using System.Diagnostics;
using System.Runtime.InteropServices;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Native;

namespace KerkenezMusic.Daemon;

public sealed class NativeTrayIcon : IDisposable
{
    private const uint TRAY_ICON_ID = 1001;

    private readonly DaemonHost _host;
    private IntPtr _hWnd;
    private Win32Methods.WndProcDelegate? _wndProc;
    private Win32Methods.NOTIFYICONDATA _nid;

    private IntPtr _iconIdle;
    private IntPtr _iconPlaying;
    private IntPtr _iconPaused;

    private Timer? _idleTrimTimer;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _registeredWait;
    private NativeTrayPopupMenu? _popupMenu;
    private bool _disposed;

    public IntPtr WindowHandle => _hWnd;

    public NativeTrayIcon(DaemonHost host)
    {
        _host = host;
        _host.TrayStateChanged += OnTrayStateChanged;
        _host.ShutdownRequested += RequestQuit;
    }

    public void Initialize()
    {
        _iconIdle = NativeIconLoader.LoadEmbeddedIcon("app.ico", 32);
        _iconPlaying = NativeIconLoader.LoadEmbeddedIcon("tray_playing.ico", 32);
        _iconPaused = NativeIconLoader.LoadEmbeddedIcon("tray_paused.ico", 32);

        CreateMessageWindow();
        _popupMenu = new NativeTrayPopupMenu(
            _host,
            LaunchOrFocusUi,
            () =>
            {
                _host.SaveQueueNow();
                RequestQuit();
            });
        _popupMenu.Initialize(_hWnd);
        AddTrayIcon();
        SetupExitEvent();

        _idleTrimTimer = new Timer(_ =>
        {
            if (_host.Audio.Status != PlaybackStatus.Playing)
                Win32Methods.TrimWorkingSet();
        }, null, 4000, 15000);
    }

    public void RunMessageLoop()
    {
        while (Win32Methods.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Win32Methods.TranslateMessage(ref msg);
            Win32Methods.DispatchMessageW(ref msg);
        }
    }

    public void RequestQuit()
    {
        if (_hWnd != IntPtr.Zero)
        {
            Win32Methods.PostMessageW(_hWnd, Win32Methods.WM_DESTROY, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private void CreateMessageWindow()
    {
        string clsName = "KerkenezMusic_TrayHost_" + Guid.NewGuid().ToString("N");
        _wndProc = WndProc;

        var wcx = new Win32Methods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Win32Methods.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = Win32Methods.GetModuleHandleW(null),
            lpszClassName = clsName
        };

        Win32Methods.RegisterClassExW(ref wcx);
        _hWnd = Win32Methods.CreateWindowExW(
            0,
            clsName,
            "KerkenezMusicTrayHost",
            0,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            Win32Methods.GetModuleHandleW(null),
            IntPtr.Zero);
    }

    private void AddTrayIcon()
    {
        _nid = new Win32Methods.NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<Win32Methods.NOTIFYICONDATA>(),
            hWnd = _hWnd,
            uID = TRAY_ICON_ID,
            uFlags = Win32Methods.NIF_MESSAGE | Win32Methods.NIF_ICON | Win32Methods.NIF_TIP,
            uCallbackMessage = Win32Methods.WM_TRAYICON,
            hIcon = _iconIdle,
            szTip = "Kerkenez Music"
        };
        Win32Methods.Shell_NotifyIconW(Win32Methods.NIM_ADD, ref _nid);
    }

    private void SetupExitEvent()
    {
        try
        {
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, IpcConstants.TrayDaemonExitEventName);
            _registeredWait = ThreadPool.RegisterWaitForSingleObject(
                _exitEvent,
                (_, timedOut) =>
                {
                    if (!timedOut) RequestQuit();
                },
                null,
                -1,
                false);
        }
        catch { }
    }

    private void OnTrayStateChanged(PlaybackStatus status, TrackRef? track)
    {
        if (_disposed || _hWnd == IntPtr.Zero) return;
        try
        {
            _nid.uFlags = Win32Methods.NIF_ICON | Win32Methods.NIF_TIP;
            _nid.hIcon = status switch
            {
                PlaybackStatus.Playing => _iconPlaying != IntPtr.Zero ? _iconPlaying : _iconIdle,
                PlaybackStatus.Paused => _iconPaused != IntPtr.Zero ? _iconPaused : _iconIdle,
                _ => _iconIdle
            };

            string tip = track == null || status == PlaybackStatus.Stopped
                ? "Kerkenez Music — Idle"
                : $"{(status == PlaybackStatus.Paused ? "⏸" : "▶")} {track.DisplayArtist} - {track.DisplayTitle}";
            if (tip.Length > 120) tip = tip[..117] + "...";
            _nid.szTip = tip;

            Win32Methods.Shell_NotifyIconW(Win32Methods.NIM_MODIFY, ref _nid);
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == Win32Methods.WM_TRAYICON)
        {
            uint ev = (uint)(lParam.ToInt64() & 0xFFFF);
            if (ev == Win32Methods.WM_LBUTTONDBLCLK || ev == Win32Methods.WM_LBUTTONUP || ev == Win32Methods.NIN_BALLOONUSERCLICK)
            {
                LaunchOrFocusUi();
                return IntPtr.Zero;
            }
            if (ev == Win32Methods.WM_RBUTTONUP)
            {
                ShowContextMenu();
                return IntPtr.Zero;
            }
        }
        else if (msg == Win32Methods.WM_DESTROY)
        {
            Win32Methods.PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return Win32Methods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        if (_popupMenu == null) return;
        if (_popupMenu.IsVisible)
        {
            _popupMenu.Hide();
            return;
        }
        if (_popupMenu.WasJustDismissedWithin(220))
            return;

        Win32Methods.GetCursorPos(out var pt);
        _popupMenu.ShowAt(pt.X, pt.Y);
    }

    private static void LaunchOrFocusUi()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            int currentPid = Environment.ProcessId;
            string procName = Path.GetFileNameWithoutExtension(exePath);
            var existing = Process.GetProcessesByName(procName)
                .FirstOrDefault(p => p.Id != currentPid && p.MainWindowHandle != IntPtr.Zero);

            if (existing != null && Win32Methods.FocusMainWindow(existing))
                return;

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true
            });
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host.TrayStateChanged -= OnTrayStateChanged;
        _host.ShutdownRequested -= RequestQuit;

        try { _idleTrimTimer?.Dispose(); } catch { }
        try { _popupMenu?.Dispose(); } catch { }
        try { _registeredWait?.Unregister(null); } catch { }
        try { _exitEvent?.Dispose(); } catch { }

        try
        {
            if (_hWnd != IntPtr.Zero)
            {
                _nid.uFlags = 0;
                Win32Methods.Shell_NotifyIconW(Win32Methods.NIM_DELETE, ref _nid);
                Win32Methods.DestroyWindow(_hWnd);
                _hWnd = IntPtr.Zero;
            }
        }
        catch { }

        if (_iconIdle != IntPtr.Zero) Win32Methods.DestroyIcon(_iconIdle);
        if (_iconPlaying != IntPtr.Zero) Win32Methods.DestroyIcon(_iconPlaying);
        if (_iconPaused != IntPtr.Zero) Win32Methods.DestroyIcon(_iconPaused);
    }
}
