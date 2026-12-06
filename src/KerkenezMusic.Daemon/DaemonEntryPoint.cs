namespace KerkenezMusic.Daemon;

public static class DaemonEntryPoint
{
    public static int Run(string[] args)
    {
        using var host = new DaemonHost();
        using var ipc = new NamedPipeIpcServer(host);
        using var tray = new NativeTrayIcon(host);

        tray.Initialize();
        host.InitializeWindowIntegrations(tray.WindowHandle);
        ipc.Start();
        tray.RunMessageLoop();

        return 0;
    }
}
