namespace KerkenezMusic.Core.Models;

public sealed record QueueEntry
{
    public required string EntryId { get; init; }
    public required string SourceGroupId { get; init; }
    public required string SourceLabel { get; init; }
    public required string SourceKind { get; init; } // Folder | Playlist | Single
    public int OriginalIndex { get; init; }
    public long InsertionOrder { get; init; }
    public required TrackRef Track { get; init; }
}

public sealed record QueueSourceChip
{
    public required string SourceGroupId { get; init; }
    public required string SourceLabel { get; init; }
    public required string SourceKind { get; init; }
    public int RemainingCount { get; init; }
    public int TotalCount { get; init; }
}

public sealed record QueueStateSnapshot
{
    public IReadOnlyList<QueueEntry> Entries { get; init; } = Array.Empty<QueueEntry>();
    public int CurrentIndex { get; init; } = -1;
    public bool IsShuffled { get; init; }
    public RepeatMode RepeatMode { get; init; } = RepeatMode.Off;
    public IReadOnlyList<QueueSourceChip> SourceChips { get; init; } = Array.Empty<QueueSourceChip>();
}

public sealed record PlaybackStateSnapshot
{
    public PlaybackStatus Status { get; init; } = PlaybackStatus.Stopped;
    public QueueEntry? CurrentEntry { get; init; }
    public long PositionMs { get; init; }
    public long DurationMs { get; init; }
    public double Volume { get; init; } = 80.0;
    public bool IsMuted { get; init; }
    public bool IsShuffled { get; init; }
    public RepeatMode RepeatMode { get; init; } = RepeatMode.Off;
    public PlaybackTelemetry Telemetry { get; init; } = new();
    public DominantPalette Palette { get; init; } = DominantPalette.DefaultFallback;
}
