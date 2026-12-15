using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Controls;

public sealed class SidebarFolderItemVm : INotifyPropertyChanged
{
    private static readonly Brush ActiveRowBgBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF));
    private bool _isActive;

    public required WatchedFolder Folder { get; init; }
    public string Name => Folder.Name;
    public string Path => Folder.Path;
    public int TrackCount => Folder.TrackCount;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive != value)
            {
                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBg)));
            }
        }
    }

    public Brush RowBg => _isActive ? ActiveRowBgBrush : Brushes.Transparent;
    public event PropertyChangedEventHandler? PropertyChanged;

    private static Brush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed class SidebarPlaylistItemVm : INotifyPropertyChanged
{
    private static readonly Brush ActiveRowBgBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF));
    private static readonly Brush FavoritesRoseBrush = CreateFrozenBrush(Color.FromRgb(0xF4, 0xF5, 0xF9));
    private static readonly Brush DefaultIconBrush = CreateFrozenBrush(Color.FromRgb(0xA6, 0xAC, 0xBE));
    private bool _isActive;

    public required PlaylistSummary Playlist { get; init; }
    public string Name => Playlist.Name;
    public bool IsFavorites => CsvPlaylistStore.IsFavoritesPlaylist(Playlist.Name);
    public string DisplayName => IsFavorites ? Lang.T(StringKeys.PlaylistFavorites) : Playlist.Name;
    public string IconGlyph => IsFavorites ? "\uEB52" : "\uE8D6";
    public Brush IconBrush => IsFavorites ? FavoritesRoseBrush : DefaultIconBrush;
    public Visibility CanModifyVisibility => IsFavorites ? Visibility.Collapsed : Visibility.Visible;
    public int TrackCount => Playlist.TrackCount;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive != value)
            {
                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBg)));
            }
        }
    }

    public Brush RowBg => _isActive ? ActiveRowBgBrush : Brushes.Transparent;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshLocalization()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));

    private static Brush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed class SidebarMixItemVm : INotifyPropertyChanged
{
    private static readonly Brush ActiveRowBgBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF));
    private bool _isActive;

    public required GeneratedMix Mix { get; init; }
    public string Title => Mix.Title;
    public string Subtitle => Mix.Subtitle;
    public int TrackCount => Mix.TrackCount;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive != value)
            {
                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBg)));
            }
        }
    }

    public string IconGlyph => Mix.Kind switch
    {
        MixKind.Daylist => "\uE823",
        MixKind.Rediscover => "\uE81C",
        _ => "\uE8B1"
    };

    public Color AccentColor
    {
        get
        {
            try
            {
                if (ColorConverter.ConvertFromString(Mix.AccentHex) is Color c)
                    return c;
            }
            catch { }
            return Color.FromRgb(0x6C, 0x7C, 0xFF);
        }
    }

    public Brush AccentBrush
    {
        get
        {
            var b = new SolidColorBrush(AccentColor);
            b.Freeze();
            return b;
        }
    }

    public Brush RowBg => _isActive ? ActiveRowBgBrush : Brushes.Transparent;
    public event PropertyChangedEventHandler? PropertyChanged;

    private static Brush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public partial class SidebarControl : UserControl
{
    public const double ExpandedWidth = 188;
    public const double CollapsedWidth = 58;
    public const string TrackDragFormat = "KerkenezMusic.Tracks";

    private static readonly Brush ActiveItemBg = new SolidColorBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF));
    private static readonly Brush ActiveBarBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0x7C, 0xFF));
    private static readonly Color DefaultAccentColor = Color.FromRgb(0x6C, 0x7C, 0xFF);
    private static readonly CubicEase IndicatorEase = CreateEase();

    private static CubicEase CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private bool _isCollapsed;
    private bool _foldersExpanded = true;
    private bool _playlistsExpanded = true;
    private bool _mixesExpanded = true;
    private bool _hasIndicatorPosition;

    private string _activeSelectionKey = "";
    private IReadOnlyList<WatchedFolder> _rawFolders = Array.Empty<WatchedFolder>();
    private IReadOnlyList<PlaylistSummary> _rawPlaylists = Array.Empty<PlaylistSummary>();
    private IReadOnlyList<GeneratedMix> _rawMixes = Array.Empty<GeneratedMix>();
    private List<SidebarFolderItemVm> _folderVms = new();
    private List<SidebarPlaylistItemVm> _playlistVms = new();
    private List<SidebarMixItemVm> _mixVms = new();

    public FontFamily IconFont { get; } = IconFontHelper.GetIconFontFamily();
    public bool IsCollapsed => _isCollapsed;

    public event Action<WatchedFolder>? FolderSelected;
    public event Action<WatchedFolder>? FolderPlayAllRequested;
    public event Action<WatchedFolder>? FolderMixRequested;
    public event Action<WatchedFolder>? FolderSaveAsPlaylistRequested;
    public event Action<WatchedFolder>? FolderRescanRequested;
    public event Action<WatchedFolder>? FolderRemoveRequested;
    public event Action? AddFolderRequested;
    public event Action? SetRootFolderRequested;

    public event Action<PlaylistSummary>? PlaylistSelected;
    public event Action<PlaylistSummary>? PlaylistPlayRequested;
    public event Action<PlaylistSummary>? PlaylistMixRequested;
    public event Action<PlaylistSummary>? PlaylistRenameRequested;
    public event Action<PlaylistSummary>? PlaylistDuplicateRequested;
    public event Action<PlaylistSummary>? PlaylistExportRequested;
    public event Action<PlaylistSummary>? PlaylistDeleteRequested;
    public event Action<PlaylistSummary, IReadOnlyList<TrackRef>>? TracksDroppedOnPlaylist;
    public event Action? NewPlaylistRequested;

    public event Action? MixesOverviewSelected;
    public event Action<GeneratedMix>? MixSelected;
    public event Action<GeneratedMix>? MixPlayRequested;
    public event Action<GeneratedMix>? MixMixShuffleRequested;
    public event Action<GeneratedMix>? MixSaveAsPlaylistRequested;
    public event Action? MixesRefreshRequested;

    public event Action? AlbumsSelected;
    public event Action? ArtistsSelected;
    public event Action? StatsSelected;
    public event Action? SettingsSelected;

    public SidebarControl()
    {
        InitializeComponent();
        ApplyIconFont();
        ApplyLocalization();
    }

    private void ApplyIconFont()
    {
        TxtToggleIcon.FontFamily = IconFont;
        IconFolders.FontFamily = IconFont;
        ChevronFolders.FontFamily = IconFont;
        IconAddFolder.FontFamily = IconFont;
        IconSetRootFolder.FontFamily = IconFont;
        IconPlaylists.FontFamily = IconFont;
        ChevronPlaylists.FontFamily = IconFont;
        IconNewPlaylist.FontFamily = IconFont;
        IconMixes.FontFamily = IconFont;
        ChevronMixes.FontFamily = IconFont;
        IconAlbums.FontFamily = IconFont;
        IconArtists.FontFamily = IconFont;
        IconStats.FontFamily = IconFont;
        IconSettings.FontFamily = IconFont;
    }

    public void ApplyLocalization()
    {
        BtnToggle.ToolTip = Lang.T(StringKeys.NavToggleSidebarTooltip);
        TxtAppBrand.Text = Lang.T(StringKeys.AppTitle);
        LblFolders.Text = Lang.T(StringKeys.NavFolders);
        LblAddFolder.Text = Lang.T(StringKeys.NavAddFolder);
        LblSetRootFolder.Text = Lang.T(StringKeys.NavSetRootFolder);
        CtxFoldersSetRoot.Header = Lang.T(StringKeys.NavSetRootFolder);
        CtxFoldersAdd.Header = Lang.T(StringKeys.NavAddFolder);
        LblPlaylists.Text = Lang.T(StringKeys.NavPlaylists);
        LblNewPlaylist.Text = Lang.T(StringKeys.NavNewPlaylist);
        LblMixes.Text = Lang.T(StringKeys.NavMixes);
        LblAlbums.Text = Lang.T(StringKeys.NavAlbums);
        LblArtists.Text = Lang.T(StringKeys.NavArtists);
        LblStats.Text = Lang.T(StringKeys.NavStats);
        LblSettings.Text = Lang.T(StringKeys.NavSettings);

        BtnFoldersHeader.ToolTip = _isCollapsed ? LblFolders.Text : null;
        BtnPlaylistsHeader.ToolTip = _isCollapsed ? LblPlaylists.Text : null;
        BtnMixesHeader.ToolTip = _isCollapsed ? LblMixes.Text : null;
        BtnAlbums.ToolTip = _isCollapsed ? LblAlbums.Text : null;
        BtnArtists.ToolTip = _isCollapsed ? LblArtists.Text : null;
        BtnStats.ToolTip = _isCollapsed ? LblStats.Text : null;
        BtnSettings.ToolTip = _isCollapsed ? LblSettings.Text : null;
        BtnAddFolder.ToolTip = _isCollapsed ? LblAddFolder.Text : null;
        BtnSetRootFolder.ToolTip = _isCollapsed ? LblSetRootFolder.Text : null;
        BtnNewPlaylist.ToolTip = _isCollapsed ? LblNewPlaylist.Text : null;

        foreach (var pl in _playlistVms)
            pl.RefreshLocalization();
    }

    public void SetActiveKey(string key)
    {
        _activeSelectionKey = key;
        UpdateActiveVmStates();

        bool mixesActive = string.Equals(key, "mixes", StringComparison.OrdinalIgnoreCase);
        bool albumsActive = string.Equals(key, "albums", StringComparison.OrdinalIgnoreCase);
        bool artistsActive = string.Equals(key, "artists", StringComparison.OrdinalIgnoreCase);
        bool statsActive = string.Equals(key, "stats", StringComparison.OrdinalIgnoreCase);
        bool setActive = string.Equals(key, "settings", StringComparison.OrdinalIgnoreCase);

        BtnMixesHeader.Background = mixesActive ? ActiveItemBg : Brushes.Transparent;
        BtnAlbums.Background = albumsActive ? ActiveItemBg : Brushes.Transparent;
        BtnArtists.Background = artistsActive ? ActiveItemBg : Brushes.Transparent;
        BtnStats.Background = statsActive ? ActiveItemBg : Brushes.Transparent;
        BtnSettings.Background = setActive ? ActiveItemBg : Brushes.Transparent;
        IndSettings.Background = setActive ? ActiveBarBrush : Brushes.Transparent;

        ScheduleIndicatorSync(animate: true);
    }

    public void SetFolders(IReadOnlyList<WatchedFolder> folders)
    {
        _rawFolders = folders;
        RebuildFolderItems();
        ScheduleIndicatorSync(animate: false);
    }

    public void SetPlaylists(IReadOnlyList<PlaylistSummary> playlists)
    {
        _rawPlaylists = playlists;
        RebuildPlaylistItems();
        ScheduleIndicatorSync(animate: false);
    }

    public void SetMixes(IReadOnlyList<GeneratedMix> mixes)
    {
        _rawMixes = mixes ?? Array.Empty<GeneratedMix>();
        RebuildMixItems();
        ScheduleIndicatorSync(animate: false);
    }

    public void SetHasDefaultRootFolder(bool hasRootFolder)
    {
        BtnSetRootFolder.Visibility = hasRootFolder ? Visibility.Collapsed : Visibility.Visible;
        ScheduleIndicatorSync(animate: false);
    }

    private void UpdateActiveVmStates()
    {
        foreach (var vm in _folderVms)
            vm.IsActive = string.Equals(_activeSelectionKey, $"folder:{vm.Folder.Id}", StringComparison.OrdinalIgnoreCase);

        foreach (var vm in _playlistVms)
            vm.IsActive = string.Equals(_activeSelectionKey, $"playlist:{vm.Playlist.Name}", StringComparison.OrdinalIgnoreCase);

        foreach (var vm in _mixVms)
            vm.IsActive = string.Equals(_activeSelectionKey, $"mix:{vm.Mix.Id}", StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildFolderItems()
    {
        _folderVms = _rawFolders.Select(f => new SidebarFolderItemVm
        {
            Folder = f,
            IsActive = string.Equals(_activeSelectionKey, $"folder:{f.Id}", StringComparison.OrdinalIgnoreCase)
        }).ToList();
        FoldersItemsControl.ItemsSource = _folderVms;
    }

    private void RebuildPlaylistItems()
    {
        _playlistVms = _rawPlaylists.Select(p => new SidebarPlaylistItemVm
        {
            Playlist = p,
            IsActive = string.Equals(_activeSelectionKey, $"playlist:{p.Name}", StringComparison.OrdinalIgnoreCase)
        }).ToList();
        PlaylistsItemsControl.ItemsSource = _playlistVms;
    }

    private void RebuildMixItems()
    {
        _mixVms = _rawMixes.Select(m => new SidebarMixItemVm
        {
            Mix = m,
            IsActive = string.Equals(_activeSelectionKey, $"mix:{m.Id}", StringComparison.OrdinalIgnoreCase)
        }).ToList();
        MixesItemsControl.ItemsSource = _mixVms;
    }

    private void ScheduleIndicatorSync(bool animate)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => UpdateSlidingIndicator(animate)));
    }

    private (Button? Button, Color Accent, double PillHeight) ResolveActiveScrollTarget()
    {
        if (string.IsNullOrEmpty(_activeSelectionKey) ||
            string.Equals(_activeSelectionKey, "settings", StringComparison.OrdinalIgnoreCase))
        {
            return (null, DefaultAccentColor, 16);
        }

        if (string.Equals(_activeSelectionKey, "mixes", StringComparison.OrdinalIgnoreCase))
            return (BtnMixesHeader, DefaultAccentColor, 18);
        if (string.Equals(_activeSelectionKey, "albums", StringComparison.OrdinalIgnoreCase))
            return (BtnAlbums, DefaultAccentColor, 18);
        if (string.Equals(_activeSelectionKey, "artists", StringComparison.OrdinalIgnoreCase))
            return (BtnArtists, DefaultAccentColor, 18);
        if (string.Equals(_activeSelectionKey, "stats", StringComparison.OrdinalIgnoreCase))
            return (BtnStats, DefaultAccentColor, 18);

        if (_activeSelectionKey.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
        {
            var vm = _folderVms.FirstOrDefault(x => x.IsActive);
            var btn = FindButtonInItemsControl(FoldersItemsControl, vm);
            return (btn, DefaultAccentColor, 16);
        }

        if (_activeSelectionKey.StartsWith("playlist:", StringComparison.OrdinalIgnoreCase))
        {
            var vm = _playlistVms.FirstOrDefault(x => x.IsActive);
            var btn = FindButtonInItemsControl(PlaylistsItemsControl, vm);
            return (btn, DefaultAccentColor, 16);
        }

        if (_activeSelectionKey.StartsWith("mix:", StringComparison.OrdinalIgnoreCase))
        {
            var vm = _mixVms.FirstOrDefault(x => x.IsActive);
            var btn = FindButtonInItemsControl(MixesItemsControl, vm);
            return (btn, vm?.AccentColor ?? DefaultAccentColor, 16);
        }

        return (null, DefaultAccentColor, 16);
    }

    private static Button? FindButtonInItemsControl(ItemsControl itemsControl, object? item)
    {
        if (item == null) return null;
        if (itemsControl.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject container)
            return null;

        if (container is Button b) return b;
        int count = VisualTreeHelper.GetChildrenCount(container);
        for (int i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(container, i) is Button childBtn)
                return childBtn;
        }
        return null;
    }

    private void UpdateSlidingIndicator(bool animate)
    {
        var (targetBtn, accentColor, pillHeight) = ResolveActiveScrollTarget();

        if (targetBtn == null || !targetBtn.IsVisible || !NavScrollContentGrid.IsAncestorOf(targetBtn))
        {
            _hasIndicatorPosition = false;
            if (animate)
                ActiveIndicatorPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = IndicatorEase });
            else
            {
                ActiveIndicatorPill.BeginAnimation(OpacityProperty, null);
                ActiveIndicatorPill.Opacity = 0.0;
            }
            return;
        }

        Point topLeft;
        try
        {
            topLeft = targetBtn.TransformToAncestor(NavScrollContentGrid).Transform(new Point(0, 0));
        }
        catch
        {
            return;
        }

        double targetX = topLeft.X + targetBtn.Padding.Left;
        double targetY = topLeft.Y + Math.Max(0.0, (targetBtn.ActualHeight - pillHeight) / 2.0);
        bool shouldAnimate = animate && _hasIndicatorPosition;
        _hasIndicatorPosition = true;

        if (shouldAnimate)
        {
            var dur = TimeSpan.FromMilliseconds(200);
            ActiveIndicatorTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, dur) { EasingFunction = IndicatorEase });
            ActiveIndicatorTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(targetY, dur) { EasingFunction = IndicatorEase });
            ActiveIndicatorPill.BeginAnimation(HeightProperty, new DoubleAnimation(pillHeight, dur) { EasingFunction = IndicatorEase });
            ActiveIndicatorPill.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = IndicatorEase });
            ActiveIndicatorBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(accentColor, dur) { EasingFunction = IndicatorEase });
        }
        else
        {
            ActiveIndicatorTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            ActiveIndicatorTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            ActiveIndicatorPill.BeginAnimation(HeightProperty, null);
            ActiveIndicatorPill.BeginAnimation(OpacityProperty, null);
            ActiveIndicatorBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);

            ActiveIndicatorTranslate.X = targetX;
            ActiveIndicatorTranslate.Y = targetY;
            ActiveIndicatorPill.Height = pillHeight;
            ActiveIndicatorPill.Opacity = 1.0;
            ActiveIndicatorBrush.Color = accentColor;
        }
    }

    public void SetCollapsed(bool collapsed, bool animate = true)
    {
        _isCollapsed = collapsed;
        double target = collapsed ? CollapsedWidth : ExpandedWidth;

        var labelVis = collapsed ? Visibility.Collapsed : Visibility.Visible;
        TxtAppBrand.Visibility = labelVis;
        LblFolders.Visibility = labelVis;
        ChevronFolders.Visibility = labelVis;
        LblAddFolder.Visibility = labelVis;
        LblSetRootFolder.Visibility = labelVis;
        LblPlaylists.Visibility = labelVis;
        ChevronPlaylists.Visibility = labelVis;
        LblNewPlaylist.Visibility = labelVis;
        LblMixes.Visibility = labelVis;
        BtnMixesChevron.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        LblAlbums.Visibility = labelVis;
        LblArtists.Visibility = labelVis;
        LblStats.Visibility = labelVis;
        LblSettings.Visibility = labelVis;

        if (collapsed)
        {
            PanelFoldersList.Visibility = Visibility.Collapsed;
            PanelPlaylistsList.Visibility = Visibility.Collapsed;
            PanelMixesList.Visibility = Visibility.Collapsed;
        }
        else
        {
            PanelFoldersList.Visibility = _foldersExpanded ? Visibility.Visible : Visibility.Collapsed;
            PanelPlaylistsList.Visibility = _playlistsExpanded ? Visibility.Visible : Visibility.Collapsed;
            PanelMixesList.Visibility = _mixesExpanded ? Visibility.Visible : Visibility.Collapsed;
        }

        ApplyLocalization();

        if (animate)
        {
            var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(90))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(WidthProperty, anim);
        }
        else
        {
            BeginAnimation(WidthProperty, null);
            Width = target;
        }
        ScheduleIndicatorSync(animate: false);
    }

    public void ToggleCollapsed() => SetCollapsed(!_isCollapsed, animate: true);

    private void BtnToggle_Click(object sender, RoutedEventArgs e) => ToggleCollapsed();

    private void BtnFoldersHeader_Click(object sender, RoutedEventArgs e)
    {
        if (_isCollapsed)
        {
            SetCollapsed(false, true);
            _foldersExpanded = true;
            PanelFoldersList.Visibility = Visibility.Visible;
            ScheduleIndicatorSync(animate: false);
            return;
        }
        _foldersExpanded = !_foldersExpanded;
        PanelFoldersList.Visibility = _foldersExpanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronFolders.Text = _foldersExpanded ? "\uE70D" : "\uE76C";
        ScheduleIndicatorSync(animate: false);
    }

    private void BtnPlaylistsHeader_Click(object sender, RoutedEventArgs e)
    {
        if (_isCollapsed)
        {
            SetCollapsed(false, true);
            _playlistsExpanded = true;
            PanelPlaylistsList.Visibility = Visibility.Visible;
            ScheduleIndicatorSync(animate: false);
            return;
        }
        _playlistsExpanded = !_playlistsExpanded;
        PanelPlaylistsList.Visibility = _playlistsExpanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronPlaylists.Text = _playlistsExpanded ? "\uE70D" : "\uE76C";
        ScheduleIndicatorSync(animate: false);
    }

    private void FolderItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarFolderItemVm vm })
        {
            SetActiveKey($"folder:{vm.Folder.Id}");
            FolderSelected?.Invoke(vm.Folder);
        }
    }

    private void FolderCtxPlayAll_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarFolderItemVm vm }) FolderPlayAllRequested?.Invoke(vm.Folder);
    }

    private void FolderCtxMix_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarFolderItemVm vm }) FolderMixRequested?.Invoke(vm.Folder);
    }

    private void FolderCtxSaveAsPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarFolderItemVm vm }) FolderSaveAsPlaylistRequested?.Invoke(vm.Folder);
    }

    private void FolderCtxRescan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarFolderItemVm vm }) FolderRescanRequested?.Invoke(vm.Folder);
    }

    private void FolderCtxRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarFolderItemVm vm }) FolderRemoveRequested?.Invoke(vm.Folder);
    }

    private void BtnAddFolder_Click(object sender, RoutedEventArgs e) => AddFolderRequested?.Invoke();
    private void BtnSetRootFolder_Click(object sender, RoutedEventArgs e) => SetRootFolderRequested?.Invoke();

    private void PlaylistItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm })
        {
            SetActiveKey($"playlist:{vm.Playlist.Name}");
            PlaylistSelected?.Invoke(vm.Playlist);
        }
    }

    private void PlaylistCtxPlay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm }) PlaylistPlayRequested?.Invoke(vm.Playlist);
    }

    private void PlaylistCtxMix_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm }) PlaylistMixRequested?.Invoke(vm.Playlist);
    }

    private void PlaylistCtxRename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm }) PlaylistRenameRequested?.Invoke(vm.Playlist);
    }

    private void PlaylistCtxDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm }) PlaylistDuplicateRequested?.Invoke(vm.Playlist);
    }

    private void PlaylistCtxExport_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm }) PlaylistExportRequested?.Invoke(vm.Playlist);
    }

    private void PlaylistCtxDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm }) PlaylistDeleteRequested?.Invoke(vm.Playlist);
    }

    private void PlaylistItem_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(TrackDragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void PlaylistItem_Drop(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarPlaylistItemVm vm } &&
            e.Data.GetDataPresent(TrackDragFormat) &&
            e.Data.GetData(TrackDragFormat) is IReadOnlyList<TrackRef> tracks &&
            tracks.Count > 0)
        {
            TracksDroppedOnPlaylist?.Invoke(vm.Playlist, tracks);
            e.Handled = true;
        }
    }

    private void BtnNewPlaylist_Click(object sender, RoutedEventArgs e) => NewPlaylistRequested?.Invoke();

    private void BtnMixesHeader_Click(object sender, RoutedEventArgs e)
    {
        SetActiveKey("mixes");
        MixesOverviewSelected?.Invoke();
    }

    private void BtnMixesChevron_Click(object sender, RoutedEventArgs e)
    {
        if (_isCollapsed)
        {
            SetCollapsed(false, true);
            _mixesExpanded = true;
            PanelMixesList.Visibility = Visibility.Visible;
            ChevronMixes.Text = "\uE70D";
            return;
        }
        _mixesExpanded = !_mixesExpanded;
        PanelMixesList.Visibility = _mixesExpanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronMixes.Text = _mixesExpanded ? "\uE70D" : "\uE76C";
        ScheduleIndicatorSync(animate: false);
    }

    private void MixItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarMixItemVm vm })
        {
            SetActiveKey($"mix:{vm.Mix.Id}");
            MixSelected?.Invoke(vm.Mix);
        }
    }

    private void MixCtxPlay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarMixItemVm vm }) MixPlayRequested?.Invoke(vm.Mix);
    }

    private void MixCtxMixShuffle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarMixItemVm vm }) MixMixShuffleRequested?.Invoke(vm.Mix);
    }

    private void MixCtxSavePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SidebarMixItemVm vm }) MixSaveAsPlaylistRequested?.Invoke(vm.Mix);
    }

    private void MixCtxRefresh_Click(object sender, RoutedEventArgs e) => MixesRefreshRequested?.Invoke();

    private void BtnAlbums_Click(object sender, RoutedEventArgs e)
    {
        SetActiveKey("albums");
        AlbumsSelected?.Invoke();
    }

    private void BtnArtists_Click(object sender, RoutedEventArgs e)
    {
        SetActiveKey("artists");
        ArtistsSelected?.Invoke();
    }

    private void BtnStats_Click(object sender, RoutedEventArgs e)
    {
        SetActiveKey("stats");
        StatsSelected?.Invoke();
    }

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        SetActiveKey("settings");
        SettingsSelected?.Invoke();
    }
}
