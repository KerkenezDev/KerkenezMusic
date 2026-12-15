using System.Windows;
using System.Windows.Controls;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Controls;

public enum TrackSortField
{
    TrackNumber = 0,
    Title = 1,
    Artist = 2,
    Album = 3,
    Duration = 4,
    DateAdded = 5
}

public partial class TopBarControl : UserControl
{
    private bool _sortDescending;
    private bool _suppressSort;

    public event Action<string, bool>? SearchChanged;
    public event Action<TrackSortField, bool>? SortChanged;
    public event Action? PlayAllClicked;
    public event Action? ShuffleAllClicked;
    public event Action? MixIntoQueueClicked;
    public event Action? SaveMixPlaylistClicked;
    public event Action? ToggleQueueClicked;
    public event Action? BackClicked;

    public string SearchQuery => TxtSearch.Text.Trim();
    public bool IsAllLocalSearch => BtnAllLocal.IsChecked == true;
    public TrackSortField SelectedSortField => (TrackSortField)Math.Max(0, CmbSort.SelectedIndex);
    public bool SortDescending => _sortDescending;

    public TopBarControl()
    {
        InitializeComponent();
        var font = IconFontHelper.GetIconFontFamily();
        IconBack.FontFamily = font;
        IconSortDir.FontFamily = font;
        IconQueue.FontFamily = font;
        PopulateSortItems();
        ApplyLocalization();
    }

    private void PopulateSortItems()
    {
        _suppressSort = true;
        int prev = Math.Max(0, CmbSort.SelectedIndex);
        CmbSort.Items.Clear();
        CmbSort.Items.Add(Lang.T(StringKeys.SortTrackNumber));
        CmbSort.Items.Add(Lang.T(StringKeys.SortTitle));
        CmbSort.Items.Add(Lang.T(StringKeys.SortArtist));
        CmbSort.Items.Add(Lang.T(StringKeys.SortAlbum));
        CmbSort.Items.Add(Lang.T(StringKeys.SortDuration));
        CmbSort.Items.Add(Lang.T(StringKeys.SortDateAdded));
        CmbSort.SelectedIndex = Math.Clamp(prev, 0, CmbSort.Items.Count - 1);
        _suppressSort = false;
    }

    public void ApplyLocalization()
    {
        PopulateSortItems();
        TxtSearchHint.Text = Lang.T(StringKeys.TopSearchPlaceholder);
        BtnAllLocal.Content = Lang.T(StringKeys.TopSearchAllLocal);
        BtnPlayAll.Content = Lang.T(StringKeys.TopPlayAll);
        BtnShuffleAll.Content = Lang.T(StringKeys.TopShuffle);
        BtnMixQueue.Content = Lang.T(StringKeys.TopMixIntoQueue);
        BtnSaveMixPlaylist.Content = Lang.T(StringKeys.MixesSaveAsPlaylist);
        BtnToggleQueue.ToolTip = Lang.T(StringKeys.TopQueueToggle);
        BtnBack.ToolTip = Lang.T(StringKeys.StatsBackToStats);
    }

    public void SetHeader(string title, string subtitle = "", bool showQuickActions = true, bool showSaveMixButton = false, bool showBackButton = false)
    {
        TxtHeader.Text = title;
        TxtSubtitle.Text = subtitle;
        PanelQuickActions.Visibility = showQuickActions ? Visibility.Visible : Visibility.Collapsed;
        BtnSaveMixPlaylist.Visibility = showQuickActions && showSaveMixButton ? Visibility.Visible : Visibility.Collapsed;
        BtnBack.Visibility = showBackButton ? Visibility.Visible : Visibility.Collapsed;
    }

    public void FocusSearchBox()
    {
        TxtSearch.Focus();
        TxtSearch.SelectAll();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtSearchHint.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        SearchChanged?.Invoke(SearchQuery, IsAllLocalSearch);
    }

    private void BtnAllLocal_Changed(object sender, RoutedEventArgs e)
        => SearchChanged?.Invoke(SearchQuery, IsAllLocalSearch);

    private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSort) return;
        SortChanged?.Invoke(SelectedSortField, _sortDescending);
    }

    private void BtnSortDir_Click(object sender, RoutedEventArgs e)
    {
        _sortDescending = !_sortDescending;
        IconSortDir.Text = _sortDescending ? "\uE74B" : "\uE74A";
        SortChanged?.Invoke(SelectedSortField, _sortDescending);
    }

    private void BtnPlayAll_Click(object sender, RoutedEventArgs e) => PlayAllClicked?.Invoke();
    private void BtnShuffleAll_Click(object sender, RoutedEventArgs e) => ShuffleAllClicked?.Invoke();
    private void BtnMixQueue_Click(object sender, RoutedEventArgs e) => MixIntoQueueClicked?.Invoke();
    private void BtnSaveMixPlaylist_Click(object sender, RoutedEventArgs e) => SaveMixPlaylistClicked?.Invoke();
    private void BtnToggleQueue_Click(object sender, RoutedEventArgs e) => ToggleQueueClicked?.Invoke();
    private void BtnBack_Click(object sender, RoutedEventArgs e) => BackClicked?.Invoke();
}
