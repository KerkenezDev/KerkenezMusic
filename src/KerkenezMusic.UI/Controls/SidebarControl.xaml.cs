using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Controls;

public sealed class SidebarFolderItemVm
{
    public required WatchedFolder Folder { get; init; }
    public string Name => Folder.Name;
    public string Path => Folder.Path;
    public int TrackCount => Folder.TrackCount;
    public bool IsActive { get; init; }
    public Brush RowBg => IsActive ? new SolidColorBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF)) : Brushes.Transparent;
    public Brush IndicatorBrush => IsActive ? new SolidColorBrush(Color.FromRgb(0x6C, 0x7C, 0xFF)) : Brushes.Transparent;
}

public sealed class SidebarPlaylistItemVm
{
    public required PlaylistSummary Playlist { get; init; }
    public string Name => Playlist.Name;
    public int TrackCount => Playlist.TrackCount;
    public bool IsActive { get; init; }
    public Brush RowBg => IsActive ? new SolidColorBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF)) : Brushes.Transparent;
    public Brush IndicatorBrush => IsActive ? new SolidColorBrush(Color.FromRgb(0x6C, 0x7C, 0xFF)) : Brushes.Transparent;
}

public sealed class SidebarMixItemVm
{
    public required GeneratedMix Mix { get; init; }
    public string Title => Mix.Title;
    public string Subtitle => Mix.Subtitle;
    public int TrackCount => Mix.TrackCount;
    public bool IsActive { get; init; }
    public string IconGlyph => Mix.Kind switch
    {
        MixKind.Daylist => "\uE823",
        MixKind.Rediscover => "\uE81C",
        _ => "\uE8B1"
    };
    public Brush AccentBrush
    {
        get
        {
            try
            {
                if (ColorConverter.ConvertFromString(Mix.AccentHex) is Color c)
                    return new SolidColorBrush(c);
            }
            catch { }
            return new SolidColorBrush(Color.FromRgb(0x6C, 0x7C, 0xFF));
        }
    }
    public Brush RowBg => IsActive ? new SolidColorBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF)) : Brushes.Transparent;
    public Brush IndicatorBrush => IsActive ? AccentBrush : Brushes.Transparent;
}

public partial class SidebarControl : UserControl
{
    public const double ExpandedWidth = 188;
    public const double CollapsedWidth = 58;
    public const string TrackDragFormat = "KerkenezMusic.Tracks";

    private static readonly Brush ActiveItemBg = new SolidColorBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF));
    private static readonly Brush ActiveBarBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0x7C, 0xFF));

    private bool _isCollapsed;
    private bool _foldersExpanded = true;
    private bool _playlistsExpanded = true;
    private bool _mixesExpanded = true;

    private string _activeSelectionKey = "";
    private IReadOnlyList<WatchedFolder> _rawFolders = Array.Empty<WatchedFolder>();
    private IReadOnlyList<PlaylistSummary> _rawPlaylists = Array.Empty<PlaylistSummary>();
    private IReadOnlyList<GeneratedMix> _rawMixes = Array.Empty<GeneratedMix>();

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
        LblSettings.Text = Lang.T(StringKeys.NavSettings);

        BtnFoldersHeader.ToolTip = _isCollapsed ? LblFolders.Text : null;
        BtnPlaylistsHeader.ToolTip = _isCollapsed ? LblPlaylists.Text : null;
        BtnMixesHeader.ToolTip = _isCollapsed ? LblMixes.Text : null;
        BtnAlbums.ToolTip = _isCollapsed ? LblAlbums.Text : null;
        BtnArtists.ToolTip = _isCollapsed ? LblArtists.Text : null;
        BtnSettings.ToolTip = _isCollapsed ? LblSettings.Text : null;
        BtnAddFolder.ToolTip = _isCollapsed ? LblAddFolder.Text : null;
        BtnSetRootFolder.ToolTip = _isCollapsed ? LblSetRootFolder.Text : null;
        BtnNewPlaylist.ToolTip = _isCollapsed ? LblNewPlaylist.Text : null;
    }

    public void SetActiveKey(string key)
    {
        _activeSelectionKey = key;
        RefreshFolderItems();
        RefreshPlaylistItems();
        RefreshMixItems();

        bool mixesActive = string.Equals(key, "mixes", StringComparison.OrdinalIgnoreCase);
        bool albumsActive = string.Equals(key, "albums", StringComparison.OrdinalIgnoreCase);
        bool artistsActive = string.Equals(key, "artists", StringComparison.OrdinalIgnoreCase);
        bool setActive = string.Equals(key, "settings", StringComparison.OrdinalIgnoreCase);

        BtnMixesHeader.Background = mixesActive ? ActiveItemBg : Brushes.Transparent;
        IndMixes.Background = mixesActive ? ActiveBarBrush : Brushes.Transparent;
        BtnAlbums.Background = albumsActive ? ActiveItemBg : Brushes.Transparent;
        IndAlbums.Background = albumsActive ? ActiveBarBrush : Brushes.Transparent;
        BtnArtists.Background = artistsActive ? ActiveItemBg : Brushes.Transparent;
        IndArtists.Background = artistsActive ? ActiveBarBrush : Brushes.Transparent;
        BtnSettings.Background = setActive ? ActiveItemBg : Brushes.Transparent;
        IndSettings.Background = setActive ? ActiveBarBrush : Brushes.Transparent;
    }

    public void SetFolders(IReadOnlyList<WatchedFolder> folders)
    {
        _rawFolders = folders;
        RefreshFolderItems();
    }

    public void SetPlaylists(IReadOnlyList<PlaylistSummary> playlists)
    {
        _rawPlaylists = playlists;
        RefreshPlaylistItems();
    }

    public void SetMixes(IReadOnlyList<GeneratedMix> mixes)
    {
        _rawMixes = mixes ?? Array.Empty<GeneratedMix>();
        RefreshMixItems();
    }

    public void SetHasDefaultRootFolder(bool hasRootFolder)
    {
        BtnSetRootFolder.Visibility = hasRootFolder ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshFolderItems()
    {
        FoldersItemsControl.ItemsSource = _rawFolders.Select(f => new SidebarFolderItemVm
        {
            Folder = f,
            IsActive = string.Equals(_activeSelectionKey, $"folder:{f.Id}", StringComparison.OrdinalIgnoreCase)
        }).ToList();
    }

    private void RefreshPlaylistItems()
    {
        PlaylistsItemsControl.ItemsSource = _rawPlaylists.Select(p => new SidebarPlaylistItemVm
        {
            Playlist = p,
            IsActive = string.Equals(_activeSelectionKey, $"playlist:{p.Name}", StringComparison.OrdinalIgnoreCase)
        }).ToList();
    }

    private void RefreshMixItems()
    {
        MixesItemsControl.ItemsSource = _rawMixes.Select(m => new SidebarMixItemVm
        {
            Mix = m,
            IsActive = string.Equals(_activeSelectionKey, $"mix:{m.Id}", StringComparison.OrdinalIgnoreCase)
        }).ToList();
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
            return;
        }
        _foldersExpanded = !_foldersExpanded;
        PanelFoldersList.Visibility = _foldersExpanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronFolders.Text = _foldersExpanded ? "\uE70D" : "\uE76C";
    }

    private void BtnPlaylistsHeader_Click(object sender, RoutedEventArgs e)
    {
        if (_isCollapsed)
        {
            SetCollapsed(false, true);
            _playlistsExpanded = true;
            PanelPlaylistsList.Visibility = Visibility.Visible;
            return;
        }
        _playlistsExpanded = !_playlistsExpanded;
        PanelPlaylistsList.Visibility = _playlistsExpanded ? Visibility.Visible : Visibility.Collapsed;
        ChevronPlaylists.Text = _playlistsExpanded ? "\uE70D" : "\uE76C";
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

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        SetActiveKey("settings");
        SettingsSelected?.Invoke();
    }
}
