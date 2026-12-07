using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Navigation;

namespace KerkenezMusic.Tests;

public sealed class StartupSourceResolverTests
{
    private static readonly IReadOnlyList<WatchedFolder> Folders = new List<WatchedFolder>
    {
        new() { Id = "root:Rock", Name = "Rock", Path = "C:\\Music\\Rock" },
        new() { Id = "root:Metal", Name = "Metal", Path = "C:\\Music\\Metal" }
    };

    private static readonly IReadOnlyList<PlaylistSummary> Playlists = new List<PlaylistSummary>
    {
        new() { Name = "Roadtrip" },
        new() { Name = "Late Night" }
    };

    private static QueueEntry Entry(string kind, string label, TrackRef track, string groupId = "g1") => new()
    {
        EntryId = Guid.NewGuid().ToString("N"),
        SourceGroupId = groupId,
        SourceLabel = label,
        SourceKind = kind,
        Track = track
    };

    [Fact]
    public void Resolve_ActiveEntry_PicksFolderPlaylistAlbumArtistAndMixOverTopFolder()
    {
        var track = new TrackRef { TrackUri = "C:\\Music\\Metal\\m1.flac", Title = "Song", Artist = "Dream Theater", Album = "Octavarium", AlbumArtist = "Dream Theater" };

        var metalFolder = Entry("Folder", "Folder: Metal", track);
        var plEntry = Entry("Playlist", "Playlist: Late Night", track);
        var albumEntry = Entry("Album", "Album: Octavarium", track);
        var artistEntry = Entry("Artist", "Artist: Dream Theater", track);
        var mixEntry = Entry("Mix", "Daily Mix 2", track);

        var rFolder = StartupSourceResolver.Resolve(
            new PlaybackStateSnapshot { CurrentEntry = metalFolder },
            new QueueStateSnapshot { Entries = new[] { metalFolder }, CurrentIndex = 0 },
            Folders,
            Playlists);
        Assert.Equal(StartupTargetKind.Folder, rFolder.Kind);
        Assert.Equal("root:Metal", rFolder.FolderId);

        var rPlaylist = StartupSourceResolver.Resolve(
            new PlaybackStateSnapshot { CurrentEntry = plEntry },
            new QueueStateSnapshot { Entries = new[] { plEntry }, CurrentIndex = 0 },
            Folders,
            Playlists);
        Assert.Equal(StartupTargetKind.Playlist, rPlaylist.Kind);
        Assert.Equal("Late Night", rPlaylist.PlaylistName);

        var rAlbum = StartupSourceResolver.Resolve(
            new PlaybackStateSnapshot { CurrentEntry = albumEntry },
            new QueueStateSnapshot { Entries = new[] { albumEntry }, CurrentIndex = 0 },
            Folders,
            Playlists);
        Assert.Equal(StartupTargetKind.Album, rAlbum.Kind);
        Assert.Equal("Octavarium", rAlbum.AlbumName);
        Assert.Equal("Dream Theater", rAlbum.ArtistName);

        var rArtist = StartupSourceResolver.Resolve(
            new PlaybackStateSnapshot { CurrentEntry = artistEntry },
            new QueueStateSnapshot { Entries = new[] { artistEntry }, CurrentIndex = 0 },
            Folders,
            Playlists);
        Assert.Equal(StartupTargetKind.Artist, rArtist.Kind);
        Assert.Equal("Dream Theater", rArtist.ArtistName);

        var rMix = StartupSourceResolver.Resolve(
            new PlaybackStateSnapshot { CurrentEntry = mixEntry },
            new QueueStateSnapshot { Entries = new[] { mixEntry }, CurrentIndex = 0 },
            Folders,
            Playlists);
        Assert.Equal(StartupTargetKind.Mix, rMix.Kind);
        Assert.Equal("Daily Mix 2", rMix.MixLabel);
    }

    [Fact]
    public void Resolve_MultiSourceQueueWithoutCurrentEntry_PicksFirstSourceChip()
    {
        var track = new TrackRef { TrackUri = "C:\\Music\\m1.flac", Title = "T1", Artist = "Opeth", Album = "Still Life" };
        var e1 = Entry("Playlist", "Playlist: Roadtrip", track, "g_pl");
        var e2 = Entry("Folder", "Folder: Rock", track, "g_fol");

        var queue = new QueueStateSnapshot
        {
            Entries = new[] { e1, e2 },
            CurrentIndex = -1,
            SourceChips = new[]
            {
                new QueueSourceChip { SourceGroupId = "g_pl", SourceLabel = "Playlist: Roadtrip", SourceKind = "Playlist", RemainingCount = 1, TotalCount = 1 },
                new QueueSourceChip { SourceGroupId = "g_fol", SourceLabel = "Folder: Rock", SourceKind = "Folder", RemainingCount = 1, TotalCount = 1 }
            }
        };

        var res = StartupSourceResolver.Resolve(new PlaybackStateSnapshot(), queue, Folders, Playlists);
        Assert.Equal(StartupTargetKind.Playlist, res.Kind);
        Assert.Equal("Roadtrip", res.PlaylistName);
    }

    [Fact]
    public void Resolve_DeletedFolderOrEmptyQueue_FallsBackGracefully()
    {
        var track = new TrackRef { TrackUri = "C:\\Music\\deleted.flac", Title = "X", Artist = "Band", Album = "Alb" };
        var deletedFolder = Entry("Folder", "Folder: MissingFolder", track, "g_del");
        var secondPlaylist = Entry("Playlist", "Playlist: Roadtrip", track, "g_pl");

        var withSecondSource = StartupSourceResolver.Resolve(
            new PlaybackStateSnapshot { CurrentEntry = deletedFolder },
            new QueueStateSnapshot
            {
                Entries = new[] { deletedFolder, secondPlaylist },
                CurrentIndex = 0,
                SourceChips = new[]
                {
                    new QueueSourceChip { SourceGroupId = "g_del", SourceLabel = "Folder: MissingFolder", SourceKind = "Folder", RemainingCount = 1, TotalCount = 1 },
                    new QueueSourceChip { SourceGroupId = "g_pl", SourceLabel = "Playlist: Roadtrip", SourceKind = "Playlist", RemainingCount = 1, TotalCount = 1 }
                }
            },
            Folders,
            Playlists);
        Assert.Equal(StartupTargetKind.Playlist, withSecondSource.Kind);
        Assert.Equal("Roadtrip", withSecondSource.PlaylistName);

        var emptyQueue = StartupSourceResolver.Resolve(new PlaybackStateSnapshot(), new QueueStateSnapshot(), Folders, Playlists);
        Assert.Equal(StartupTargetKind.Folder, emptyQueue.Kind);
        Assert.Equal("root:Rock", emptyQueue.FolderId);

        var playlistOnly = StartupSourceResolver.Resolve(new PlaybackStateSnapshot(), new QueueStateSnapshot(), Array.Empty<WatchedFolder>(), Playlists);
        Assert.Equal(StartupTargetKind.Playlist, playlistOnly.Kind);
        Assert.Equal("Roadtrip", playlistOnly.PlaylistName);
    }
}
