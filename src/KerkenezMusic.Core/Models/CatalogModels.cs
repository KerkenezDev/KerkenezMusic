namespace KerkenezMusic.Core.Models;

public enum CatalogBrowseKind
{
    Albums = 0,
    Artists = 1
}

public enum CatalogSortField
{
    Name = 0,
    Artist = 1,
    TrackCount = 2,
    Year = 3,
    DateAdded = 4
}

public sealed record CatalogFilterRequest
{
    public IReadOnlyList<string> FolderIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> PlaylistNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
    public string SearchQuery { get; init; } = "";
    public CatalogSortField SortBy { get; init; } = CatalogSortField.Name;
    public bool SortDescending { get; init; } = false;
}

public sealed record GenreFacet(string Name, int TrackCount);

public sealed record AlbumCatalogItem
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsUnknownAlbum { get; init; }
    public string Artist { get; init; } = "";
    public bool IsVariousArtists { get; init; }
    public int Year { get; init; }
    public int TrackCount { get; init; }
    public long TotalDurationMs { get; init; }
    public DateTimeOffset LatestAddedUtc { get; init; }
    public string CoverTrackUri { get; init; } = "";
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
    public IReadOnlyList<TrackRef> Tracks { get; init; } = Array.Empty<TrackRef>();
}

public sealed record ArtistCatalogItem
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsUnknownArtist { get; init; }
    public int AlbumCount { get; init; }
    public int TrackCount { get; init; }
    public long TotalDurationMs { get; init; }
    public int LatestYear { get; init; }
    public DateTimeOffset LatestAddedUtc { get; init; }
    public string CoverTrackUri { get; init; } = "";
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
    public IReadOnlyList<TrackRef> Tracks { get; init; } = Array.Empty<TrackRef>();
}

public sealed record LibraryCatalogSnapshot
{
    public IReadOnlyList<AlbumCatalogItem> Albums { get; init; } = Array.Empty<AlbumCatalogItem>();
    public IReadOnlyList<ArtistCatalogItem> Artists { get; init; } = Array.Empty<ArtistCatalogItem>();
    public IReadOnlyList<GenreFacet> AvailableGenres { get; init; } = Array.Empty<GenreFacet>();
    public int TotalMatchingTracks { get; init; }
    public int TotalScopedTracks { get; init; }
}
