namespace KerkenezMusic.Core.Models;

public sealed record TrackRef
{
    public string TrackUri { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public int TrackNumber { get; init; }
    public int Year { get; init; }
    public string Genre { get; init; } = "";
    public long DurationMs { get; init; }
    public string Codec { get; init; } = "";
    public int BitrateKbps { get; init; }
    public int SampleRateHz { get; init; }
    public int BitDepth { get; init; }
    public int Channels { get; init; }
    public long FileSizeBytes { get; init; }
    public bool HasEmbeddedArt { get; init; }
    public bool HasEmbeddedLyrics { get; init; }
    public bool IsAvailable { get; init; } = true;
    public DateTimeOffset AddedUtc { get; init; } = DateTimeOffset.UtcNow;

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title)
        ? Path.GetFileNameWithoutExtension(TrackUri)
        : Title;

    public string DisplayArtist => string.IsNullOrWhiteSpace(Artist)
        ? "Unknown Artist"
        : Artist;
}

public sealed record WatchedFolder
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool Recursive { get; init; } = true;
    public DateTimeOffset AddedUtc { get; init; } = DateTimeOffset.UtcNow;
    public int TrackCount { get; init; }
    public bool IsFromRootScan { get; init; }
}

public sealed record PlaylistSummary
{
    public string Name { get; init; } = "";
    public string FileName { get; init; } = "";
    public string FilePath { get; init; } = "";
    public int TrackCount { get; init; }
    public DateTimeOffset LastModifiedUtc { get; init; }
}

public sealed record PlaylistTrackItem
{
    public int Position { get; init; }
    public required TrackRef Track { get; init; }
}
