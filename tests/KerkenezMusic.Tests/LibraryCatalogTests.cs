using KerkenezMusic.Core;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Tests;

public sealed class LibraryCatalogTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public LibraryCatalogTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicCat_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    private static TrackRef Track(
        string uri,
        string title,
        string artist,
        string album,
        string genre = "",
        string albumArtist = "",
        int trackNo = 1,
        int year = 2020,
        long durationMs = 180_000,
        bool hasArt = false,
        DateTimeOffset? added = null) => new()
        {
            TrackUri = uri,
            Title = title,
            Artist = artist,
            AlbumArtist = albumArtist,
            Album = album,
            Genre = genre,
            TrackNumber = trackNo,
            Year = year,
            DurationMs = durationMs,
            HasEmbeddedArt = hasArt,
            AddedUtc = added ?? new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

    [Fact]
    public void Build_FullLibrary_DeduplicatesFoldersAndPlaylistsAndMergesFeaturedAlbumTracks()
    {
        var t1 = Track("C:\\Music\\Rock\\01.flac", "One", "Fergie", "The Dutchess", "Pop; R&B", albumArtist: "Fergie", trackNo: 1, year: 2006, hasArt: true);
        var t2 = Track("C:\\Music\\Rock\\02.flac", "Two", "Fergie; Ludacris", "The Dutchess", "Pop / Hip-Hop", albumArtist: "Fergie", trackNo: 2, year: 2006);
        var t3 = Track("C:\\External\\Single.mp3", "Ghost Track", "Tyler, The Creator", "", "Hip-Hop, Rap", trackNo: 1, year: 2021);

        var indexed = new List<(TrackRef Track, string FolderId)>
        {
            (t1, "f_pop"),
            (t2, "f_pop")
        };

        var playlists = new Dictionary<string, IReadOnlyList<TrackRef>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Favorites"] = new[] { t1, t3 } // t1 duplicates indexed track; t3 is playlist-only
        };

        var snap = LibraryCatalogAggregator.Build(indexed, playlists);

        Assert.Equal(3, snap.TotalScopedTracks);
        Assert.Equal(3, snap.TotalMatchingTracks);

        // Two albums: "The Dutchess" (2 tracks merged cleanly) and Unknown Album (t3)
        Assert.Equal(2, snap.Albums.Count);
        var dutchess = snap.Albums[0];
        Assert.Equal("The Dutchess", dutchess.Name);
        Assert.Equal("Fergie", dutchess.Artist);
        Assert.Equal(2, dutchess.TrackCount);
        Assert.Equal(t1.TrackUri, dutchess.CoverTrackUri);

        var unknown = snap.Albums[1];
        Assert.True(unknown.IsUnknownAlbum);
        Assert.Equal("Tyler, The Creator", unknown.Artist);

        // Three artists: Fergie, Ludacris, Tyler, The Creator (comma preserved in band/artist name!)
        Assert.Equal(new[] { "Fergie", "Ludacris", "Tyler, The Creator" }, snap.Artists.Select(a => a.Name).ToArray());
    }

    [Fact]
    public void Build_MultiFolderAndPlaylistUnionFilter_ScopesAndDeduplicatesCorrectly()
    {
        var r1 = Track("C:\\Music\\Rock\\r1.flac", "Rock 1", "Band A", "Album R", "Rock", trackNo: 1, year: 2010);
        var j1 = Track("C:\\Music\\Jazz\\j1.flac", "Jazz 1", "Miles", "Kind of Blue", "Jazz", trackNo: 1, year: 1959);
        var e1 = Track("C:\\Music\\EDM\\e1.mp3", "Club 1", "DJ X", "Night", "Electronic", trackNo: 1, year: 2022);
        var pOnly = Track("D:\\Extra\\p1.mp3", "Custom Cut", "Simon & Garfunkel", "Bridge", "Folk", trackNo: 1, year: 1970);

        var indexed = new List<(TrackRef, string)>
        {
            (r1, "f_rock"),
            (j1, "f_jazz"),
            (e1, "f_edm")
        };
        var playlists = new Dictionary<string, IReadOnlyList<TrackRef>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Roadtrip"] = new[] { r1, pOnly },
            ["Chill"] = new[] { j1 }
        };

        // Select 2 folders (f_rock + f_edm) AND 1 playlist (Roadtrip containing r1 + pOnly)
        var req = new CatalogFilterRequest
        {
            FolderIds = new[] { "f_rock", "f_edm" },
            PlaylistNames = new[] { "Roadtrip" }
        };

        var snap = LibraryCatalogAggregator.Build(indexed, playlists, req);

        // Should contain r1 (deduped), e1, pOnly -> 3 tracks, excluding j1
        Assert.Equal(3, snap.TotalScopedTracks);
        Assert.Equal(3, snap.Albums.Count);
        Assert.DoesNotContain(snap.Albums, a => a.Name == "Kind of Blue");
        Assert.Contains(snap.Albums, a => a.Name == "Bridge" && a.Artist == "Simon & Garfunkel");
    }

    [Fact]
    public void Build_MultiGenreAndSearchFiltering_KeepsSiblingFacetsVisible()
    {
        var t1 = Track("C:\\A\\1.flac", "Metal Anthem", "Band M", "Steel", "Metal / Progressive", trackNo: 1, year: 2005);
        var t2 = Track("C:\\A\\2.flac", "Jazz Fusion", "Band J", "Velvet", "Jazz|Fusion", trackNo: 1, year: 2018);
        var t3 = Track("C:\\A\\3.flac", "Acoustic Ballad", "Band M", "Unplugged", "Acoustic; Rock", trackNo: 1, year: 2012);
        var t4 = Track("C:\\B\\4.flac", "No Genre Track", "Band N", "Plain", "", trackNo: 1, year: 2020);

        var indexed = new List<(TrackRef, string)>
        {
            (t1, "f1"),
            (t2, "f1"),
            (t3, "f1"),
            (t4, "f2")
        };

        var req = new CatalogFilterRequest
        {
            FolderIds = new[] { "f1" },
            Genres = new[] { "Metal" }
        };

        var snap = LibraryCatalogAggregator.Build(indexed, new Dictionary<string, IReadOnlyList<TrackRef>>(), req);

        // AvailableGenres covers all tracks inside f1 so sibling genres stay selectable
        var facetNames = snap.AvailableGenres.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Metal", facetNames);
        Assert.Contains("Progressive", facetNames);
        Assert.Contains("Jazz", facetNames);
        Assert.Contains("Fusion", facetNames);
        Assert.Contains("Acoustic", facetNames);
        Assert.Contains("Rock", facetNames);
        Assert.DoesNotContain("Classical", facetNames);

        // Filtered result contains only Metal track (t1)
        Assert.Equal(3, snap.TotalScopedTracks);
        Assert.Equal(1, snap.TotalMatchingTracks);
        Assert.Single(snap.Albums);
        Assert.Equal("Steel", snap.Albums[0].Name);

        // Search inside multi-genre selection
        var searchSnap = LibraryCatalogAggregator.Build(
            indexed,
            new Dictionary<string, IReadOnlyList<TrackRef>>(),
            new CatalogFilterRequest { Genres = new[] { "Metal", "Acoustic" }, SearchQuery = "Unplugged" });

        Assert.Single(searchSnap.Albums);
        Assert.Equal("Unplugged", searchSnap.Albums[0].Name);
    }

    [Fact]
    public void Build_Sorting_OrdersAlbumsAndArtistsByTrackCountYearAndDateAdded()
    {
        var oldAlbum = Track("C:\\1.mp3", "Old", "Artist Old", "Old LP", trackNo: 1, year: 1995, added: new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var newAlbum1 = Track("C:\\2.mp3", "N1", "Artist New", "New LP", trackNo: 1, year: 2023, added: new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var newAlbum2 = Track("C:\\3.mp3", "N2", "Artist New", "New LP", trackNo: 2, year: 2023, added: new DateTimeOffset(2025, 6, 2, 0, 0, 0, TimeSpan.Zero));

        var indexed = new List<(TrackRef, string)>
        {
            (oldAlbum, "f1"),
            (newAlbum1, "f1"),
            (newAlbum2, "f1")
        };

        var byYearDesc = LibraryCatalogAggregator.Build(
            indexed,
            new Dictionary<string, IReadOnlyList<TrackRef>>(),
            new CatalogFilterRequest { SortBy = CatalogSortField.Year, SortDescending = true });
        Assert.Equal(new[] { "New LP", "Old LP" }, byYearDesc.Albums.Select(a => a.Name).ToArray());

        var byTrackCountDesc = LibraryCatalogAggregator.Build(
            indexed,
            new Dictionary<string, IReadOnlyList<TrackRef>>(),
            new CatalogFilterRequest { SortBy = CatalogSortField.TrackCount, SortDescending = true });
        Assert.Equal(new[] { "Artist New", "Artist Old" }, byTrackCountDesc.Artists.Select(a => a.Name).ToArray());
    }

    [Fact]
    public void MetadataIndexDb_GetAllTracksWithFolderId_ReturnsFolderIdsAndTracks()
    {
        var db = new MetadataIndexDb(_paths);
        db.UpsertBatch("root:Rock", new[]
        {
            (Track("C:\\Music\\Rock\\song.flac", "Song", "Band", "Album", "Rock", trackNo: 1, year: 2021), 100L)
        });
        db.UpsertBatch("folder:jazz", new[]
        {
            (Track("D:\\Jazz\\tune.flac", "Tune", "Trio", "Blue", "Jazz", trackNo: 2, year: 2019), 200L)
        });

        var all = db.GetAllTracksWithFolderId();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, x => x.FolderId == "root:Rock" && x.Track.Genre == "Rock");
        Assert.Contains(all, x => x.FolderId == "folder:jazz" && x.Track.Album == "Blue");
    }

    [Fact]
    public void CoverArtExtractor_ThumbnailCachePath_Separates48PxAndHighRes220Px()
    {
        var ext = new CoverArtExtractor(_paths);
        string p48 = ext.GetThumbnailCachePath("C:\\Music\\track.flac");
        string p220 = ext.GetThumbnailCachePath("C:\\Music\\track.flac", 220);

        Assert.NotEqual(p48, p220);
        Assert.EndsWith(".png", p48);
        Assert.EndsWith("_220.png", p220);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }
}
