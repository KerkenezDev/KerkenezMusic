using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using KerkenezMusic.Audio;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Native;
using KerkenezMusic.Core.Services;
using KerkenezMusic.Daemon;

namespace KerkenezMusic.Tests;

public sealed class DaemonAndLocalizationTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public DaemonAndLocalizationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicDaemon_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    [Fact]
    public void AllLanguages_CoverEveryStringKey()
    {
        var keys = typeof(StringKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(keys);

        var en = new EnglishLanguage();
        var tr = new TurkishLanguage();

        foreach (var k in keys)
        {
            Assert.True(en.HasString(k), $"EnglishLanguage missing key: {k}");
            Assert.True(tr.HasString(k), $"TurkishLanguage missing key: {k}");
            Assert.False(string.IsNullOrWhiteSpace(en.GetString(k)));
            Assert.False(string.IsNullOrWhiteSpace(tr.GetString(k)));
        }

        // Runtime switch test
        LanguageManager.Instance.SetLanguage("tr");
        Assert.Equal("Kerkenez Müzik", Lang.T(StringKeys.AppTitle));
        LanguageManager.Instance.SetLanguage("en");
        Assert.Equal("Kerkenez Music", Lang.T(StringKeys.AppTitle));
    }

    [Fact]
    public void NativeIconLoader_LoadsAllThreeEmbeddedIcosCleanly()
    {
        string[] names = { "app.ico", "tray_playing.ico", "tray_paused.ico" };
        foreach (var name in names)
        {
            IntPtr hIcon = NativeIconLoader.LoadEmbeddedIcon(name, 32);
            Assert.NotEqual(IntPtr.Zero, hIcon);
            Win32Methods.DestroyIcon(hIcon);
        }
    }

    [Fact]
    public async Task NamedPipeIpcServer_Roundtrip_HydratesAndControlsQueue()
    {
        string pipeName = "KerkenezMusic_TestPipe_" + Guid.NewGuid().ToString("N");
        using var mockAudio = new MockAudioBackend();
        using var host = new DaemonHost(_paths, mockAudio);
        using var server = new NamedPipeIpcServer(host, pipeName);
        server.Start();

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

        static async Task<IpcEnvelope> ReadResponseAsync(StreamReader r, string expectedId, List<string>? seenEvents = null)
        {
            while (true)
            {
                string? msgLine = await r.ReadLineAsync();
                Assert.False(string.IsNullOrWhiteSpace(msgLine));
                var env = JsonSerializer.Deserialize<IpcEnvelope>(msgLine!, IpcJson.Options)!;
                if (string.Equals(env.Kind, "event", StringComparison.OrdinalIgnoreCase))
                {
                    seenEvents?.Add(env.Command);
                    continue;
                }
                if (env.Id == expectedId)
                    return env;
            }
        }

        var req = new IpcEnvelope { Kind = "request", Id = "1", Command = IpcCommands.GetSnapshot };
        await writer.WriteLineAsync(JsonSerializer.Serialize(req, IpcJson.Options));

        var resp = await ReadResponseAsync(reader, "1");
        Assert.True(resp.Ok);
        var hydration = resp.Payload!.Value.Deserialize<FullStateHydration>(IpcJson.Options);
        Assert.NotNull(hydration);
        Assert.Equal(0.60, hydration!.Settings.WindowWidthScale);
        Assert.Equal(360, hydration.Settings.QueuePanelWidth);

        // Persist queue panel width directly to config.json
        var widthReq = new IpcEnvelope
        {
            Kind = "request",
            Id = "width1",
            Command = IpcCommands.SetQueuePanelWidth,
            Payload = JsonSerializer.SerializeToElement(425.0, IpcJson.Options)
        };
        await writer.WriteLineAsync(JsonSerializer.Serialize(widthReq, IpcJson.Options));
        var widthResp = await ReadResponseAsync(reader, "width1");
        Assert.True(widthResp.Ok);
        Assert.Equal(425.0, widthResp.Payload!.Value.GetDouble());
        string savedConfig = File.ReadAllText(_paths.ConfigFilePath);
        Assert.Contains("\"QueuePanelWidth\": 425", savedConfig);

        // Query diagnostics and verify response cleanly
        var diagReq = new IpcEnvelope { Kind = "request", Id = "2", Command = IpcCommands.GetDaemonDiagnostics };
        await writer.WriteLineAsync(JsonSerializer.Serialize(diagReq, IpcJson.Options));
        var diagResp = await ReadResponseAsync(reader, "2");
        var diag = diagResp.Payload!.Value.Deserialize<DaemonDiagnostics>(IpcJson.Options)!;
        Assert.Contains("KerkenezMusic.Daemon", diag.LoadedAssemblyNames, StringComparer.OrdinalIgnoreCase);

        // Toggle favorite via IPC and verify GetFavoriteUris roundtrip
        Assert.NotNull(hydration.FavoriteTrackUris);
        string favSong = Path.Combine(_root, "ipc_fav.mp3");
        File.WriteAllBytes(favSong, Array.Empty<byte>());
        var favTrack = new TrackRef { TrackUri = favSong, Title = "IPC Fav", Artist = "Tester", DurationMs = 123_000 };

        var toggleReq = new IpcEnvelope
        {
            Kind = "request",
            Id = "fav1",
            Command = IpcCommands.ToggleFavorite,
            Payload = JsonSerializer.SerializeToElement(favTrack, IpcJson.Options)
        };
        await writer.WriteLineAsync(JsonSerializer.Serialize(toggleReq, IpcJson.Options));

        var seenEvents = new List<string>();
        var toggleResp = await ReadResponseAsync(reader, "fav1", seenEvents);
        Assert.True(toggleResp.Ok);
        Assert.Contains(IpcEvents.FavoritesChanged, seenEvents);
        var favRes = toggleResp.Payload!.Value.Deserialize<FavoriteToggleResult>(IpcJson.Options)!;
        Assert.True(favRes.IsFavorite);
        Assert.Contains(favSong, favRes.FavoriteUris);

        var getFavReq = new IpcEnvelope { Kind = "request", Id = "fav2", Command = IpcCommands.GetFavoriteUris };
        await writer.WriteLineAsync(JsonSerializer.Serialize(getFavReq, IpcJson.Options));
        var getFavResp = await ReadResponseAsync(reader, "fav2");
        Assert.True(getFavResp.Ok);
        var favUris = getFavResp.Payload!.Value.Deserialize<List<string>>(IpcJson.Options)!;
        Assert.Contains(favSong, favUris);

        var statsReq = new IpcEnvelope
        {
            Kind = "request",
            Id = "stats1",
            Command = IpcCommands.GetListeningStats,
            Payload = JsonSerializer.SerializeToElement(new ListeningStatsRequest { PeriodKind = StatsPeriodKind.Last30Days }, IpcJson.Options)
        };
        await writer.WriteLineAsync(JsonSerializer.Serialize(statsReq, IpcJson.Options));
        var statsResp = await ReadResponseAsync(reader, "stats1");
        Assert.True(statsResp.Ok);
        var statsSnap = statsResp.Payload!.Value.Deserialize<ListeningStatsSnapshot>(IpcJson.Options)!;
        Assert.Equal(StatsPeriodKind.Last30Days, statsSnap.PeriodKind);
    }

    [Fact]
    public async Task CrossfeedSetting_NormalizesPersistsAndAppliesViaDaemon()
    {
        var validDefault = ConfigService.HealAndNormalize(new AppSettings { CrossfeedMode = "Default" });
        Assert.Equal("Default", validDefault.CrossfeedMode);
        var validCmoy = ConfigService.HealAndNormalize(new AppSettings { CrossfeedMode = "Cmoy" });
        Assert.Equal("Cmoy", validCmoy.CrossfeedMode);
        var validJanMeier = ConfigService.HealAndNormalize(new AppSettings { CrossfeedMode = "JanMeier" });
        Assert.Equal("JanMeier", validJanMeier.CrossfeedMode);
        var invalid = ConfigService.HealAndNormalize(new AppSettings { CrossfeedMode = "InvalidProfile" });
        Assert.Equal("Off", invalid.CrossfeedMode);

        var configService = new ConfigService(_paths);
        var initial = configService.Settings.Clone();
        initial.CrossfeedMode = "Cmoy";
        Assert.True(configService.SaveConfig(initial));

        using var mockAudio = new MockAudioBackend();
        using var host = new DaemonHost(_paths, mockAudio);
        Assert.Equal(CrossfeedMode.Cmoy, mockAudio.CrossfeedMode);

        var updated = host.ConfigService.Settings.Clone();
        updated.CrossfeedMode = "JanMeier";
        var payloadEl = JsonSerializer.SerializeToElement(updated, IpcJson.Options);
        var savedObj = await host.HandleIpcCommandAsync(IpcCommands.SaveSettings, payloadEl);
        var saved = Assert.IsType<AppSettings>(savedObj);
        Assert.Equal("JanMeier", saved.CrossfeedMode);
        Assert.Equal(CrossfeedMode.JanMeier, mockAudio.CrossfeedMode);

        string configJson = File.ReadAllText(_paths.ConfigFilePath);
        Assert.Contains("\"CrossfeedMode\": \"JanMeier\"", configJson);

        updated.CrossfeedMode = "Off";
        await host.HandleIpcCommandAsync(IpcCommands.SaveSettings, JsonSerializer.SerializeToElement(updated, IpcJson.Options));
        Assert.Equal(CrossfeedMode.Off, mockAudio.CrossfeedMode);
    }

    [Fact]
    public async Task LiveDaemonExe_LoadsZeroGuiAssemblies()
    {
        // Locate KerkenezMusic.exe matching current build configuration
        string preferredConfig = AppContext.BaseDirectory.Contains("\\Release\\", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";
        string fallbackConfig = preferredConfig == "Release" ? "Debug" : "Release";

        string configDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "KerkenezMusic", "bin", preferredConfig, "net10.0-windows10.0.19041.0", "KerkenezMusic.exe"));
        if (!File.Exists(configDir))
        {
            configDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "KerkenezMusic", "bin", fallbackConfig, "net10.0-windows10.0.19041.0", "KerkenezMusic.exe"));
        }
        Assert.True(File.Exists(configDir), $"Expected KerkenezMusic.exe at {configDir}");

        // Skip if a real daemon is already running on the machine mutex
        if (Mutex.TryOpenExisting(IpcConstants.TrayDaemonMutexName, out var existing))
        {
            existing.Dispose();
            return;
        }

        string isolatedAppData = Path.Combine(_root, "live_appdata", "music");
        var psi = new ProcessStartInfo
        {
            FileName = configDir,
            Arguments = "--daemon --no-register",
            CreateNoWindow = true,
            UseShellExecute = false
        };
        psi.Environment["KERKENEZ_MUSIC_APPDATA"] = isolatedAppData;

        using var proc = Process.Start(psi);
        Assert.NotNull(proc);

        try
        {
            using var client = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(5000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

            var req = new IpcEnvelope { Kind = "request", Id = "diag", Command = IpcCommands.GetDaemonDiagnostics };
            await writer.WriteLineAsync(JsonSerializer.Serialize(req, IpcJson.Options));

            string? line = await reader.ReadLineAsync();
            Assert.False(string.IsNullOrWhiteSpace(line));
            var resp = JsonSerializer.Deserialize<IpcEnvelope>(line!, IpcJson.Options)!;
            Assert.True(resp.Ok);

            var diag = resp.Payload!.Value.Deserialize<DaemonDiagnostics>(IpcJson.Options)!;
            Assert.DoesNotContain("PresentationFramework", diag.LoadedAssemblyNames, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("PresentationCore", diag.LoadedAssemblyNames, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("WindowsBase", diag.LoadedAssemblyNames, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("System.Windows.Forms", diag.LoadedAssemblyNames, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("KerkenezMusic.UI", diag.LoadedAssemblyNames, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Microsoft.Web.WebView2.Wpf", diag.LoadedAssemblyNames, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(diag.LoadedAssemblyNames, name => name.StartsWith("KerkenezMusic.Providers", StringComparison.OrdinalIgnoreCase));

            // Shutdown cleanly
            var shutdown = new IpcEnvelope { Kind = "request", Id = "bye", Command = IpcCommands.ShutdownDaemon };
            await writer.WriteLineAsync(JsonSerializer.Serialize(shutdown, IpcJson.Options));
            await reader.ReadLineAsync();
        }
        finally
        {
            try
            {
                if (!proc.WaitForExit(3000))
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
