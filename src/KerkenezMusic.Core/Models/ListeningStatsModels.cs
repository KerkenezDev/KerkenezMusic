namespace KerkenezMusic.Core.Models;

public enum StatsPeriodKind
{
    LastWeek = 0,
    Last30Days = 1,
    LastYear = 2,
    AllTime = 3,
    Month = 4
}

public enum StatsRankMode
{
    PlayTime = 0,
    PlayCount = 1
}

public sealed record ListeningStatsRequest
{
    public StatsPeriodKind PeriodKind { get; init; } = StatsPeriodKind.Last30Days;
    public string? YearMonth { get; init; }
    public StatsRankMode RankBy { get; init; } = StatsRankMode.PlayTime;
    public bool ExcludeEarlySkips { get; init; } = true;
    public int TopLimit { get; init; } = 20;
}

public sealed record ArchiveMonthInfo(
    string YearMonth,
    int Year,
    int Month,
    int TotalPlays,
    long TotalActivePlayMs);

public sealed record TopArtistStat
{
    public int Rank { get; init; }
    public string ArtistName { get; init; } = "";
    public int PlayCount { get; init; }
    public int CompleteCount { get; init; }
    public long TotalActivePlayMs { get; init; }
    public int UniqueTrackCount { get; init; }
    public string CoverTrackUri { get; init; } = "";
    public double ShareRatio { get; init; }
}

public sealed record TopTrackStat
{
    public int Rank { get; init; }
    public required TrackRef Track { get; init; }
    public int PlayCount { get; init; }
    public int CompleteCount { get; init; }
    public long TotalActivePlayMs { get; init; }
    public double ShareRatio { get; init; }
}

public sealed record TimeOfDayBreakdown
{
    public long MorningMs { get; init; }
    public long AfternoonMs { get; init; }
    public long EveningMs { get; init; }
    public long LateNightMs { get; init; }
    public TimeBucket PeakBucket { get; init; } = TimeBucket.Evening;
}

public sealed record ListeningStatsSnapshot
{
    public StatsPeriodKind PeriodKind { get; init; }
    public string? YearMonth { get; init; }
    public StatsRankMode RankBy { get; init; }
    public bool ExcludeEarlySkips { get; init; } = true;
    public bool IsFromArchiveOnly { get; init; }
    public DateTimeOffset? PeriodStartUtc { get; init; }
    public DateTimeOffset? PeriodEndUtc { get; init; }
    public long TotalListeningMs { get; init; }
    public int TotalPlays { get; init; }
    public int TotalCompletes { get; init; }
    public int UniqueTrackCount { get; init; }
    public int UniqueArtistCount { get; init; }
    public double CompletionRate { get; init; }
    public TimeOfDayBreakdown TimeBreakdown { get; init; } = new();
    public IReadOnlyList<TopArtistStat> TopArtists { get; init; } = Array.Empty<TopArtistStat>();
    public IReadOnlyList<TopTrackStat> TopTracks { get; init; } = Array.Empty<TopTrackStat>();
    public IReadOnlyList<TrackRef> TopPlaylistTracks { get; init; } = Array.Empty<TrackRef>();
    public IReadOnlyList<string> CoverTrackUris { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ArchiveMonthInfo> AvailableArchiveMonths { get; init; } = Array.Empty<ArchiveMonthInfo>();
}
