using System.Globalization;
using System.Text.RegularExpressions;
using KerkenezMusic.Core.Models;
using TagLib.Id3v2;

namespace KerkenezMusic.Core.Library;

public sealed class LyricsService
{
    private static readonly Regex LrcTimestampRegex = new(
        @"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]",
        RegexOptions.Compiled);

    public LyricsDocument LoadOnDemand(string localTrackPath)
    {
        if (string.IsNullOrWhiteSpace(localTrackPath) || !File.Exists(localTrackPath))
            return LyricsDocument.Empty;

        // 1. Check same-directory .lrc sidecar file
        try
        {
            string lrcPath = Path.ChangeExtension(localTrackPath, ".lrc");
            if (File.Exists(lrcPath))
            {
                string rawLrc = File.ReadAllText(lrcPath);
                var parsed = ParseText(rawLrc, "Sidecar .lrc");
                if (parsed.HasLyrics) return parsed;
            }
        }
        catch { }

        // 2. Check embedded tags lazily
        try
        {
            using var tagFile = TagLib.File.Create(localTrackPath);

            // Check ID3v2 SYLT (Synchronized Lyrics)
            if (tagFile.GetTag(TagLib.TagTypes.Id3v2) is Tag id3v2)
            {
                var sylt = id3v2.GetFrames<SynchronisedLyricsFrame>().FirstOrDefault();
                if (sylt?.Text is { Length: > 0 })
                {
                    var lines = sylt.Text
                        .Where(t => !string.IsNullOrWhiteSpace(t.Text))
                        .Select(t => new LyricsLine { TimestampMs = Math.Max(0, t.Time), Text = t.Text.Trim() })
                        .OrderBy(l => l.TimestampMs)
                        .ToList();

                    if (lines.Count > 0)
                    {
                        return new LyricsDocument
                        {
                            HasLyrics = true,
                            IsSynced = true,
                            Source = "Embedded SYLT",
                            Lines = lines,
                            PlainText = string.Join(Environment.NewLine, lines.Select(l => l.Text))
                        };
                    }
                }
            }

            // Check Vorbis/FLAC/Opus SYNCEDLYRICS / LYRICS / UNSYNCEDLYRICS
            if (tagFile.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
            {
                foreach (var field in new[] { "SYNCEDLYRICS", "LYRICS", "UNSYNCEDLYRICS" })
                {
                    var vals = xiph.GetField(field);
                    if (vals is { Length: > 0 } && !string.IsNullOrWhiteSpace(vals[0]))
                    {
                        var doc = ParseText(vals[0], $"Embedded {field}");
                        if (doc.HasLyrics) return doc;
                    }
                }
            }

            // Generic TagLib Lyrics (covers ID3v2 USLT, MP4 ©lyr, etc.)
            if (!string.IsNullOrWhiteSpace(tagFile.Tag.Lyrics))
            {
                var doc = ParseText(tagFile.Tag.Lyrics, "Embedded Lyrics");
                if (doc.HasLyrics) return doc;
            }
        }
        catch { }

        return LyricsDocument.Empty;
    }

    public static LyricsDocument ParseText(string rawText, string source = "Lyrics")
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return LyricsDocument.Empty;

        var rawLines = rawText.Replace("\r\n", "\n").Split('\n');
        var syncedLines = new List<LyricsLine>();
        var plainLines = new List<string>();

        foreach (var rawLine in rawLines)
        {
            var matches = LrcTimestampRegex.Matches(rawLine);
            if (matches.Count > 0)
            {
                string lyricText = LrcTimestampRegex.Replace(rawLine, "").Trim();
                foreach (Match m in matches)
                {
                    int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    int ms = 0;
                    if (m.Groups[3].Success)
                    {
                        string frac = m.Groups[3].Value;
                        ms = frac.Length switch
                        {
                            1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100,
                            2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,
                            _ => int.Parse(frac[..3], CultureInfo.InvariantCulture)
                        };
                    }

                    long totalMs = ((min * 60L) + sec) * 1000L + ms;
                    syncedLines.Add(new LyricsLine
                    {
                        TimestampMs = totalMs,
                        Text = string.IsNullOrEmpty(lyricText) ? "♪" : lyricText
                    });
                }
            }
            else if (!rawLine.TrimStart().StartsWith('['))
            {
                plainLines.Add(rawLine.TrimEnd());
            }
        }

        if (syncedLines.Count > 0)
        {
            syncedLines.Sort((a, b) => a.TimestampMs.CompareTo(b.TimestampMs));
            return new LyricsDocument
            {
                HasLyrics = true,
                IsSynced = true,
                Source = source,
                Lines = syncedLines,
                PlainText = string.Join(Environment.NewLine, syncedLines.Select(l => l.Text))
            };
        }

        string cleanPlain = string.Join(Environment.NewLine, plainLines).Trim();
        if (string.IsNullOrWhiteSpace(cleanPlain))
            return LyricsDocument.Empty;

        return new LyricsDocument
        {
            HasLyrics = true,
            IsSynced = false,
            Source = source,
            PlainText = cleanPlain
        };
    }
}
