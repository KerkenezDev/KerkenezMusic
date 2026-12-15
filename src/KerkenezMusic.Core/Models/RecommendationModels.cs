namespace KerkenezMusic.Core.Models;

public enum TimeBucket
{
    Morning = 0,
    Afternoon = 1,
    Evening = 2,
    LateNight = 3
}

public static class TimeBucketHelper
{
    public static TimeBucket FromLocalTime(DateTime localTime) => localTime.Hour switch
    {
        >= 5 and <= 11 => TimeBucket.Morning,
        >= 12 and <= 16 => TimeBucket.Afternoon,
        >= 17 and <= 21 => TimeBucket.Evening,
        _ => TimeBucket.LateNight
    };
}

public enum PlaybackEndReason
{
    Completed = 0,
    ManualNext = 1,
    ManualJump = 2,
    ManualPrevious = 3,
    Stopped = 4,
    Error = 5
}

public sealed record TrackListeningEvent
{
    public string TrackUri { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string SourceKind { get; init; } = "Folder";
    public long DurationMs { get; init; }
    public long ActivePlayMs { get; init; }
    public long ExitPositionMs { get; init; }
    public long MaxPositionMs { get; init; }
    public int SeekBackCount { get; init; }
    public bool HasSyncedLyrics { get; init; }
    public long LastLyricMs { get; init; }
    public int TotalLyricLines { get; init; }
    public int HeardLyricLines { get; init; }
    public PlaybackEndReason EndReason { get; init; }
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset EndedUtc { get; init; }
    public TimeBucket TimeBucket { get; init; }
    public bool IsWeekend { get; init; }
}

public sealed record CompletionEvaluation
{
    public double TimeCompletionRatio { get; init; }
    public double? LyricCompletionRatio { get; init; }
    public double EffectiveCompletion { get; init; }
    public bool LyricsFinishedBeforeSkip { get; init; }
    public bool CountsAsCompleted { get; init; }
    public bool IsEarlySkip { get; init; }
    public double RewardDelta { get; init; }
}

public sealed record TrackAffinityStats
{
    public string TrackUri { get; init; } = "";
    public int PlayCount { get; init; }
    public int CompleteCount { get; init; }
    public int EarlySkipCount { get; init; }
    public int RewindCount { get; init; }
    public double WeightedAffinity { get; init; }
    public double TotalActivePlaySec { get; init; }
    public DateTimeOffset? LastPlayedUtc { get; init; }
    public DateTimeOffset? LastCompletedUtc { get; init; }
    public double MorningScore { get; init; }
    public double AfternoonScore { get; init; }
    public double EveningScore { get; init; }
    public double LateNightScore { get; init; }

    public double GetBucketScore(TimeBucket bucket) => bucket switch
    {
        TimeBucket.Morning => MorningScore,
        TimeBucket.Afternoon => AfternoonScore,
        TimeBucket.Evening => EveningScore,
        TimeBucket.LateNight => LateNightScore,
        _ => 0.0
    };
}

public sealed record CoOccurrenceEdge(string KeyA, string KeyB, double Weight, DateTimeOffset LastUpdatedUtc);

public sealed record CachedLyricTiming(
    string TrackUri,
    long FileSizeBytes,
    long LastWriteUtcTicks,
    bool HasSyncedLyrics,
    long LastLyricMs,
    int LineCount);

public sealed record TrackSonicFeatures
{
    public string TrackUri { get; init; } = "";
    public long FileSizeBytes { get; init; }
    public long LastWriteUtcTicks { get; init; }
    public float RmsEnergy { get; init; }
    public float DynamicRange { get; init; }
    public float SpectralCentroid { get; init; }
    public float SpectralRolloff { get; init; }
    public float ZeroCrossingRate { get; init; }
    public float LowBandRatio { get; init; }
    public float MidBandRatio { get; init; }
    public float HighBandRatio { get; init; }
    public float TempoBpm { get; init; }
    public float TempoConfidence { get; init; }
    public float SpectralFlux { get; init; }
    public float SilenceRatio { get; init; }
    public DateTimeOffset AnalyzedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public enum MixKind
{
    Daylist = 0,
    DailyMix = 1,
    Rediscover = 2,
    Radio = 3,
    TopStats = 4
}

public sealed record GeneratedMix
{
    public string Id { get; init; } = "";
    public MixKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string AccentHex { get; init; } = "#6C7CFF";
    public IReadOnlyList<string> ReasonTags { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> CoverTrackUris { get; init; } = Array.Empty<string>();
    public IReadOnlyList<TrackRef> Tracks { get; init; } = Array.Empty<TrackRef>();
    public int TrackCount { get; init; }
    public long TotalDurationMs { get; init; }
    public DateTimeOffset GeneratedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record TasteInsights
{
    public int TotalPlayEvents { get; init; }
    public int LearnedTrackCount { get; init; }
    public int AnalyzedTrackCount { get; init; }
    public int TotalLibraryTrackCount { get; init; }
    public bool IsSonicAnalysisRunning { get; init; }
    public TimeBucket CurrentTimeBucket { get; init; }
    public IReadOnlyList<string> TopArtists { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> TopGenres { get; init; } = Array.Empty<string>();
}

public sealed record MixesHubSnapshot
{
    public IReadOnlyList<GeneratedMix> Mixes { get; init; } = Array.Empty<GeneratedMix>();
    public TasteInsights Insights { get; init; } = new();
    public string DateKey { get; init; } = "";
    public int RefreshSalt { get; init; }
}

public sealed record RadioSeedRequest
{
    public string SeedKind { get; init; } = "Track";
    public string SeedLabel { get; init; } = "";
    public IReadOnlyList<string> SeedTrackUris { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ExcludeTrackUris { get; init; } = Array.Empty<string>();
    public int Count { get; init; } = 25;
    public bool PlayImmediately { get; init; } = true;
}
