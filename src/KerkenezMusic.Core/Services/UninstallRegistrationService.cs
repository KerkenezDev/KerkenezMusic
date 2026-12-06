using System.Reflection;
using Microsoft.Win32;

namespace KerkenezMusic.Core.Services;

public static class UninstallRegistrationService
{
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezMusic";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "KerkenezMusicTray";
    private const string DisplayName = "Kerkenez Music";
    private const string Publisher = "ismlEraslan";
    private const string RepoUrl = "https://github.com/ismlEraslan/KerkenezMusic";

    public static string CurrentVersion
    {
        get
        {
            try
            {
                var attr = typeof(UninstallRegistrationService).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(attr))
                {
                    int plus = attr.IndexOf('+');
                    return (plus > 0 ? attr[..plus] : attr).Trim();
                }
            }
            catch { }
            return "1.0.0";
        }
    }

    public static void RegisterOrUpdate()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;

            UpdateUninstallEntry(exePath);
            UpdateStartupRunKeyIfPresent(exePath);
            ShortcutService.UpdateShortcutsIfMoved();
        }
        catch { }
    }

    public static void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (runKey == null) return;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                    runKey.SetValue(RunValueName, $"\"{exePath}\" --daemon");
            }
            else
            {
                runKey.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("UninstallReg", $"Failed updating Run key: {ex.Message}");
        }
    }

    private static void UpdateUninstallEntry(string exePath)
    {
        string installDir = Path.GetDirectoryName(exePath) ?? "";
        string uninstallCmd = $"\"{exePath}\" --uninstall";
        string quietUninstallCmd = $"\"{exePath}\" --uninstall --quiet";
        string displayIcon = $"\"{exePath}\",0";
        string activeVersion = CurrentVersion;

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath, writable: true);
        if (key == null) return;

        key.SetValue("DisplayName", DisplayName);
        key.SetValue("DisplayVersion", activeVersion);
        key.SetValue("Publisher", Publisher);
        key.SetValue("DisplayIcon", displayIcon);
        key.SetValue("InstallLocation", installDir);
        key.SetValue("UninstallString", uninstallCmd);
        key.SetValue("QuietUninstallString", quietUninstallCmd);
        key.SetValue("URLInfoAbout", RepoUrl);
        key.SetValue("HelpLink", RepoUrl);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

        if (Version.TryParse(activeVersion.TrimStart('v', 'V'), out var parsed))
        {
            key.SetValue("MajorVersion", parsed.Major, RegistryValueKind.DWord);
            key.SetValue("MinorVersion", parsed.Minor, RegistryValueKind.DWord);
        }

        if (key.GetValue("InstallDate") == null)
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));

        try
        {
            long kb = new FileInfo(exePath).Length / 1024;
            key.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void UpdateStartupRunKeyIfPresent(string exePath)
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (runKey == null) return;

        var val = runKey.GetValue(RunValueName) as string;
        if (!string.IsNullOrWhiteSpace(val))
        {
            string expected = $"\"{exePath}\" --daemon";
            if (!string.Equals(val, expected, StringComparison.OrdinalIgnoreCase))
                runKey.SetValue(RunValueName, expected);
        }
    }

    public static void UnregisterAll()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false); } catch { }
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            runKey?.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch { }
        ShortcutService.DeleteShortcuts();
    }
}
