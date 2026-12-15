using System.Text.Json;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly object _lock = new();

    public static bool IsFirstInstallation { get; } = !File.Exists(AppPaths.Default.ConfigFilePath);

    public AppSettings Settings { get; private set; }

    public event Action<AppSettings>? SettingsChanged;

    public ConfigService(AppPaths? paths = null)
    {
        _paths = paths ?? AppPaths.Default;
        _paths.EnsureDirectories();
        Settings = LoadConfig();
    }

    public AppSettings LoadConfig()
    {
        lock (_lock)
        {
            try
            {
                _paths.EnsureDirectories();
                if (File.Exists(_paths.ConfigFilePath))
                {
                    string json = File.ReadAllText(_paths.ConfigFilePath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded != null)
                    {
                        var healed = HealAndNormalize(loaded);
                        Settings = healed;
                        return healed;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ConfigService", $"Failed loading config, restoring defaults: {ex.Message}");
            }

            var defaults = AppSettings.CreateDefault();
            Settings = defaults;
            SaveConfigInternal(defaults, notify: false);
            return defaults;
        }
    }

    public bool SaveConfig(AppSettings? settingsToSave = null)
    {
        lock (_lock)
        {
            var target = HealAndNormalize(settingsToSave ?? Settings);
            Settings = target;
            return SaveConfigInternal(target, notify: true);
        }
    }

    private bool SaveConfigInternal(AppSettings settings, bool notify)
    {
        try
        {
            _paths.EnsureDirectories();
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tmp = _paths.ConfigFilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _paths.ConfigFilePath, overwrite: true);

            if (notify)
            {
                SettingsChanged?.Invoke(settings.Clone());
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("ConfigService", $"Error saving config: {ex.Message}");
            return false;
        }
    }

    public static AppSettings HealAndNormalize(AppSettings? s)
    {
        s ??= AppSettings.CreateDefault();

        if (s.WindowWidthScale < 0.25 || s.WindowWidthScale > 1.0) s.WindowWidthScale = 0.60;
        if (s.WindowHeightScale < 0.25 || s.WindowHeightScale > 1.0) s.WindowHeightScale = 0.56;
        if (s.QueuePanelWidth < 200 || s.QueuePanelWidth > 600) s.QueuePanelWidth = 300;
        if (s.GradientIntensity < 0.0 || s.GradientIntensity > 1.0) s.GradientIntensity = 0.72;
        if (string.IsNullOrWhiteSpace(s.FallbackAccentHex) || !s.FallbackAccentHex.StartsWith('#')) s.FallbackAccentHex = "#3A4684";
        if (string.IsNullOrWhiteSpace(s.AudioDeviceId)) s.AudioDeviceId = "auto";
        if (s.ReplayGainMode is not ("Off" or "Track" or "Album")) s.ReplayGainMode = "Off";
        if (s.ReplayGainPreampDb < -15 || s.ReplayGainPreampDb > 15) s.ReplayGainPreampDb = 0.0;
        if (s.CrossfadeSeconds < 0 || s.CrossfadeSeconds > 10) s.CrossfadeSeconds = 0.0;
        if (s.CrossfeedMode is not ("Off" or "Default" or "Cmoy" or "JanMeier")) s.CrossfeedMode = "Off";
        if (s.Volume < 0 || s.Volume > 100) s.Volume = 80.0;
        if (string.IsNullOrWhiteSpace(s.AppVersion)) s.AppVersion = "1.0.0";

        return s;
    }
}
