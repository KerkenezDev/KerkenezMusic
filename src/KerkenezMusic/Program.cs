using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Native;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => AppPaths.Default.CleanTempFolder();

        if (HasSwitch(args, "--uninstall", "/uninstall", "-uninstall"))
        {
            bool quiet = HasSwitch(args, "--quiet", "/quiet", "-quiet", "--silent", "/silent", "-silent", "-s", "-q");
            return HandleUninstall(quiet);
        }

        if (!HasSwitch(args, "--no-register"))
        {
            UninstallRegistrationService.RegisterOrUpdate();
            NotificationService.EnsureRegistered();
        }

        if (HasSwitch(args, "--daemon", "/daemon", "-daemon", "--tray", "/tray", "-tray"))
        {
            return RunDaemonMode(args);
        }

        return RunMainUiMode(args);
    }

    private static bool HasSwitch(string[]? args, params string[] candidates)
    {
        if (args == null || args.Length == 0) return false;
        foreach (var a in args)
        {
            foreach (var c in candidates)
            {
                if (string.Equals(a, c, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private static int RunDaemonMode(string[] args)
    {
        using var mutex = new Mutex(true, IpcConstants.TrayDaemonMutexName, out bool createdNew);
        if (!createdNew) return 0;

        try
        {
            return LaunchDaemon(args);
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { }
        }
    }

    private static int RunMainUiMode(string[] args)
    {
        using var mainMutex = new Mutex(true, IpcConstants.MainUiMutexName, out bool createdNewMain);
        if (!createdNewMain)
        {
            FocusExistingMainWindow();
            return 0;
        }

        try
        {
            var configService = new ConfigService();
            if (configService.Settings.KeepPlayingInTray)
            {
                EnsureDaemonStarted();
            }

            return LaunchUi(args);
        }
        finally
        {
            AppPaths.Default.CleanTempFolder();
            try { mainMutex.ReleaseMutex(); } catch { }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LaunchDaemon(string[] args)
        => KerkenezMusic.Daemon.DaemonEntryPoint.Run(args);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LaunchUi(string[] args)
        => KerkenezMusic.UI.UiEntryPoint.Run(args);

    public static void EnsureDaemonStarted()
    {
        try
        {
            if (Mutex.TryOpenExisting(IpcConstants.TrayDaemonMutexName, out var existing))
            {
                existing.Dispose();
                return;
            }

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--daemon",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch { }
    }

    private static void FocusExistingMainWindow()
    {
        try
        {
            int currentPid = Environment.ProcessId;
            string? exePath = Environment.ProcessPath;
            string procName = string.IsNullOrWhiteSpace(exePath)
                ? "KerkenezMusic"
                : Path.GetFileNameWithoutExtension(exePath);

            var existingMain = Process.GetProcessesByName(procName)
                .FirstOrDefault(p => p.Id != currentPid && p.MainWindowHandle != IntPtr.Zero);

            if (existingMain != null)
                Win32Methods.FocusMainWindow(existingMain);
        }
        catch { }
    }

    private static int HandleUninstall(bool quiet)
    {
        bool deletePlaylists = false;
        if (!quiet)
        {
            int confirm = Win32Methods.MessageBoxW(
                IntPtr.Zero,
                "Uninstall Kerkenez Music?\n\nThis will stop the background tray daemon and remove shortcuts, Windows startup entries, Add/Remove Programs registration, and cache files.",
                "Uninstall Kerkenez Music",
                Win32Methods.MB_YESNO | Win32Methods.MB_ICONWARNING);
            if (confirm != Win32Methods.IDYES)
                return 0;

            if (Directory.Exists(AppPaths.Default.PlaylistsFolder) &&
                Directory.EnumerateFiles(AppPaths.Default.PlaylistsFolder, "*.csv").Any())
            {
                int plChoice = Win32Methods.MessageBoxW(
                    IntPtr.Zero,
                    $"Also delete your human-readable CSV playlists under:\n{AppPaths.Default.PlaylistsFolder}\n\nClick YES to delete playlists, or NO to keep them safely on disk.",
                    "Keep CSV Playlists?",
                    Win32Methods.MB_YESNO | Win32Methods.MB_ICONQUESTION);
                deletePlaylists = plChoice == Win32Methods.IDYES;
            }
        }

        // 1. Signal daemon exit cleanly and terminate any lingering instances
        try
        {
            if (EventWaitHandle.TryOpenExisting(IpcConstants.TrayDaemonExitEventName, out var exitEv))
            {
                using (exitEv) exitEv.Set();
                Thread.Sleep(600);
            }
        }
        catch { }

        try
        {
            int selfPid = Environment.ProcessId;
            string procName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "KerkenezMusic");
            foreach (var p in Process.GetProcessesByName(procName))
            {
                if (p.Id == selfPid) continue;
                try
                {
                    if (!p.WaitForExit(1000))
                        p.Kill(entireProcessTree: true);
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        // 2. Remove registry keys & shortcuts
        UninstallRegistrationService.UnregisterAll();

        // 3. Clean temp & cache data (preserving CSV playlists unless user explicitly confirmed deletion)
        AppPaths.Default.CleanTempFolder();
        try
        {
            if (deletePlaylists)
            {
                if (Directory.Exists(AppPaths.Default.AppDataFolder))
                    Directory.Delete(AppPaths.Default.AppDataFolder, recursive: true);
            }
            else
            {
                if (Directory.Exists(AppPaths.Default.CacheFolder))
                    Directory.Delete(AppPaths.Default.CacheFolder, recursive: true);
                if (Directory.Exists(AppPaths.Default.LogsFolder))
                    Directory.Delete(AppPaths.Default.LogsFolder, recursive: true);
                if (File.Exists(AppPaths.Default.ConfigFilePath))
                    File.Delete(AppPaths.Default.ConfigFilePath);
                if (File.Exists(AppPaths.Default.QueueJsonPath))
                    File.Delete(AppPaths.Default.QueueJsonPath);
                foreach (string dbFile in new[]
                {
                    AppPaths.Default.ListeningDbPath,
                    AppPaths.Default.ListeningDbPath + "-wal",
                    AppPaths.Default.ListeningDbPath + "-shm"
                })
                {
                    if (File.Exists(dbFile)) File.Delete(dbFile);
                }
            }
        }
        catch { }

        if (!quiet)
        {
            Win32Methods.MessageBoxW(
                IntPtr.Zero,
                deletePlaylists
                    ? "Kerkenez Music and all data have been uninstalled."
                    : $"Kerkenez Music has been uninstalled.\nYour CSV playlists were preserved at:\n{AppPaths.Default.PlaylistsFolder}",
                "Uninstall Complete",
                Win32Methods.MB_OK | Win32Methods.MB_ICONINFORMATION);
        }

        return 0;
    }
}
