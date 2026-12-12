using System.Text.Json;
using KerkenezMusic.Audio;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Recommendations;
using KerkenezMusic.Daemon;

namespace KerkenezMusic.Tests;

public sealed class RecommendationEngineTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public RecommendationEngineTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicRec_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    private static TrackRef Track(string uri, string title, string artist, string album, string genre, int year = 2020) => new()
    {
        TrackUri = uri,
        Title = title,
        Artist = artist,
        Album = album,
        Genre = genre,
        Year = year,
        DurationMs = 220_000,
        HasEmbeddedArt = true
    };

    private static RecommendationContext BuildSampleLibraryContext()
    {
        var metal = new[]
        {
            Track("C:\\Music\\Metal\\m1.flac", "Pull Me Under", "Dream Theater", "Images", "Prog Metal", 1992),
            Track("C:\\Music\\Metal\\m2.flac", "Panic Attack", "Dream Theater", "Octavarium", "Prog Metal", 2005),
            Track("C:\\Music\\Metal\\m3.flac", "Harvest", "Opeth", "Blackwater Park", "Prog Metal", 2001),
            Track("C:\\Music\\Metal\\m4.flac", "Hallowed Be Thy Name", "Iron Maiden", "Number", "Heavy Metal", 1982)
        };
        var pop = new[]
        {
            Track("C:\\Music\\Pop\\p1.mp3", "Style", "Taylor Swift", "1989", "Pop", 2014),
            Track("C:\\Music\\Pop\\p2.mp3", "Blank Space", "Taylor Swift", "1989", "Pop", 2014),
            Track("C:\\Music\\Pop\\p3.mp3", "Levitating", "Dua Lipa", "Future Nostalgia", "Pop; Synth-Pop", 2020),
            Track("C:\\Music\\Pop\\p4.mp3", "Don't Start Now", "Dua Lipa", "Future Nostalgia", "Pop", 2020)
        };
        var jazz = new[]
        {
            Track("C:\\Music\\Jazz\\j1.flac", "So What", "Miles Davis", "Kind of Blue", "Jazz", 1959),
            Track("C:\\Music\\Jazz\\j2.flac", "Blue in Green", "Miles Davis", "Kind of Blue", "Jazz", 1959),
            Track("C:\\Music\\Jazz\\j3.flac", "Take Five", "Dave Brubeck", "Time Out", "Jazz", 1959),
            Track("C:\\Music\\Jazz\\j4.flac", "Autumn Leaves", "Bill Evans", "Portrait in Jazz", "Jazz", 1960)
        };

        var indexed = new List<(TrackRef Track, string FolderId)>();
        indexed.AddRange(metal.Select(t => (t, "root:Metal")));
        indexed.AddRange(pop.Select(t => (t, "root:Pop")));
        indexed.AddRange(jazz.Select(t => (t, "root:Jazz")));

        var sonic = new Dictionary<string, TrackSonicFeatures>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in metal)
            sonic[t.TrackUri] = new TrackSonicFeatures { TrackUri = t.TrackUri, RmsEnergy = 0.78f, SpectralCentroid = 0.62f, HighBandRatio = 0.55f, TempoBpm = 148f, TempoConfidence = 0.8f };
        foreach (var t in pop)
            sonic[t.TrackUri] = new TrackSonicFeatures { TrackUri = t.TrackUri, RmsEnergy = 0.58f, SpectralCentroid = 0.45f, HighBandRatio = 0.35f, TempoBpm = 118f, TempoConfidence = 0.9f };
        foreach (var t in jazz)
            sonic[t.TrackUri] = new TrackSonicFeatures { TrackUri = t.TrackUri, RmsEnergy = 0.24f, SpectralCentroid = 0.22f, HighBandRatio = 0.16f, TempoBpm = 92f, TempoConfidence = 0.7f };

        return new RecommendationContext
        {
            IndexedTracks = indexed,
            SonicFeatures = sonic
        };
    }

    [Fact]
    public void GenerateMixesHub_ColdStartClustersDistinctVibesAndDeterministicRefresh()
    {
        var ctx = BuildSampleLibraryContext();
        var now = new DateTime(2026, 12, 7, 14, 0, 0);

        var snapA = RecommendationEngine.GenerateMixesHub(ctx, now, refreshSalt: 0);
        var snapB = RecommendationEngine.GenerateMixesHub(ctx, now, refreshSalt: 0);

        Assert.NotEmpty(snapA.Mixes);
        Assert.Equal(MixKind.Daylist, snapA.Mixes[0].Kind);
        Assert.Contains(snapA.Mixes, m => m.Kind == MixKind.DailyMix);
        Assert.Contains(snapA.Mixes, m => m.Kind == MixKind.Rediscover);
        Assert.Equal(12, snapA.Insights.TotalLibraryTrackCount);
        Assert.Equal(12, snapA.Insights.AnalyzedTrackCount);

        // Deterministic same day & salt
        Assert.Equal(
            snapA.Mixes[0].Tracks.Select(t => t.TrackUri).ToArray(),
            snapB.Mixes[0].Tracks.Select(t => t.TrackUri).ToArray());

        // Each mix has reason tags and cover art URIs
        foreach (var mix in snapA.Mixes)
        {
            Assert.NotEmpty(mix.Tracks);
            Assert.NotEmpty(mix.CoverTrackUris);
            Assert.NotEmpty(mix.ReasonTags);
        }
    }

    [Fact]
    public void GenerateMixesHub_DaylistAdaptsToTimeBucketAndRediscoverPrefersOldFavorites()
    {
        var baseCtx = BuildSampleLibraryContext();
        var lateNightTrack = "C:\\Music\\Jazz\\j2.flac";
        var morningTrack = "C:\\Music\\Pop\\p1.mp3";
        var oldGem = "C:\\Music\\Metal\\m4.flac";

        var stats = new Dictionary<string, TrackAffinityStats>(StringComparer.OrdinalIgnoreCase)
        {
            [lateNightTrack] = new TrackAffinityStats
            {
                TrackUri = lateNightTrack,
                PlayCount = 6,
                CompleteCount = 6,
                WeightedAffinity = 6.0,
                LateNightScore = 8.0,
                MorningScore = -1.0,
                LastPlayedUtc = DateTimeOffset.UtcNow.AddHours(-2)
            },
            [morningTrack] = new TrackAffinityStats
            {
                TrackUri = morningTrack,
                PlayCount = 6,
                CompleteCount = 6,
                WeightedAffinity = 6.0,
                MorningScore = 8.0,
                LateNightScore = -2.0,
                LastPlayedUtc = DateTimeOffset.UtcNow.AddHours(-1)
            },
            [oldGem] = new TrackAffinityStats
            {
                TrackUri = oldGem,
                PlayCount = 5,
                CompleteCount = 5,
                WeightedAffinity = 5.5,
                LastPlayedUtc = DateTimeOffset.UtcNow.AddDays(-40)
            }
        };

        var ctx = baseCtx with { TrackStats = stats, TotalPlayEvents = 17 };

        var lateSnap = RecommendationEngine.GenerateMixesHub(ctx, new DateTime(2026, 12, 7, 23, 30, 0));
        var daylist = lateSnap.Mixes.First(m => m.Kind == MixKind.Daylist);
        Assert.Equal("Late Night Daylist", daylist.Title);
        Assert.Equal(lateNightTrack, daylist.Tracks[0].TrackUri);

        var rediscover = lateSnap.Mixes.First(m => m.Kind == MixKind.Rediscover);
        int idxOldGem = rediscover.Tracks.ToList().FindIndex(t => t.TrackUri == oldGem);
        int idxRecent = rediscover.Tracks.ToList().FindIndex(t => t.TrackUri == morningTrack);
        Assert.True(idxOldGem >= 0 && (idxRecent < 0 || idxOldGem < idxRecent));
    }

    [Fact]
    public void GenerateRadio_RespectsExcludesStartsWithSeedTrackAndPrefersSimilarTracks()
    {
        var ctx = BuildSampleLibraryContext();
        string seedMetal = "C:\\Music\\Metal\\m1.flac";

        var radio = RecommendationEngine.GenerateRadio(ctx, new RadioSeedRequest
        {
            SeedKind = "Track",
            SeedLabel = "Pull Me Under",
            SeedTrackUris = new[] { seedMetal },
            Count = 5,
            PlayImmediately = true
        });

        Assert.Equal(5, radio.Count);
        Assert.Equal(seedMetal, radio[0].TrackUri);
        // Next recommendations should favor similar Prog/Heavy Metal tracks
        Assert.True(radio.Skip(1).Count(t => t.TrackUri.Contains("\\Metal\\")) >= 2);

        // Auto-Radio exclusion check
        var excludedRadio = RecommendationEngine.GenerateRadio(ctx, new RadioSeedRequest
        {
            SeedKind = "AutoRadio",
            SeedLabel = "Pull Me Under",
            SeedTrackUris = new[] { seedMetal },
            ExcludeTrackUris = new[] { seedMetal, "C:\\Music\\Metal\\m2.flac" },
            Count = 6,
            PlayImmediately = false
        });
        Assert.DoesNotContain(excludedRadio, t => t.TrackUri == seedMetal);
        Assert.DoesNotContain(excludedRadio, t => t.TrackUri == "C:\\Music\\Metal\\m2.flac");
    }

    [Fact]
    public async Task DaemonHost_HandlesMixesRadioAutoRadioAndClearHistoryIpc()
    {
        string folder = Path.Combine(_root, "Music");
        Directory.CreateDirectory(folder);
        string wav = Path.Combine(folder, "test.wav");
        File.WriteAllBytes(wav, new byte[64]);

        using var mockAudio = new MockAudioBackend();
        using var host = new DaemonHost(_paths, mockAudio);

        await host.HandleIpcCommandAsync(IpcCommands.AddFolder, JsonSerializer.SerializeToElement(new AddFolderRequest(folder), IpcJson.Options));

        var hubObj = await host.HandleIpcCommandAsync(IpcCommands.GetMixesHub, null);
        var hub = Assert.IsType<MixesHubSnapshot>(hubObj);
        Assert.NotEmpty(hub.Mixes);

        var autoRadioObj = await host.HandleIpcCommandAsync(IpcCommands.SetAutoRadio, JsonSerializer.SerializeToElement(true, IpcJson.Options));
        Assert.Equal(true, autoRadioObj);
        Assert.True(host.ConfigService.Settings.AutoRadioOnQueueEnd);

        var radioQueueObj = await host.HandleIpcCommandAsync(
            IpcCommands.StartRadio,
            JsonSerializer.SerializeToElement(new RadioSeedRequest
            {
                SeedKind = "Track",
                SeedLabel = "test",
                SeedTrackUris = new[] { wav },
                Count = 5,
                PlayImmediately = true
            }, IpcJson.Options));
        var radioQueue = Assert.IsType<QueueStateSnapshot>(radioQueueObj);
        Assert.Single(radioQueue.Entries);

        var clearedObj = await host.HandleIpcCommandAsync(IpcCommands.ClearListeningHistory, null);
        Assert.Equal(true, clearedObj);
    }

    [Fact]
    public void GenerateMixesHub_FavoritesBoostMixesRadioInsights_WithoutCollapsingDailyMixes()
    {
        var baseCtx = BuildSampleLibraryContext();
        string favMetal = "C:\\Music\\Metal\\m1.flac";
        string favJazz = "C:\\Music\\Jazz\\j1.flac";
        var favTrackList = baseCtx.IndexedTracks
            .Where(x => x.Track.TrackUri == favMetal || x.Track.TrackUri == favJazz)
            .Select(x => x.Track)
            .ToList();

        var ctx = baseCtx with
        {
            FavoriteTrackUris = new HashSet<string>(new[] { favMetal, favJazz }, StringComparer.OrdinalIgnoreCase),
            PlaylistTracks = new Dictionary<string, IReadOnlyList<TrackRef>>(StringComparer.OrdinalIgnoreCase)
            {
                [CsvPlaylistStore.FavoritesPlaylistName] = favTrackList
            }
        };

        var snap = RecommendationEngine.GenerateMixesHub(ctx, new DateTime(2026, 12, 13, 15, 0, 0), refreshSalt: 0);

        // Diverse favorites in Favorites playlist should not collapse Daily Mixes into a single cluster
        var dailyMixes = snap.Mixes.Where(m => m.Kind == MixKind.DailyMix).ToList();
        Assert.True(dailyMixes.Count >= 2);

        // Daylist and Rediscover reflect explicit favorites even with zero play events
        var daylist = snap.Mixes.First(m => m.Kind == MixKind.Daylist);
        Assert.Contains(daylist.Tracks, t => t.TrackUri == favMetal || t.TrackUri == favJazz);

        var rediscover = snap.Mixes.First(m => m.Kind == MixKind.Rediscover);
        Assert.Contains(rediscover.Tracks, t => t.TrackUri == favMetal || t.TrackUri == favJazz);

        // Taste Insights top artists include favorited track artists
        Assert.Contains(snap.Insights.TopArtists, a => a == "Dream Theater" || a == "Miles Davis");

        // Fallback Radio (empty seed URIs) prefers favorited tracks
        var fallbackRadio = RecommendationEngine.GenerateRadio(ctx, new RadioSeedRequest
        {
            SeedKind = "Artist",
            SeedLabel = "",
            SeedTrackUris = Array.Empty<string>(),
            Count = 5,
            PlayImmediately = false
        });
        Assert.Contains(fallbackRadio, t => t.TrackUri == favMetal || t.TrackUri == favJazz);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }
}
