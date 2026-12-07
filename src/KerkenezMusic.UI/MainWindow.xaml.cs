using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Services;
using KerkenezMusic.UI.Controls;
using KerkenezMusic.UI.Dialogs;
using KerkenezMusic.UI.Ipc;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;
using Microsoft.Win32;

namespace KerkenezMusic.UI;

public partial class MainWindow : Window
{
    private readonly NamedPipeIpcClient _ipc = new();
    private readonly DynamicBackdropController _backdrop = new();
    private readonly ThumbnailLruCache _thumbCache = new(240);

    private AppSettings _settings = AppSettings.CreateDefault();
    private PlaybackStateSnapshot _playback = new();
    private QueueStateSnapshot _queue = new();
    private IReadOnlyList<WatchedFolder> _folders = Array.Empty<WatchedFolder>();
    private IReadOnlyList<PlaylistSummary> _playlists = Array.Empty<PlaylistSummary>();
    private bool _isQueueVisible = true;
    private bool _isClosingCleanly;

    public NamedPipeIpcClient Ipc => _ipc;
    public ThumbnailLruCache ThumbCache => _thumbCache;
    public AppSettings Settings => _settings;

    public MainWindow()
    {
        InitializeComponent();
        WindowChromeHelper.ApplyDarkTitleBar(this);
        var captionFont = IconFontHelper.GetIconFontFamily();
        IconWinMin.FontFamily = captionFont;
        IconWinMax.FontFamily = captionFont;
        IconWinClose.FontFamily = captionFont;

        LoadWindowIcon();
        RootBackdropGrid.Background = _backdrop.Brush;
        UpdateMaximizeChromeState();

        ApplyWindowScaling(_settings.WindowWidthScale, _settings.WindowHeightScale, centerOnMonitor: true);

        WireSidebarEvents();
        _ipc.EventReceived += OnIpcEvent;
        LanguageManager.Instance.LanguageChanged += (_, _) => ApplyLocalization();
        StateChanged += (_, _) => UpdateMaximizeChromeState();

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private void UpdateMaximizeChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootChromeContainer.Padding = maximized ? new Thickness(7) : new Thickness(0);
        IconWinMax.Text = maximized ? "\uE923" : "\uE922";
    }

    private void BtnWinMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnWinMax_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void BtnWinClose_Click(object sender, RoutedEventArgs e) => Close();

    private void LoadWindowIcon()
    {
        try
        {
            var asm = typeof(AppPaths).Assembly;
            string? res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("app.ico", StringComparison.OrdinalIgnoreCase));
            if (res != null)
            {
                using var s = asm.GetManifestResourceStream(res);
                if (s != null)
                {
                    Icon = BitmapFrame.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    TitleBarIcon.Source = Icon;
                }
            }
        }
        catch { }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _ipc.ConnectAndEnsureDaemonAsync();
            var hydration = await _ipc.SendAsync<FullStateHydration>(IpcCommands.GetSnapshot);
            if (hydration != null)
            {
                HydrateState(hydration);
            }

            if (ConfigService.IsFirstInstallation && !ShortcutService.ShortcutsExist)
            {
                var res = MessageBox.Show(
                    this,
                    Lang.T(StringKeys.PromptShortcutsMessage),
                    Lang.T(StringKeys.PromptShortcutsTitle),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (res == MessageBoxResult.Yes)
                {
                    ShortcutService.CreateShortcuts(createDesktop: true, createStartMenu: true);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow", $"Failed hydrating from daemon: {ex.Message}");
        }
    }

    private void HydrateState(FullStateHydration h)
    {
        _settings = h.Settings;
        _playback = h.Playback;
        _queue = h.Queue;
        _folders = h.Folders;
        _playlists = h.Playlists;

        LanguageManager.Instance.InitializeFromCultureOrConfig(_settings.Language);
        ApplyLocalization();
        ApplyWindowScaling(_settings.WindowWidthScale, _settings.WindowHeightScale, centerOnMonitor: true);

        Sidebar.SetCollapsed(_settings.CollapseSidebarByDefault, animate: false);
        Sidebar.SetFolders(_folders);
        Sidebar.SetPlaylists(_playlists);
        Sidebar.SetHasDefaultRootFolder(!string.IsNullOrWhiteSpace(_settings.DefaultLibraryRootFolder));

        SetQueuePanelVisible(_settings.ShowQueuePanelByDefault);
        _backdrop.ApplyPalette(_playback.Palette, _settings);
        OnStateHydrated(h);
    }

    partial void OnStateHydrated(FullStateHydration h);
    partial void OnIpcEventDispatched(string eventName, JsonElement? payload);
    partial void OnLibraryListsRefreshed();
    partial void OnMixesChangedEvent();

    private void OnIpcEvent(string eventName, JsonElement? payload)
    {
        switch (eventName)
        {
            case IpcEvents.PlaybackChanged when payload.HasValue:
                var pb = payload.Value.Deserialize<PlaybackStateSnapshot>(IpcJson.Options);
                if (pb != null)
                {
                    _playback = pb;
                    _backdrop.ApplyPalette(pb.Palette, _settings);
                }
                break;

            case IpcEvents.QueueChanged when payload.HasValue:
                var q = payload.Value.Deserialize<QueueStateSnapshot>(IpcJson.Options);
                if (q != null) _queue = q;
                break;

            case IpcEvents.SettingsUpdated when payload.HasValue:
                var s = payload.Value.Deserialize<AppSettings>(IpcJson.Options);
                if (s != null)
                {
                    _settings = s;
                    Sidebar.SetHasDefaultRootFolder(!string.IsNullOrWhiteSpace(s.DefaultLibraryRootFolder));
                    LanguageManager.Instance.InitializeFromCultureOrConfig(s.Language);
                    _backdrop.ApplyPalette(_playback.Palette, _settings);
                    if (_isQueueVisible)
                    {
                        double nextW = Math.Clamp(s.QueuePanelWidth, 240, 620);
                        if (Math.Abs(QueuePanelCol.ActualWidth - nextW) >= 1.0)
                            QueuePanelCol.Width = new GridLength(nextW);
                    }
                }
                break;

            case IpcEvents.LibraryChanged:
                _ = RefreshLibraryListsAsync();
                break;

            case IpcEvents.MixesChanged:
                OnMixesChangedEvent();
                break;
        }

        OnIpcEventDispatched(eventName, payload);
    }

    private async Task RefreshLibraryListsAsync()
    {
        try
        {
            _folders = await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.GetFolders) ?? new();
            _playlists = await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.GetPlaylists) ?? new();
            Sidebar.SetFolders(_folders);
            Sidebar.SetPlaylists(_playlists);
            OnLibraryListsRefreshed();
        }
        catch { }
    }

    private void WireSidebarEvents()
    {
        Sidebar.AddFolderRequested += async () => await AddWatchedFolderInteractiveAsync();
        Sidebar.SetRootFolderRequested += async () => await SetDefaultRootFolderInteractiveAsync();
        Sidebar.NewPlaylistRequested += async () => await CreateNewPlaylistInteractiveAsync();
        Sidebar.FolderRescanRequested += async f =>
        {
            try { await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.RescanFolders); } catch { }
        };
        Sidebar.FolderRemoveRequested += async f =>
        {
            try { await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.RemoveFolder, f.Id); } catch { }
        };
        Sidebar.FolderPlayAllRequested += async f =>
        {
            var tracks = await _ipc.SendAsync<List<TrackRef>>(IpcCommands.GetFolderTracks, f.Id) ?? new();
            if (tracks.Count > 0)
                await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.Enqueue, new EnqueueRequest
                {
                    Mode = QueueInsertMode.PlayNow,
                    SourceLabel = $"Folder: {f.Name}",
                    SourceKind = "Folder",
                    Tracks = tracks
                });
        };
        Sidebar.FolderMixRequested += async f =>
        {
            var tracks = await _ipc.SendAsync<List<TrackRef>>(IpcCommands.GetFolderTracks, f.Id) ?? new();
            if (tracks.Count > 0)
                await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.Enqueue, new EnqueueRequest
                {
                    Mode = QueueInsertMode.MixAndShuffle,
                    SourceLabel = $"Folder: {f.Name}",
                    SourceKind = "Folder",
                    Tracks = tracks
                });
        };
        Sidebar.FolderSaveAsPlaylistRequested += async f =>
        {
            var dlg = new TextInputDialog(Lang.T(StringKeys.CtxSaveFolderAsPlaylist), Lang.T(StringKeys.PromptPlaylistNameLabel), f.Name) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                await _ipc.SendAsync<PlaylistSummary>(IpcCommands.SaveFolderAsPlaylist, new SaveFolderAsPlaylistRequest(f.Id, dlg.ResponseText));
            }
        };
        Sidebar.PlaylistPlayRequested += async p =>
        {
            var items = await _ipc.SendAsync<List<PlaylistTrackItem>>(IpcCommands.GetPlaylistTracks, p.Name) ?? new();
            var tracks = items.Select(x => x.Track).ToList();
            if (tracks.Count > 0)
                await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.Enqueue, new EnqueueRequest
                {
                    Mode = QueueInsertMode.PlayNow,
                    SourceLabel = $"Playlist: {p.Name}",
                    SourceKind = "Playlist",
                    Tracks = tracks
                });
        };
        Sidebar.PlaylistMixRequested += async p =>
        {
            var items = await _ipc.SendAsync<List<PlaylistTrackItem>>(IpcCommands.GetPlaylistTracks, p.Name) ?? new();
            var tracks = items.Select(x => x.Track).ToList();
            if (tracks.Count > 0)
                await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.Enqueue, new EnqueueRequest
                {
                    Mode = QueueInsertMode.MixAndShuffle,
                    SourceLabel = $"Playlist: {p.Name}",
                    SourceKind = "Playlist",
                    Tracks = tracks
                });
        };
        Sidebar.PlaylistRenameRequested += async p =>
        {
            var dlg = new TextInputDialog(Lang.T(StringKeys.PromptRenamePlaylistTitle), Lang.T(StringKeys.PromptPlaylistNameLabel), p.Name) { Owner = this };
            if (dlg.ShowDialog() == true && !string.Equals(dlg.ResponseText, p.Name, StringComparison.OrdinalIgnoreCase))
            {
                await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.RenamePlaylist, new RenamePlaylistRequest(p.Name, dlg.ResponseText));
            }
        };
        Sidebar.PlaylistDuplicateRequested += async p =>
        {
            var dlg = new TextInputDialog(Lang.T(StringKeys.CtxDuplicatePlaylist), Lang.T(StringKeys.PromptPlaylistNameLabel), $"{p.Name} Copy") { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                await _ipc.SendAsync<PlaylistSummary>(IpcCommands.DuplicatePlaylist, new DuplicatePlaylistRequest(p.Name, dlg.ResponseText));
            }
        };
        Sidebar.PlaylistExportRequested += async p =>
        {
            var sfd = new SaveFileDialog { Filter = "M3U8 Playlist|*.m3u8|M3U Playlist|*.m3u", FileName = p.Name + ".m3u8" };
            if (sfd.ShowDialog(this) == true)
            {
                await _ipc.SendAsync<bool>(IpcCommands.ExportM3u, new ExportM3uRequest(p.Name, sfd.FileName));
            }
        };
        Sidebar.PlaylistDeleteRequested += async p =>
        {
            if (MessageBox.Show(this, $"Delete playlist '{p.Name}'?", Lang.T(StringKeys.CtxDeletePlaylist), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.DeletePlaylist, p.Name);
            }
        };
        Sidebar.TracksDroppedOnPlaylist += async (p, tracks) =>
        {
            await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.AddToPlaylist, new AddToPlaylistRequest(p.Name, tracks));
        };
    }

    public async Task AddWatchedFolderInteractiveAsync()
    {
        var dlg = new OpenFolderDialog { Title = Lang.T(StringKeys.NavAddFolder), Multiselect = false };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.AddFolder, new AddFolderRequest(dlg.FolderName, Recursive: true));
        }
    }

    public async Task SetDefaultRootFolderInteractiveAsync()
    {
        var dlg = new OpenFolderDialog { Title = Lang.T(StringKeys.SettingsDefaultRootFolder), Multiselect = false };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.SetDefaultLibraryRoot, dlg.FolderName);
        }
    }

    public async Task CreateNewPlaylistInteractiveAsync(IReadOnlyList<TrackRef>? initialTracks = null)
    {
        var dlg = new TextInputDialog(Lang.T(StringKeys.PromptNewPlaylistTitle), Lang.T(StringKeys.PromptPlaylistNameLabel)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            await _ipc.SendAsync<PlaylistSummary>(IpcCommands.CreatePlaylist, new CreatePlaylistRequest(dlg.ResponseText));
            if (initialTracks is { Count: > 0 })
            {
                await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.AddToPlaylist, new AddToPlaylistRequest(dlg.ResponseText, initialTracks));
            }
        }
    }

    public void SetQueuePanelVisible(bool visible)
    {
        _isQueueVisible = visible;
        if (visible)
        {
            double w = Math.Clamp(_settings.QueuePanelWidth, 240, 620);
            QueuePanelCol.Width = new GridLength(w);
            QueuePanelCol.MinWidth = 240;
            QueueSplitter.Visibility = Visibility.Visible;
            QueueChromeBorder.Visibility = Visibility.Visible;
        }
        else
        {
            QueuePanelCol.MinWidth = 0;
            QueuePanelCol.Width = new GridLength(0);
            QueueSplitter.Visibility = Visibility.Collapsed;
            QueueChromeBorder.Visibility = Visibility.Collapsed;
        }
        OnQueueVisibilityChanged(visible);
    }

    partial void OnQueueVisibilityChanged(bool visible);

    private void QueueSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!_isQueueVisible) return;

        double rawWidth = QueuePanelCol.Width.IsAbsolute && QueuePanelCol.Width.Value > 0
            ? QueuePanelCol.Width.Value
            : QueuePanelCol.ActualWidth;
        if (rawWidth < 200) return;

        double clamped = Math.Clamp(Math.Round(rawWidth), 240.0, 620.0);
        _settings.QueuePanelWidth = clamped;
        _ = PersistQueuePanelWidthAsync(clamped);
    }

    private async Task PersistQueuePanelWidthAsync(double width)
    {
        try
        {
            await _ipc.SendAsync<double>(IpcCommands.SetQueuePanelWidth, width);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow", $"Failed persisting queue panel width: {ex.Message}");
        }
    }

    public void ApplyWindowScaling(double widthScale, double heightScale, bool centerOnMonitor)
    {
        double ws = Math.Clamp(widthScale, 0.30, 1.0);
        double hs = Math.Clamp(heightScale, 0.30, 1.0);
        var workDip = GetActiveMonitorWorkAreaDip();
        Width = Math.Max(MinWidth, Math.Round(workDip.Width * ws));
        Height = Math.Max(MinHeight, Math.Round(workDip.Height * hs));

        if (centerOnMonitor)
        {
            Left = workDip.Left + (workDip.Width - Width) / 2.0;
            Top = workDip.Top + (workDip.Height - Height) / 2.0;
        }
    }

    public Rect GetActiveMonitorWorkAreaDip()
    {
        GetCursorPos(out var pt);
        IntPtr hMon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hMon != IntPtr.Zero && GetMonitorInfoW(hMon, ref mi))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX <= 0 ? 1.0 : dpi.DpiScaleX;
            double sy = dpi.DpiScaleY <= 0 ? 1.0 : dpi.DpiScaleY;
            var rc = mi.rcWork;
            return new Rect(
                rc.Left / sx,
                rc.Top / sy,
                (rc.Right - rc.Left) / sx,
                (rc.Bottom - rc.Top) / sy);
        }

        return SystemParameters.WorkArea;
    }

    public void ApplyLocalization()
    {
        Title = Lang.T(StringKeys.AppTitle);
        TxtWindowTitle.Text = Title;
        Sidebar.ApplyLocalization();
        OnApplyLocalization();
    }

    partial void OnApplyLocalization();

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isClosingCleanly) return;
        _isClosingCleanly = true;

        if (!_settings.KeepPlayingInTray && _ipc.IsConnected)
        {
            try
            {
                _ipc.SendAsync<bool>(IpcCommands.ShutdownDaemon).GetAwaiter().GetResult();
            }
            catch { }
        }

        _ipc.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
}
