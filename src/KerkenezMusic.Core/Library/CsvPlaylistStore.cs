using System.Globalization;
using System.Text;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Library;

public sealed class CsvPlaylistStore
{
    public const string FavoritesPlaylistName = "Favorites";

    public static bool IsFavoritesPlaylist(string? name)
        => string.Equals(name?.Trim(), FavoritesPlaylistName, StringComparison.OrdinalIgnoreCase);

    private static readonly string[] Header =
    {
        "position", "track_uri",
        "title", "artist", "album", "duration_ms", "added_utc"
    };

    private readonly AppPaths _paths;
    private readonly object _lock = new();

    public CsvPlaylistStore(AppPaths? paths = null)
    {
        _paths = paths ?? AppPaths.Default;
        _paths.EnsureDirectories();
    }

    public string GetPlaylistFilePath(string name)
    {
        string safe = SanitizeFileName(name);
        return Path.Combine(_paths.PlaylistsFolder, safe + ".csv");
    }

    public IReadOnlyList<PlaylistSummary> GetPlaylists()
    {
        lock (_lock)
        {
            _paths.EnsureDirectories();
            var dir = new DirectoryInfo(_paths.PlaylistsFolder);
            if (!dir.Exists) return Array.Empty<PlaylistSummary>();

            var list = new List<PlaylistSummary>();
            foreach (var file in dir.EnumerateFiles("*.csv").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                var tracks = ReadRawRows(file.FullName, metadataResolver: null);
                list.Add(new PlaylistSummary
                {
                    Name = Path.GetFileNameWithoutExtension(file.Name),
                    FileName = file.Name,
                    FilePath = file.FullName,
                    TrackCount = tracks.Count,
                    LastModifiedUtc = file.LastWriteTimeUtc
                });
            }
            return list
                .OrderByDescending(p => IsFavoritesPlaylist(p.Name))
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public PlaylistSummary EnsureFavoritesPlaylist()
        => CreatePlaylist(FavoritesPlaylistName);

    public HashSet<string> GetFavoriteTrackUris()
    {
        lock (_lock)
        {
            string path = ResolveExistingPath(FavoritesPlaylistName);
            if (!File.Exists(path))
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var tracks = ReadRawRows(path, null);
            return tracks
                .Where(t => !string.IsNullOrWhiteSpace(t.TrackUri))
                .Select(t => t.TrackUri)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    public FavoriteToggleResult ToggleFavorite(TrackRef track)
    {
        if (string.IsNullOrWhiteSpace(track.TrackUri))
            throw new ArgumentException("Track URI cannot be empty.", nameof(track));

        lock (_lock)
        {
            string path = GetPlaylistFilePath(FavoritesPlaylistName);
            var existing = File.Exists(path) ? ReadRawRows(path, null) : new List<TrackRef>();

            bool alreadyFavorite = existing.Any(t => string.Equals(t.TrackUri, track.TrackUri, StringComparison.OrdinalIgnoreCase));
            bool nowFavorite;

            if (alreadyFavorite)
            {
                existing.RemoveAll(t => string.Equals(t.TrackUri, track.TrackUri, StringComparison.OrdinalIgnoreCase));
                nowFavorite = false;
            }
            else
            {
                existing.Add(track with { AddedUtc = track.AddedUtc == default ? DateTimeOffset.UtcNow : track.AddedUtc });
                nowFavorite = true;
            }

            WriteTracks(path, existing);
            var uris = existing
                .Where(t => !string.IsNullOrWhiteSpace(t.TrackUri))
                .Select(t => t.TrackUri)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new FavoriteToggleResult(track.TrackUri, nowFavorite, uris);
        }
    }

    public PlaylistSummary CreatePlaylist(string name)
    {
        string clean = ValidateName(name);
        lock (_lock)
        {
            string path = GetPlaylistFilePath(clean);
            if (!File.Exists(path))
            {
                WriteTracks(path, Array.Empty<TrackRef>());
            }
            var fi = new FileInfo(path);
            return new PlaylistSummary
            {
                Name = Path.GetFileNameWithoutExtension(fi.Name),
                FileName = fi.Name,
                FilePath = fi.FullName,
                TrackCount = ReadRawRows(fi.FullName, null).Count,
                LastModifiedUtc = fi.LastWriteTimeUtc
            };
        }
    }

    public bool RenamePlaylist(string oldName, string newName)
    {
        string cleanNew = ValidateName(newName);
        if (IsFavoritesPlaylist(oldName) || IsFavoritesPlaylist(cleanNew))
            throw new InvalidOperationException("The Favorites playlist cannot be renamed.");

        lock (_lock)
        {
            string oldPath = ResolveExistingPath(oldName);
            if (!File.Exists(oldPath)) return false;

            string newPath = GetPlaylistFilePath(cleanNew);
            if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
                return true;

            if (File.Exists(newPath))
                throw new InvalidOperationException($"A playlist named '{cleanNew}' already exists.");

            File.Move(oldPath, newPath);
            return true;
        }
    }

    public PlaylistSummary DuplicatePlaylist(string sourceName, string newName)
    {
        string cleanNew = ValidateName(newName);
        lock (_lock)
        {
            string srcPath = ResolveExistingPath(sourceName);
            if (!File.Exists(srcPath))
                throw new FileNotFoundException($"Playlist '{sourceName}' was not found.");

            string dstPath = GetPlaylistFilePath(cleanNew);
            if (File.Exists(dstPath))
                throw new InvalidOperationException($"Playlist '{cleanNew}' already exists.");

            File.Copy(srcPath, dstPath);
            var fi = new FileInfo(dstPath);
            return new PlaylistSummary
            {
                Name = Path.GetFileNameWithoutExtension(fi.Name),
                FileName = fi.Name,
                FilePath = fi.FullName,
                TrackCount = ReadRawRows(fi.FullName, null).Count,
                LastModifiedUtc = fi.LastWriteTimeUtc
            };
        }
    }

    public bool DeletePlaylist(string name)
    {
        if (IsFavoritesPlaylist(name))
            throw new InvalidOperationException("The Favorites playlist cannot be deleted.");

        lock (_lock)
        {
            string path = ResolveExistingPath(name);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    public IReadOnlyList<PlaylistTrackItem> GetTracks(string playlistName, Func<string, TrackRef?>? metadataResolver = null)
    {
        lock (_lock)
        {
            string path = ResolveExistingPath(playlistName);
            if (!File.Exists(path)) return Array.Empty<PlaylistTrackItem>();

            var tracks = ReadRawRows(path, metadataResolver);
            var items = new List<PlaylistTrackItem>(tracks.Count);
            for (int i = 0; i < tracks.Count; i++)
            {
                items.Add(new PlaylistTrackItem { Position = i, Track = tracks[i] });
            }
            return items;
        }
    }

    public int AddTracks(string playlistName, IEnumerable<TrackRef> tracksToAdd)
    {
        lock (_lock)
        {
            string path = ResolveExistingPath(playlistName);
            var existing = File.Exists(path) ? ReadRawRows(path, null) : new List<TrackRef>();
            int countBefore = existing.Count;
            var now = DateTimeOffset.UtcNow;
            bool dedupeFavorites = IsFavoritesPlaylist(playlistName);
            var seen = dedupeFavorites
                ? existing.Select(t => t.TrackUri).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : null;

            foreach (var t in tracksToAdd)
            {
                if (string.IsNullOrWhiteSpace(t.TrackUri)) continue;
                if (seen != null && !seen.Add(t.TrackUri)) continue;
                existing.Add(t with { AddedUtc = t.AddedUtc == default ? now : t.AddedUtc });
            }

            WriteTracks(path, existing);
            return existing.Count - countBefore;
        }
    }

    public int RemoveTracks(string playlistName, IReadOnlyCollection<int> positions)
    {
        if (positions.Count == 0) return 0;
        lock (_lock)
        {
            string path = ResolveExistingPath(playlistName);
            if (!File.Exists(path)) return 0;

            var existing = ReadRawRows(path, null);
            var toRemove = new HashSet<int>(positions);
            var kept = new List<TrackRef>(existing.Count);
            int removed = 0;
            for (int i = 0; i < existing.Count; i++)
            {
                if (toRemove.Contains(i))
                    removed++;
                else
                    kept.Add(existing[i]);
            }

            if (removed > 0)
                WriteTracks(path, kept);
            return removed;
        }
    }

    public void ReorderTracks(string playlistName, IReadOnlyList<int> sourcePositions, int targetPosition)
    {
        if (sourcePositions.Count == 0) return;
        lock (_lock)
        {
            string path = ResolveExistingPath(playlistName);
            if (!File.Exists(path)) return;

            var list = ReadRawRows(path, null);
            var moveSet = new HashSet<int>(sourcePositions.Where(p => p >= 0 && p < list.Count));
            if (moveSet.Count == 0) return;

            var moving = moveSet.OrderBy(i => i).Select(i => list[i]).ToList();
            int removedBeforeTarget = moveSet.Count(i => i < targetPosition);
            var remaining = new List<TrackRef>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                if (!moveSet.Contains(i))
                    remaining.Add(list[i]);
            }

            int insertAt = Math.Clamp(targetPosition - removedBeforeTarget, 0, remaining.Count);
            remaining.InsertRange(insertAt, moving);
            WriteTracks(path, remaining);
        }
    }

    public int Deduplicate(string playlistName)
    {
        lock (_lock)
        {
            string path = ResolveExistingPath(playlistName);
            if (!File.Exists(path)) return 0;

            var existing = ReadRawRows(path, null);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deduped = new List<TrackRef>(existing.Count);
            foreach (var t in existing)
            {
                if (seen.Add(t.TrackUri))
                    deduped.Add(t);
            }

            int removed = existing.Count - deduped.Count;
            if (removed > 0)
                WriteTracks(path, deduped);
            return removed;
        }
    }

    public PlaylistSummary SaveTracksAsPlaylist(string playlistName, IEnumerable<TrackRef> tracks)
    {
        string clean = ValidateName(playlistName);
        lock (_lock)
        {
            string path = GetPlaylistFilePath(clean);
            WriteTracks(path, tracks);
            var fi = new FileInfo(path);
            return new PlaylistSummary
            {
                Name = Path.GetFileNameWithoutExtension(fi.Name),
                FileName = fi.Name,
                FilePath = fi.FullName,
                TrackCount = ReadRawRows(fi.FullName, null).Count,
                LastModifiedUtc = fi.LastWriteTimeUtc
            };
        }
    }

    public bool RelinkTrack(string playlistName, int position, string newLocalPath, Func<string, TrackRef?>? metadataResolver = null)
    {
        lock (_lock)
        {
            string path = ResolveExistingPath(playlistName);
            if (!File.Exists(path)) return false;

            var existing = ReadRawRows(path, null);
            if (position < 0 || position >= existing.Count) return false;

            string fullNew = Path.GetFullPath(newLocalPath);
            var resolved = metadataResolver?.Invoke(fullNew);
            var cur = existing[position];

            existing[position] = resolved != null
                ? resolved with { AddedUtc = cur.AddedUtc, IsAvailable = File.Exists(fullNew) }
                : cur with
                {
                    TrackUri = fullNew,
                    IsAvailable = File.Exists(fullNew)
                };

            WriteTracks(path, existing);
            return true;
        }
    }

    public int PruneUnavailable(string playlistName)
    {
        lock (_lock)
        {
            string path = ResolveExistingPath(playlistName);
            if (!File.Exists(path)) return 0;

            var existing = ReadRawRows(path, null);
            var kept = existing.Where(t => File.Exists(t.TrackUri)).ToList();
            int pruned = existing.Count - kept.Count;
            if (pruned > 0)
                WriteTracks(path, kept);
            return pruned;
        }
    }

    public PlaylistSummary ImportM3u(string m3uPath, string? playlistName = null, Func<string, TrackRef?>? metadataResolver = null)
    {
        if (!File.Exists(m3uPath))
            throw new FileNotFoundException("M3U playlist file not found.", m3uPath);

        string name = string.IsNullOrWhiteSpace(playlistName)
            ? Path.GetFileNameWithoutExtension(m3uPath)
            : playlistName;

        string baseDir = Path.GetDirectoryName(m3uPath) ?? "";
        var lines = File.ReadAllLines(m3uPath);
        var tracks = new List<TrackRef>();
        string? pendingTitle = null;
        string? pendingArtist = null;
        long pendingDurationMs = 0;

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase)) continue;

            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                string meta = line[8..];
                int commaIdx = meta.IndexOf(',');
                if (commaIdx >= 0)
                {
                    if (int.TryParse(meta[..commaIdx].Trim(), out int secs) && secs > 0)
                        pendingDurationMs = secs * 1000L;
                    string display = meta[(commaIdx + 1)..].Trim();
                    int dash = display.IndexOf(" - ", StringComparison.Ordinal);
                    if (dash > 0)
                    {
                        pendingArtist = display[..dash].Trim();
                        pendingTitle = display[(dash + 3)..].Trim();
                    }
                    else
                    {
                        pendingTitle = display;
                    }
                }
                continue;
            }

            if (line.StartsWith('#')) continue;

            string resolvedPath = Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(baseDir, line));
            var fromIndex = metadataResolver?.Invoke(resolvedPath);
            if (fromIndex != null)
            {
                tracks.Add(fromIndex);
            }
            else
            {
                tracks.Add(new TrackRef
                {
                    TrackUri = resolvedPath,
                    Title = pendingTitle ?? Path.GetFileNameWithoutExtension(resolvedPath),
                    Artist = pendingArtist ?? "",
                    DurationMs = pendingDurationMs,
                    IsAvailable = File.Exists(resolvedPath)
                });
            }

            pendingTitle = null;
            pendingArtist = null;
            pendingDurationMs = 0;
        }

        return SaveTracksAsPlaylist(name, tracks);
    }

    public void ExportM3u(string playlistName, string outputPath)
    {
        var items = GetTracks(playlistName);
        var sb = new StringBuilder();
        sb.AppendLine("#EXTM3U");
        foreach (var item in items)
        {
            var t = item.Track;
            int secs = (int)Math.Round(t.DurationMs / 1000.0);
            string label = string.IsNullOrWhiteSpace(t.Artist) ? t.DisplayTitle : $"{t.Artist} - {t.DisplayTitle}";
            sb.AppendLine($"#EXTINF:{secs},{label}");
            sb.AppendLine(t.TrackUri);
        }
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(false));
    }

    private string ResolveExistingPath(string name)
    {
        string candidate = GetPlaylistFilePath(name);
        if (File.Exists(candidate)) return candidate;

        if (string.IsNullOrWhiteSpace(name) ||
            name.Contains(Path.DirectorySeparatorChar) ||
            name.Contains(Path.AltDirectorySeparatorChar) ||
            name.Contains(':') ||
            name.Contains("..", StringComparison.Ordinal))
        {
            return candidate;
        }

        string root = Path.GetFullPath(_paths.PlaylistsFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string direct = Path.GetFullPath(Path.Combine(root, name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? name : name + ".csv"));
        if (direct.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(direct))
            return direct;

        return candidate;
    }

    private static List<TrackRef> ReadRawRows(string path, Func<string, TrackRef?>? metadataResolver)
    {
        string raw = File.ReadAllText(path);
        var rows = CsvCodec.Parse(raw);
        var tracks = new List<TrackRef>();

        int colPos = 0, colSrc = -1, colProv = -1, colUri = 1, colTitle = 2, colArtist = 3, colAlbum = 4, colDur = 5, colAdded = 6;
        bool hasHeader = false;

        if (rows.Count > 0 && IsHeaderRow(rows[0]))
        {
            hasHeader = true;
            var hdr = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
            colPos = hdr.IndexOf("position");
            colSrc = hdr.IndexOf("source_type");
            colProv = hdr.IndexOf("provider_id");
            colUri = hdr.IndexOf("track_uri");
            colTitle = hdr.IndexOf("title");
            colArtist = hdr.IndexOf("artist");
            colAlbum = hdr.IndexOf("album");
            colDur = hdr.IndexOf("duration_ms");
            colAdded = hdr.IndexOf("added_utc");
        }

        int start = hasHeader ? 1 : 0;
        for (int i = start; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Count == 0) continue;

            // Tolerate hand-edited CSV rows that only supply a track_uri column
            string uri;
            string srcRaw = "";
            string provId = "";
            string title;
            string artist;
            string album;
            long durationMs;
            DateTimeOffset addedUtc;

            if (!hasHeader && r.Count == 1)
            {
                uri = r[0].Trim();
                title = "";
                artist = "";
                album = "";
                durationMs = 0;
                addedUtc = DateTimeOffset.UtcNow;
            }
            else
            {
                uri = GetCol(r, colUri);
                if (string.IsNullOrWhiteSpace(uri) && r.Count == 1) uri = r[0].Trim();
                srcRaw = GetCol(r, colSrc);
                provId = GetCol(r, colProv);
                title = GetCol(r, colTitle);
                artist = GetCol(r, colArtist);
                album = GetCol(r, colAlbum);
                long.TryParse(GetCol(r, colDur), NumberStyles.Integer, CultureInfo.InvariantCulture, out durationMs);
                if (!DateTimeOffset.TryParse(GetCol(r, colAdded), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out addedUtc))
                    addedUtc = DateTimeOffset.UtcNow;
            }

            if (string.IsNullOrWhiteSpace(uri)) continue;

            // Skip legacy cloud rows from older playlists cleanly
            if (string.Equals(srcRaw, "cloud", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(provId))
            {
                continue;
            }

            TrackRef? enriched = metadataResolver?.Invoke(uri);
            bool available = File.Exists(uri);

            tracks.Add(new TrackRef
            {
                TrackUri = uri,
                Title = !string.IsNullOrWhiteSpace(title) ? title : (enriched?.Title ?? Path.GetFileNameWithoutExtension(uri)),
                Artist = !string.IsNullOrWhiteSpace(artist) ? artist : (enriched?.Artist ?? ""),
                Album = !string.IsNullOrWhiteSpace(album) ? album : (enriched?.Album ?? ""),
                AlbumArtist = enriched?.AlbumArtist ?? "",
                TrackNumber = enriched?.TrackNumber ?? 0,
                Year = enriched?.Year ?? 0,
                Genre = enriched?.Genre ?? "",
                DurationMs = durationMs > 0 ? durationMs : (enriched?.DurationMs ?? 0),
                Codec = enriched?.Codec ?? "",
                BitrateKbps = enriched?.BitrateKbps ?? 0,
                SampleRateHz = enriched?.SampleRateHz ?? 0,
                BitDepth = enriched?.BitDepth ?? 0,
                Channels = enriched?.Channels ?? 0,
                FileSizeBytes = enriched?.FileSizeBytes ?? 0,
                HasEmbeddedArt = enriched?.HasEmbeddedArt ?? false,
                HasEmbeddedLyrics = enriched?.HasEmbeddedLyrics ?? false,
                IsAvailable = available,
                AddedUtc = addedUtc
            });
        }

        return tracks;
    }

    private static void WriteTracks(string path, IEnumerable<TrackRef> tracks)
    {
        var rows = new List<string?[]> { Header };
        int pos = 0;
        foreach (var t in tracks)
        {
            rows.Add(new string?[]
            {
                pos.ToString(CultureInfo.InvariantCulture),
                t.TrackUri,
                t.Title,
                t.Artist,
                t.Album,
                t.DurationMs.ToString(CultureInfo.InvariantCulture),
                (t.AddedUtc == default ? DateTimeOffset.UtcNow : t.AddedUtc).ToString("O", CultureInfo.InvariantCulture)
            });
            pos++;
        }
        CsvCodec.WriteAtomic(path, rows);
    }

    private static bool IsHeaderRow(List<string> row)
        => row.Any(c => string.Equals(c.Trim(), "track_uri", StringComparison.OrdinalIgnoreCase));

    private static string GetCol(List<string> row, int index)
        => index >= 0 && index < row.Count ? row[index].Trim() : "";

    private static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Playlist name cannot be empty.", nameof(name));
        return name.Trim();
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        string clean = sb.ToString().Trim(' ', '.');
        return string.IsNullOrWhiteSpace(clean) ? "Playlist" : clean;
    }
}
