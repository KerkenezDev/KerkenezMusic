using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Controls;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Views;

public sealed class TrackRowViewModel : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private bool _isFavorite;

    public int Index { get; init; }
    public int PlaylistPosition { get; init; }
    public required TrackRef Track { get; init; }
    public string DisplayTitle => Track.DisplayTitle;
    public string DisplayArtist => Track.DisplayArtist;
    public string Album => Track.Album;
    public string FormatBadge => string.IsNullOrWhiteSpace(Track.Codec) ? "" : Track.Codec.ToUpperInvariant();
    public Visibility FormatVisibility => string.IsNullOrWhiteSpace(Track.Codec) ? Visibility.Collapsed : Visibility.Visible;
    public string DurationText => BottomPlayerBar.FormatMs(Track.DurationMs);
    public double RowOpacity => Track.IsAvailable ? 1.0 : 0.48;
    public string UnavailableLabel => Lang.T(StringKeys.TrackUnavailable);
    public Visibility UnavailableVisibility => Track.IsAvailable ? Visibility.Collapsed : Visibility.Visible;
    public string FavoriteTooltip => _isFavorite ? Lang.T(StringKeys.FavoriteRemoveTooltip) : Lang.T(StringKeys.FavoriteAddTooltip);

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteTooltip)));
            }
        }
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (_thumbnail != value)
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class TrackListView : UserControl
{
    private static readonly CubicEase OverlayEase = CreateEase();

    private static CubicEase CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private readonly ObservableCollection<TrackRowViewModel> _rows = new();
    private readonly DispatcherTimer _deferredUnselectTimer;
    private ThumbnailLruCache? _thumbCache;
    private CancellationTokenSource? _thumbLoadCts;
    private Point _dragStartPoint;
    private bool _isCustomPlaylist;
    private bool _allowSaveFolderAsPlaylist = true;
    private bool _selectionBarOpen;
    private int _selectionAnimVersion;
    private TrackRowViewModel? _lastSingleSelectedVm;
    private TrackRowViewModel? _pendingToggleUnselectVm;
    private long _lastSelectionChangedTickMs;
    private IReadOnlyList<PlaylistSummary> _availablePlaylists = Array.Empty<PlaylistSummary>();
    private HashSet<string> _favoriteUris = new(StringComparer.OrdinalIgnoreCase);

    public FontFamily IconFont { get; } = IconFontHelper.GetIconFontFamily();

    public event Action<int, IReadOnlyList<TrackRef>>? PlayRequestedAt;
    public event Action<IReadOnlyList<TrackRef>>? PlayNextRequested;
    public event Action<IReadOnlyList<TrackRef>>? AppendRequested;
    public event Action<IReadOnlyList<TrackRef>>? MixAndShuffleRequested;
    public event Action<IReadOnlyList<TrackRef>>? StartRadioRequested;
    public event Action<TrackRef>? ToggleFavoriteRequested;
    public event Action<string, IReadOnlyList<TrackRef>>? AddToExistingPlaylistRequested;
    public event Action<IReadOnlyList<TrackRef>>? AddToNewPlaylistRequested;
    public event Action? SaveFolderAsPlaylistRequested;
    public event Action<IReadOnlyList<int>>? RemoveFromPlaylistRequested;
    public event Action<IReadOnlyList<int>, int>? ReorderPlaylistRequested;
    public event Action? DeduplicatePlaylistRequested;
    public event Action<int>? RelinkTrackRequested;
    public event Action? PruneUnavailableRequested;
    public event Action? ImportM3uRequested;
    public event Action? ExportM3uRequested;
    public event Action<int>? SelectionCountChanged;

    public TrackListView()
    {
        InitializeComponent();
        TxtEmptyIcon.FontFamily = IconFont;
        IconClearSelection.FontFamily = IconFont;
        TracksList.ItemsSource = _rows;
        _deferredUnselectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _deferredUnselectTimer.Tick += (_, _) =>
        {
            _deferredUnselectTimer.Stop();
            if (_pendingToggleUnselectVm != null &&
                TracksList.SelectedItems.Count == 1 &&
                ReferenceEquals(TracksList.SelectedItem, _pendingToggleUnselectVm))
            {
                TracksList.SelectedItems.Clear();
            }
            _pendingToggleUnselectVm = null;
        };
        Unloaded += (_, _) => _deferredUnselectTimer.Stop();
        ApplyLocalization();
    }

    public void SetThumbnailCache(ThumbnailLruCache cache) => _thumbCache = cache;

    public void SetAvailablePlaylists(IReadOnlyList<PlaylistSummary> playlists)
        => _availablePlaylists = playlists;

    public void SetFavoriteUris(IReadOnlySet<string> favoriteUris)
    {
        _favoriteUris = new HashSet<string>(favoriteUris, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
        {
            row.IsFavorite = _favoriteUris.Contains(row.Track.TrackUri);
        }
    }

    public void ApplyLocalization()
    {
        HdrTitle.Text = Lang.T(StringKeys.ColTitle);
        HdrArtist.Text = Lang.T(StringKeys.ColArtist);
        HdrAlbum.Text = Lang.T(StringKeys.ColAlbum);
        HdrFormat.Text = Lang.T(StringKeys.ColFormat);
        HdrDuration.Text = Lang.T(StringKeys.ColDuration);
        BtnClearSelection.ToolTip = Lang.T(StringKeys.SelectionClearTooltip);
        BtnSelPlayNext.Content = Lang.T(StringKeys.CtxPlayNext);
        BtnSelAppend.Content = Lang.T(StringKeys.CtxAppendToQueue);
        BtnSelAddToPlaylist.Content = Lang.T(StringKeys.CtxAddToPlaylist);
        BtnSelRemove.Content = Lang.T(StringKeys.CtxRemoveFromPlaylist);
        if (TracksList.SelectedItems.Count > 0)
            TxtSelectionCount.Text = Lang.Format(StringKeys.TopSelectedCount, TracksList.SelectedItems.Count);
    }

    public void SetTracks(IReadOnlyList<TrackRef> tracks, bool isCustomPlaylist, IReadOnlyList<int>? playlistPositions = null, bool allowSaveFolderAsPlaylist = true)
    {
        _isCustomPlaylist = isCustomPlaylist;
        _allowSaveFolderAsPlaylist = allowSaveFolderAsPlaylist;
        _thumbLoadCts?.Cancel();
        _thumbLoadCts = new CancellationTokenSource();

        _rows.Clear();
        for (int i = 0; i < tracks.Count; i++)
        {
            var tr = tracks[i];
            int pos = playlistPositions != null && i < playlistPositions.Count ? playlistPositions[i] : i;
            var vm = new TrackRowViewModel
            {
                Index = i,
                PlaylistPosition = pos,
                Track = tr,
                IsFavorite = _favoriteUris.Contains(tr.TrackUri),
                Thumbnail = _thumbCache?.TryGetCached(tr.TrackUri)
            };
            _rows.Add(vm);
        }

        EmptyStatePanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectionCountChanged?.Invoke(0);
        _ = LoadThumbnailsGraduallyAsync(_thumbLoadCts.Token);
    }

    public IReadOnlyList<TrackRef> GetAllTracks() => _rows.Select(r => r.Track).ToList();

    public IReadOnlyList<TrackRef> GetSelectedTracks()
        => TracksList.SelectedItems.Cast<TrackRowViewModel>().OrderBy(r => r.Index).Select(r => r.Track).ToList();

    public IReadOnlyList<int> GetSelectedPlaylistPositions()
        => TracksList.SelectedItems.Cast<TrackRowViewModel>().OrderBy(r => r.PlaylistPosition).Select(r => r.PlaylistPosition).ToList();

    private async Task LoadThumbnailsGraduallyAsync(CancellationToken ct)
    {
        if (_thumbCache == null) return;
        foreach (var row in _rows.ToArray())
        {
            if (ct.IsCancellationRequested) break;
            if (row.Thumbnail != null) continue;
            try
            {
                var img = await _thumbCache.GetOrLoadAsync(row.Track.TrackUri, ct);
                if (!ct.IsCancellationRequested && img != null)
                    row.Thumbnail = img;
            }
            catch { }
        }
    }

    private void RowFavorite_Clicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TrackRowViewModel vm })
        {
            ToggleFavoriteRequested?.Invoke(vm.Track);
        }
    }

    private void TracksList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int count = TracksList.SelectedItems.Count;
        _lastSelectionChangedTickMs = Environment.TickCount64;
        _lastSingleSelectedVm = count == 1 ? TracksList.SelectedItem as TrackRowViewModel : null;
        UpdateSelectionOverlay(count);
        SelectionCountChanged?.Invoke(count);
    }

    private void UpdateSelectionOverlay(int selectedCount)
    {
        bool show = selectedCount > 0;
        if (show)
        {
            TxtSelectionCount.Text = Lang.Format(StringKeys.TopSelectedCount, selectedCount);
            BtnSelRemove.Visibility = _isCustomPlaylist ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_selectionBarOpen == show) return;
        _selectionBarOpen = show;
        int ver = ++_selectionAnimVersion;

        if (show)
        {
            SelectionBarOverlay.Visibility = Visibility.Visible;
            ColumnHeaderBorder.IsHitTestVisible = false;
            var dur = TimeSpan.FromMilliseconds(180);
            SelectionBarTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, dur) { EasingFunction = OverlayEase });
            SelectionBarOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, dur) { EasingFunction = OverlayEase });
            ColumnHeaderBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, dur) { EasingFunction = OverlayEase });
        }
        else
        {
            var dur = TimeSpan.FromMilliseconds(150);
            var slideOut = new DoubleAnimation(-36.0, dur) { EasingFunction = OverlayEase };
            slideOut.Completed += (_, _) =>
            {
                if (ver == _selectionAnimVersion && !_selectionBarOpen)
                {
                    SelectionBarOverlay.Visibility = Visibility.Collapsed;
                    ColumnHeaderBorder.IsHitTestVisible = true;
                }
            };
            SelectionBarTranslate.BeginAnimation(TranslateTransform.YProperty, slideOut);
            SelectionBarOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, dur) { EasingFunction = OverlayEase });
            ColumnHeaderBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = OverlayEase });
        }
    }

    private void BtnClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _deferredUnselectTimer.Stop();
        _pendingToggleUnselectVm = null;
        TracksList.SelectedItems.Clear();
    }

    private void BtnSelPlayNext_Click(object sender, RoutedEventArgs e)
    {
        var sel = GetSelectedTracks();
        if (sel.Count > 0) PlayNextRequested?.Invoke(sel);
    }

    private void BtnSelAppend_Click(object sender, RoutedEventArgs e)
    {
        var sel = GetSelectedTracks();
        if (sel.Count > 0) AppendRequested?.Invoke(sel);
    }

    private void BtnSelAddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var sel = GetSelectedTracks();
        if (sel.Count == 0) return;

        if (_availablePlaylists.Count == 0)
        {
            AddToNewPlaylistRequested?.Invoke(sel);
            return;
        }

        var menu = new ContextMenu();
        foreach (var pl in _availablePlaylists)
        {
            string name = pl.Name;
            menu.Items.Add(MakeItem(name, () => AddToExistingPlaylistRequested?.Invoke(name, sel)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("+ " + Lang.T(StringKeys.NavNewPlaylist), () => AddToNewPlaylistRequested?.Invoke(sel)));
        menu.PlacementTarget = BtnSelAddToPlaylist;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void BtnSelRemove_Click(object sender, RoutedEventArgs e)
    {
        if (!_isCustomPlaylist) return;
        var pos = GetSelectedPlaylistPositions();
        if (pos.Count > 0) RemoveFromPlaylistRequested?.Invoke(pos);
    }

    private void TracksList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;

        _deferredUnselectTimer.Stop();
        _pendingToggleUnselectVm = null;

        var container = FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject);
        var vm = container?.DataContext as TrackRowViewModel ?? TracksList.SelectedItem as TrackRowViewModel;
        if (vm != null)
        {
            container ??= TracksList.ItemContainerGenerator.ContainerFromItem(vm) as ListBoxItem;
            if (container != null)
                RowPulseHelper.TriggerPlaybackConfirmPulse(container, e.GetPosition(container));
            PlayRequestedAt?.Invoke(vm.Index, GetAllTracks());
        }
    }

    private void TracksList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && TracksList.SelectedItems.Count > 0)
        {
            _deferredUnselectTimer.Stop();
            _pendingToggleUnselectVm = null;
            TracksList.SelectedItems.Clear();
            e.Handled = true;
        }
    }

    private void TracksList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _deferredUnselectTimer.Stop();
        _pendingToggleUnselectVm = null;

        var src = e.OriginalSource as DependencyObject;
        if (src == null || FindVisualParent<ScrollBar>(src) != null || IsInsideButton(src))
            return;

        var container = FindVisualParent<ListBoxItem>(src);
        if (container == null)
        {
            // Clicking empty space below rows clears selection cleanly
            if (TracksList.SelectedItems.Count > 0)
                TracksList.SelectedItems.Clear();
            return;
        }

        if (e.ClickCount == 1 &&
            container.DataContext is TrackRowViewModel vm &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0 &&
            TracksList.SelectedItems.Count == 1 &&
            ReferenceEquals(_lastSingleSelectedVm, vm) &&
            (Environment.TickCount64 - _lastSelectionChangedTickMs) >= 350)
        {
            // Defer unselect until mouse-up + short double-click guard window so double-click playback & drag keep working
            _pendingToggleUnselectVm = vm;
        }
    }

    private void TracksList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        Vector diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _deferredUnselectTimer.Stop();
        _pendingToggleUnselectVm = null;

        var selected = GetSelectedTracks();
        if (selected.Count == 0) return;

        var data = new DataObject();
        data.SetData(SidebarControl.TrackDragFormat, selected);
        if (_isCustomPlaylist)
        {
            data.SetData("KerkenezMusic.PlaylistPositions", GetSelectedPlaylistPositions().ToArray());
        }

        DragDrop.DoDragDrop(TracksList, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    private void TracksList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pendingToggleUnselectVm != null &&
            TracksList.SelectedItems.Count == 1 &&
            ReferenceEquals(TracksList.SelectedItem, _pendingToggleUnselectVm))
        {
            _deferredUnselectTimer.Stop();
            _deferredUnselectTimer.Start();
        }
    }

    private static bool IsInsideButton(DependencyObject? dep)
        => FindVisualParent<ButtonBase>(dep) != null;

    private static T? FindVisualParent<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void TracksList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _isCustomPlaylist && e.Data.GetDataPresent("KerkenezMusic.PlaylistPositions")
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void TracksList_Drop(object sender, DragEventArgs e)
    {
        if (!_isCustomPlaylist || !e.Data.GetDataPresent("KerkenezMusic.PlaylistPositions")) return;
        if (e.Data.GetData("KerkenezMusic.PlaylistPositions") is not int[] positions) return;

        int targetPos = _rows.Count;
        var pos = e.GetPosition(TracksList);
        if (TracksList.InputHitTest(pos) is DependencyObject dep)
        {
            var container = ItemsControl.ContainerFromElement(TracksList, dep) as ListBoxItem;
            if (container?.DataContext is TrackRowViewModel targetVm)
                targetPos = targetVm.PlaylistPosition;
        }

        ReorderPlaylistRequested?.Invoke(positions, targetPos);
        e.Handled = true;
    }

    private void TracksList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        TrackContextMenu.Items.Clear();
        var selected = GetSelectedTracks();
        if (selected.Count == 0 && _rows.Count == 0)
        {
            e.Handled = true;
            return;
        }

        if (selected.Count > 0)
        {
            var firstIdx = TracksList.SelectedItems.Cast<TrackRowViewModel>().Min(r => r.Index);
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxPlayNow), () => PlayRequestedAt?.Invoke(firstIdx, GetAllTracks())));
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxPlayNext), () => PlayNextRequested?.Invoke(selected)));
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxAppendToQueue), () => AppendRequested?.Invoke(selected)));
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxMixAndShuffle), () => MixAndShuffleRequested?.Invoke(selected)));
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxStartRadio), () => StartRadioRequested?.Invoke(selected)));
            TrackContextMenu.Items.Add(new Separator());

            bool allFavorited = selected.All(t => _favoriteUris.Contains(t.TrackUri));
            string favHeader = allFavorited
                ? Lang.T(StringKeys.CtxRemoveFromFavorites)
                : Lang.T(StringKeys.CtxAddToFavorites);
            TrackContextMenu.Items.Add(MakeItem(favHeader, () =>
            {
                foreach (var t in selected)
                {
                    bool isFav = _favoriteUris.Contains(t.TrackUri);
                    if (allFavorited || !isFav)
                        ToggleFavoriteRequested?.Invoke(t);
                }
            }));

            var addMenu = new MenuItem { Header = Lang.T(StringKeys.CtxAddToPlaylist) };
            foreach (var pl in _availablePlaylists)
            {
                string name = pl.Name;
                addMenu.Items.Add(MakeItem(name, () => AddToExistingPlaylistRequested?.Invoke(name, selected)));
            }
            if (_availablePlaylists.Count > 0) addMenu.Items.Add(new Separator());
            addMenu.Items.Add(MakeItem("+ " + Lang.T(StringKeys.NavNewPlaylist), () => AddToNewPlaylistRequested?.Invoke(selected)));
            TrackContextMenu.Items.Add(addMenu);
        }

        if (!_isCustomPlaylist)
        {
            if (_allowSaveFolderAsPlaylist)
            {
                TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxSaveFolderAsPlaylist), () => SaveFolderAsPlaylistRequested?.Invoke()));
            }
        }
        else
        {
            TrackContextMenu.Items.Add(new Separator());
            if (selected.Count == 1)
            {
                var vm = (TrackRowViewModel)TracksList.SelectedItem;
                if (!vm.Track.IsAvailable)
                {
                    TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxRelinkFile), () => RelinkTrackRequested?.Invoke(vm.PlaylistPosition)));
                }
            }
            if (selected.Count > 0)
            {
                var positions = GetSelectedPlaylistPositions();
                TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxRemoveFromPlaylist), () => RemoveFromPlaylistRequested?.Invoke(positions)));
            }
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxDeduplicate), () => DeduplicatePlaylistRequested?.Invoke()));
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxPruneUnavailable), () => PruneUnavailableRequested?.Invoke()));
            TrackContextMenu.Items.Add(new Separator());
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxImportM3u), () => ImportM3uRequested?.Invoke()));
            TrackContextMenu.Items.Add(MakeItem(Lang.T(StringKeys.CtxExportM3u), () => ExportM3uRequested?.Invoke()));
        }
    }

    private static MenuItem MakeItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }
}
