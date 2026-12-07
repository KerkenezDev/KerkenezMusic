using KerkenezMusic.Core;
using KerkenezMusic.Core.AudioAnalysis;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Recommendations;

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
