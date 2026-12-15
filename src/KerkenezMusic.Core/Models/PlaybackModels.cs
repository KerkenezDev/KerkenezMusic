namespace KerkenezMusic.Core.Models;

public enum PlaybackStatus
{
    Stopped = 0,
    Playing = 1,
    Paused = 2
}

public enum RepeatMode
{
    Off = 0,
    RepeatAll = 1,
    RepeatOne = 2
}

public sealed record PlaybackTelemetry
{
    public string Codec { get; init; } = "";
    public string FileFormat { get; init; } = "";
    public int BitrateKbps { get; init; }
    public int SampleRateHz { get; init; }
    public int BitDepth { get; init; }
    public int Channels { get; init; }
    public long FileSizeBytes { get; init; }
}

public sealed record DominantPalette
{
    public string PrimaryHex { get; init; } = "#2C3359";
    public string SecondaryHex { get; init; } = "#1E243D";
    public string TertiaryHex { get; init; } = "#181A24";
    public bool IsFallback { get; init; } = true;

    public static DominantPalette DefaultFallback { get; } = new();
}

public sealed record LyricsLine
{
    public long TimestampMs { get; init; }
    public string Text { get; init; } = "";
}

public sealed record LyricsDocument
{
    public bool HasLyrics { get; init; }
    public bool IsSynced { get; init; }
    public string Source { get; init; } = "";
    public string PlainText { get; init; } = "";
    public IReadOnlyList<LyricsLine> Lines { get; init; } = Array.Empty<LyricsLine>();

    public static LyricsDocument Empty { get; } = new();
}

public sealed record AudioDeviceInfo
{
    public string Id { get; init; } = "auto";
    public string Description { get; init; } = "System Default";
}

public sealed record DaemonDiagnostics
{
    public int ProcessId { get; init; }
    public double WorkingSetMb { get; init; }
    public double PrivateMemoryMb { get; init; }
    public string LibMpvVersion { get; init; } = "";
    public string AppVersion { get; init; } = KerkenezMusic.Core.Services.UninstallRegistrationService.CurrentVersion;
    public int LoadedAssemblyCount { get; init; }
    public IReadOnlyList<string> LoadedAssemblyNames { get; init; } = Array.Empty<string>();
}
