using KerkenezMusic.Core;
using KerkenezMusic.Core.AudioAnalysis;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Recommendations;
using Microsoft.Data.Sqlite;

namespace KerkenezMusic.Tests;

public sealed class TelemetryAndSonicTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public TelemetryAndSonicTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicTel_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    [Fact]
    public void CompletionScorer_SyncedLyricsFinishedBeforeOutroSkip_CountsAsCompletedWithZeroPenalty()
    {
        // 10-minute prog-metal song where vocals end at 9:15 and user skips final 42 seconds
        var ev = new TrackListeningEvent
        {
            TrackUri = "C:\\Music\\Octavarium.flac",
            DurationMs = 600_000,
            ActivePlayMs = 550_000,
            ExitPositionMs = 558_000,
            MaxPositionMs = 559_000,
            HasSyncedLyrics = true,
            LastLyricMs = 555_000,
            TotalLyricLines = 60,
            HeardLyricLines = 60,
            EndReason = PlaybackEndReason.ManualNext,
            StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-9),
            EndedUtc = DateTimeOffset.UtcNow,
            TimeBucket = TimeBucket.Evening
        };

        var eval = CompletionScorer.Evaluate(ev);

        Assert.True(eval.LyricsFinishedBeforeSkip);
        Assert.True(eval.CountsAsCompleted);
        Assert.False(eval.IsEarlySkip);
        Assert.True(eval.RewardDelta >= 1.0);
    }

    [Fact]
    public void CompletionScorer_EarlySkipRapidClickStopAndRewind_BehaveAccurately()
    {
        var earlySkip = CompletionScorer.Evaluate(new TrackListeningEvent
        {
            DurationMs = 240_000,
            ActivePlayMs = 9_000,
            MaxPositionMs = 9_000,
            EndReason = PlaybackEndReason.ManualNext
        });
        Assert.True(earlySkip.IsEarlySkip);
        Assert.False(earlySkip.CountsAsCompleted);
        Assert.True(earlySkip.RewardDelta < -0.5);

        // < 1.2s rapid queue click-through should NOT penalize
        var rapidClick = CompletionScorer.Evaluate(new TrackListeningEvent
        {
            DurationMs = 240_000,
            ActivePlayMs = 600,
            MaxPositionMs = 600,
            EndReason = PlaybackEndReason.ManualNext
        });
        Assert.False(rapidClick.IsEarlySkip);
        Assert.Equal(0.0, rapidClick.RewardDelta);

        // Long 8-min instrumental skipped with 35s left
        var longInstrumental = CompletionScorer.Evaluate(new TrackListeningEvent
        {
            DurationMs = 480_000,
            ActivePlayMs = 430_000,
            MaxPositionMs = 445_000,
            HasSyncedLyrics = false,
            EndReason = PlaybackEndReason.ManualNext
        });
        Assert.True(longInstrumental.CountsAsCompleted);
        Assert.False(longInstrumental.IsEarlySkip);

        // Stop playback never hurts score
        var stopped = CompletionScorer.Evaluate(new TrackListeningEvent
        {
            DurationMs = 240_000,
            ActivePlayMs = 10_000,
            MaxPositionMs = 10_000,
            EndReason = PlaybackEndReason.Stopped
        });
        Assert.False(stopped.IsEarlySkip);
        Assert.True(stopped.RewardDelta >= 0.0);

        // Rewinds increase reward
        var rewound = CompletionScorer.Evaluate(new TrackListeningEvent
        {
            DurationMs = 200_000,
            ActivePlayMs = 200_000,
            MaxPositionMs = 200_000,
            SeekBackCount = 2,
            EndReason = PlaybackEndReason.Completed
        });
        Assert.Equal(1.4, rewound.RewardDelta, 3);
    }

    [Fact]
    public void ListeningTelemetryDb_RecordsEventsCoOccurrencesLyricTimingAndClearsCleanly()
    {
        var db = new ListeningTelemetryDb(_paths);
        var t1 = new TrackRef { TrackUri = "C:\\Music\\a.flac", Title = "A", Artist = "Dream Theater;John Petrucci", Album = "Images" };
        var t2 = new TrackRef { TrackUri = "C:\\Music\\b.flac", Title = "B", Artist = "Opeth", Album = "Blackwater" };

        var ev = new TrackListeningEvent
        {
            TrackUri = t1.TrackUri,
            Artist = t1.Artist,
            Album = t1.Album,
            DurationMs = 300_000,
            ActivePlayMs = 290_000,
            MaxPositionMs = 295_000,
            SeekBackCount = 1,
            EndReason = PlaybackEndReason.Completed,
            StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
            EndedUtc = DateTimeOffset.UtcNow,
            TimeBucket = TimeBucket.LateNight
        };
        var eval = CompletionScorer.Evaluate(ev);
        db.RecordEvent(ev, eval);
        db.RecordSessionTransition(t1, t2, 1.0, DateTimeOffset.UtcNow);
        db.UpsertLyricTiming(new CachedLyricTiming(t1.TrackUri, 1234, 5678, true, 260_000, 40));

        var stats = db.GetAllTrackStats();
        Assert.True(stats.TryGetValue(t1.TrackUri, out var st));
        Assert.Equal(1, st.PlayCount);
        Assert.Equal(1, st.CompleteCount);
        Assert.Equal(1, st.RewindCount);
        Assert.True(st.WeightedAffinity >= 1.19);
        Assert.True(st.LateNightScore >= 1.19);
        Assert.Single(db.GetTrackCoOccurrences());
        Assert.Equal(2, db.GetArtistCoOccurrences().Count); // Dream Theater<->Opeth + John Petrucci<->Opeth

        var cachedLyr = db.GetCachedLyricTiming(t1.TrackUri);
        Assert.NotNull(cachedLyr);
        Assert.Equal(260_000, cachedLyr!.LastLyricMs);

        db.ClearAll();
        Assert.Empty(db.GetAllTrackStats());
        Assert.Empty(db.GetTrackCoOccurrences());
        Assert.Equal(0, db.GetTotalEventCount());
    }

    [Fact]
    public void ListeningTelemetryDb_MonthlyArchiveAndPeriodStats_ComputeTopArtistsSongsAndTop20Cleanly()
    {
        var db = new ListeningTelemetryDb(_paths);
        var now = new DateTimeOffset(2026, 12, 15, 20, 0, 0, TimeSpan.Zero);

        var t1 = new TrackRef { TrackUri = "C:\\Music\\m1.flac", Title = "Pull Me Under", Artist = "Dream Theater", Album = "Images", DurationMs = 480_000, HasEmbeddedArt = true };
        var t2 = new TrackRef { TrackUri = "C:\\Music\\m2.flac", Title = "Harvest", Artist = "Opeth", Album = "Blackwater Park", DurationMs = 360_000, HasEmbeddedArt = true };
        var t3 = new TrackRef { TrackUri = "C:\\Music\\m3.flac", Title = "So What", Artist = "Miles Davis", Album = "Kind of Blue", DurationMs = 540_000, HasEmbeddedArt = true };
        var catalog = new Dictionary<string, TrackRef>(StringComparer.OrdinalIgnoreCase)
        {
            [t1.TrackUri] = t1,
            [t2.TrackUri] = t2,
            [t3.TrackUri] = t3
        };

        void LogListen(TrackRef tr, DateTimeOffset endedUtc, long activeMs, PlaybackEndReason reason, TimeBucket bucket)
        {
            var ev = new TrackListeningEvent
            {
                TrackUri = tr.TrackUri,
                Title = tr.Title,
                Artist = tr.Artist,
                Album = tr.Album,
                DurationMs = tr.DurationMs,
                ActivePlayMs = activeMs,
                MaxPositionMs = activeMs,
                EndReason = reason,
                StartedUtc = endedUtc.AddMilliseconds(-activeMs),
                EndedUtc = endedUtc,
                TimeBucket = bucket
            };
            db.RecordEvent(ev, CompletionScorer.Evaluate(ev));
        }

        // Old archival month: 2024-03 (local mid-month)
        var march2024 = new DateTimeOffset(2024, 3, 15, 18, 0, 0, TimeSpan.FromHours(3)).ToUniversalTime();
        LogListen(t3, march2024, 500_000, PlaybackEndReason.Completed, TimeBucket.Evening);
        LogListen(t3, march2024.AddHours(1), 450_000, PlaybackEndReason.Completed, TimeBucket.Evening);

        // 18 days ago (inside Last30Days, outside LastWeek)
        LogListen(t2, now.AddDays(-18), 350_000, PlaybackEndReason.Completed, TimeBucket.Afternoon);
        LogListen(t2, now.AddDays(-18).AddHours(1), 350_000, PlaybackEndReason.Completed, TimeBucket.Afternoon);
        LogListen(t2, now.AddDays(-18).AddHours(2), 350_000, PlaybackEndReason.Completed, TimeBucket.Afternoon);

        // 2 days ago (inside LastWeek): t1 has higher total time, t2 has an early skip that should be excluded when ExcludeEarlySkips=true
        LogListen(t1, now.AddDays(-2), 470_000, PlaybackEndReason.Completed, TimeBucket.LateNight);
        LogListen(t1, now.AddDays(-1), 470_000, PlaybackEndReason.Completed, TimeBucket.LateNight);
        LogListen(t2, now.AddDays(-1), 120_000, PlaybackEndReason.Completed, TimeBucket.Morning);
        LogListen(t2, now.AddDays(-1).AddMinutes(5), 120_000, PlaybackEndReason.Completed, TimeBucket.Morning);
        LogListen(t2, now.AddDays(-1).AddMinutes(10), 120_000, PlaybackEndReason.Completed, TimeBucket.Morning);
        LogListen(t2, now.AddDays(-1).AddMinutes(15), 9_000, PlaybackEndReason.ManualNext, TimeBucket.Morning); // early skip

        // LastWeek by PlayTime -> t1 (940s) beats t2 (360s)
        var weekTime = db.QueryStats(new ListeningStatsRequest
        {
            PeriodKind = StatsPeriodKind.LastWeek,
            RankBy = StatsRankMode.PlayTime,
            ExcludeEarlySkips = true
        }, uri => catalog.GetValueOrDefault(uri), now);

        Assert.Equal(5, weekTime.TotalPlays); // early skip excluded
        Assert.Equal("Dream Theater", weekTime.TopArtists[0].ArtistName);
        Assert.Equal(t1.TrackUri, weekTime.TopTracks[0].Track.TrackUri);
        Assert.Equal(TimeBucket.LateNight, weekTime.TimeBreakdown.PeakBucket);
        Assert.Equal(2, weekTime.TopPlaylistTracks.Count);

        // LastWeek by PlayCount -> t2 (3 plays) beats t1 (2 plays)
        var weekCount = db.QueryStats(new ListeningStatsRequest
        {
            PeriodKind = StatsPeriodKind.LastWeek,
            RankBy = StatsRankMode.PlayCount,
            ExcludeEarlySkips = true
        }, uri => catalog.GetValueOrDefault(uri), now);
        Assert.Equal(t2.TrackUri, weekCount.TopTracks[0].Track.TrackUri);
        Assert.Equal("Opeth", weekCount.TopArtists[0].ArtistName);

        // Include early skips increases LastWeek play count
        var weekWithSkips = db.QueryStats(new ListeningStatsRequest
        {
            PeriodKind = StatsPeriodKind.LastWeek,
            ExcludeEarlySkips = false
        }, uri => catalog.GetValueOrDefault(uri), now);
        Assert.Equal(6, weekWithSkips.TotalPlays);

        // Last30Days includes both 18-day and 2-day events
        var last30 = db.QueryStats(new ListeningStatsRequest
        {
            PeriodKind = StatsPeriodKind.Last30Days
        }, uri => catalog.GetValueOrDefault(uri), now);
        Assert.Equal(8, last30.TotalPlays);
        Assert.Equal("Opeth", last30.TopArtists[0].ArtistName);

        // Monthly Archive 2024-03 returns Miles Davis without needing play_events scan
        var marchStats = db.QueryStats(new ListeningStatsRequest
        {
            PeriodKind = StatsPeriodKind.Month,
            YearMonth = "2024-03"
        }, uri => catalog.GetValueOrDefault(uri), now);
        Assert.True(marchStats.IsFromArchiveOnly);
        Assert.Equal(2, marchStats.TotalPlays);
        Assert.Equal("Miles Davis", marchStats.TopArtists[0].ArtistName);
        Assert.Equal(t3.TrackUri, marchStats.TopPlaylistTracks[0].TrackUri);
        Assert.Contains(marchStats.AvailableArchiveMonths, m => m.YearMonth == "2024-03");

        // AllTime spans 2024-03 + 2026-11/12
        var allTime = db.QueryStats(new ListeningStatsRequest
        {
            PeriodKind = StatsPeriodKind.AllTime
        }, uri => catalog.GetValueOrDefault(uri), now);
        Assert.Equal(10, allTime.TotalPlays);
        Assert.Equal(3, allTime.UniqueTrackCount);

        // ClearAll clears archives too
        db.ClearAll();
        var afterClear = db.QueryStats(new ListeningStatsRequest { PeriodKind = StatsPeriodKind.AllTime }, null, now);
        Assert.Equal(0, afterClear.TotalPlays);
        Assert.Empty(afterClear.AvailableArchiveMonths);
    }

    [Fact]
    public void ListeningTelemetryDb_BackfillsMonthlyArchivesFromLegacyPlayEvents()
    {
        // Seed legacy play_events directly before ListeningTelemetryDb initializes monthly tables
        using (var conn = new SqliteConnection($"Data Source={_paths.ListeningDbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE play_events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    track_uri TEXT NOT NULL COLLATE NOCASE,
                    ended_utc INTEGER NOT NULL,
                    active_play_ms INTEGER NOT NULL,
                    duration_ms INTEGER NOT NULL,
                    effective_completion REAL NOT NULL,
                    end_reason INTEGER NOT NULL,
                    is_early_skip INTEGER NOT NULL,
                    lyrics_finished INTEGER NOT NULL,
                    seek_back_count INTEGER NOT NULL,
                    time_bucket INTEGER NOT NULL,
                    is_weekend INTEGER NOT NULL,
                    source_kind TEXT NOT NULL
                );
                INSERT INTO play_events (
                    track_uri, ended_utc, active_play_ms, duration_ms, effective_completion,
                    end_reason, is_early_skip, lyrics_finished, seek_back_count, time_bucket, is_weekend, source_kind
                ) VALUES (
                    'C:\Music\legacy.flac', $ended, 210000, 220000, 0.95,
                    0, 0, 0, 0, 2, 0, 'Folder'
                );
                """;
            long marchTicks = new DateTimeOffset(2024, 3, 10, 19, 0, 0, TimeSpan.Zero).UtcTicks;
            cmd.Parameters.AddWithValue("$ended", marchTicks);
            cmd.ExecuteNonQuery();
        }

        var db = new ListeningTelemetryDb(_paths);
        var march = db.QueryStats(new ListeningStatsRequest
        {
            PeriodKind = StatsPeriodKind.Month,
            YearMonth = "2024-03"
        }, _ => new TrackRef { TrackUri = @"C:\Music\legacy.flac", Title = "Legacy Track", Artist = "Legacy Artist" });

        Assert.Equal(1, march.TotalPlays);
        Assert.Equal(210_000, march.TotalListeningMs);
        Assert.Single(march.TopArtists);
        Assert.Equal("Legacy Artist", march.TopArtists[0].ArtistName);
        Assert.Contains(march.AvailableArchiveMonths, m => m.YearMonth == "2024-03");
    }

    [Fact]
    public void WindowsMediaFoundationAndSonicExtractor_DistinguishesBrightEnergeticVsAmbientWavAndPersistsInDb()
    {
        string energeticWav = Path.Combine(_root, "energetic_140bpm.wav");
        string ambientWav = Path.Combine(_root, "ambient_calm.wav");

        // 48kHz stereo bright 140 BPM pulsing harmonic wave vs soft slow 180 Hz sine wave
        WriteTestWav(energeticWav, sampleRate: 48_000, seconds: 6, isEnergeticPulse: true);
        WriteTestWav(ambientWav, sampleRate: 48_000, seconds: 6, isEnergeticPulse: false);

        var fi1 = new FileInfo(energeticWav);
        var fi2 = new FileInfo(ambientWav);

        var f1 = WindowsMediaFoundationDecoder.DecodeAndExtract(energeticWav, fi1.Length, fi1.LastWriteTimeUtc.Ticks);
        var f2 = WindowsMediaFoundationDecoder.DecodeAndExtract(ambientWav, fi2.Length, fi2.LastWriteTimeUtc.Ticks);

        Assert.NotNull(f1);
        Assert.NotNull(f2);
        Assert.True(float.IsFinite(f1!.TempoBpm) && f1.TempoBpm is >= 55f and <= 200f);
        Assert.True(f1.RmsEnergy > f2!.RmsEnergy);
        Assert.True(f1.SpectralCentroid > f2.SpectralCentroid);
        Assert.True(f1.HighBandRatio > f2.HighBandRatio);

        var db = new MetadataIndexDb(_paths);
        db.UpsertSonicFeature(f1);
        db.UpsertSonicFeature(f2);

        Assert.Equal(2, db.GetSonicAnalyzedCount());
        var loaded = db.GetAllSonicFeatures();
        Assert.Equal(f1.RmsEnergy, loaded[energeticWav].RmsEnergy, 4);
        Assert.Equal(f2.SpectralCentroid, loaded[ambientWav].SpectralCentroid, 4);
    }

    private static void WriteTestWav(string path, int sampleRate, int seconds, bool isEnergeticPulse)
    {
        int totalFrames = sampleRate * seconds;
        int channels = 2;
        short bitsPerSample = 16;
        int dataBytes = totalFrames * channels * 2;

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);

        bw.Write("RIFF"u8.ToArray());
        bw.Write(36 + dataBytes);
        bw.Write("WAVEfmt "u8.ToArray());
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * 2);
        bw.Write((short)(channels * 2));
        bw.Write(bitsPerSample);
        bw.Write("data"u8.ToArray());
        bw.Write(dataBytes);

        for (int i = 0; i < totalFrames; i++)
        {
            double t = i / (double)sampleRate;
            double val;
            if (isEnergeticPulse)
            {
                // 140 BPM beat envelope (2.333 Hz) + bright multi-harmonic signal up to 4 kHz
                double beatPhase = (t * (140.0 / 60.0)) % 1.0;
                double env = 0.28 + 0.72 * Math.Exp(-beatPhase * 4.0);
                val = env * 0.85 * (
                    0.40 * Math.Sin(2 * Math.PI * 110 * t) +
                    0.35 * Math.Sin(2 * Math.PI * 1200 * t) +
                    0.25 * Math.Sin(2 * Math.PI * 3600 * t));
            }
            else
            {
                // Quiet, smooth 180 Hz ambient wave
                val = 0.08 * Math.Sin(2 * Math.PI * 180 * t);
            }

            short sample = (short)Math.Clamp(val * 32760.0, short.MinValue, short.MaxValue);
            bw.Write(sample);
            bw.Write(sample);
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }
}
