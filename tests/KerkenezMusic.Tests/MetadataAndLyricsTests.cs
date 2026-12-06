using System.Diagnostics;
using System.Text.Json;
using KerkenezMusic.Audio;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Daemon;

namespace KerkenezMusic.Tests;

public sealed class MetadataAndLyricsTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public MetadataAndLyricsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicMeta_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    [Fact]
    public async Task MetadataIndex_Rescans5000UnchangedFiles_UnderOneSecond()
    {
        var db = new MetadataIndexDb(_paths);
        var scanner = new MetadataScanner(db);
        string folderPath = Path.Combine(_root, "Library5k");
        Directory.CreateDirectory(folderPath);

        var folder = new WatchedFolder
        {
            Id = "f5k",
            Name = "Library5k",
            Path = folderPath,
            Recursive = true
        };

        var batch = new List<(TrackRef, long)>(5000);
        for (int i = 0; i < 5000; i++)
        {
            string p = Path.Combine(folderPath, $"track_{i:D4}.mp3");
            File.WriteAllBytes(p, Array.Empty<byte>());
            var fi = new FileInfo(p);
            batch.Add((new TrackRef
            {
                TrackUri = p,
                Title = $"Track {i}",
                Artist = "Artist",
                Album = "Album",
                Codec = "MP3",
                FileSizeBytes = fi.Length
            }, fi.LastWriteTimeUtc.Ticks));
        }

        db.UpsertBatch(folder.Id, batch);

        var sw = Stopwatch.StartNew();
        var result = await scanner.ScanFolderAsync(folder);
        sw.Stop();

        Assert.Equal(5000, result.TotalFiles);
        Assert.Equal(5000, result.SkippedUnchanged);
        Assert.Equal(0, result.UpdatedOrAdded);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Expected < 1000ms rescan, got {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void DominantColorExtractor_SkipsWhiteBlackGray_ReturnsSaturatedStopsUnder10Ms()
    {
        // Build 32x32 BGRA buffer: half pure white/black/gray, half rich crimson & teal
        int w = 32, h = 32;
        byte[] bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w + x) * 4;
                if (x < 8)
                {
                    // Pure white
                    bgra[idx] = 255; bgra[idx + 1] = 255; bgra[idx + 2] = 255; bgra[idx + 3] = 255;
                }
                else if (x < 14)
                {
                    // Pure black
                    bgra[idx] = 5; bgra[idx + 1] = 5; bgra[idx + 2] = 5; bgra[idx + 3] = 255;
                }
                else if (x < 18)
                {
                    // Gray
                    bgra[idx] = 128; bgra[idx + 1] = 128; bgra[idx + 2] = 128; bgra[idx + 3] = 255;
                }
                else if (y < 16)
                {
                    // Crimson (R=220, G=35, B=65)
                    bgra[idx] = 65; bgra[idx + 1] = 35; bgra[idx + 2] = 220; bgra[idx + 3] = 255;
                }
                else
                {
                    // Teal (R=20, G=180, B=190)
                    bgra[idx] = 190; bgra[idx + 1] = 180; bgra[idx + 2] = 20; bgra[idx + 3] = 255;
                }
            }
        }

        var sw = Stopwatch.StartNew();
        var palette = DominantColorExtractor.ExtractFromBgra32Pixels(bgra, w, h);
        sw.Stop();

        Assert.False(palette.IsFallback);
        Assert.NotEqual("#FFFFFF", palette.PrimaryHex, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual("#000000", palette.PrimaryHex, StringComparer.OrdinalIgnoreCase);
        Assert.True(sw.ElapsedMilliseconds < 10, $"Expected <10ms extraction, took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void DominantColorExtractor_MonochromeImage_ReturnsFallbackPalette()
    {
        byte[] bgra = new byte[32 * 32 * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 140; bgra[i + 1] = 140; bgra[i + 2] = 140; bgra[i + 3] = 255;
        }

        var palette = DominantColorExtractor.ExtractFromBgra32Pixels(bgra, 32, 32);
        Assert.True(palette.IsFallback);
        Assert.Equal(DominantPalette.DefaultFallback.PrimaryHex, palette.PrimaryHex);
    }

    [Fact]
    public void LyricsService_ParsesMultiTimestampLrc_AndSidecarFile()
    {
        string lrc = """
            [ar:Test Artist]
            [00:10.50][01:05.25]Chorus line
            [00:04.00]Intro line
            """;

        var doc = LyricsService.ParseText(lrc);
        Assert.True(doc.HasLyrics);
        Assert.True(doc.IsSynced);
        Assert.Equal(3, doc.Lines.Count);
        Assert.Equal(4000, doc.Lines[0].TimestampMs);
        Assert.Equal("Intro line", doc.Lines[0].Text);
        Assert.Equal(10500, doc.Lines[1].TimestampMs);
        Assert.Equal(65250, doc.Lines[2].TimestampMs);

        string fakeAudio = Path.Combine(_root, "song.flac");
        File.WriteAllBytes(fakeAudio, Array.Empty<byte>());
        File.WriteAllText(Path.Combine(_root, "song.lrc"), "[00:01.00]Hello from sidecar");

        var lyrSvc = new LyricsService();
        var loaded = lyrSvc.LoadOnDemand(fakeAudio);
        Assert.True(loaded.HasLyrics);
        Assert.True(loaded.IsSynced);
        Assert.Single(loaded.Lines);
        Assert.Equal("Hello from sidecar", loaded.Lines[0].Text);
    }

    [Fact]
    public async Task DaemonHost_DefaultRootFolder_AutoDiscoversSubfoldersAndRootFiles()
    {
        string rootMusic = Path.Combine(_root, "MusicRoot");
        string rockDir = Path.Combine(rootMusic, "Rock");
        string jazzDir = Path.Combine(rootMusic, "Jazz");
        Directory.CreateDirectory(rockDir);
        Directory.CreateDirectory(jazzDir);
        File.WriteAllBytes(Path.Combine(rockDir, "a.mp3"), Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(jazzDir, "b.flac"), Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(rootMusic, "loose.mp3"), Array.Empty<byte>());

        using var mockAudio = new MockAudioBackend();
        using var host = new DaemonHost(_paths, mockAudio);

        var payload = JsonSerializer.SerializeToElement(rootMusic, IpcJson.Options);
        var folders = await host.HandleIpcCommandAsync(IpcCommands.SetDefaultLibraryRoot, payload) as IReadOnlyList<WatchedFolder>;

        Assert.NotNull(folders);
        Assert.Contains(folders!, f => f.IsFromRootScan && f.Name == "Rock" && f.TrackCount == 1);
        Assert.Contains(folders!, f => f.IsFromRootScan && f.Name == "Jazz" && f.TrackCount == 1);
        Assert.Contains(folders!, f => f.IsFromRootScan && f.Id == "root:__self__" && f.TrackCount == 1);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
