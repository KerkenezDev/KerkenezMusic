using KerkenezMusic.Core.Models;
using Microsoft.Data.Sqlite;

namespace KerkenezMusic.Core.Library;

public sealed record FileFingerprint(long FileSizeBytes, long LastWriteUtcTicks);

public sealed class MetadataIndexDb
{
    private readonly string _dbPath;
    private readonly string _connString;
    private readonly object _writeLock = new();

    public MetadataIndexDb(AppPaths? paths = null)
    {
        var p = paths ?? AppPaths.Default;
        p.EnsureDirectories();
        _dbPath = p.MetadataDbPath;
        _connString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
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
                CREATE TABLE IF NOT EXISTS tracks (
                    full_path TEXT PRIMARY KEY COLLATE NOCASE,
                    folder_id TEXT NOT NULL,
                    file_size INTEGER NOT NULL,
                    last_write_utc INTEGER NOT NULL,
                    title TEXT NOT NULL,
                    artist TEXT NOT NULL,
                    album TEXT NOT NULL,
                    album_artist TEXT NOT NULL,
                    track_number INTEGER NOT NULL,
                    year INTEGER NOT NULL,
                    genre TEXT NOT NULL,
                    duration_ms INTEGER NOT NULL,
                    codec TEXT NOT NULL,
                    bitrate_kbps INTEGER NOT NULL,
                    sample_rate_hz INTEGER NOT NULL,
                    bit_depth INTEGER NOT NULL,
                    channels INTEGER NOT NULL,
                    has_embedded_art INTEGER NOT NULL,
                    has_embedded_lyrics INTEGER NOT NULL,
                    added_utc INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_tracks_folder ON tracks(folder_id);
                CREATE INDEX IF NOT EXISTS idx_tracks_search ON tracks(title, artist, album);

                CREATE TABLE IF NOT EXISTS track_sonic_features (
                    full_path TEXT PRIMARY KEY COLLATE NOCASE,
                    file_size INTEGER NOT NULL,
                    last_write_utc INTEGER NOT NULL,
                    rms_energy REAL NOT NULL,
                    dynamic_range REAL NOT NULL,
                    spectral_centroid REAL NOT NULL,
                    spectral_rolloff REAL NOT NULL,
                    zero_crossing_rate REAL NOT NULL,
                    low_band_ratio REAL NOT NULL,
                    mid_band_ratio REAL NOT NULL,
                    high_band_ratio REAL NOT NULL,
                    tempo_bpm REAL NOT NULL,
                    tempo_confidence REAL NOT NULL,
                    spectral_flux REAL NOT NULL,
                    silence_ratio REAL NOT NULL,
                    analyzed_utc INTEGER NOT NULL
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

    public Dictionary<string, FileFingerprint> GetFingerprintsByFolder(string folderId)
    {
        var map = new Dictionary<string, FileFingerprint>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT full_path, file_size, last_write_utc FROM tracks WHERE folder_id = $fid;";
        cmd.Parameters.AddWithValue("$fid", folderId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = new FileFingerprint(reader.GetInt64(1), reader.GetInt64(2));
        }
        return map;
    }

    public void UpsertBatch(string folderId, IReadOnlyList<(TrackRef Track, long LastWriteUtcTicks)> items)
    {
        if (items.Count == 0) return;
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO tracks (
                    full_path, folder_id, file_size, last_write_utc,
                    title, artist, album, album_artist, track_number, year, genre,
                    duration_ms, codec, bitrate_kbps, sample_rate_hz, bit_depth, channels,
                    has_embedded_art, has_embedded_lyrics, added_utc
                ) VALUES (
                    $path, $fid, $size, $mtime,
                    $title, $artist, $album, $albumArtist, $trackNo, $year, $genre,
                    $dur, $codec, $bitrate, $sr, $bd, $ch,
                    $art, $lyr, $added
                )
                ON CONFLICT(full_path) DO UPDATE SET
                    folder_id = excluded.folder_id,
                    file_size = excluded.file_size,
                    last_write_utc = excluded.last_write_utc,
                    title = excluded.title,
                    artist = excluded.artist,
                    album = excluded.album,
                    album_artist = excluded.album_artist,
                    track_number = excluded.track_number,
                    year = excluded.year,
                    genre = excluded.genre,
                    duration_ms = excluded.duration_ms,
                    codec = excluded.codec,
                    bitrate_kbps = excluded.bitrate_kbps,
                    sample_rate_hz = excluded.sample_rate_hz,
                    bit_depth = excluded.bit_depth,
                    channels = excluded.channels,
                    has_embedded_art = excluded.has_embedded_art,
                    has_embedded_lyrics = excluded.has_embedded_lyrics;
                """;

            var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
            var pFid = cmd.Parameters.Add("$fid", SqliteType.Text);
            var pSize = cmd.Parameters.Add("$size", SqliteType.Integer);
            var pMtime = cmd.Parameters.Add("$mtime", SqliteType.Integer);
            var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);
            var pArtist = cmd.Parameters.Add("$artist", SqliteType.Text);
            var pAlbum = cmd.Parameters.Add("$album", SqliteType.Text);
            var pAlbumArtist = cmd.Parameters.Add("$albumArtist", SqliteType.Text);
            var pTrackNo = cmd.Parameters.Add("$trackNo", SqliteType.Integer);
            var pYear = cmd.Parameters.Add("$year", SqliteType.Integer);
            var pGenre = cmd.Parameters.Add("$genre", SqliteType.Text);
            var pDur = cmd.Parameters.Add("$dur", SqliteType.Integer);
            var pCodec = cmd.Parameters.Add("$codec", SqliteType.Text);
            var pBitrate = cmd.Parameters.Add("$bitrate", SqliteType.Integer);
            var pSr = cmd.Parameters.Add("$sr", SqliteType.Integer);
            var pBd = cmd.Parameters.Add("$bd", SqliteType.Integer);
            var pCh = cmd.Parameters.Add("$ch", SqliteType.Integer);
            var pArt = cmd.Parameters.Add("$art", SqliteType.Integer);
            var pLyr = cmd.Parameters.Add("$lyr", SqliteType.Integer);
            var pAdded = cmd.Parameters.Add("$added", SqliteType.Integer);

            foreach (var (t, mtime) in items)
            {
                pPath.Value = t.TrackUri;
                pFid.Value = folderId;
                pSize.Value = t.FileSizeBytes;
                pMtime.Value = mtime;
                pTitle.Value = t.Title;
                pArtist.Value = t.Artist;
                pAlbum.Value = t.Album;
                pAlbumArtist.Value = t.AlbumArtist;
                pTrackNo.Value = t.TrackNumber;
                pYear.Value = t.Year;
                pGenre.Value = t.Genre;
                pDur.Value = t.DurationMs;
                pCodec.Value = t.Codec;
                pBitrate.Value = t.BitrateKbps;
                pSr.Value = t.SampleRateHz;
                pBd.Value = t.BitDepth;
                pCh.Value = t.Channels;
                pArt.Value = t.HasEmbeddedArt ? 1 : 0;
                pLyr.Value = t.HasEmbeddedLyrics ? 1 : 0;
                pAdded.Value = t.AddedUtc.UtcTicks;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void DeletePaths(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return;

        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM tracks WHERE full_path = $path;";
            var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
            foreach (var p in list)
            {
                pPath.Value = p;
                cmd.ExecuteNonQuery();
            }
            using var delCmd = conn.CreateCommand();
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM track_sonic_features WHERE full_path = $path;";
            var pDel = delCmd.Parameters.Add("$path", SqliteType.Text);
            foreach (var p in list)
            {
                pDel.Value = p;
                delCmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void DeleteByFolder(string folderId)
    {
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM track_sonic_features WHERE full_path IN (SELECT full_path FROM tracks WHERE folder_id = $fid);
                DELETE FROM tracks WHERE folder_id = $fid;
                """;
            cmd.Parameters.AddWithValue("$fid", folderId);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteByFolderPrefix(string folderIdPrefix)
    {
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM track_sonic_features WHERE full_path IN (SELECT full_path FROM tracks WHERE folder_id LIKE $prefix);
                DELETE FROM tracks WHERE folder_id LIKE $prefix;
                """;
            cmd.Parameters.AddWithValue("$prefix", folderIdPrefix + "%");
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
                DELETE FROM track_sonic_features;
                DELETE FROM tracks;
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<TrackRef> GetTracksByFolder(string folderId)
    {
        var list = new List<TrackRef>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT full_path, file_size, title, artist, album, album_artist,
                   track_number, year, genre, duration_ms, codec, bitrate_kbps,
                   sample_rate_hz, bit_depth, channels, has_embedded_art, has_embedded_lyrics, added_utc
            FROM tracks
            WHERE folder_id = $fid
            ORDER BY album COLLATE NOCASE, track_number, title COLLATE NOCASE;
            """;
        cmd.Parameters.AddWithValue("$fid", folderId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadTrack(reader));
        }
        return list;
    }

    public IReadOnlyList<(TrackRef Track, string FolderId)> GetAllTracksWithFolderId()
    {
        var list = new List<(TrackRef, string)>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT full_path, file_size, title, artist, album, album_artist,
                   track_number, year, genre, duration_ms, codec, bitrate_kbps,
                   sample_rate_hz, bit_depth, channels, has_embedded_art, has_embedded_lyrics, added_utc, folder_id
            FROM tracks
            ORDER BY album COLLATE NOCASE, track_number, title COLLATE NOCASE;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add((ReadTrack(reader), reader.GetString(18)));
        }
        return list;
    }

    public TrackRef? GetByPath(string fullPath)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT full_path, file_size, title, artist, album, album_artist,
                   track_number, year, genre, duration_ms, codec, bitrate_kbps,
                   sample_rate_hz, bit_depth, channels, has_embedded_art, has_embedded_lyrics, added_utc
            FROM tracks
            WHERE full_path = $path
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$path", fullPath);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadTrack(reader) : null;
    }

    public IReadOnlyList<TrackRef> SearchLocal(string query, int limit = 500)
    {
        var list = new List<TrackRef>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        string q = $"%{(query ?? "").Trim()}%";
        cmd.CommandText = """
            SELECT full_path, file_size, title, artist, album, album_artist,
                   track_number, year, genre, duration_ms, codec, bitrate_kbps,
                   sample_rate_hz, bit_depth, channels, has_embedded_art, has_embedded_lyrics, added_utc
            FROM tracks
            WHERE title LIKE $q OR artist LIKE $q OR album LIKE $q
            ORDER BY artist COLLATE NOCASE, album COLLATE NOCASE, track_number, title COLLATE NOCASE
            LIMIT $lim;
            """;
        cmd.Parameters.AddWithValue("$q", q);
        cmd.Parameters.AddWithValue("$lim", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadTrack(reader));
        }
        return list;
    }

    public int GetTrackCount(string? folderId = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        if (string.IsNullOrEmpty(folderId))
        {
            cmd.CommandText = "SELECT COUNT(*) FROM tracks;";
        }
        else
        {
            cmd.CommandText = "SELECT COUNT(*) FROM tracks WHERE folder_id = $fid;";
            cmd.Parameters.AddWithValue("$fid", folderId);
        }
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public long GetDatabaseFileSizeBytes()
        => File.Exists(_dbPath) ? new FileInfo(_dbPath).Length : 0;

    public Dictionary<string, FileFingerprint> GetAllTrackFingerprints()
    {
        var map = new Dictionary<string, FileFingerprint>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT full_path, file_size, last_write_utc FROM tracks;";

        using var r = cmd.ExecuteReader();
        while (r.Read())
            map[r.GetString(0)] = new FileFingerprint(r.GetInt64(1), r.GetInt64(2));
        return map;
    }

    public Dictionary<string, FileFingerprint> GetSonicFeatureFingerprints()
    {
        var map = new Dictionary<string, FileFingerprint>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT full_path, file_size, last_write_utc FROM track_sonic_features;";

        using var r = cmd.ExecuteReader();
        while (r.Read())
            map[r.GetString(0)] = new FileFingerprint(r.GetInt64(1), r.GetInt64(2));
        return map;
    }

    public Dictionary<string, TrackSonicFeatures> GetAllSonicFeatures()
    {
        var map = new Dictionary<string, TrackSonicFeatures>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT full_path, file_size, last_write_utc,
                   rms_energy, dynamic_range, spectral_centroid, spectral_rolloff,
                   zero_crossing_rate, low_band_ratio, mid_band_ratio, high_band_ratio,
                   tempo_bpm, tempo_confidence, spectral_flux, silence_ratio, analyzed_utc
            FROM track_sonic_features;
            """;

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string uri = r.GetString(0);
            long ticks = r.GetInt64(15);
            map[uri] = new TrackSonicFeatures
            {
                TrackUri = uri,
                FileSizeBytes = r.GetInt64(1),
                LastWriteUtcTicks = r.GetInt64(2),
                RmsEnergy = r.GetFloat(3),
                DynamicRange = r.GetFloat(4),
                SpectralCentroid = r.GetFloat(5),
                SpectralRolloff = r.GetFloat(6),
                ZeroCrossingRate = r.GetFloat(7),
                LowBandRatio = r.GetFloat(8),
                MidBandRatio = r.GetFloat(9),
                HighBandRatio = r.GetFloat(10),
                TempoBpm = r.GetFloat(11),
                TempoConfidence = r.GetFloat(12),
                SpectralFlux = r.GetFloat(13),
                SilenceRatio = r.GetFloat(14),
                AnalyzedUtc = ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : DateTimeOffset.UtcNow
            };
        }
        return map;
    }

    public void UpsertSonicFeature(TrackSonicFeatures feat)
    {
        if (string.IsNullOrWhiteSpace(feat.TrackUri)) return;
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO track_sonic_features (
                    full_path, file_size, last_write_utc,
                    rms_energy, dynamic_range, spectral_centroid, spectral_rolloff,
                    zero_crossing_rate, low_band_ratio, mid_band_ratio, high_band_ratio,
                    tempo_bpm, tempo_confidence, spectral_flux, silence_ratio, analyzed_utc
                ) VALUES (
                    $path, $size, $mtime,
                    $rms, $dr, $cent, $roll,
                    $zcr, $low, $mid, $high,
                    $bpm, $bconf, $flux, $sil, $utc
                )
                ON CONFLICT(full_path) DO UPDATE SET
                    file_size = excluded.file_size,
                    last_write_utc = excluded.last_write_utc,
                    rms_energy = excluded.rms_energy,
                    dynamic_range = excluded.dynamic_range,
                    spectral_centroid = excluded.spectral_centroid,
                    spectral_rolloff = excluded.spectral_rolloff,
                    zero_crossing_rate = excluded.zero_crossing_rate,
                    low_band_ratio = excluded.low_band_ratio,
                    mid_band_ratio = excluded.mid_band_ratio,
                    high_band_ratio = excluded.high_band_ratio,
                    tempo_bpm = excluded.tempo_bpm,
                    tempo_confidence = excluded.tempo_confidence,
                    spectral_flux = excluded.spectral_flux,
                    silence_ratio = excluded.silence_ratio,
                    analyzed_utc = excluded.analyzed_utc;
                """;
            cmd.Parameters.AddWithValue("$path", feat.TrackUri);
            cmd.Parameters.AddWithValue("$size", feat.FileSizeBytes);
            cmd.Parameters.AddWithValue("$mtime", feat.LastWriteUtcTicks);
            cmd.Parameters.AddWithValue("$rms", feat.RmsEnergy);
            cmd.Parameters.AddWithValue("$dr", feat.DynamicRange);
            cmd.Parameters.AddWithValue("$cent", feat.SpectralCentroid);
            cmd.Parameters.AddWithValue("$roll", feat.SpectralRolloff);
            cmd.Parameters.AddWithValue("$zcr", feat.ZeroCrossingRate);
            cmd.Parameters.AddWithValue("$low", feat.LowBandRatio);
            cmd.Parameters.AddWithValue("$mid", feat.MidBandRatio);
            cmd.Parameters.AddWithValue("$high", feat.HighBandRatio);
            cmd.Parameters.AddWithValue("$bpm", feat.TempoBpm);
            cmd.Parameters.AddWithValue("$bconf", feat.TempoConfidence);
            cmd.Parameters.AddWithValue("$flux", feat.SpectralFlux);
            cmd.Parameters.AddWithValue("$sil", feat.SilenceRatio);
            cmd.Parameters.AddWithValue("$utc", feat.AnalyzedUtc.UtcTicks);
            cmd.ExecuteNonQuery();
        }
    }

    public int GetSonicAnalyzedCount()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM track_sonic_features;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void ClearSonicFeatures()
    {
        lock (_writeLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM track_sonic_features;";
            cmd.ExecuteNonQuery();
        }
    }

    private static TrackRef ReadTrack(SqliteDataReader r)
    {
        long addedTicks = r.GetInt64(17);
        string path = r.GetString(0);
        return new TrackRef
        {
            TrackUri = path,
            FileSizeBytes = r.GetInt64(1),
            Title = r.GetString(2),
            Artist = r.GetString(3),
            Album = r.GetString(4),
            AlbumArtist = r.GetString(5),
            TrackNumber = r.GetInt32(6),
            Year = r.GetInt32(7),
            Genre = r.GetString(8),
            DurationMs = r.GetInt64(9),
            Codec = r.GetString(10),
            BitrateKbps = r.GetInt32(11),
            SampleRateHz = r.GetInt32(12),
            BitDepth = r.GetInt32(13),
            Channels = r.GetInt32(14),
            HasEmbeddedArt = r.GetInt32(15) != 0,
            HasEmbeddedLyrics = r.GetInt32(16) != 0,
            IsAvailable = true,
            AddedUtc = addedTicks > 0 ? new DateTimeOffset(addedTicks, TimeSpan.Zero) : DateTimeOffset.UtcNow
        };
    }
}
