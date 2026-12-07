using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Controls;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Views;

public sealed class MixCardViewModel : INotifyPropertyChanged
{
    private bool _useMosaic;
    private ImageSource? _art0;
    private ImageSource? _art1;
    private ImageSource? _art2;
    private ImageSource? _art3;

    public required GeneratedMix Mix { get; init; }
    public string Title => Mix.Title;
    public string Subtitle => Mix.Subtitle;
    public string MetaText { get; init; } = "";
    public string BadgeText => Mix.Kind == MixKind.Rediscover ? "REDISCOVER" : "DAILY MIX";
    public string FallbackGlyph => Mix.Kind == MixKind.Rediscover ? "\uE81C" : "\uE8B1";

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

    public bool UseMosaic
    {
        get => _useMosaic;
        set
        {
            if (_useMosaic != value)
            {
                _useMosaic = value;
                Notify(nameof(UseMosaic));
                Notify(nameof(MosaicVisibility));
                Notify(nameof(SingleCoverVisibility));
            }
        }
    }

    public Visibility MosaicVisibility => UseMosaic ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SingleCoverVisibility => !UseMosaic && Art0 != null ? Visibility.Visible : Visibility.Collapsed;
    public ImageSource? SingleCover => Art0;

    public ImageSource? Art0
    {
        get => _art0;
        set
        {
            _art0 = value;
            Notify(nameof(Art0));
            Notify(nameof(SingleCover));
            Notify(nameof(SingleCoverVisibility));
        }
    }

    public ImageSource? Art1 { get => _art1; set { _art1 = value; Notify(nameof(Art1)); } }
    public ImageSource? Art2 { get => _art2; set { _art2 = value; Notify(nameof(Art2)); } }
    public ImageSource? Art3 { get => _art3; set { _art3 = value; Notify(nameof(Art3)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MixesOverviewView : UserControl, ILocalizableView
{
    private readonly ObservableCollection<MixCardViewModel> _cards = new();
    private ThumbnailLruCache? _thumbCache;
    private CancellationTokenSource? _coverCts;
    private MixesHubSnapshot? _snapshot;
    private GeneratedMix? _daylist;

    public FontFamily IconFont { get; } = IconFontHelper.GetIconFontFamily();

    public event Action<GeneratedMix>? MixSelected;
    public event Action<GeneratedMix, QueueInsertMode>? MixEnqueueRequested;
    public event Action<GeneratedMix>? MixSaveAsPlaylistRequested;
    public event Action? RefreshRequested;
    public event Action<string>? ArtistRadioRequested;

    public MixesOverviewView()
    {
        InitializeComponent();
        TxtHeaderIcon.FontFamily = IconFont;
        IconRefresh.FontFamily = IconFont;
        TxtEmptyIcon.FontFamily = IconFont;
        DaylistFallbackIcon.FontFamily = IconFont;

        MixCardsItemsControl.ItemsSource = _cards;
        ApplyLocalization();
    }

    public void SetThumbnailCache(ThumbnailLruCache cache) => _thumbCache = cache;

    public void UpdateSnapshot(MixesHubSnapshot snapshot)
    {
        _snapshot = snapshot;
        _coverCts?.Cancel();
        _coverCts = new CancellationTokenSource();

        _cards.Clear();
        _daylist = snapshot.Mixes.FirstOrDefault(m => m.Kind == MixKind.Daylist);

        if (_daylist != null)
        {
            DaylistHeroBorder.Visibility = Visibility.Visible;
            DaylistHeroBorder.Tag = _daylist;
            TxtDaylistTitle.Text = FormatMixDisplayTitle(_daylist);
            TxtDaylistSubtitle.Text = _daylist.Subtitle;
            string countText = string.Format(Lang.T(StringKeys.BrowseTracksCount), _daylist.TrackCount);
            string durText = BottomPlayerBar.FormatMs(_daylist.TotalDurationMs);
            TxtDaylistMeta.Text = $"{countText} · {durText}";

            DaylistTagsPanel.Children.Clear();
            foreach (string tag in _daylist.ReasonTags.Take(4))
            {
                DaylistTagsPanel.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 5, 0),
                    Child = new TextBlock
                    {
                        Text = tag,
                        FontSize = 10.5,
                        Foreground = (Brush)FindResource("TextSecondaryBrush")
                    }
                });
            }
        }
        else
        {
            DaylistHeroBorder.Visibility = Visibility.Collapsed;
            DaylistHeroBorder.Tag = null;
        }

        foreach (var mix in snapshot.Mixes.Where(m => m.Kind != MixKind.Daylist))
        {
            string countText = string.Format(Lang.T(StringKeys.BrowseTracksCount), mix.TrackCount);
            string durText = BottomPlayerBar.FormatMs(mix.TotalDurationMs);
            var displayMix = mix with { Title = FormatMixDisplayTitle(mix) };

            _cards.Add(new MixCardViewModel
            {
                Mix = displayMix,
                MetaText = $"{countText} · {durText}"
            });
        }

        UpdateInsights(snapshot.Insights);
        EmptyStatePanel.Visibility = snapshot.Mixes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        _ = LoadCollageArtworkAsync(_coverCts.Token);
    }

    public void UpdateSonicProgress(int analyzedCount, int totalCount, bool isRunning)
    {
        if (_snapshot == null) return;
        var updatedInsights = _snapshot.Insights with
        {
            AnalyzedTrackCount = analyzedCount,
            TotalLibraryTrackCount = totalCount > 0 ? totalCount : _snapshot.Insights.TotalLibraryTrackCount,
            IsSonicAnalysisRunning = isRunning
        };
        _snapshot = _snapshot with { Insights = updatedInsights };
        UpdateHeaderSubtitle(updatedInsights);
    }

    private void UpdateHeaderSubtitle(TasteInsights insights)
    {
        string learnedPart = $"{insights.LearnedTrackCount} tracks learned";
        string sonicPart = insights.TotalLibraryTrackCount > 0
            ? $"{insights.AnalyzedTrackCount}/{insights.TotalLibraryTrackCount} tracks sonic-indexed"
            : "";
        if (insights.IsSonicAnalysisRunning)
            sonicPart += " (analyzing...)";

        TxtSubtitle.Text = string.IsNullOrEmpty(sonicPart) ? learnedPart : $"{learnedPart} · {sonicPart}";
    }

    private void UpdateInsights(TasteInsights insights)
    {
        UpdateHeaderSubtitle(insights);
        TxtInsightsStats.Text = $"{insights.TotalPlayEvents} listening events recorded";

        TopArtistsPanel.Children.Clear();
        foreach (string artist in insights.TopArtists)
        {
            string aName = artist;
            var pillContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            pillContent.Children.Add(new TextBlock
            {
                Text = "\uE968",
                FontFamily = IconFont,
                FontSize = 11,
                Foreground = (Brush)FindResource("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 5, 0)
            });
            pillContent.Children.Add(new TextBlock { Text = aName, VerticalAlignment = VerticalAlignment.Center });

            var btn = new Button
            {
                Style = (Style)FindResource("FrostedButtonStyle"),
                Content = pillContent,
                Padding = new Thickness(9, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 11.5
            };
            btn.Click += (_, _) => ArtistRadioRequested?.Invoke(aName);
            TopArtistsPanel.Children.Add(btn);
        }
        TopArtistsGroup.Visibility = TopArtistsPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        TopGenresPanel.Children.Clear();
        foreach (string genre in insights.TopGenres)
        {
            TopGenresPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                BorderBrush = (Brush)FindResource("HairlineBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock
                {
                    Text = genre,
                    FontSize = 11.5,
                    Foreground = (Brush)FindResource("TextSecondaryBrush")
                }
            });
        }
        TopGenresGroup.Visibility = TopGenresPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        InsightsBorder.Visibility = (TopArtistsPanel.Children.Count > 0 || TopGenresPanel.Children.Count > 0 || insights.TotalPlayEvents > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async Task LoadCollageArtworkAsync(CancellationToken ct)
    {
        if (_thumbCache == null) return;

        if (_daylist != null)
        {
            var uris = _daylist.CoverTrackUris;
            var imgs = await LoadUpToFourAsync(uris, ct);
            if (ct.IsCancellationRequested) return;

            if (imgs.Count >= 2)
            {
                DaylistSingleImg.Source = null;
                DaylistMosaicGrid.Visibility = Visibility.Visible;
                DaylistImg0.Source = imgs[0];
                DaylistImg1.Source = imgs[Math.Min(1, imgs.Count - 1)];
                DaylistImg2.Source = imgs[Math.Min(2, imgs.Count - 1)];
                DaylistImg3.Source = imgs[Math.Min(3, imgs.Count - 1)];
            }
            else
            {
                DaylistMosaicGrid.Visibility = Visibility.Collapsed;
                DaylistSingleImg.Source = imgs.Count == 1 ? imgs[0] : null;
            }
        }

        foreach (var card in _cards.ToArray())
        {
            if (ct.IsCancellationRequested) break;
            var imgs = await LoadUpToFourAsync(card.Mix.CoverTrackUris, ct);
            if (ct.IsCancellationRequested || imgs.Count == 0) continue;

            card.Art0 = imgs[0];
            card.Art1 = imgs[Math.Min(1, imgs.Count - 1)];
            card.Art2 = imgs[Math.Min(2, imgs.Count - 1)];
            card.Art3 = imgs[Math.Min(3, imgs.Count - 1)];
            card.UseMosaic = imgs.Count >= 2;
        }
    }

    private async Task<List<ImageSource>> LoadUpToFourAsync(IReadOnlyList<string> uris, CancellationToken ct)
    {
        var result = new List<ImageSource>(4);
        if (_thumbCache == null || uris.Count == 0) return result;

        foreach (string uri in uris.Take(4))
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                var img = _thumbCache.TryGetCached(uri, 220) ?? await _thumbCache.GetOrLoadAsync(uri, 220, ct);
                if (img != null) result.Add(img);
            }
            catch { }
        }
        return result;
    }

    public static string FormatMixDisplayTitle(GeneratedMix mix) => mix.Kind switch
    {
        MixKind.Daylist when mix.ReasonTags.Contains("Morning", StringComparer.OrdinalIgnoreCase) || mix.Title.StartsWith("Morning", StringComparison.OrdinalIgnoreCase) => Lang.T(StringKeys.MixesDaylistMorning),
        MixKind.Daylist when mix.ReasonTags.Contains("Afternoon", StringComparer.OrdinalIgnoreCase) || mix.Title.StartsWith("Afternoon", StringComparison.OrdinalIgnoreCase) => Lang.T(StringKeys.MixesDaylistAfternoon),
        MixKind.Daylist when mix.ReasonTags.Contains("Evening", StringComparer.OrdinalIgnoreCase) || mix.Title.StartsWith("Evening", StringComparison.OrdinalIgnoreCase) => Lang.T(StringKeys.MixesDaylistEvening),
        MixKind.Daylist => Lang.T(StringKeys.MixesDaylistLateNight),
        MixKind.Rediscover => Lang.T(StringKeys.MixesRediscoverTitle),
        MixKind.DailyMix when mix.Id.StartsWith("daily-") && int.TryParse(mix.Id[6..], out int n) => string.Format(Lang.T(StringKeys.MixesDailyMixTitle), n),
        _ => mix.Title
    };

    public void ApplyLocalization()
    {
        TxtTitle.Text = Lang.T(StringKeys.NavMixes);
        LblRefresh.Text = Lang.T(StringKeys.MixesRefresh);
        TxtEmptyMessage.Text = Lang.T(StringKeys.MixesEmpty);
        BtnDaylistPlay.Content = Lang.T(StringKeys.TopPlayAll);
        BtnDaylistMixQueue.Content = Lang.T(StringKeys.TopMixIntoQueue);
        BtnDaylistSave.Content = Lang.T(StringKeys.MixesSaveAsPlaylist);
        LblInsightsTitle.Text = Lang.T(StringKeys.MixesTasteInsights);
        LblTopArtists.Text = $"{Lang.T(StringKeys.MixesTopArtists)} — {Lang.T(StringKeys.CtxStartRadio)}";
        LblTopGenres.Text = Lang.T(StringKeys.MixesTopGenres);

        if (_snapshot != null)
            UpdateSnapshot(_snapshot);
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();

    private void DaylistHero_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (_daylist != null) MixSelected?.Invoke(_daylist);
    }

    private void BtnDaylistPlay_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_daylist != null) MixEnqueueRequested?.Invoke(_daylist, QueueInsertMode.PlayNow);
    }

    private void BtnDaylistMixQueue_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_daylist != null) MixEnqueueRequested?.Invoke(_daylist, QueueInsertMode.MixAndShuffle);
    }

    private void BtnDaylistSave_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_daylist != null) MixSaveAsPlaylistRequested?.Invoke(_daylist);
    }

    private void MixCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (sender is FrameworkElement { Tag: MixCardViewModel vm })
            MixSelected?.Invoke(vm.Mix);
    }

    private void BtnMixCardPlay_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: MixCardViewModel vm })
            MixEnqueueRequested?.Invoke(vm.Mix, QueueInsertMode.PlayNow);
    }

    private void MixElement_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        GeneratedMix? mix = sender switch
        {
            FrameworkElement { Tag: MixCardViewModel vm } => vm.Mix,
            FrameworkElement { Tag: GeneratedMix m } => m,
            _ => null
        };

        if (mix == null || (sender as FrameworkElement)?.ContextMenu is not ContextMenu menu)
        {
            e.Handled = true;
            return;
        }

        menu.Items.Clear();
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxPlayNow), () => MixEnqueueRequested?.Invoke(mix, QueueInsertMode.PlayNow)));
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxPlayNext), () => MixEnqueueRequested?.Invoke(mix, QueueInsertMode.PlayNext)));
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxAppendToQueue), () => MixEnqueueRequested?.Invoke(mix, QueueInsertMode.Append)));
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxMixAndShuffle), () => MixEnqueueRequested?.Invoke(mix, QueueInsertMode.MixAndShuffle)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem(Lang.T(StringKeys.MixesSaveAsPlaylist), () => MixSaveAsPlaylistRequested?.Invoke(mix)));
    }

    private static MenuItem MakeItem(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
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
}
