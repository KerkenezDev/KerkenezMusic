using System.Text.Json;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.Core.Queue;

public sealed record PersistedQueueState
{
    public IReadOnlyList<QueueEntry> Entries { get; init; } = Array.Empty<QueueEntry>();
    public int CurrentIndex { get; init; } = -1;
    public bool IsShuffled { get; init; }
    public RepeatMode RepeatMode { get; init; } = RepeatMode.Off;
    public long PositionMs { get; init; }
}

public sealed class QueuePersistence
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly object _ioLock = new();

    public QueuePersistence(AppPaths? paths = null)
    {
        _paths = paths ?? AppPaths.Default;
        _paths.EnsureDirectories();
    }

    public void Save(QueueStateSnapshot snapshot, long positionMs)
    {
        lock (_ioLock)
        {
            try
            {
                _paths.EnsureDirectories();
                var payload = new PersistedQueueState
                {
                    Entries = snapshot.Entries,
                    CurrentIndex = snapshot.CurrentIndex,
                    IsShuffled = snapshot.IsShuffled,
                    RepeatMode = snapshot.RepeatMode,
                    PositionMs = Math.Max(0, positionMs)
                };

                string json = JsonSerializer.Serialize(payload, JsonOptions);
                string tmp = _paths.QueueJsonPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _paths.QueueJsonPath, overwrite: true);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("QueuePersistence", $"Failed saving queue.json: {ex.Message}");
            }
        }
    }

    public PersistedQueueState? Load()
    {
        lock (_ioLock)
        {
            try
            {
                if (!File.Exists(_paths.QueueJsonPath)) return null;
                string json = File.ReadAllText(_paths.QueueJsonPath);
                return JsonSerializer.Deserialize<PersistedQueueState>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("QueuePersistence", $"Failed loading queue.json: {ex.Message}");
                return null;
            }
        }
    }
}
