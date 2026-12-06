namespace KerkenezMusic.Core.Services;

public static class ShortcutService
{
    public static string StartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "Kerkenez Music.lnk");

    public static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "Kerkenez Music.lnk");

    public static bool ShortcutsExist => File.Exists(StartMenuShortcutPath) || File.Exists(DesktopShortcutPath);

    public static bool CreateShortcuts(bool createDesktop = true, bool createStartMenu = true)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;

            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return false;

            dynamic shell = Activator.CreateInstance(shellType)!;

            if (createStartMenu)
            {
                string? dir = Path.GetDirectoryName(StartMenuShortcutPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                dynamic sc = shell.CreateShortcut(StartMenuShortcutPath);
                sc.TargetPath = exePath;
                sc.WorkingDirectory = Path.GetDirectoryName(exePath);
                sc.Description = "Kerkenez Music — Local-First Audio Player";
                sc.IconLocation = exePath + ",0";
                sc.Save();
            }

            if (createDesktop)
            {
                string? dir = Path.GetDirectoryName(DesktopShortcutPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                dynamic sc = shell.CreateShortcut(DesktopShortcutPath);
                sc.TargetPath = exePath;
                sc.WorkingDirectory = Path.GetDirectoryName(exePath);
                sc.Description = "Kerkenez Music — Local-First Audio Player";
                sc.IconLocation = exePath + ",0";
                sc.Save();
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ShortcutService", $"Failed creating shortcuts: {ex.Message}");
            return false;
        }
    }

    public static void UpdateShortcutsIfMoved()
    {
        try
        {
            bool hasStart = File.Exists(StartMenuShortcutPath);
            bool hasDesk = File.Exists(DesktopShortcutPath);
            if (hasStart || hasDesk)
                CreateShortcuts(hasDesk, hasStart);
        }
        catch { }
    }

    public static void DeleteShortcuts()
    {
        string[] paths =
        {
            StartMenuShortcutPath,
            DesktopShortcutPath,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Kerkenez Music.lnk")
        };

        foreach (var p in paths)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                    File.Delete(p);
            }
            catch { }
        }
    }
}
