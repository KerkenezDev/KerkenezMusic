using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.UI.Ipc;

public sealed class NamedPipeIpcClient : IDisposable
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IpcEnvelope>> _pending = new();
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamWriter? _writer;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private bool _disposed;

    public bool IsConnected => _pipe is { IsConnected: true };

    public event Action<string, JsonElement?>? EventReceived;
    public event Action<bool>? ConnectionStateChanged;

    public async Task ConnectAndEnsureDaemonAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;

        await _connectLock.WaitAsync(ct);
        try
        {
            if (IsConnected) return;

            if (!await TryConnectOnceAsync(400, ct))
            {
                StartDaemonProcess();
                for (int i = 0; i < 20; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (await TryConnectOnceAsync(350, ct))
                        break;
                    await Task.Delay(150, ct);
                }
            }

            if (!IsConnected)
                throw new TimeoutException("Could not connect to Kerkenez Music daemon over Named-Pipe IPC.");
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task<bool> TryConnectOnceAsync(int timeoutMs, CancellationToken ct)
    {
        NamedPipeClientStream? pipe = null;
        try
        {
            pipe = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeoutMs, ct);

            _pipe = pipe;
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            _cts = new CancellationTokenSource();
            _readTask = Task.Run(() => ReadLoopAsync(pipe, _cts.Token));
            ConnectionStateChanged?.Invoke(true);
            return true;
        }
        catch
        {
            pipe?.Dispose();
            return false;
        }
    }

    private static void StartDaemonProcess()
    {
        try
        {
            if (Mutex.TryOpenExisting(IpcConstants.TrayDaemonMutexName, out var existing))
            {
                existing.Dispose();
                return;
            }

            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return;

            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--daemon",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("IpcClient", $"Failed spawning daemon: {ex.Message}");
        }
    }

    public async Task<T?> SendAsync<T>(string command, object? payload = null, CancellationToken ct = default)
    {
        var resp = await SendRawAsync(command, payload, ct);
        if (!resp.Ok)
            throw new InvalidOperationException(resp.Error ?? $"IPC command '{command}' failed.");

        if (!resp.Payload.HasValue) return default;
        return resp.Payload.Value.Deserialize<T>(IpcJson.Options);
    }

    public async Task SendAsync(string command, object? payload = null, CancellationToken ct = default)
    {
        var resp = await SendRawAsync(command, payload, ct);
        if (!resp.Ok)
            throw new InvalidOperationException(resp.Error ?? $"IPC command '{command}' failed.");
    }

    private async Task<IpcEnvelope> SendRawAsync(string command, object? payload, CancellationToken ct)
    {
        if (!IsConnected)
            await ConnectAndEnsureDaemonAsync(ct);

        string id = Guid.NewGuid().ToString("N")[..12];
        var tcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var env = new IpcEnvelope
        {
            Kind = "request",
            Id = id,
            Command = command,
            Payload = payload != null ? JsonSerializer.SerializeToElement(payload, IpcJson.Options) : null
        };

        string line = JsonSerializer.Serialize(env, IpcJson.Options);

        try
        {
            await _writeLock.WaitAsync(ct);
            try
            {
                if (_writer == null || _pipe is not { IsConnected: true })
                    throw new IOException("IPC pipe disconnected.");
                await _writer.WriteLineAsync(line);
            }
            finally
            {
                _writeLock.Release();
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
            using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
            return await tcs.Task;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                IpcEnvelope? msg;
                try { msg = JsonSerializer.Deserialize<IpcEnvelope>(line, IpcJson.Options); }
                catch { continue; }

                if (msg == null) continue;

                if (string.Equals(msg.Kind, "response", StringComparison.OrdinalIgnoreCase))
                {
                    if (_pending.TryRemove(msg.Id, out var tcs))
                        tcs.TrySetResult(msg);
                }
                else if (string.Equals(msg.Kind, "event", StringComparison.OrdinalIgnoreCase))
                {
                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher != null && !dispatcher.HasShutdownStarted)
                    {
                        _ = dispatcher.BeginInvoke(() => EventReceived?.Invoke(msg.Command, msg.Payload));
                    }
                }
            }
        }
        catch { }
        finally
        {
            foreach (var kv in _pending)
            {
                kv.Value.TrySetCanceled();
            }
            _pending.Clear();
            ConnectionStateChanged?.Invoke(false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _connectLock.Dispose();
        _writeLock.Dispose();
        _cts?.Dispose();
    }
}
