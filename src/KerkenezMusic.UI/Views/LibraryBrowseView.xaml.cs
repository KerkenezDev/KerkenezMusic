using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Controls;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Views;

public sealed class CatalogCardViewModel : INotifyPropertyChanged
{
    private ImageSource? _coverArt;

    public CatalogBrowseKind Kind { get; init; }
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string MetaText { get; init; } = "";
    public string CoverTrackUri { get; init; } = "";
    public AlbumCatalogItem? AlbumItem { get; init; }
    public ArtistCatalogItem? ArtistItem { get; init; }
    public IReadOnlyList<TrackRef> Tracks { get; init; } = Array.Empty<TrackRef>();

    public bool IsArtist => Kind == CatalogBrowseKind.Artists;
    public double ArtBoxSize => IsArtist ? 142.0 : 152.0;
    public HorizontalAlignment ArtHorizontalAlignment => IsArtist ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
    public CornerRadius CoverCornerRadius => IsArtist ? new CornerRadius(71) : new CornerRadius(8);
    public TextAlignment TextAlignment => IsArtist ? TextAlignment.Center : TextAlignment.Left;
    public string PlaceholderGlyph => IsArtist ? "\uE77B" : "\uE93C";

    public ImageSource? CoverArt
    {
        get => _coverArt;
        set
        {
            if (_coverArt != value)
            {
                _coverArt = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CoverArt)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CoverVisibility)));
            }
        }
    }

    public Visibility CoverVisibility => _coverArt != null ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class LibraryBrowseView : UserControl, ILocalizableView
{
    private readonly ObservableCollection<CatalogCardViewModel> _cards = new();
    private readonly DispatcherTimer _searchDebounce;

    private readonly HashSet<string> _selectedFolderIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedPlaylistNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedGenres = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<WatchedFolder> _availableFolders = Array.Empty<WatchedFolder>();
    private IReadOnlyList<PlaylistSummary> _availablePlaylists = Array.Empty<PlaylistSummary>();
    private IReadOnlyList<GenreFacet> _availableGenres = Array.Empty<GenreFacet>();

    private ThumbnailLruCache? _thumbCache;
    private CancellationTokenSource? _coverLoadCts;

    private CatalogBrowseKind _activeKind = CatalogBrowseKind.Albums;
    private CatalogSortField _sortField = CatalogSortField.Name;
    private bool _sortDescending;
    private bool _suppressEvents;
    private bool _isInitialized;

    private LibraryCatalogSnapshot? _lastSnapshot;
    private CatalogCardViewModel? _detailCard;
    private int _queryVersion;

    public FontFamily IconFont { get; } = IconFontHelper.GetIconFontFamily();
    public CatalogBrowseKind ActiveKind => _activeKind;
    public bool IsInDetailView => DetailModeRoot.Visibility == Visibility.Visible;

    public event Func<CatalogFilterRequest, Task<LibraryCatalogSnapshot>>? QueryCatalogRequested;
    public event Action<IReadOnlyList<TrackRef>, int, string, string>? PlayTracksRequested;
    public event Action<IReadOnlyList<TrackRef>, string, string>? ShuffleTracksRequested;
    public event Action<IReadOnlyList<TrackRef>, QueueInsertMode, string, string>? EnqueueTracksRequested;
    public event Action<IReadOnlyList<TrackRef>, string, string>? StartRadioRequested;
    public event Action<TrackRef>? ToggleFavoriteRequested;
    public event Action<string, IReadOnlyList<TrackRef>>? AddToExistingPlaylistRequested;
    public event Action<IReadOnlyList<TrackRef>>? AddToNewPlaylistRequested;

    public LibraryBrowseView()
    {
        InitializeComponent();
        ApplyIconFonts();

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _ = RefreshAsync();
        };

        CardsItemsControl.ItemsSource = _cards;
        WireDetailTrackListEvents();

        _isInitialized = true;
        PopulateSortOptions();
        ApplyLocalization();
    }

    private void ApplyIconFonts()
    {
        TxtIconMode.FontFamily = IconFont;
        IconClearSearch.FontFamily = IconFont;
        IconSortDir.FontFamily = IconFont;
        IconFilters.FontFamily = IconFont;
        TxtEmptyIcon.FontFamily = IconFont;
        IconBackArrow.FontFamily = IconFont;
        DetailCoverPlaceholderIcon.FontFamily = IconFont;
    }

    private void WireDetailTrackListEvents()
    {
        DetailTrackList.PlayRequestedAt += (idx, tracks) =>
        {
            if (_detailCard != null)
                PlayTracksRequested?.Invoke(tracks, idx, GetDetailSourceLabel(_detailCard), GetDetailSourceKind());
        };
        DetailTrackList.PlayNextRequested += tracks =>
        {
            if (_detailCard != null)
                EnqueueTracksRequested?.Invoke(tracks, QueueInsertMode.PlayNext, GetDetailSourceLabel(_detailCard), GetDetailSourceKind());
        };
        DetailTrackList.AppendRequested += tracks =>
        {
            if (_detailCard != null)
                EnqueueTracksRequested?.Invoke(tracks, QueueInsertMode.Append, GetDetailSourceLabel(_detailCard), GetDetailSourceKind());
        };
        DetailTrackList.MixAndShuffleRequested += tracks =>
        {
            if (_detailCard != null)
                EnqueueTracksRequested?.Invoke(tracks, QueueInsertMode.MixAndShuffle, GetDetailSourceLabel(_detailCard), GetDetailSourceKind());
        };
        DetailTrackList.StartRadioRequested += tracks =>
        {
            if (tracks.Count > 0)
            {
                string label = tracks.Count == 1 ? tracks[0].DisplayTitle : (_detailCard?.Title ?? "Mix");
                StartRadioRequested?.Invoke(tracks, label, tracks.Count == 1 ? "Track" : GetDetailSourceKind());
            }
        };
        DetailTrackList.AddToExistingPlaylistRequested += (name, tracks) => AddToExistingPlaylistRequested?.Invoke(name, tracks);
        DetailTrackList.AddToNewPlaylistRequested += tracks => AddToNewPlaylistRequested?.Invoke(tracks);
        DetailTrackList.ToggleFavoriteRequested += track => ToggleFavoriteRequested?.Invoke(track);
    }

    public void SetThumbnailCache(ThumbnailLruCache cache)
    {
        _thumbCache = cache;
        DetailTrackList.SetThumbnailCache(cache);
    }

    public void SetFavoriteUris(IReadOnlySet<string> favoriteUris)
        => DetailTrackList.SetFavoriteUris(favoriteUris);

    public void SetAvailableSources(IReadOnlyList<WatchedFolder> folders, IReadOnlyList<PlaylistSummary> playlists)
    {
        _availableFolders = folders ?? Array.Empty<WatchedFolder>();
        _availablePlaylists = playlists ?? Array.Empty<PlaylistSummary>();
        DetailTrackList.SetAvailablePlaylists(_availablePlaylists);

        // Prune removed folders/playlists from active filter sets.
        var validFolders = _availableFolders.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _selectedFolderIds.RemoveWhere(id => !validFolders.Contains(id));

        var validPlaylists = _availablePlaylists.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _selectedPlaylistNames.RemoveWhere(name => !validPlaylists.Contains(name));

        RebuildSourceFilterChips();
        RebuildActiveFilterPills();
        UpdateFilterChromeState();
    }

    public async Task OpenModeAsync(CatalogBrowseKind kind)
    {
        if (_activeKind != kind || IsInDetailView)
        {
            ExitDetailView();
        }

        _activeKind = kind;
        if (_activeKind == CatalogBrowseKind.Artists && _sortField == CatalogSortField.Artist)
        {
            _sortField = CatalogSortField.Name;
        }

        PopulateSortOptions();
        ApplyLocalization();
        await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (QueryCatalogRequested == null) return;

        int ver = ++_queryVersion;
        var req = BuildCurrentFilterRequest();

        try
        {
            var snapshot = await QueryCatalogRequested(req);
            if (ver != _queryVersion) return;

            ApplySnapshot(snapshot);
        }
        catch
        {
            // Keep prior view state intact if IPC query fails transiently.
        }
    }

    public void ApplySnapshot(LibraryCatalogSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        _availableGenres = snapshot.AvailableGenres;

        RebuildGenreFilterChips();
        RebuildActiveFilterPills();
        UpdateFilterChromeState();
        RebuildCards(snapshot);

        // If the user currently has a detail album/artist open, sync its track list if still present.
        if (IsInDetailView && _detailCard != null)
        {
            var matching = _cards.FirstOrDefault(c => string.Equals(c.Key, _detailCard.Key, StringComparison.OrdinalIgnoreCase));
            if (matching != null)
            {
                ShowDetailForCard(matching);
            }
            else
            {
                ExitDetailView();
            }
        }
    }

    public CatalogFilterRequest BuildCurrentFilterRequest()
    {
        return new CatalogFilterRequest
        {
            FolderIds = _selectedFolderIds.ToArray(),
            PlaylistNames = _selectedPlaylistNames.ToArray(),
            Genres = _selectedGenres.ToArray(),
            SearchQuery = (TxtSearch.Text ?? "").Trim(),
            SortBy = _sortField,
            SortDescending = _sortDescending
        };
    }

    public void ExitDetailView()
    {
        _detailCard = null;
        DetailModeRoot.Visibility = Visibility.Collapsed;
        GridModeRoot.Visibility = Visibility.Visible;
    }

    public bool TryOpenDetailByTitle(string title, string? artistHint = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;

        var exact = _cards
            .Where(c => string.Equals(c.Title, title.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (exact.Count == 0) return false;

        CatalogCardViewModel? chosen = null;
        if (!string.IsNullOrWhiteSpace(artistHint) && exact.Count > 1)
        {
            chosen = exact.FirstOrDefault(c =>
                c.Subtitle.Contains(artistHint.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        chosen ??= exact[0];
        ShowDetailForCard(chosen);
        return true;
    }

    public void FocusSearchBox()
    {
        if (IsInDetailView) ExitDetailView();
        TxtSearch.Focus();
        TxtSearch.SelectAll();
    }

    public void ApplyLocalization()
    {
        if (!_isInitialized) return;

        bool isAlbums = _activeKind == CatalogBrowseKind.Albums;
        TxtIconMode.Text = isAlbums ? "\uE93C" : "\uE77B";
        TxtViewTitle.Text = Lang.T(isAlbums ? StringKeys.NavAlbums : StringKeys.NavArtists);
        TxtSearchHint.Text = Lang.T(isAlbums ? StringKeys.BrowseSearchAlbums : StringKeys.BrowseSearchArtists);
        LblFilters.Text = Lang.T(StringKeys.BrowseFilters);
        LblClearFilters.Text = Lang.T(StringKeys.BrowseClearFilters);
        LblEmptyClear.Text = Lang.T(StringKeys.BrowseClearFilters);
        LblFilterFolders.Text = Lang.T(StringKeys.BrowseFilterFolders);
        LblFilterPlaylists.Text = Lang.T(StringKeys.BrowseFilterPlaylists);
        LblFilterGenres.Text = Lang.T(StringKeys.BrowseFilterGenres);
        TxtNoGenresHint.Text = Lang.T(StringKeys.BrowseNoGenres);

        BtnDetailPlayAll.Content = Lang.T(StringKeys.TopPlayAll);
        BtnDetailShuffle.Content = Lang.T(StringKeys.TopShuffle);
        BtnDetailMix.Content = Lang.T(StringKeys.TopMixIntoQueue);
        BtnDetailStartRadio.Content = Lang.T(StringKeys.CtxStartRadio);
        LblBackToGrid.Text = Lang.T(isAlbums ? StringKeys.BrowseBackToAlbums : StringKeys.BrowseBackToArtists);

        PopulateSortOptions();
        DetailTrackList.ApplyLocalization();

        if (_lastSnapshot != null)
        {
            RebuildCards(_lastSnapshot);
            RebuildActiveFilterPills();
        }
        else
        {
            UpdateEmptyState();
        }

        if (IsInDetailView && _detailCard != null)
        {
            var currentKey = _detailCard.Key;
            var refreshed = _cards.FirstOrDefault(c => string.Equals(c.Key, currentKey, StringComparison.OrdinalIgnoreCase));
            if (refreshed != null) ShowDetailForCard(refreshed);
        }
    }

    private void PopulateSortOptions()
    {
        _suppressEvents = true;
        CmbSort.Items.Clear();

        void AddOption(CatalogSortField field, string label)
        {
            CmbSort.Items.Add(new ComboBoxItem { Content = label, Tag = field });
        }

        AddOption(CatalogSortField.Name, Lang.T(StringKeys.SortName));
        if (_activeKind == CatalogBrowseKind.Albums)
            AddOption(CatalogSortField.Artist, Lang.T(StringKeys.SortArtist));
        AddOption(CatalogSortField.TrackCount, Lang.T(StringKeys.SortTrackCount));
        AddOption(CatalogSortField.Year, Lang.T(StringKeys.SortYear));
        AddOption(CatalogSortField.DateAdded, Lang.T(StringKeys.SortDateAdded));

        ComboBoxItem? match = CmbSort.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag is CatalogSortField f && f == _sortField);

        CmbSort.SelectedItem = match ?? CmbSort.Items[0];
        if (CmbSort.SelectedItem is ComboBoxItem chosen && chosen.Tag is CatalogSortField cf)
            _sortField = cf;

        IconSortDir.Text = _sortDescending ? "\uE74B" : "\uE74A";
        _suppressEvents = false;
    }

    private void RebuildSourceFilterChips()
    {
        _suppressEvents = true;

        FoldersChipPanel.Children.Clear();
        foreach (var folder in _availableFolders)
        {
            var chip = CreateToggleChip(
                folder.Name,
                folder.TrackCount > 0 ? folder.TrackCount.ToString() : null,
                _selectedFolderIds.Contains(folder.Id),
                checkedNow =>
                {
                    if (checkedNow) _selectedFolderIds.Add(folder.Id);
                    else _selectedFolderIds.Remove(folder.Id);
                    OnFiltersChanged();
                });
            FoldersChipPanel.Children.Add(chip);
        }
        FoldersFilterGroup.Visibility = _availableFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        PlaylistsChipPanel.Children.Clear();
        foreach (var pl in _availablePlaylists)
        {
            var chip = CreateToggleChip(
                pl.Name,
                pl.TrackCount > 0 ? pl.TrackCount.ToString() : null,
                _selectedPlaylistNames.Contains(pl.Name),
                checkedNow =>
                {
                    if (checkedNow) _selectedPlaylistNames.Add(pl.Name);
                    else _selectedPlaylistNames.Remove(pl.Name);
                    OnFiltersChanged();
                });
            PlaylistsChipPanel.Children.Add(chip);
        }
        PlaylistsFilterGroup.Visibility = _availablePlaylists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _suppressEvents = false;
    }

    private void RebuildGenreFilterChips()
    {
        _suppressEvents = true;
        GenresChipPanel.Children.Clear();

        var shownGenres = new List<GenreFacet>(_availableGenres);
        var presentNames = shownGenres.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Keep any currently checked genre visible with 0 count if user switched sources so they can uncheck it.
        foreach (string sel in _selectedGenres.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            if (!presentNames.Contains(sel))
                shownGenres.Add(new GenreFacet(sel, 0));
        }

        foreach (var genre in shownGenres)
        {
            string genreName = genre.Name;
            var chip = CreateToggleChip(
                genreName,
                genre.TrackCount > 0 ? genre.TrackCount.ToString() : "0",
                _selectedGenres.Contains(genreName),
                checkedNow =>
                {
                    if (checkedNow) _selectedGenres.Add(genreName);
                    else _selectedGenres.Remove(genreName);
                    OnFiltersChanged();
                });
            GenresChipPanel.Children.Add(chip);
        }

        bool hasAnyGenre = shownGenres.Count > 0;
        GenresChipPanel.Visibility = hasAnyGenre ? Visibility.Visible : Visibility.Collapsed;
        TxtNoGenresHint.Visibility = hasAnyGenre ? Visibility.Collapsed : Visibility.Visible;
        _suppressEvents = false;
    }

    private ToggleButton CreateToggleChip(string label, string? countText, bool isChecked, Action<bool> onChanged)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        });

        if (!string.IsNullOrEmpty(countText))
        {
            panel.Children.Add(new TextBlock
            {
                Text = countText,
                FontSize = 10.5,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            });
        }

        var btn = new ToggleButton
        {
            Style = (Style)FindResource("FrostedToggleChipStyle"),
            Content = panel,
            IsChecked = isChecked,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 6),
            FontSize = 12
        };

        btn.Checked += (_, _) =>
        {
            if (!_suppressEvents) onChanged(true);
        };
        btn.Unchecked += (_, _) =>
        {
            if (!_suppressEvents) onChanged(false);
        };
        return btn;
    }

    private void RebuildActiveFilterPills()
    {
        ActivePillsPanel.Children.Clear();

        foreach (string folderId in _selectedFolderIds.ToArray())
        {
            string label = _availableFolders.FirstOrDefault(f => string.Equals(f.Id, folderId, StringComparison.OrdinalIgnoreCase))?.Name ?? folderId;
            ActivePillsPanel.Children.Add(CreateActivePill("\uE8B7", label, () =>
            {
                _selectedFolderIds.Remove(folderId);
                RebuildSourceFilterChips();
                OnFiltersChanged();
            }));
        }

        foreach (string plName in _selectedPlaylistNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            ActivePillsPanel.Children.Add(CreateActivePill("\uE8D6", plName, () =>
            {
                _selectedPlaylistNames.Remove(plName);
                RebuildSourceFilterChips();
                OnFiltersChanged();
            }));
        }

        foreach (string genre in _selectedGenres.OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            ActivePillsPanel.Children.Add(CreateActivePill("\uE8EC", genre, () =>
            {
                _selectedGenres.Remove(genre);
                RebuildGenreFilterChips();
                OnFiltersChanged();
            }));
        }

        ActivePillsPanel.Visibility = ActivePillsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement CreateActivePill(string glyph, string text, Action onRemove)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 11,
            Foreground = (Brush)FindResource("AccentHoverBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 5, 0)
        });
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = "\uE711",
            FontFamily = IconFont,
            FontSize = 9,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 1, 0, 0)
        });

        var btn = new Button
        {
            Style = (Style)FindResource("FrostedButtonStyle"),
            Background = new SolidColorBrush(Color.FromArgb(0x32, 0x6C, 0x7C, 0xFF)),
            BorderBrush = (Brush)FindResource("AccentBrush"),
            Content = panel,
            Padding = new Thickness(9, 3, 8, 3),
            Margin = new Thickness(0, 0, 6, 4)
        };
        btn.Click += (_, _) => onRemove();
        return btn;
    }

    private void OnFiltersChanged()
    {
        RebuildActiveFilterPills();
        UpdateFilterChromeState();
        _ = RefreshAsync();
    }

    private void UpdateFilterChromeState()
    {
        int criterionCount = _selectedFolderIds.Count + _selectedPlaylistNames.Count + _selectedGenres.Count;
        bool hasSearch = !string.IsNullOrWhiteSpace(TxtSearch.Text);

        TxtActiveFilterCount.Text = criterionCount.ToString();
        ActiveFilterBadge.Visibility = criterionCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        bool anyFilter = criterionCount > 0 || hasSearch;
        BtnClearAll.Visibility = anyFilter ? Visibility.Visible : Visibility.Collapsed;
        BtnEmptyClear.Visibility = anyFilter ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RebuildCards(LibraryCatalogSnapshot snapshot)
    {
        _coverLoadCts?.Cancel();
        _coverLoadCts = new CancellationTokenSource();

        _cards.Clear();
        bool isAlbums = _activeKind == CatalogBrowseKind.Albums;

        if (isAlbums)
        {
            foreach (var album in snapshot.Albums)
            {
                string title = album.IsUnknownAlbum ? Lang.T(StringKeys.BrowseUnknownAlbum) : album.Name;
                string artistText = !string.IsNullOrWhiteSpace(album.Artist)
                    ? album.Artist
                    : album.IsVariousArtists
                        ? Lang.T(StringKeys.BrowseVariousArtists)
                        : Lang.T(StringKeys.BrowseUnknownArtist);

                string trackCountText = string.Format(Lang.T(StringKeys.BrowseTracksCount), album.TrackCount);
                string meta = album.Year > 0 ? $"{album.Year} · {trackCountText}" : trackCountText;

                _cards.Add(new CatalogCardViewModel
                {
                    Kind = CatalogBrowseKind.Albums,
                    Key = album.Key,
                    Title = title,
                    Subtitle = artistText,
                    MetaText = meta,
                    CoverTrackUri = album.CoverTrackUri,
                    AlbumItem = album,
                    Tracks = album.Tracks,
                    CoverArt = _thumbCache?.TryGetCached(album.CoverTrackUri, 220)
                });
            }

            string albumsSummary = string.Format(Lang.T(StringKeys.BrowseAlbumsCount), _cards.Count);
            string tracksSummary = string.Format(Lang.T(StringKeys.BrowseTracksCount), snapshot.TotalMatchingTracks);
            string scopeTag = HasActiveFilters() ? Lang.T(StringKeys.BrowseFiltered) : Lang.T(StringKeys.BrowseAllLibrary);
            TxtViewSubtitle.Text = $"{albumsSummary} · {tracksSummary} · {scopeTag}";
        }
        else
        {
            foreach (var artist in snapshot.Artists)
            {
                string title = artist.IsUnknownArtist ? Lang.T(StringKeys.BrowseUnknownArtist) : artist.Name;
                string albumSummary = artist.AlbumCount > 0
                    ? string.Format(Lang.T(StringKeys.BrowseAlbumsCount), artist.AlbumCount)
                    : Lang.T(StringKeys.BrowseUnknownAlbum);
                string trackSummary = string.Format(Lang.T(StringKeys.BrowseTracksCount), artist.TrackCount);
                string genreHint = artist.Genres.Count > 0 ? string.Join(", ", artist.Genres.Take(2)) : "";

                _cards.Add(new CatalogCardViewModel
                {
                    Kind = CatalogBrowseKind.Artists,
                    Key = artist.Key,
                    Title = title,
                    Subtitle = $"{albumSummary} · {trackSummary}",
                    MetaText = genreHint,
                    CoverTrackUri = artist.CoverTrackUri,
                    ArtistItem = artist,
                    Tracks = artist.Tracks,
                    CoverArt = _thumbCache?.TryGetCached(artist.CoverTrackUri, 220)
                });
            }

            string artistsSummary = string.Format(Lang.T(StringKeys.BrowseArtistsCount), _cards.Count);
            string tracksSummary = string.Format(Lang.T(StringKeys.BrowseTracksCount), snapshot.TotalMatchingTracks);
            string scopeTag = HasActiveFilters() ? Lang.T(StringKeys.BrowseFiltered) : Lang.T(StringKeys.BrowseAllLibrary);
            TxtViewSubtitle.Text = $"{artistsSummary} · {tracksSummary} · {scopeTag}";
        }

        UpdateEmptyState();
        _ = LoadCardCoversGraduallyAsync(_coverLoadCts.Token);
    }

    private void UpdateEmptyState()
    {
        bool isAlbums = _activeKind == CatalogBrowseKind.Albums;
        TxtEmptyIcon.Text = isAlbums ? "\uE93C" : "\uE77B";
        TxtEmptyMessage.Text = Lang.T(isAlbums ? StringKeys.BrowseEmptyAlbums : StringKeys.BrowseEmptyArtists);
        EmptyStatePanel.Visibility = _cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnEmptyClear.Visibility = HasActiveFilters() ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool HasActiveFilters()
        => _selectedFolderIds.Count > 0
        || _selectedPlaylistNames.Count > 0
        || _selectedGenres.Count > 0
        || !string.IsNullOrWhiteSpace(TxtSearch.Text);

    private async Task LoadCardCoversGraduallyAsync(CancellationToken ct)
    {
        if (_thumbCache == null) return;
        foreach (var card in _cards.ToArray())
        {
            if (ct.IsCancellationRequested) break;
            if (card.CoverArt != null || string.IsNullOrWhiteSpace(card.CoverTrackUri)) continue;
            try
            {
                var img = await _thumbCache.GetOrLoadAsync(card.CoverTrackUri, 220, ct);
                if (!ct.IsCancellationRequested && img != null)
                {
                    card.CoverArt = img;
                    if (_detailCard != null && string.Equals(_detailCard.Key, card.Key, StringComparison.OrdinalIgnoreCase))
                        ApplyDetailCover(img);
                }
            }
            catch
            {
            }
        }
    }

    private void ShowDetailForCard(CatalogCardViewModel card)
    {
        _detailCard = card;
        bool isArtist = card.IsArtist;

        CornerRadius cr = isArtist ? new CornerRadius(48) : new CornerRadius(10);
        DetailCoverPlaceholderBg.CornerRadius = cr;
        DetailCoverArtBorder.CornerRadius = cr;
        DetailCoverRing.CornerRadius = cr;
        DetailCoverPlaceholderIcon.Text = isArtist ? "\uE77B" : "\uE93C";

        ApplyDetailCover(card.CoverArt);

        TxtDetailTitle.Text = card.Title;
        string durationText = BottomPlayerBar.FormatMs(isArtist
            ? card.ArtistItem?.TotalDurationMs ?? card.Tracks.Sum(t => Math.Max(0L, t.DurationMs))
            : card.AlbumItem?.TotalDurationMs ?? card.Tracks.Sum(t => Math.Max(0L, t.DurationMs)));

        if (isArtist)
        {
            TxtDetailSubtitle.Text = $"{card.Subtitle} · {durationText}";
        }
        else
        {
            string yearPart = card.AlbumItem is { Year: > 0 } a ? $"{a.Year} · " : "";
            string trackPart = string.Format(Lang.T(StringKeys.BrowseTracksCount), card.Tracks.Count);
            TxtDetailSubtitle.Text = $"{card.Subtitle} · {yearPart}{trackPart} · {durationText}";
        }

        IReadOnlyList<string> genres = isArtist
            ? card.ArtistItem?.Genres ?? Array.Empty<string>()
            : card.AlbumItem?.Genres ?? Array.Empty<string>();

        DetailGenresPanel.Children.Clear();
        foreach (string g in genres.Take(5))
        {
            DetailGenresPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                BorderBrush = (Brush)FindResource("HairlineBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 6, 2),
                Child = new TextBlock
                {
                    Text = g,
                    FontSize = 11,
                    Foreground = (Brush)FindResource("TextSecondaryBrush")
                }
            });
        }
        DetailGenresPanel.Visibility = DetailGenresPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        DetailTrackList.SetTracks(card.Tracks, isCustomPlaylist: false, allowSaveFolderAsPlaylist: false);
        GridModeRoot.Visibility = Visibility.Collapsed;
        DetailModeRoot.Visibility = Visibility.Visible;
    }

    private void ApplyDetailCover(ImageSource? art)
    {
        DetailCoverBrush.ImageSource = art;
        DetailCoverArtBorder.Visibility = art != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private string GetDetailSourceLabel(CatalogCardViewModel card)
        => card.IsArtist ? $"Artist: {card.Title}" : $"Album: {card.Title}";

    private string GetDetailSourceKind()
        => _activeKind == CatalogBrowseKind.Artists ? "Artist" : "Album";

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(TxtSearch.Text);
        TxtSearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        BtnClearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        UpdateFilterChromeState();

        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
    {
        TxtSearch.Clear();
        TxtSearch.Focus();
    }

    private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (CmbSort.SelectedItem is ComboBoxItem { Tag: CatalogSortField field })
        {
            _sortField = field;
            _ = RefreshAsync();
        }
    }

    private void BtnSortDir_Click(object sender, RoutedEventArgs e)
    {
        _sortDescending = !_sortDescending;
        IconSortDir.Text = _sortDescending ? "\uE74B" : "\uE74A";
        _ = RefreshAsync();
    }

    private void ToggleFilters_Changed(object sender, RoutedEventArgs e)
    {
        FilterDrawerBorder.Visibility = ToggleFilters.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnClearAll_Click(object sender, RoutedEventArgs e)
    {
        _suppressEvents = true;
        _selectedFolderIds.Clear();
        _selectedPlaylistNames.Clear();
        _selectedGenres.Clear();
        TxtSearch.Clear();
        TxtSearchHint.Visibility = Visibility.Visible;
        BtnClearSearch.Visibility = Visibility.Collapsed;
        _suppressEvents = false;

        _searchDebounce.Stop();
        RebuildSourceFilterChips();
        RebuildGenreFilterChips();
        RebuildActiveFilterPills();
        UpdateFilterChromeState();
        _ = RefreshAsync();
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        if (sender is FrameworkElement { Tag: CatalogCardViewModel card })
        {
            ShowDetailForCard(card);
        }
    }

    private static bool IsInsideButton(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is ButtonBase) return true;
            dep = VisualTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void BtnCardPlay_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: CatalogCardViewModel card } && card.Tracks.Count > 0)
        {
            PlayTracksRequested?.Invoke(card.Tracks, 0, GetDetailSourceLabel(card), GetDetailSourceKind());
        }
    }

    private void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CatalogCardViewModel card, ContextMenu: ContextMenu menu } || card.Tracks.Count == 0)
        {
            e.Handled = true;
            return;
        }

        menu.Items.Clear();
        string label = GetDetailSourceLabel(card);
        string kind = GetDetailSourceKind();

        menu.Items.Add(MakeMenuItem(Lang.T(StringKeys.CtxPlayNow), () => PlayTracksRequested?.Invoke(card.Tracks, 0, label, kind)));
        menu.Items.Add(MakeMenuItem(Lang.T(StringKeys.CtxPlayNext), () => EnqueueTracksRequested?.Invoke(card.Tracks, QueueInsertMode.PlayNext, label, kind)));
        menu.Items.Add(MakeMenuItem(Lang.T(StringKeys.CtxAppendToQueue), () => EnqueueTracksRequested?.Invoke(card.Tracks, QueueInsertMode.Append, label, kind)));
        menu.Items.Add(MakeMenuItem(Lang.T(StringKeys.CtxMixAndShuffle), () => EnqueueTracksRequested?.Invoke(card.Tracks, QueueInsertMode.MixAndShuffle, label, kind)));
        menu.Items.Add(MakeMenuItem(Lang.T(StringKeys.CtxStartRadio), () => StartRadioRequested?.Invoke(card.Tracks, card.Title, kind)));
        menu.Items.Add(new Separator());

        var addMenu = new MenuItem { Header = Lang.T(StringKeys.CtxAddToPlaylist) };
        foreach (var pl in _availablePlaylists)
        {
            string plName = pl.Name;
            addMenu.Items.Add(MakeMenuItem(plName, () => AddToExistingPlaylistRequested?.Invoke(plName, card.Tracks)));
        }
        if (_availablePlaylists.Count > 0) addMenu.Items.Add(new Separator());
        addMenu.Items.Add(MakeMenuItem("+ " + Lang.T(StringKeys.NavNewPlaylist), () => AddToNewPlaylistRequested?.Invoke(card.Tracks)));
        menu.Items.Add(addMenu);
    }

    private static MenuItem MakeMenuItem(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    private void BtnBackToGrid_Click(object sender, RoutedEventArgs e)
        => ExitDetailView();

    private void BtnDetailPlayAll_Click(object sender, RoutedEventArgs e)
    {
        if (_detailCard != null && _detailCard.Tracks.Count > 0)
            PlayTracksRequested?.Invoke(_detailCard.Tracks, 0, GetDetailSourceLabel(_detailCard), GetDetailSourceKind());
    }

    private void BtnDetailShuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_detailCard != null && _detailCard.Tracks.Count > 0)
            ShuffleTracksRequested?.Invoke(_detailCard.Tracks, GetDetailSourceLabel(_detailCard), GetDetailSourceKind());
    }

    private void BtnDetailMix_Click(object sender, RoutedEventArgs e)
    {
        if (_detailCard != null && _detailCard.Tracks.Count > 0)
            EnqueueTracksRequested?.Invoke(_detailCard.Tracks, QueueInsertMode.MixAndShuffle, GetDetailSourceLabel(_detailCard), GetDetailSourceKind());
    }

    private void BtnDetailStartRadio_Click(object sender, RoutedEventArgs e)
    {
        if (_detailCard != null && _detailCard.Tracks.Count > 0)
            StartRadioRequested?.Invoke(_detailCard.Tracks, _detailCard.Title, GetDetailSourceKind());
    }
}
