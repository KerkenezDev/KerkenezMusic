using System.Collections.Concurrent;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.Core.Library;

public sealed record FolderScanResult(int TotalFiles, int UpdatedOrAdded, int Removed, int SkippedUnchanged, long ElapsedMs);

public sealed class MetadataScanner
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".opus", ".ogg", ".m4a", ".aac", ".wav", ".alac", ".wma", ".aiff", ".wv"
    };

    private readonly MetadataIndexDb _db;

    public MetadataScanner(MetadataIndexDb db)
    {
        _db = db;
    }

    public async Task<FolderScanResult> ScanFolderAsync(WatchedFolder folder, CancellationToken cancellationToken = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (!Directory.Exists(folder.Path))
        {
            return new FolderScanResult(0, 0, 0, 0, sw.ElapsedMilliseconds);
        }

        var existingFingerprints = _db.GetFingerprintsByFolder(folder.Id);
        var searchOpt = folder.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = folder.Recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
        };

        var foundPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toParse = new List<FileInfo>();
        int skipped = 0;

        foreach (var filePath in Directory.EnumerateFiles(folder.Path, "*.*", enumOpts))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string ext = Path.GetExtension(filePath);
            if (!SupportedExtensions.Contains(ext)) continue;

            foundPaths.Add(filePath);
            var fi = new FileInfo(filePath);
            long size = fi.Length;
            long mtime = fi.LastWriteTimeUtc.Ticks;

            if (existingFingerprints.TryGetValue(filePath, out var fp) &&
                fp.FileSizeBytes == size &&
                fp.LastWriteUtcTicks == mtime)
            {
                skipped++;
                continue;
            }

            toParse.Add(fi);
        }

        var removedPaths = existingFingerprints.Keys.Where(p => !foundPaths.Contains(p)).ToList();
        if (removedPaths.Count > 0)
        {
            _db.DeletePaths(removedPaths);
        }

        if (toParse.Count > 0)
        {
            var parsed = new ConcurrentBag<(TrackRef Track, long LastWriteUtcTicks)>();
            int maxDop = Math.Clamp(Environment.ProcessorCount, 2, 4);
            await Parallel.ForEachAsync(
                toParse,
                new ParallelOptions { MaxDegreeOfParallelism = maxDop, CancellationToken = cancellationToken },
                (fi, ct) =>
                {
                    var item = ReadTrackMetadata(fi);
                    parsed.Add((item, fi.LastWriteTimeUtc.Ticks));
                    return ValueTask.CompletedTask;
                });

            _db.UpsertBatch(folder.Id, parsed.ToList());
        }

        sw.Stop();
        return new FolderScanResult(foundPaths.Count, toParse.Count, removedPaths.Count, skipped, sw.ElapsedMilliseconds);
    }

    public static TrackRef ReadTrackMetadata(FileInfo fi)
    {
        string fallbackTitle = Path.GetFileNameWithoutExtension(fi.Name);
        string extCodec = Path.GetExtension(fi.Name).TrimStart('.').ToUpperInvariant();

        try
        {
            using var tagFile = TagLib.File.Create(fi.FullName);
            var tag = tagFile.Tag;
            var props = tagFile.Properties;

            string title = string.IsNullOrWhiteSpace(tag.Title) ? fallbackTitle : tag.Title.Trim();
            string artist = tag.FirstPerformer?.Trim() ?? "";
            string album = tag.Album?.Trim() ?? "";
            string albumArtist = tag.FirstAlbumArtist?.Trim() ?? "";
            string genre = tag.Genres is { Length: > 0 }
                ? string.Join("; ", tag.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                : "";
            int trackNo = (int)tag.Track;
            int year = (int)tag.Year;
            long durationMs = props != null ? (long)props.Duration.TotalMilliseconds : 0;
            int bitrate = props?.AudioBitrate ?? 0;
            int sampleRate = props?.AudioSampleRate ?? 0;
            int bitDepth = props?.BitsPerSample ?? 0;
            int channels = props?.AudioChannels ?? 0;
            string codec = props?.Codecs?.FirstOrDefault(c => c != null)?.Description ?? extCodec;
            if (codec.Length > 28) codec = extCodec;

            bool hasArt = tag.Pictures is { Length: > 0 };
            bool hasLyrics = !string.IsNullOrWhiteSpace(tag.Lyrics);

            return new TrackRef
            {
                TrackUri = fi.FullName,
                Title = title,
                Artist = artist,
                Album = album,
                AlbumArtist = albumArtist,
                TrackNumber = trackNo,
                Year = year,
                Genre = genre,
                DurationMs = durationMs,
                Codec = string.IsNullOrWhiteSpace(codec) ? extCodec : codec,
                BitrateKbps = bitrate,
                SampleRateHz = sampleRate,
                BitDepth = bitDepth,
                Channels = channels,
                FileSizeBytes = fi.Length,
                HasEmbeddedArt = hasArt,
                HasEmbeddedLyrics = hasLyrics,
                IsAvailable = true,
                AddedUtc = DateTimeOffset.UtcNow
            };
        }
        catch (Exception ex)
        {
            AppLogger.Debug("MetadataScanner", $"Fallback metadata for '{fi.Name}': {ex.Message}");
            return new TrackRef
            {
                TrackUri = fi.FullName,
                Title = fallbackTitle,
                Codec = extCodec,
                FileSizeBytes = fi.Length,
                IsAvailable = true,
                AddedUtc = DateTimeOffset.UtcNow
            };
        }
    }
}
