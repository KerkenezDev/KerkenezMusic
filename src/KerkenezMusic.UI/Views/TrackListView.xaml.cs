using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Controls;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Views;

public sealed class TrackRowViewModel : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;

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
    private readonly ObservableCollection<TrackRowViewModel> _rows = new();
    private ThumbnailLruCache? _thumbCache;
    private CancellationTokenSource? _thumbLoadCts;
    private Point _dragStartPoint;
    private bool _isCustomPlaylist;
    private bool _allowSaveFolderAsPlaylist = true;
    private IReadOnlyList<PlaylistSummary> _availablePlaylists = Array.Empty<PlaylistSummary>();

    public FontFamily IconFont { get; } = IconFontHelper.GetIconFontFamily();

    public event Action<int, IReadOnlyList<TrackRef>>? PlayRequestedAt;
    public event Action<IReadOnlyList<TrackRef>>? PlayNextRequested;
    public event Action<IReadOnlyList<TrackRef>>? AppendRequested;
    public event Action<IReadOnlyList<TrackRef>>? MixAndShuffleRequested;
    public event Action<IReadOnlyList<TrackRef>>? StartRadioRequested;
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
        TracksList.ItemsSource = _rows;
        ApplyLocalization();
    }

    public void SetThumbnailCache(ThumbnailLruCache cache) => _thumbCache = cache;

    public void SetAvailablePlaylists(IReadOnlyList<PlaylistSummary> playlists)
        => _availablePlaylists = playlists;

    public void ApplyLocalization()
    {
        HdrTitle.Text = Lang.T(StringKeys.ColTitle);
        HdrArtist.Text = Lang.T(StringKeys.ColArtist);
        HdrAlbum.Text = Lang.T(StringKeys.ColAlbum);
        HdrFormat.Text = Lang.T(StringKeys.ColFormat);
        HdrDuration.Text = Lang.T(StringKeys.ColDuration);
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

    private void TracksList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => SelectionCountChanged?.Invoke(TracksList.SelectedItems.Count);

    private void TracksList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TracksList.SelectedItem is TrackRowViewModel vm)
        {
            PlayRequestedAt?.Invoke(vm.Index, GetAllTracks());
        }
    }

    private void TracksList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => _dragStartPoint = e.GetPosition(null);

    private void TracksList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        Vector diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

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
