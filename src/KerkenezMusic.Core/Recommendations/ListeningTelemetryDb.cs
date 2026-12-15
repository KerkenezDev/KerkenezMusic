using System.Globalization;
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

                CREATE TABLE IF NOT EXISTS monthly_track_archive (
                    year_month TEXT NOT NULL,
                    track_uri TEXT NOT NULL COLLATE NOCASE,
                    title TEXT NOT NULL,
                    artist TEXT NOT NULL,
                    play_count INTEGER NOT NULL,
                    complete_count INTEGER NOT NULL,
                    active_play_ms INTEGER NOT NULL,
                    PRIMARY KEY (year_month, track_uri)
                );
                CREATE INDEX IF NOT EXISTS idx_monthly_track_ym ON monthly_track_archive(year_month);

                CREATE TABLE IF NOT EXISTS monthly_summary_archive (
                    year_month TEXT PRIMARY KEY,
                    total_plays INTEGER NOT NULL,
                    total_completes INTEGER NOT NULL,
                    total_active_play_ms INTEGER NOT NULL,
                    morning_ms INTEGER NOT NULL,
                    afternoon_ms INTEGER NOT NULL,
                    evening_ms INTEGER NOT NULL,
                    late_night_ms INTEGER NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();

            BackfillMonthlyArchivesIfEmpty(conn);
        }
    }

    private static void BackfillMonthlyArchivesIfEmpty(SqliteConnection conn)
    {
        using var chkArch = conn.CreateCommand();
        chkArch.CommandText = "SELECT COUNT(*) FROM monthly_summary_archive;";
        if (Convert.ToInt64(chkArch.ExecuteScalar()) > 0) return;

        using var chkEvents = conn.CreateCommand();
        chkEvents.CommandText = "SELECT COUNT(*) FROM play_events;";
        if (Convert.ToInt64(chkEvents.ExecuteScalar()) == 0) return;

        var trackRollups = new Dictionary<(string Ym, string Uri), (int Plays, int Completes, long ActiveMs)>();
        var monthRollups = new Dictionary<string, (int Plays, int Completes, long TotalMs, long MorningMs, long AfternoonMs, long EveningMs, long LateNightMs)>(StringComparer.Ordinal);

        using (var sel = conn.CreateCommand())
        {
            sel.CommandText = """
                SELECT track_uri, ended_utc, active_play_ms, effective_completion, time_bucket
                FROM play_events
                WHERE is_early_skip = 0
                  AND (active_play_ms >= 5000 OR effective_completion >= 0.82);
                """;
            using var r = sel.ExecuteReader();
            while (r.Read())
            {
                string uri = r.GetString(0);
                long endedTicks = r.GetInt64(1);
                long activeMs = Math.Max(0L, r.GetInt64(2));
                double comp = r.GetDouble(3);
                var bucket = (TimeBucket)r.GetInt32(4);

                string ym = new DateTimeOffset(endedTicks, TimeSpan.Zero)
                    .ToLocalTime()
                    .ToString("yyyy-MM", CultureInfo.InvariantCulture);
                int isComplete = comp >= 0.82 ? 1 : 0;

                var tKey = (ym, uri.ToLowerInvariant());
                if (trackRollups.TryGetValue(tKey, out var curT))
                    trackRollups[tKey] = (curT.Plays + 1, curT.Completes + isComplete, curT.ActiveMs + activeMs);
                else
                    trackRollups[tKey] = (1, isComplete, activeMs);

                var mCur = monthRollups.GetValueOrDefault(ym);
                long mMs = bucket == TimeBucket.Morning ? activeMs : 0;
                long aMs = bucket == TimeBucket.Afternoon ? activeMs : 0;
                long eMs = bucket == TimeBucket.Evening ? activeMs : 0;
                long lMs = bucket == TimeBucket.LateNight ? activeMs : 0;
                monthRollups[ym] = (
                    mCur.Plays + 1,
                    mCur.Completes + isComplete,
                    mCur.TotalMs + activeMs,
                    mCur.MorningMs + mMs,
                    mCur.AfternoonMs + aMs,
                    mCur.EveningMs + eMs,
                    mCur.LateNightMs + lMs);
            }
        }

        if (monthRollups.Count == 0) return;

        using var tx = conn.BeginTransaction();
        foreach (var (key, val) in trackRollups)
        {
            using var insT = conn.CreateCommand();
            insT.Transaction = tx;
            insT.CommandText = """
                INSERT INTO monthly_track_archive (year_month, track_uri, title, artist, play_count, complete_count, active_play_ms)
                VALUES ($ym, $uri, '', '', $pc, $cc, $ms)
                ON CONFLICT(year_month, track_uri) DO UPDATE SET
                    play_count = monthly_track_archive.play_count + excluded.play_count,
                    complete_count = monthly_track_archive.complete_count + excluded.complete_count,
                    active_play_ms = monthly_track_archive.active_play_ms + excluded.active_play_ms;
                """;
            insT.Parameters.AddWithValue("$ym", key.Ym);
            insT.Parameters.AddWithValue("$uri", key.Uri);
            insT.Parameters.AddWithValue("$pc", val.Plays);
            insT.Parameters.AddWithValue("$cc", val.Completes);
            insT.Parameters.AddWithValue("$ms", val.ActiveMs);
            insT.ExecuteNonQuery();
        }

        foreach (var (ym, val) in monthRollups)
        {
            using var insM = conn.CreateCommand();
            insM.Transaction = tx;
            insM.CommandText = """
                INSERT INTO monthly_summary_archive (year_month, total_plays, total_completes, total_active_play_ms, morning_ms, afternoon_ms, evening_ms, late_night_ms)
                VALUES ($ym, $pc, $cc, $ms, $m, $a, $e, $l)
                ON CONFLICT(year_month) DO UPDATE SET
                    total_plays = excluded.total_plays,
                    total_completes = excluded.total_completes,
                    total_active_play_ms = excluded.total_active_play_ms,
                    morning_ms = excluded.morning_ms,
                    afternoon_ms = excluded.afternoon_ms,
                    evening_ms = excluded.evening_ms,
                    late_night_ms = excluded.late_night_ms;
                """;
            insM.Parameters.AddWithValue("$ym", ym);
            insM.Parameters.AddWithValue("$pc", val.Plays);
            insM.Parameters.AddWithValue("$cc", val.Completes);
            insM.Parameters.AddWithValue("$ms", val.TotalMs);
            insM.Parameters.AddWithValue("$m", val.MorningMs);
            insM.Parameters.AddWithValue("$a", val.AfternoonMs);
            insM.Parameters.AddWithValue("$e", val.EveningMs);
            insM.Parameters.AddWithValue("$l", val.LateNightMs);
            insM.ExecuteNonQuery();
        }
        tx.Commit();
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

            if (!eval.IsEarlySkip && (eval.CountsAsCompleted || ev.ActivePlayMs >= 5_000 || eval.EffectiveCompletion >= 0.25))
            {
                string ym = ev.EndedUtc.ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture);
                long activeMs = Math.Max(0L, ev.ActivePlayMs);
                int completeInc = eval.CountsAsCompleted ? 1 : 0;

                using (var archT = conn.CreateCommand())
                {
                    archT.Transaction = tx;
                    archT.CommandText = """
                        INSERT INTO monthly_track_archive (
                            year_month, track_uri, title, artist, play_count, complete_count, active_play_ms
                        ) VALUES ($ym, $uri, $title, $artist, 1, $cc, $ms)
                        ON CONFLICT(year_month, track_uri) DO UPDATE SET
                            title = CASE WHEN excluded.title <> '' THEN excluded.title ELSE monthly_track_archive.title END,
                            artist = CASE WHEN excluded.artist <> '' THEN excluded.artist ELSE monthly_track_archive.artist END,
                            play_count = monthly_track_archive.play_count + 1,
                            complete_count = monthly_track_archive.complete_count + excluded.complete_count,
                            active_play_ms = monthly_track_archive.active_play_ms + excluded.active_play_ms;
                        """;
                    archT.Parameters.AddWithValue("$ym", ym);
                    archT.Parameters.AddWithValue("$uri", ev.TrackUri);
                    archT.Parameters.AddWithValue("$title", ev.Title ?? "");
                    archT.Parameters.AddWithValue("$artist", ev.Artist ?? "");
                    archT.Parameters.AddWithValue("$cc", completeInc);
                    archT.Parameters.AddWithValue("$ms", activeMs);
                    archT.ExecuteNonQuery();
                }

                using (var archS = conn.CreateCommand())
                {
                    archS.Transaction = tx;
                    archS.CommandText = """
                        INSERT INTO monthly_summary_archive (
                            year_month, total_plays, total_completes, total_active_play_ms,
                            morning_ms, afternoon_ms, evening_ms, late_night_ms
                        ) VALUES ($ym, 1, $cc, $ms, $m, $a, $e, $l)
                        ON CONFLICT(year_month) DO UPDATE SET
                            total_plays = monthly_summary_archive.total_plays + 1,
                            total_completes = monthly_summary_archive.total_completes + excluded.total_completes,
                            total_active_play_ms = monthly_summary_archive.total_active_play_ms + excluded.total_active_play_ms,
                            morning_ms = monthly_summary_archive.morning_ms + excluded.morning_ms,
                            afternoon_ms = monthly_summary_archive.afternoon_ms + excluded.afternoon_ms,
                            evening_ms = monthly_summary_archive.evening_ms + excluded.evening_ms,
                            late_night_ms = monthly_summary_archive.late_night_ms + excluded.late_night_ms;
                        """;
                    archS.Parameters.AddWithValue("$ym", ym);
                    archS.Parameters.AddWithValue("$cc", completeInc);
                    archS.Parameters.AddWithValue("$ms", activeMs);
                    archS.Parameters.AddWithValue("$m", ev.TimeBucket == TimeBucket.Morning ? activeMs : 0L);
                    archS.Parameters.AddWithValue("$a", ev.TimeBucket == TimeBucket.Afternoon ? activeMs : 0L);
                    archS.Parameters.AddWithValue("$e", ev.TimeBucket == TimeBucket.Evening ? activeMs : 0L);
                    archS.Parameters.AddWithValue("$l", ev.TimeBucket == TimeBucket.LateNight ? activeMs : 0L);
                    archS.ExecuteNonQuery();
                }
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

    public ListeningStatsSnapshot QueryStats(
        ListeningStatsRequest req,
        Func<string, TrackRef?>? metadataResolver = null,
        DateTimeOffset? nowUtcOverride = null)
    {
        DateTimeOffset nowUtc = nowUtcOverride ?? DateTimeOffset.UtcNow;
        using var conn = OpenConnection();

        var availableMonths = ReadAvailableArchiveMonths(conn);
        var trackMap = new Dictionary<string, TrackAccum>(StringComparer.OrdinalIgnoreCase);

        long totalListeningMs = 0;
        int totalPlays = 0;
        int totalCompletes = 0;
        long morningMs = 0, afternoonMs = 0, eveningMs = 0, lateNightMs = 0;

        bool isFromArchiveOnly = false;
        string? resolvedYearMonth = null;
        DateTimeOffset? periodStartUtc = null;
        DateTimeOffset? periodEndUtc = nowUtc;

        if (req.PeriodKind == StatsPeriodKind.Month)
        {
            isFromArchiveOnly = true;
            resolvedYearMonth = !string.IsNullOrWhiteSpace(req.YearMonth)
                ? req.YearMonth.Trim()
                : (availableMonths.FirstOrDefault()?.YearMonth ?? nowUtc.ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture));

            if (TryParseYearMonth(resolvedYearMonth, out int y, out int m))
            {
                var localStart = new DateTimeOffset(new DateTime(y, m, 1, 0, 0, 0, DateTimeKind.Local));
                periodStartUtc = localStart.ToUniversalTime();
                periodEndUtc = localStart.AddMonths(1).ToUniversalTime();
            }

            AccumulateFromMonthlyArchive(
                conn,
                "WHERE year_month = $ym",
                cmd => cmd.Parameters.AddWithValue("$ym", resolvedYearMonth),
                trackMap,
                ref totalPlays,
                ref totalCompletes,
                ref totalListeningMs,
                ref morningMs,
                ref afternoonMs,
                ref eveningMs,
                ref lateNightMs);
        }
        else if (req.PeriodKind == StatsPeriodKind.AllTime)
        {
            isFromArchiveOnly = true;
            periodStartUtc = null;
            periodEndUtc = nowUtc;

            AccumulateFromMonthlyArchive(
                conn,
                "",
                _ => { },
                trackMap,
                ref totalPlays,
                ref totalCompletes,
                ref totalListeningMs,
                ref morningMs,
                ref afternoonMs,
                ref eveningMs,
                ref lateNightMs);
        }
        else
        {
            int days = req.PeriodKind switch
            {
                StatsPeriodKind.LastWeek => 7,
                StatsPeriodKind.LastYear => 365,
                _ => 30
            };
            periodStartUtc = nowUtc.AddDays(-days);
            long cutoffTicks = periodStartUtc.Value.UtcTicks;

            AccumulateFromPlayEvents(
                conn,
                cutoffTicks,
                req.ExcludeEarlySkips,
                trackMap,
                ref totalPlays,
                ref totalCompletes,
                ref totalListeningMs,
                ref morningMs,
                ref afternoonMs,
                ref eveningMs,
                ref lateNightMs);

            if (req.PeriodKind == StatsPeriodKind.LastYear)
            {
                long? minEventTicks = GetEarliestPlayEventTicks(conn);
                string cutoffYm = periodStartUtc.Value.ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture);
                string? minEventYm = minEventTicks.HasValue
                    ? new DateTimeOffset(minEventTicks.Value, TimeSpan.Zero).ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture)
                    : null;

                if (minEventYm == null)
                {
                    AccumulateFromMonthlyArchive(
                        conn,
                        "WHERE year_month >= $cutoffYm",
                        cmd => cmd.Parameters.AddWithValue("$cutoffYm", cutoffYm),
                        trackMap,
                        ref totalPlays,
                        ref totalCompletes,
                        ref totalListeningMs,
                        ref morningMs,
                        ref afternoonMs,
                        ref eveningMs,
                        ref lateNightMs);
                }
                else if (minEventTicks!.Value > cutoffTicks && string.CompareOrdinal(cutoffYm, minEventYm) < 0)
                {
                    AccumulateFromMonthlyArchive(
                        conn,
                        "WHERE year_month >= $cutoffYm AND year_month < $minYm",
                        cmd =>
                        {
                            cmd.Parameters.AddWithValue("$cutoffYm", cutoffYm);
                            cmd.Parameters.AddWithValue("$minYm", minEventYm);
                        },
                        trackMap,
                        ref totalPlays,
                        ref totalCompletes,
                        ref totalListeningMs,
                        ref morningMs,
                        ref afternoonMs,
                        ref eveningMs,
                        ref lateNightMs);
                }
            }
        }

        var resolvedTracks = new List<(TrackRef Track, TrackAccum Stats)>(trackMap.Count);
        foreach (var acc in trackMap.Values)
        {
            TrackRef? indexed = metadataResolver?.Invoke(acc.TrackUri);
            TrackRef track = indexed != null
                ? indexed with { IsAvailable = File.Exists(acc.TrackUri) }
                : new TrackRef
                {
                    TrackUri = acc.TrackUri,
                    Title = !string.IsNullOrWhiteSpace(acc.Title) ? acc.Title : Path.GetFileNameWithoutExtension(acc.TrackUri),
                    Artist = acc.Artist ?? "",
                    IsAvailable = File.Exists(acc.TrackUri)
                };
            resolvedTracks.Add((track, acc));
        }

        Comparison<(TrackRef Track, TrackAccum Stats)> trackComparer = req.RankBy == StatsRankMode.PlayCount
            ? (a, b) =>
            {
                int cmp = b.Stats.PlayCount.CompareTo(a.Stats.PlayCount);
                if (cmp != 0) return cmp;
                cmp = b.Stats.ActivePlayMs.CompareTo(a.Stats.ActivePlayMs);
                return cmp != 0 ? cmp : b.Stats.CompleteCount.CompareTo(a.Stats.CompleteCount);
            }
            : (a, b) =>
            {
                int cmp = b.Stats.ActivePlayMs.CompareTo(a.Stats.ActivePlayMs);
                if (cmp != 0) return cmp;
                cmp = b.Stats.PlayCount.CompareTo(a.Stats.PlayCount);
                return cmp != 0 ? cmp : b.Stats.CompleteCount.CompareTo(a.Stats.CompleteCount);
            };
        resolvedTracks.Sort(trackComparer);

        var artistMap = new Dictionary<string, ArtistAccum>(StringComparer.OrdinalIgnoreCase);
        foreach (var (track, st) in resolvedTracks)
        {
            var artists = LibraryCatalogAggregator.ParseArtists(track);
            foreach (string artist in artists)
            {
                if (!artistMap.TryGetValue(artist, out var aa))
                {
                    aa = new ArtistAccum(artist);
                    artistMap[artist] = aa;
                }
                aa.PlayCount += st.PlayCount;
                aa.CompleteCount += st.CompleteCount;
                aa.ActivePlayMs += st.ActivePlayMs;
                aa.TrackUris.Add(track.TrackUri);
                if (string.IsNullOrEmpty(aa.CoverTrackUri) || (!aa.HasEmbeddedCover && track.HasEmbeddedArt))
                {
                    aa.CoverTrackUri = track.TrackUri;
                    aa.HasEmbeddedCover = track.HasEmbeddedArt;
                }
            }
        }

        var sortedArtists = artistMap.Values.ToList();
        sortedArtists.Sort(req.RankBy == StatsRankMode.PlayCount
            ? (a, b) =>
            {
                int cmp = b.PlayCount.CompareTo(a.PlayCount);
                return cmp != 0 ? cmp : b.ActivePlayMs.CompareTo(a.ActivePlayMs);
            }
            : (a, b) =>
            {
                int cmp = b.ActivePlayMs.CompareTo(a.ActivePlayMs);
                return cmp != 0 ? cmp : b.PlayCount.CompareTo(a.PlayCount);
            });

        int limit = Math.Clamp(req.TopLimit, 5, 50);

        double topTrackMetric = resolvedTracks.Count > 0
            ? (req.RankBy == StatsRankMode.PlayCount ? resolvedTracks[0].Stats.PlayCount : resolvedTracks[0].Stats.ActivePlayMs)
            : 0.0;
        var topTracks = new List<TopTrackStat>(Math.Min(limit, resolvedTracks.Count));
        for (int i = 0; i < Math.Min(limit, resolvedTracks.Count); i++)
        {
            var (t, st) = resolvedTracks[i];
            double m = req.RankBy == StatsRankMode.PlayCount ? st.PlayCount : st.ActivePlayMs;
            topTracks.Add(new TopTrackStat
            {
                Rank = i + 1,
                Track = t,
                PlayCount = st.PlayCount,
                CompleteCount = st.CompleteCount,
                TotalActivePlayMs = st.ActivePlayMs,
                ShareRatio = topTrackMetric > 0 ? Math.Clamp(m / topTrackMetric, 0.0, 1.0) : 0.0
            });
        }

        double topArtistMetric = sortedArtists.Count > 0
            ? (req.RankBy == StatsRankMode.PlayCount ? sortedArtists[0].PlayCount : sortedArtists[0].ActivePlayMs)
            : 0.0;
        var topArtists = new List<TopArtistStat>(Math.Min(limit, sortedArtists.Count));
        for (int i = 0; i < Math.Min(limit, sortedArtists.Count); i++)
        {
            var a = sortedArtists[i];
            double m = req.RankBy == StatsRankMode.PlayCount ? a.PlayCount : a.ActivePlayMs;
            topArtists.Add(new TopArtistStat
            {
                Rank = i + 1,
                ArtistName = a.Name,
                PlayCount = a.PlayCount,
                CompleteCount = a.CompleteCount,
                TotalActivePlayMs = a.ActivePlayMs,
                UniqueTrackCount = a.TrackUris.Count,
                CoverTrackUri = a.CoverTrackUri,
                ShareRatio = topArtistMetric > 0 ? Math.Clamp(m / topArtistMetric, 0.0, 1.0) : 0.0
            });
        }

        var topPlaylistTracks = resolvedTracks
            .Take(20)
            .Select(x => x.Track)
            .ToList();

        var coverUris = new List<string>(4);
        var seenCoverKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tr in topPlaylistTracks.OrderByDescending(t => t.HasEmbeddedArt))
        {
            string key = !string.IsNullOrWhiteSpace(tr.Album) ? tr.Album : tr.DisplayArtist;
            if (seenCoverKeys.Add(key))
            {
                coverUris.Add(tr.TrackUri);
                if (coverUris.Count == 4) break;
            }
        }
        if (coverUris.Count == 0 && topPlaylistTracks.Count > 0)
            coverUris.Add(topPlaylistTracks[0].TrackUri);

        TimeBucket peakBucket = TimeBucket.Evening;
        long peakVal = -1;
        void CheckBucket(TimeBucket b, long val)
        {
            if (val > peakVal)
            {
                peakVal = val;
                peakBucket = b;
            }
        }
        CheckBucket(TimeBucket.Evening, eveningMs);
        CheckBucket(TimeBucket.Afternoon, afternoonMs);
        CheckBucket(TimeBucket.Morning, morningMs);
        CheckBucket(TimeBucket.LateNight, lateNightMs);

        return new ListeningStatsSnapshot
        {
            PeriodKind = req.PeriodKind,
            YearMonth = resolvedYearMonth,
            RankBy = req.RankBy,
            ExcludeEarlySkips = req.ExcludeEarlySkips,
            IsFromArchiveOnly = isFromArchiveOnly,
            PeriodStartUtc = periodStartUtc,
            PeriodEndUtc = periodEndUtc,
            TotalListeningMs = totalListeningMs,
            TotalPlays = totalPlays,
            TotalCompletes = totalCompletes,
            UniqueTrackCount = resolvedTracks.Count,
            UniqueArtistCount = sortedArtists.Count,
            CompletionRate = totalPlays > 0 ? Math.Clamp(totalCompletes / (double)totalPlays, 0.0, 1.0) : 0.0,
            TimeBreakdown = new TimeOfDayBreakdown
            {
                MorningMs = morningMs,
                AfternoonMs = afternoonMs,
                EveningMs = eveningMs,
                LateNightMs = lateNightMs,
                PeakBucket = peakBucket
            },
            TopArtists = topArtists,
            TopTracks = topTracks,
            TopPlaylistTracks = topPlaylistTracks,
            CoverTrackUris = coverUris,
            AvailableArchiveMonths = availableMonths
        };
    }

    private sealed class TrackAccum
    {
        public TrackAccum(string uri) => TrackUri = uri;
        public string TrackUri { get; }
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public int PlayCount { get; set; }
        public int CompleteCount { get; set; }
        public long ActivePlayMs { get; set; }
    }

    private sealed class ArtistAccum
    {
        public ArtistAccum(string name) => Name = name;
        public string Name { get; }
        public int PlayCount { get; set; }
        public int CompleteCount { get; set; }
        public long ActivePlayMs { get; set; }
        public HashSet<string> TrackUris { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string CoverTrackUri { get; set; } = "";
        public bool HasEmbeddedCover { get; set; }
    }

    private static List<ArchiveMonthInfo> ReadAvailableArchiveMonths(SqliteConnection conn)
    {
        var list = new List<ArchiveMonthInfo>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT year_month, total_plays, total_active_play_ms
            FROM monthly_summary_archive
            ORDER BY year_month DESC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string ym = r.GetString(0);
            if (TryParseYearMonth(ym, out int year, out int month))
            {
                list.Add(new ArchiveMonthInfo(ym, year, month, r.GetInt32(1), r.GetInt64(2)));
            }
        }
        return list;
    }

    private static long? GetEarliestPlayEventTicks(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MIN(ended_utc) FROM play_events;";
        object? res = cmd.ExecuteScalar();
        return res is null or DBNull ? null : Convert.ToInt64(res);
    }

    private static void AccumulateFromPlayEvents(
        SqliteConnection conn,
        long cutoffTicks,
        bool excludeEarlySkips,
        Dictionary<string, TrackAccum> trackMap,
        ref int totalPlays,
        ref int totalCompletes,
        ref long totalListeningMs,
        ref long morningMs,
        ref long afternoonMs,
        ref long eveningMs,
        ref long lateNightMs)
    {
        string skipClause = excludeEarlySkips ? "AND is_early_skip = 0" : "";
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT track_uri, active_play_ms, effective_completion, time_bucket
            FROM play_events
            WHERE ended_utc >= $cutoff
              AND (active_play_ms >= 5000 OR effective_completion >= 0.82)
              {skipClause};
            """;
        cmd.Parameters.AddWithValue("$cutoff", cutoffTicks);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string uri = r.GetString(0);
            long activeMs = Math.Max(0L, r.GetInt64(1));
            double comp = r.GetDouble(2);
            var bucket = (TimeBucket)r.GetInt32(3);
            int completeInc = comp >= 0.82 ? 1 : 0;

            if (!trackMap.TryGetValue(uri, out var acc))
            {
                acc = new TrackAccum(uri);
                trackMap[uri] = acc;
            }
            acc.PlayCount++;
            acc.CompleteCount += completeInc;
            acc.ActivePlayMs += activeMs;

            totalPlays++;
            totalCompletes += completeInc;
            totalListeningMs += activeMs;
            switch (bucket)
            {
                case TimeBucket.Morning: morningMs += activeMs; break;
                case TimeBucket.Afternoon: afternoonMs += activeMs; break;
                case TimeBucket.Evening: eveningMs += activeMs; break;
                case TimeBucket.LateNight: lateNightMs += activeMs; break;
            }
        }
    }

    private static void AccumulateFromMonthlyArchive(
        SqliteConnection conn,
        string whereClause,
        Action<SqliteCommand> bindParams,
        Dictionary<string, TrackAccum> trackMap,
        ref int totalPlays,
        ref int totalCompletes,
        ref long totalListeningMs,
        ref long morningMs,
        ref long afternoonMs,
        ref long eveningMs,
        ref long lateNightMs)
    {
        using (var cmdSum = conn.CreateCommand())
        {
            cmdSum.CommandText = $"""
                SELECT COALESCE(SUM(total_plays), 0),
                       COALESCE(SUM(total_completes), 0),
                       COALESCE(SUM(total_active_play_ms), 0),
                       COALESCE(SUM(morning_ms), 0),
                       COALESCE(SUM(afternoon_ms), 0),
                       COALESCE(SUM(evening_ms), 0),
                       COALESCE(SUM(late_night_ms), 0)
                FROM monthly_summary_archive
                {whereClause};
                """;
            bindParams(cmdSum);
            using var r = cmdSum.ExecuteReader();
            if (r.Read())
            {
                totalPlays += r.GetInt32(0);
                totalCompletes += r.GetInt32(1);
                totalListeningMs += r.GetInt64(2);
                morningMs += r.GetInt64(3);
                afternoonMs += r.GetInt64(4);
                eveningMs += r.GetInt64(5);
                lateNightMs += r.GetInt64(6);
            }
        }

        using (var cmdTr = conn.CreateCommand())
        {
            cmdTr.CommandText = $"""
                SELECT track_uri, title, artist, play_count, complete_count, active_play_ms
                FROM monthly_track_archive
                {whereClause};
                """;
            bindParams(cmdTr);
            using var r = cmdTr.ExecuteReader();
            while (r.Read())
            {
                string uri = r.GetString(0);
                string title = r.GetString(1);
                string artist = r.GetString(2);
                int pc = r.GetInt32(3);
                int cc = r.GetInt32(4);
                long ms = Math.Max(0L, r.GetInt64(5));

                if (!trackMap.TryGetValue(uri, out var acc))
                {
                    acc = new TrackAccum(uri);
                    trackMap[uri] = acc;
                }
                if (string.IsNullOrWhiteSpace(acc.Title) && !string.IsNullOrWhiteSpace(title))
                    acc.Title = title;
                if (string.IsNullOrWhiteSpace(acc.Artist) && !string.IsNullOrWhiteSpace(artist))
                    acc.Artist = artist;
                acc.PlayCount += pc;
                acc.CompleteCount += cc;
                acc.ActivePlayMs += ms;
            }
        }
    }

    private static bool TryParseYearMonth(string? ym, out int year, out int month)
    {
        year = 0;
        month = 0;
        if (string.IsNullOrWhiteSpace(ym) || ym.Length != 7 || ym[4] != '-') return false;
        return int.TryParse(ym.AsSpan(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out year) &&
               int.TryParse(ym.AsSpan(5, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out month) &&
               month is >= 1 and <= 12;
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
                DELETE FROM monthly_track_archive;
                DELETE FROM monthly_summary_archive;
                """;
            cmd.ExecuteNonQuery();
        }
    }
}
