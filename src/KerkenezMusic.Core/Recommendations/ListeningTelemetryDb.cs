using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using Microsoft.Data.Sqlite;

namespace KerkenezMusic.Core.Recommendations;

public sealed class ListeningTelemetryDb
{
    private const double HalfLifeDays = 45.0;
    private const int MaxPlayEvents = 25_000;

    private readonly string _connString;
    private readonly object _writeLock = new();

    public ListeningTelemetryDb(AppPaths? paths = null)
    {
        var p = paths ?? AppPaths.Default;
        p.EnsureDirectories();
        _connString = new SqliteConnectionStringBuilder
        {
            DataSource = p.ListeningDbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS play_events (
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
                CREATE INDEX IF NOT EXISTS idx_play_events_ended ON play_events(ended_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_play_events_track ON play_events(track_uri);

                CREATE TABLE IF NOT EXISTS track_stats (
                    track_uri TEXT PRIMARY KEY COLLATE NOCASE,
                    play_count INTEGER NOT NULL,
                    complete_count INTEGER NOT NULL,
                    early_skip_count INTEGER NOT NULL,
                    rewind_count INTEGER NOT NULL,
                    weighted_affinity REAL NOT NULL,
                    total_active_play_sec REAL NOT NULL,
                    last_played_utc INTEGER NOT NULL,
                    last_completed_utc INTEGER NOT NULL,
                    morning_score REAL NOT NULL,
                    afternoon_score REAL NOT NULL,
                    evening_score REAL NOT NULL,
                    late_night_score REAL NOT NULL
                );

                CREATE TABLE IF NOT EXISTS co_occurrence (
                    uri_a TEXT NOT NULL COLLATE NOCASE,
                    uri_b TEXT NOT NULL COLLATE NOCASE,
                    weight REAL NOT NULL,
                    last_updated_utc INTEGER NOT NULL,
                    PRIMARY KEY (uri_a, uri_b)
                );

                CREATE TABLE IF NOT EXISTS artist_co_occurrence (
                    artist_a TEXT NOT NULL COLLATE NOCASE,
                    artist_b TEXT NOT NULL COLLATE NOCASE,
                    weight REAL NOT NULL,
                    last_updated_utc INTEGER NOT NULL,
                    PRIMARY KEY (artist_a, artist_b)
                );

                CREATE TABLE IF NOT EXISTS lyric_timing_cache (
                    track_uri TEXT PRIMARY KEY COLLATE NOCASE,
                    file_size INTEGER NOT NULL,
                    last_write_utc INTEGER NOT NULL,
                    has_synced_lyrics INTEGER NOT NULL,
                    last_lyric_ms INTEGER NOT NULL,
                    line_count INTEGER NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connString);
        conn.Open();
        return conn;
    }

    public void RecordEvent(TrackListeningEvent ev, CompletionEvaluation eval)
    {
        if (string.IsNullOrWhiteSpace(ev.TrackUri)) return;

        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO play_events (
                        track_uri, ended_utc, active_play_ms, duration_ms,
                        effective_completion, end_reason, is_early_skip,
                        lyrics_finished, seek_back_count, time_bucket, is_weekend, source_kind
                    ) VALUES (
                        $uri, $ended, $active, $dur,
                        $comp, $reason, $early,
                        $lyr, $seek, $bucket, $wknd, $src
                    );
                    """;
                ins.Parameters.AddWithValue("$uri", ev.TrackUri);
                ins.Parameters.AddWithValue("$ended", ev.EndedUtc.UtcTicks);
                ins.Parameters.AddWithValue("$active", ev.ActivePlayMs);
                ins.Parameters.AddWithValue("$dur", ev.DurationMs);
                ins.Parameters.AddWithValue("$comp", eval.EffectiveCompletion);
                ins.Parameters.AddWithValue("$reason", (int)ev.EndReason);
                ins.Parameters.AddWithValue("$early", eval.IsEarlySkip ? 1 : 0);
                ins.Parameters.AddWithValue("$lyr", eval.LyricsFinishedBeforeSkip ? 1 : 0);
                ins.Parameters.AddWithValue("$seek", ev.SeekBackCount);
                ins.Parameters.AddWithValue("$bucket", (int)ev.TimeBucket);
                ins.Parameters.AddWithValue("$wknd", ev.IsWeekend ? 1 : 0);
                ins.Parameters.AddWithValue("$src", ev.SourceKind ?? "");
                ins.ExecuteNonQuery();
            }

            // Read existing stats so we apply recency exponential decay smoothly.
            int plays = 0, completes = 0, earlySkips = 0, rewinds = 0;
            double affinity = 0, totalSec = 0;
            long lastPlayedTicks = 0, lastCompletedTicks = 0;
            double mScore = 0, aScore = 0, eScore = 0, lScore = 0;
            bool exists = false;

            using (var sel = conn.CreateCommand())
            {
                sel.Transaction = tx;
                sel.CommandText = """
                    SELECT play_count, complete_count, early_skip_count, rewind_count,
                           weighted_affinity, total_active_play_sec, last_played_utc, last_completed_utc,
                           morning_score, afternoon_score, evening_score, late_night_score
                    FROM track_stats
                    WHERE track_uri = $uri
                    LIMIT 1;
                    """;
                sel.Parameters.AddWithValue("$uri", ev.TrackUri);
                using var r = sel.ExecuteReader();
                if (r.Read())
                {
                    exists = true;
                    plays = r.GetInt32(0);
                    completes = r.GetInt32(1);
                    earlySkips = r.GetInt32(2);
                    rewinds = r.GetInt32(3);
                    affinity = r.GetDouble(4);
                    totalSec = r.GetDouble(5);
                    lastPlayedTicks = r.GetInt64(6);
                    lastCompletedTicks = r.GetInt64(7);
                    mScore = r.GetDouble(8);
                    aScore = r.GetDouble(9);
                    eScore = r.GetDouble(10);
                    lScore = r.GetDouble(11);
                }
            }

            double decay = 1.0;
            if (exists && lastPlayedTicks > 0 && ev.EndedUtc.UtcTicks > lastPlayedTicks)
            {
                double elapsedDays = (ev.EndedUtc.UtcTicks - lastPlayedTicks) / (double)TimeSpan.TicksPerDay;
                decay = Math.Pow(0.5, elapsedDays / HalfLifeDays);
            }

            // Contextual skips weigh more heavily on the current time-of-day bucket than global affinity.
            double globalDelta = eval.IsEarlySkip ? eval.RewardDelta * 0.65 : eval.RewardDelta;
            double bucketDelta = eval.RewardDelta;

            plays += 1;
            if (eval.CountsAsCompleted)
            {
                completes += 1;
                lastCompletedTicks = Math.Max(lastCompletedTicks, ev.EndedUtc.UtcTicks);
            }
            if (eval.IsEarlySkip)
                earlySkips += 1;
            rewinds += Math.Max(0, ev.SeekBackCount);

            affinity = Math.Clamp((affinity * decay) + globalDelta, -6.0, 25.0);
            totalSec += Math.Max(0.0, ev.ActivePlayMs / 1000.0);
            lastPlayedTicks = Math.Max(lastPlayedTicks, ev.EndedUtc.UtcTicks);

            mScore *= decay;
            aScore *= decay;
            eScore *= decay;
            lScore *= decay;
            switch (ev.TimeBucket)
            {
                case TimeBucket.Morning: mScore = Math.Clamp(mScore + bucketDelta, -4.0, 15.0); break;
                case TimeBucket.Afternoon: aScore = Math.Clamp(aScore + bucketDelta, -4.0, 15.0); break;
                case TimeBucket.Evening: eScore = Math.Clamp(eScore + bucketDelta, -4.0, 15.0); break;
                case TimeBucket.LateNight: lScore = Math.Clamp(lScore + bucketDelta, -4.0, 15.0); break;
            }

            using (var ups = conn.CreateCommand())
            {
                ups.Transaction = tx;
                ups.CommandText = """
                    INSERT INTO track_stats (
                        track_uri, play_count, complete_count, early_skip_count, rewind_count,
                        weighted_affinity, total_active_play_sec, last_played_utc, last_completed_utc,
                        morning_score, afternoon_score, evening_score, late_night_score
                    ) VALUES (
                        $uri, $pc, $cc, $esc, $rc,
                        $aff, $sec, $lp, $lc,
                        $ms, $as, $es, $ls
                    )
                    ON CONFLICT(track_uri) DO UPDATE SET
                        play_count = excluded.play_count,
                        complete_count = excluded.complete_count,
                        early_skip_count = excluded.early_skip_count,
                        rewind_count = excluded.rewind_count,
                        weighted_affinity = excluded.weighted_affinity,
                        total_active_play_sec = excluded.total_active_play_sec,
                        last_played_utc = excluded.last_played_utc,
                        last_completed_utc = excluded.last_completed_utc,
                        morning_score = excluded.morning_score,
                        afternoon_score = excluded.afternoon_score,
                        evening_score = excluded.evening_score,
                        late_night_score = excluded.late_night_score;
                    """;
                ups.Parameters.AddWithValue("$uri", ev.TrackUri);
                ups.Parameters.AddWithValue("$pc", plays);
                ups.Parameters.AddWithValue("$cc", completes);
                ups.Parameters.AddWithValue("$esc", earlySkips);
                ups.Parameters.AddWithValue("$rc", rewinds);
                ups.Parameters.AddWithValue("$aff", affinity);
                ups.Parameters.AddWithValue("$sec", totalSec);
                ups.Parameters.AddWithValue("$lp", lastPlayedTicks);
                ups.Parameters.AddWithValue("$lc", lastCompletedTicks);
                ups.Parameters.AddWithValue("$ms", mScore);
                ups.Parameters.AddWithValue("$as", aScore);
                ups.Parameters.AddWithValue("$es", eScore);
                ups.Parameters.AddWithValue("$ls", lScore);
                ups.ExecuteNonQuery();
            }

            if ((plays % 200) == 0)
            {
                using var trim = conn.CreateCommand();
                trim.Transaction = tx;
                trim.CommandText = """
                    DELETE FROM play_events
                    WHERE id NOT IN (SELECT id FROM play_events ORDER BY id DESC LIMIT $lim);
                    """;
                trim.Parameters.AddWithValue("$lim", MaxPlayEvents);
                trim.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void RecordSessionTransition(TrackRef prev, TrackRef curr, double weightDelta, DateTimeOffset utc)
    {
        if (string.IsNullOrWhiteSpace(prev.TrackUri) || string.IsNullOrWhiteSpace(curr.TrackUri))
            return;
        if (string.Equals(prev.TrackUri, curr.TrackUri, StringComparison.OrdinalIgnoreCase))
            return;
        if (weightDelta <= 0.0)
            return;

        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            long ticks = utc.UtcTicks;

            var (ua, ub) = CanonicalPair(prev.TrackUri, curr.TrackUri);
            UpsertEdge(conn, tx, "co_occurrence", "uri_a", "uri_b", ua, ub, weightDelta, ticks);

            var prevArtists = LibraryCatalogAggregator.ParseArtists(prev);
            var currArtists = LibraryCatalogAggregator.ParseArtists(curr);
            foreach (string pa in prevArtists)
            {
                foreach (string ca in currArtists)
                {
                    if (string.Equals(pa, ca, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var (aa, ab) = CanonicalPair(pa, ca);
                    UpsertEdge(conn, tx, "artist_co_occurrence", "artist_a", "artist_b", aa, ab, weightDelta * 0.75, ticks);
                }
            }

            tx.Commit();
        }
    }

    private static (string A, string B) CanonicalPair(string first, string second)
    {
        return string.Compare(first, second, StringComparison.OrdinalIgnoreCase) <= 0
            ? (first, second)
            : (second, first);
    }

    private static void UpsertEdge(
        SqliteConnection conn,
        SqliteTransaction tx,
        string table,
        string colA,
        string colB,
        string a,
        string b,
        double weightDelta,
        long ticks)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            INSERT INTO {table} ({colA}, {colB}, weight, last_updated_utc)
            VALUES ($a, $b, $w, $t)
            ON CONFLICT({colA}, {colB}) DO UPDATE SET
                weight = MIN(20.0, {table}.weight + excluded.weight),
                last_updated_utc = excluded.last_updated_utc;
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        cmd.Parameters.AddWithValue("$w", Math.Min(20.0, weightDelta));
        cmd.Parameters.AddWithValue("$t", ticks);
        cmd.ExecuteNonQuery();
    }

    public Dictionary<string, TrackAffinityStats> GetAllTrackStats()
    {
        var map = new Dictionary<string, TrackAffinityStats>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT track_uri, play_count, complete_count, early_skip_count, rewind_count,
                   weighted_affinity, total_active_play_sec, last_played_utc, last_completed_utc,
                   morning_score, afternoon_score, evening_score, late_night_score
            FROM track_stats;
            """;

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string uri = r.GetString(0);
            long lp = r.GetInt64(7);
            long lc = r.GetInt64(8);
            map[uri] = new TrackAffinityStats
            {
                TrackUri = uri,
                PlayCount = r.GetInt32(1),
                CompleteCount = r.GetInt32(2),
                EarlySkipCount = r.GetInt32(3),
                RewindCount = r.GetInt32(4),
                WeightedAffinity = r.GetDouble(5),
                TotalActivePlaySec = r.GetDouble(6),
                LastPlayedUtc = lp > 0 ? new DateTimeOffset(lp, TimeSpan.Zero) : null,
                LastCompletedUtc = lc > 0 ? new DateTimeOffset(lc, TimeSpan.Zero) : null,
                MorningScore = r.GetDouble(9),
                AfternoonScore = r.GetDouble(10),
                EveningScore = r.GetDouble(11),
                LateNightScore = r.GetDouble(12)
            };
        }
        return map;
    }

    public IReadOnlyList<CoOccurrenceEdge> GetTrackCoOccurrences(int maxEdges = 12_000)
        => ReadEdges("co_occurrence", "uri_a", "uri_b", maxEdges);

    public IReadOnlyList<CoOccurrenceEdge> GetArtistCoOccurrences(int maxEdges = 4_000)
        => ReadEdges("artist_co_occurrence", "artist_a", "artist_b", maxEdges);

    private IReadOnlyList<CoOccurrenceEdge> ReadEdges(string table, string colA, string colB, int limit)
    {
        var list = new List<CoOccurrenceEdge>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {colA}, {colB}, weight, last_updated_utc
            FROM {table}
            ORDER BY weight DESC
            LIMIT $lim;
            """;
        cmd.Parameters.AddWithValue("$lim", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            long ticks = r.GetInt64(3);
            list.Add(new CoOccurrenceEdge(
                r.GetString(0),
                r.GetString(1),
                r.GetDouble(2),
                ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : DateTimeOffset.UtcNow));
        }
        return list;
    }

    public IReadOnlyList<string> GetRecentPlayedUris(int limit = 60)
    {
        var list = new List<string>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT track_uri
            FROM play_events
            ORDER BY ended_utc DESC
            LIMIT $lim;
            """;
        cmd.Parameters.AddWithValue("$lim", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(r.GetString(0));
        return list;
    }

    public int GetTotalEventCount()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM play_events;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public CachedLyricTiming? GetCachedLyricTiming(string trackUri)
    {
        if (string.IsNullOrWhiteSpace(trackUri)) return null;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT file_size, last_write_utc, has_synced_lyrics, last_lyric_ms, line_count
            FROM lyric_timing_cache
            WHERE track_uri = $uri
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$uri", trackUri);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new CachedLyricTiming(
            trackUri,
            r.GetInt64(0),
            r.GetInt64(1),
            r.GetInt32(2) != 0,
            r.GetInt64(3),
            r.GetInt32(4));
    }

    public void UpsertLyricTiming(CachedLyricTiming timing)
    {
        if (string.IsNullOrWhiteSpace(timing.TrackUri)) return;
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO lyric_timing_cache (
                    track_uri, file_size, last_write_utc, has_synced_lyrics, last_lyric_ms, line_count
                ) VALUES ($uri, $size, $mtime, $synced, $lastMs, $lines)
                ON CONFLICT(track_uri) DO UPDATE SET
                    file_size = excluded.file_size,
                    last_write_utc = excluded.last_write_utc,
                    has_synced_lyrics = excluded.has_synced_lyrics,
                    last_lyric_ms = excluded.last_lyric_ms,
                    line_count = excluded.line_count;
                """;
            cmd.Parameters.AddWithValue("$uri", timing.TrackUri);
            cmd.Parameters.AddWithValue("$size", timing.FileSizeBytes);
            cmd.Parameters.AddWithValue("$mtime", timing.LastWriteUtcTicks);
            cmd.Parameters.AddWithValue("$synced", timing.HasSyncedLyrics ? 1 : 0);
            cmd.Parameters.AddWithValue("$lastMs", timing.LastLyricMs);
            cmd.Parameters.AddWithValue("$lines", timing.LineCount);
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearAll()
    {
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM play_events;
                DELETE FROM track_stats;
                DELETE FROM co_occurrence;
                DELETE FROM artist_co_occurrence;
                """;
            cmd.ExecuteNonQuery();
        }
    }
}
