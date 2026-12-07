using KerkenezMusic.Core.AudioAnalysis;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.Daemon;

public sealed class BackgroundSonicAnalyzer : IDisposable
{
    private readonly MetadataIndexDb _indexDb;
    private readonly Func<bool> _isEnabled;
    private readonly object _gate = new();

    private CancellationTokenSource? _runCts;
    private Task? _workerTask;
    private volatile bool _isRunning;
    private bool _disposed;

    public bool IsRunning => _isRunning;

    public event Action? ProgressUpdated;
    public event Action? PassCompleted;

    public BackgroundSonicAnalyzer(MetadataIndexDb indexDb, Func<bool> isEnabled)
    {
        _indexDb = indexDb;
        _isEnabled = isEnabled;
    }

    public void TriggerScan(bool immediate = false)
    {
        if (_disposed || !_isEnabled())
        {
            StopCurrentRun();
            return;
        }

        lock (_gate)
        {
            if (_disposed || !_isEnabled()) return;
            _runCts?.Cancel();
            _runCts?.Dispose();
            _runCts = new CancellationTokenSource();
            var ct = _runCts.Token;
            _workerTask = Task.Run(() => RunPassAsync(immediate, ct), ct);
        }
    }

    public void StopCurrentRun()
    {
        lock (_gate)
        {
            try { _runCts?.Cancel(); } catch { }
            _isRunning = false;
        }
    }

    private async Task RunPassAsync(bool immediate, CancellationToken ct)
    {
        try
        {
            if (!immediate)
                await Task.Delay(TimeSpan.FromSeconds(4), ct);

            if (ct.IsCancellationRequested || !_isEnabled() || !OperatingSystem.IsWindows())
                return;

            _isRunning = true;

            var indexed = _indexDb.GetAllTrackFingerprints();
            var existingSonic = _indexDb.GetSonicFeatureFingerprints();

            var pending = new List<(string Path, FileFingerprint Fp)>();
            foreach (var (path, fp) in indexed)
            {
                if (existingSonic.TryGetValue(path, out var sfp) &&
                    sfp.FileSizeBytes == fp.FileSizeBytes &&
                    sfp.LastWriteUtcTicks == fp.LastWriteUtcTicks)
                {
                    continue;
                }
                pending.Add((path, fp));
            }

            if (pending.Count == 0)
            {
                _isRunning = false;
                return;
            }

            int analyzedInPass = 0;
            foreach (var (path, fp) in pending)
            {
                if (ct.IsCancellationRequested || !_isEnabled())
                    break;

                if (File.Exists(path))
                {
                    var feat = WindowsMediaFoundationDecoder.DecodeAndExtract(path, fp.FileSizeBytes, fp.LastWriteUtcTicks);
                    if (feat != null)
                    {
                        _indexDb.UpsertSonicFeature(feat);
                        analyzedInPass++;
                    }
                }

                if (analyzedInPass > 0 && (analyzedInPass % 20) == 0)
                    ProgressUpdated?.Invoke();

                await Task.Delay(35, ct);
            }

            _isRunning = false;
            if (analyzedInPass > 0)
                PassCompleted?.Invoke();
        }
        catch (OperationCanceledException)
        {
            _isRunning = false;
        }
        catch (Exception ex)
        {
            _isRunning = false;
            AppLogger.Debug("SonicAnalyzer", $"Background pass stopped: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCurrentRun();
        lock (_gate)
        {
            try { _runCts?.Dispose(); } catch { }
            _runCts = null;
        }
    }
}
