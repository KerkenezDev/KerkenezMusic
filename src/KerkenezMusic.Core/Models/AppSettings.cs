namespace KerkenezMusic.Core.Models;

public sealed class AppSettings
{
    // Interface & Layout
    public double WindowWidthScale { get; set; } = 0.60;
    public double WindowHeightScale { get; set; } = 0.56;
    public bool CollapseSidebarByDefault { get; set; } = false;
    public bool ShowQueuePanelByDefault { get; set; } = true;
    public double QueuePanelWidth { get; set; } = 360;
    public bool EnableDynamicGradient { get; set; } = true;
    public double GradientIntensity { get; set; } = 0.72;
    public bool SmoothGradientTransition { get; set; } = true;
    public string FallbackAccentHex { get; set; } = "#3A4684";
    public string Language { get; set; } = "";

    // Audio & Output
    public string AudioDeviceId { get; set; } = "auto";
    public bool WasapiExclusive { get; set; } = false;
    public string ReplayGainMode { get; set; } = "Off"; // Off | Track | Album
    public double ReplayGainPreampDb { get; set; } = 0.0;
    public bool PreventClipping { get; set; } = true;
    public bool GaplessPlayback { get; set; } = true;
    public double CrossfadeSeconds { get; set; } = 0.0;
    public string CrossfeedMode { get; set; } = "Off"; // Off | Default | Cmoy | JanMeier
    public bool LogarithmicVolume { get; set; } = true;
    public double Volume { get; set; } = 80.0;
    public bool IsMuted { get; set; } = false;

    // Library & Playlists
    public string DefaultLibraryRootFolder { get; set; } = "";
    public bool AutoWatchFolders { get; set; } = true;

    // System Tray, Daemon & Startup
    public bool KeepPlayingInTray { get; set; } = true;
    public bool StartDaemonWithWindows { get; set; } = false;
    public bool EnableSmtc { get; set; } = true;
    public bool EnableTrackNotifications { get; set; } = false;

    // Mixes, Telemetry & Sonic Analysis
    public bool EnableListeningTelemetry { get; set; } = true;
    public bool EnableSonicAnalysis { get; set; } = true;
    public bool AutoRadioOnQueueEnd { get; set; } = false;

    // Metadata
    public string AppVersion { get; set; } = KerkenezMusic.Core.Services.UninstallRegistrationService.CurrentVersion;

    public static AppSettings CreateDefault() => new();

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
