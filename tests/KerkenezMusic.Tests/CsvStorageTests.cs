using KerkenezMusic.Core;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Tests;

public sealed class CsvStorageTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public CsvStorageTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    [Fact]
    public void CsvCodec_HandlesQuotesCommasAndNewlines_RoundTrip()
    {
        var rows = new List<string[]>
        {
            new[] { "position", "title", "artist" },
            new[] { "0", "Hello, \"World\"", "Line1\nLine2" }
        };

        string csv = CsvCodec.Serialize(rows);
        var parsed = CsvCodec.Parse(csv);

        Assert.Equal(2, parsed.Count);
        Assert.Equal("Hello, \"World\"", parsed[1][1]);
        Assert.Equal("Line1\nLine2", parsed[1][2]);
    }

    [Fact]
    public void FolderStore_CrudAndPersistence_Works()
    {
        var store = new FolderStore(_paths);
        string musicDir = Path.Combine(_root, "MyMusic");
        Directory.CreateDirectory(musicDir);

        var added = store.AddFolder(musicDir, recursive: true, name: "Chill");
        Assert.Equal("Chill", added.Name);
        Assert.True(File.Exists(_paths.FoldersCsvPath));

        var folders = store.GetFolders();
        Assert.Single(folders);
        Assert.True(folders[0].Recursive);

        Assert.True(store.SetRecursive(added.Id, false));
        Assert.False(store.GetFolders()[0].Recursive);

        Assert.True(store.RemoveFolder(added.Id));
        Assert.Empty(store.GetFolders());
    }

    [Fact]
    public void CsvPlaylistStore_Crud_LocalTracks_Reorder_Dedupe_HandEdited_AndM3u()
    {
        var store = new CsvPlaylistStore(_paths);
        string song1 = Path.Combine(_root, "a.flac");
        string song2 = Path.Combine(_root, "b.mp3");
        string song3 = Path.Combine(_root, "c.opus");
        File.WriteAllBytes(song1, Array.Empty<byte>());
        File.WriteAllBytes(song2, Array.Empty<byte>());
        File.WriteAllBytes(song3, Array.Empty<byte>());

        store.CreatePlaylist("Roadtrip");
        store.AddTracks("Roadtrip", new[]
        {
            new TrackRef { TrackUri = song1, Title = "Song A", Artist = "Artist 1", DurationMs = 120000 },
            new TrackRef { TrackUri = song3, Title = "Song C", Artist = "Artist 3", DurationMs = 200000 },
            new TrackRef { TrackUri = song1, Title = "Song A", Artist = "Artist 1", DurationMs = 120000 },
            new TrackRef { TrackUri = Path.Combine(_root, "missing.mp3"), Title = "Offline", Artist = "Lost" }
        });

        // Deduplicate removes duplicate song1
        int removedDupes = store.Deduplicate("Roadtrip");
        Assert.Equal(1, removedDupes);

        var tracks = store.GetTracks("Roadtrip");
        Assert.Equal(3, tracks.Count);
        Assert.True(tracks[0].Track.IsAvailable);
        Assert.True(tracks[1].Track.IsAvailable);
        Assert.False(tracks[2].Track.IsAvailable); // Missing local file preserved!

        // Reorder: move missing track (index 2) to index 0
        store.ReorderTracks("Roadtrip", new[] { 2 }, 0);
        tracks = store.GetTracks("Roadtrip");
        Assert.Equal("Offline", tracks[0].Track.Title);

        // Relink missing track to song2
        Assert.True(store.RelinkTrack("Roadtrip", 0, song2));
        tracks = store.GetTracks("Roadtrip");
        Assert.True(tracks[0].Track.IsAvailable);

        // Legacy 9-column CSV containing a cloud row skips the cloud row cleanly while preserving local rows
        string legacyPath = store.GetPlaylistFilePath("LegacyMixed");
        File.WriteAllText(legacyPath,
            $"position,source_type,provider_id,track_uri,title,artist,album,duration_ms,added_utc\r\n" +
            $"0,local,,\"{song1}\",Local One,Artist A,Alb,120000,2026-01-01T00:00:00Z\r\n" +
            $"1,cloud,ytmusic,yt_abc123,Cloud Old,Artist B,Alb,180000,2026-01-01T00:00:00Z\r\n");
        var legacyTracks = store.GetTracks("LegacyMixed");
        Assert.Single(legacyTracks);
        Assert.Equal("Local One", legacyTracks[0].Track.Title);

        // Hand-edited minimal CSV tolerance + enrichment callback
        string handPath = store.GetPlaylistFilePath("HandEdited");
        File.WriteAllText(handPath, $"{song1}\r\n");
        var handTracks = store.GetTracks("HandEdited", uri => new TrackRef
        {
            TrackUri = uri,
            Title = "Enriched Title",
            Artist = "Enriched Artist",
            DurationMs = 95000
        });
        Assert.Single(handTracks);
        Assert.Equal("Enriched Title", handTracks[0].Track.Title);
        Assert.Equal(95000, handTracks[0].Track.DurationMs);

        // M3U export + import
        string m3uPath = Path.Combine(_root, "out.m3u8");
        store.ExportM3u("Roadtrip", m3uPath);
        var imported = store.ImportM3u(m3uPath, "ImportedList");
        Assert.Equal(3, imported.TrackCount);
    }

    [Fact]
    public void CsvPlaylistStore_RejectsPathTraversalAndAbsolutePathsOutsidePlaylistsFolder()
    {
        var store = new CsvPlaylistStore(_paths);
        string outsideCsv = Path.Combine(_root, "folders.csv");
        File.WriteAllText(outsideCsv, "id,name,path,recursive,added_utc\r\nf1,Secret,C:\\Music\\Secret,true,2026-01-01T00:00:00Z\r\n");

        Assert.Empty(store.GetTracks(@"..\folders"));
        Assert.Empty(store.GetTracks(@"..\folders.csv"));
        Assert.Empty(store.GetTracks(outsideCsv));

        Assert.False(store.DeletePlaylist(@"..\folders"));
        Assert.False(store.DeletePlaylist(outsideCsv));
        Assert.True(File.Exists(outsideCsv));
    }

    [Fact]
    public void CsvPlaylistStore_FavoritesLifecycle_AndProtection_Works()
    {
        var store = new CsvPlaylistStore(_paths);
        string song1 = Path.Combine(_root, "fav1.flac");
        string song2 = Path.Combine(_root, "fav2.mp3");
        File.WriteAllBytes(song1, Array.Empty<byte>());
        File.WriteAllBytes(song2, Array.Empty<byte>());

        store.CreatePlaylist("AAA First Alphabetically");
        var favSummary = store.EnsureFavoritesPlaylist();
        Assert.Equal(CsvPlaylistStore.FavoritesPlaylistName, favSummary.Name);

        // Favorites is always pinned first in GetPlaylists()
        var playlists = store.GetPlaylists();
        Assert.Equal(2, playlists.Count);
        Assert.Equal(CsvPlaylistStore.FavoritesPlaylistName, playlists[0].Name);

        var t1 = new TrackRef { TrackUri = song1, Title = "Fav One", Artist = "Artist A", DurationMs = 180_000 };
        var t2 = new TrackRef { TrackUri = song2, Title = "Fav Two", Artist = "Artist B", DurationMs = 200_000 };

        // Toggle on -> off -> on
        var added = store.ToggleFavorite(t1);
        Assert.True(added.IsFavorite);
        Assert.Single(added.FavoriteUris);
        Assert.Contains(song1, store.GetFavoriteTrackUris());

        // AddTracks on Favorites deduplicates
        int addedCount = store.AddTracks(CsvPlaylistStore.FavoritesPlaylistName, new[] { t1, t2 });
        Assert.Equal(1, addedCount);
        Assert.Equal(2, store.GetFavoriteTrackUris().Count);

        var removed = store.ToggleFavorite(t1);
        Assert.False(removed.IsFavorite);
        Assert.Single(removed.FavoriteUris);
        Assert.DoesNotContain(song1, store.GetFavoriteTrackUris());
        Assert.Contains(song2, store.GetFavoriteTrackUris());

        // Protection against renaming or deleting Favorites
        Assert.Throws<InvalidOperationException>(() => store.RenamePlaylist("Favorites", "Renamed"));
        Assert.Throws<InvalidOperationException>(() => store.RenamePlaylist("AAA First Alphabetically", "Favorites"));
        Assert.Throws<InvalidOperationException>(() => store.DeletePlaylist("Favorites"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
