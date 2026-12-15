using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Controls;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Views;

public sealed class TopArtistStatVm : INotifyPropertyChanged
{
    private static readonly Brush TopRankBrush = CreateFrozenBrush(Color.FromRgb(0x8E, 0x9C, 0xFF));
    private static readonly Brush DefaultRankBrush = CreateFrozenBrush(Color.FromRgb(0x6E, 0x74, 0x87));

    private ImageSource? _coverArt;

    public required TopArtistStat Stat { get; init; }
    public string ArtistName => Stat.ArtistName;
    public string CoverTrackUri => Stat.CoverTrackUri;
    public double ShareRatio => Math.Clamp(Stat.ShareRatio, 0.05, 1.0);
    public string RankText => Stat.Rank.ToString();
    public FontWeight RankWeight => Stat.Rank <= 3 ? FontWeights.Bold : FontWeights.SemiBold;
    public Brush RankBrush => Stat.Rank <= 3 ? TopRankBrush : DefaultRankBrush;
    public string Subtitle { get; init; } = "";
    public string PrimaryMetricText { get; init; } = "";

    public ImageSource? CoverArt
    {
        get => _coverArt;
        set
        {
            if (_coverArt != value)
            {
                _coverArt = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CoverArt)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static Brush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed class TopTrackStatVm : INotifyPropertyChanged
{
    private static readonly Brush TopRankBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush DefaultRankBrush = CreateFrozenBrush(Color.FromRgb(0x6E, 0x74, 0x87));

    private ImageSource? _coverArt;

    public required TopTrackStat Stat { get; init; }
    public int Index { get; init; }
    public TrackRef Track => Stat.Track;
    public string Title => Stat.Track.DisplayTitle;
    public string Artist => Stat.Track.DisplayArtist;
    public double ShareRatio => Math.Clamp(Stat.ShareRatio, 0.05, 1.0);
    public string RankText => Stat.Rank.ToString();
    public FontWeight RankWeight => Stat.Rank <= 3 ? FontWeights.Bold : FontWeights.SemiBold;
    public Brush RankBrush => Stat.Rank <= 3 ? TopRankBrush : DefaultRankBrush;
    public string PrimaryMetricText { get; init; } = "";
    public string SecondaryMetricText { get; init; } = "";

    public ImageSource? CoverArt
    {
        get => _coverArt;
        set
        {
            if (_coverArt != value)
            {
                _coverArt = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CoverArt)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static Brush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

internal sealed class ArchiveMonthComboItem
{
    public ArchiveMonthComboItem(ArchiveMonthInfo info, string label)
    {
        Info = info;
        Label = label;
    }

    public ArchiveMonthInfo Info { get; }
    public string Label { get; }
    public override string ToString() => Label;
}

public partial class StatsView : UserControl, ILocalizableView
{
    private readonly ObservableCollection<TopArtistStatVm> _artists = new();
    private readonly ObservableCollection<TopTrackStatVm> _songs = new();

    private ThumbnailLruCache? _thumbCache;
    private CancellationTokenSource? _coverCts;
    private ListeningStatsSnapshot? _snapshot;

    private StatsPeriodKind _periodKind = StatsPeriodKind.Last30Days;
    private string? _selectedYearMonth;
    private StatsRankMode _rankMode = StatsRankMode.PlayTime;
    private bool _excludeEarlySkips = true;
    private bool _suppressControls;
    private int _queryVersion;

    public FontFamily IconFont { get; } = IconFontHelper.GetIconFontFamily();

    public event Func<ListeningStatsRequest, Task<ListeningStatsSnapshot>>? QueryStatsRequested;
    public event Action<GeneratedMix>? SeeAsPlaylistRequested;
    public event Action<IReadOnlyList<TrackRef>, int, string, string>? PlayTracksRequested;
    public event Action<IReadOnlyList<TrackRef>, QueueInsertMode, string, string>? EnqueueTracksRequested;
    public event Action<GeneratedMix>? SaveAsPlaylistRequested;
    public event Action<string>? OpenArtistRequested;
    public event Action<string>? ArtistRadioRequested;
    public event Action<IReadOnlyList<TrackRef>, string, string>? StartTrackRadioRequested;

    public StatsView()
    {
        InitializeComponent();
        TxtHeaderIcon.FontFamily = IconFont;
        IconRankMode.FontFamily = IconFont;
        IconRefresh.FontFamily = IconFont;
        TxtEmptyIcon.FontFamily = IconFont;
        PromoFallbackIcon.FontFamily = IconFont;

        ArtistsItemsControl.ItemsSource = _artists;
        SongsItemsControl.ItemsSource = _songs;

        ApplyLocalization();
    }

    public void SetThumbnailCache(ThumbnailLruCache cache) => _thumbCache = cache;

    public void ApplyLocalization()
    {
        TxtTitle.Text = Lang.T(StringKeys.StatsTitle);
        ToggleLastWeek.Content = Lang.T(StringKeys.StatsPeriodLastWeek);
        ToggleLast30Days.Content = Lang.T(StringKeys.StatsPeriodLast30Days);
        ToggleLastYear.Content = Lang.T(StringKeys.StatsPeriodLastYear);
        ToggleAllTime.Content = Lang.T(StringKeys.StatsPeriodAllTime);
        LblExcludeSkips.Text = Lang.T(StringKeys.StatsExcludeSkips);
        LblRankMode.Text = _rankMode == StatsRankMode.PlayTime
            ? Lang.T(StringKeys.StatsRankByTime)
            : Lang.T(StringKeys.StatsRankByPlays);

        LblKpiTime.Text = Lang.T(StringKeys.StatsKpiTotalTime);
        LblKpiPlays.Text = Lang.T(StringKeys.StatsKpiTotalPlays);
        LblKpiUnique.Text = Lang.T(StringKeys.StatsKpiUniqueLibrary);
        LblKpiPeak.Text = Lang.T(StringKeys.StatsKpiPeakTime);
        LblTopArtists.Text = Lang.T(StringKeys.StatsTopArtists);
        LblTopSongs.Text = Lang.T(StringKeys.StatsTopSongs);

        TxtEmptyTitle.Text = Lang.T(StringKeys.StatsEmptyTitle);
        TxtEmptySubtitle.Text = Lang.T(StringKeys.StatsEmptySubtitle);
        TxtPromoBadge.Text = Lang.T(StringKeys.StatsTop20Badge);
        BtnSeeAsPlaylist.Content = Lang.T(StringKeys.StatsSeeAsPlaylist);
        BtnPlayTop20.Content = Lang.T(StringKeys.StatsPlayTop20);
        BtnSaveTopPlaylist.Content = Lang.T(StringKeys.StatsSaveTopPlaylist);

        if (_snapshot != null)
            RenderSnapshot(_snapshot);
        else
            RebuildArchiveCombo(Array.Empty<ArchiveMonthInfo>());
    }

    public async Task RefreshAsync()
    {
        if (QueryStatsRequested == null) return;

        int ver = ++_queryVersion;
        var req = new ListeningStatsRequest
        {
            PeriodKind = _periodKind,
            YearMonth = _selectedYearMonth,
            RankBy = _rankMode,
            ExcludeEarlySkips = _excludeEarlySkips,
            TopLimit = 20
        };

        try
        {
            var snap = await QueryStatsRequested(req);
            if (ver != _queryVersion) return;
            _snapshot = snap;
            RenderSnapshot(snap);
        }
        catch
        {
        }
    }

    private void RenderSnapshot(ListeningStatsSnapshot snap)
    {
        _coverCts?.Cancel();
        _coverCts = new CancellationTokenSource();

        RebuildArchiveCombo(snap.AvailableArchiveMonths);
        SyncFilterControls(snap);

        string periodLabel = FormatPeriodLabel(snap);
        string totalDurationText = FormatDurationCompact(snap.TotalListeningMs);
        string playsSub = string.Format(Lang.T(StringKeys.StatsPlaysCountFormat), snap.TotalPlays);
        TxtPeriodSubtitle.Text = snap.IsFromArchiveOnly
            ? $"{periodLabel} · {Lang.T(StringKeys.StatsArchiveBadge)}"
            : periodLabel;

        bool hasData = snap.TotalPlays > 0 && (snap.TopTracks.Count > 0 || snap.TopArtists.Count > 0);
        EmptyStatePanel.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
        StatsContentPanel.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;

        _artists.Clear();
        _songs.Clear();

        if (!hasData)
        {
            PlaylistPromoBorder.Visibility = Visibility.Collapsed;
            return;
        }

        // 1. KPI Cards
        TxtKpiTime.Text = totalDurationText;
        TxtKpiTimeSub.Text = periodLabel;

        TxtKpiPlays.Text = snap.TotalPlays.ToString("N0", CultureInfo.CurrentCulture);
        int compPct = (int)Math.Round(snap.CompletionRate * 100.0);
        TxtKpiPlaysSub.Text = string.Format(Lang.T(StringKeys.StatsCompletedPctFormat), compPct);

        TxtKpiUnique.Text = $"{snap.UniqueArtistCount} / {snap.UniqueTrackCount}";
        TxtKpiUniqueSub.Text = $"{snap.UniqueArtistCount} {Lang.T(StringKeys.NavArtists).ToLowerInvariant()} · {string.Format(Lang.T(StringKeys.BrowseTracksCount), snap.UniqueTrackCount)}";

        TxtKpiPeak.Text = FormatBucketName(snap.TimeBreakdown.PeakBucket);
        UpdateTimeDistributionBar(snap.TimeBreakdown);

        // 2. Top Artists
        TxtArtistsCountBadge.Text = snap.TopArtists.Count.ToString();
        foreach (var a in snap.TopArtists)
        {
            string durStr = FormatDurationCompact(a.TotalActivePlayMs);
            string playsStr = string.Format(Lang.T(StringKeys.StatsPlaysCountFormat), a.PlayCount);
            string tracksStr = string.Format(Lang.T(StringKeys.BrowseTracksCount), a.UniqueTrackCount);

            _artists.Add(new TopArtistStatVm
            {
                Stat = a,
                Subtitle = _rankMode == StatsRankMode.PlayTime
                    ? $"{playsStr} · {tracksStr}"
                    : $"{durStr} · {tracksStr}",
                PrimaryMetricText = _rankMode == StatsRankMode.PlayTime ? durStr : playsStr,
                CoverArt = string.IsNullOrWhiteSpace(a.CoverTrackUri) ? null : _thumbCache?.TryGetCached(a.CoverTrackUri)
            });
        }

        // 3. Top Songs
        TxtSongsCountBadge.Text = snap.TopTracks.Count.ToString();
        for (int i = 0; i < snap.TopTracks.Count; i++)
        {
            var s = snap.TopTracks[i];
            string durStr = FormatDurationCompact(s.TotalActivePlayMs);
            string playsStr = string.Format(Lang.T(StringKeys.StatsPlaysCountFormat), s.PlayCount);

            _songs.Add(new TopTrackStatVm
            {
                Stat = s,
                Index = i,
                PrimaryMetricText = _rankMode == StatsRankMode.PlayTime ? durStr : playsStr,
                SecondaryMetricText = _rankMode == StatsRankMode.PlayTime ? playsStr : durStr,
                CoverArt = _thumbCache?.TryGetCached(s.Track.TrackUri)
            });
        }

        // 4. Bottom "See as a Playlist" Top 20 Card
        if (snap.TopPlaylistTracks.Count > 0)
        {
            PlaylistPromoBorder.Visibility = Visibility.Visible;
            TxtPromoTitle.Text = string.Format(Lang.T(StringKeys.StatsTop20TitleFormat), periodLabel);
            long playlistDurMs = snap.TopPlaylistTracks.Sum(t => Math.Max(0L, t.DurationMs));
            string countText = string.Format(Lang.T(StringKeys.BrowseTracksCount), snap.TopPlaylistTracks.Count);
            TxtPromoMeta.Text = $"{countText} · {BottomPlayerBar.FormatMs(playlistDurMs)} · {playsSub}";
        }
        else
        {
            PlaylistPromoBorder.Visibility = Visibility.Collapsed;
        }

        _ = LoadArtworkAsync(snap.CoverTrackUris, _coverCts.Token);
    }

    private void SyncFilterControls(ListeningStatsSnapshot snap)
    {
        _suppressControls = true;
        ToggleLastWeek.IsChecked = snap.PeriodKind == StatsPeriodKind.LastWeek;
        ToggleLast30Days.IsChecked = snap.PeriodKind == StatsPeriodKind.Last30Days;
        ToggleLastYear.IsChecked = snap.PeriodKind == StatsPeriodKind.LastYear;
        ToggleAllTime.IsChecked = snap.PeriodKind == StatsPeriodKind.AllTime;
        ToggleExcludeSkips.IsChecked = snap.ExcludeEarlySkips;
        LblRankMode.Text = snap.RankBy == StatsRankMode.PlayTime
            ? Lang.T(StringKeys.StatsRankByTime)
            : Lang.T(StringKeys.StatsRankByPlays);

        if (snap.PeriodKind == StatsPeriodKind.Month && !string.IsNullOrWhiteSpace(snap.YearMonth))
        {
            int idx = -1;
            for (int i = 1; i < CmbArchiveMonth.Items.Count; i++)
            {
                if (CmbArchiveMonth.Items[i] is ArchiveMonthComboItem item &&
                    string.Equals(item.Info.YearMonth, snap.YearMonth, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            CmbArchiveMonth.SelectedIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            CmbArchiveMonth.SelectedIndex = 0;
        }
        _suppressControls = false;
    }

    private void RebuildArchiveCombo(IReadOnlyList<ArchiveMonthInfo> months)
    {
        _suppressControls = true;
        CmbArchiveMonth.Items.Clear();
        CmbArchiveMonth.Items.Add(Lang.T(StringKeys.StatsArchivePlaceholder));

        var culture = GetActiveCulture();
        foreach (var m in months)
        {
            string monthTitle = new DateTime(m.Year, m.Month, 1).ToString("MMMM yyyy", culture);
            string playsText = string.Format(Lang.T(StringKeys.StatsPlaysCountFormat), m.TotalPlays);
            CmbArchiveMonth.Items.Add(new ArchiveMonthComboItem(m, $"{monthTitle} ({playsText})"));
        }

        CmbArchiveMonth.IsEnabled = months.Count > 0;
        if (CmbArchiveMonth.SelectedIndex < 0)
            CmbArchiveMonth.SelectedIndex = 0;
        _suppressControls = false;
    }

    private void UpdateTimeDistributionBar(TimeOfDayBreakdown b)
    {
        long sum = b.MorningMs + b.AfternoonMs + b.EveningMs + b.LateNightMs;
        if (sum <= 0)
        {
            ColMorning.Width = new GridLength(1, GridUnitType.Star);
            ColAfternoon.Width = new GridLength(1, GridUnitType.Star);
            ColEvening.Width = new GridLength(1, GridUnitType.Star);
            ColLateNight.Width = new GridLength(1, GridUnitType.Star);
            return;
        }

        ColMorning.Width = new GridLength(Math.Max(0.04, b.MorningMs / (double)sum), GridUnitType.Star);
        ColAfternoon.Width = new GridLength(Math.Max(0.04, b.AfternoonMs / (double)sum), GridUnitType.Star);
        ColEvening.Width = new GridLength(Math.Max(0.04, b.EveningMs / (double)sum), GridUnitType.Star);
        ColLateNight.Width = new GridLength(Math.Max(0.04, b.LateNightMs / (double)sum), GridUnitType.Star);
    }

    private async Task LoadArtworkAsync(IReadOnlyList<string> promoUris, CancellationToken ct)
    {
        if (_thumbCache == null) return;

        // 1. Promo 2x2 Mosaic
        var promoImgs = new List<ImageSource>(4);
        foreach (string uri in promoUris.Take(4))
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                var img = _thumbCache.TryGetCached(uri, 160) ?? await _thumbCache.GetOrLoadAsync(uri, 160, ct);
                if (img != null) promoImgs.Add(img);
            }
            catch { }
        }
        if (ct.IsCancellationRequested) return;

        if (promoImgs.Count >= 2)
        {
            PromoSingleImg.Source = null;
            PromoMosaicGrid.Visibility = Visibility.Visible;
            PromoImg0.Source = promoImgs[0];
            PromoImg1.Source = promoImgs[Math.Min(1, promoImgs.Count - 1)];
            PromoImg2.Source = promoImgs[Math.Min(2, promoImgs.Count - 1)];
            PromoImg3.Source = promoImgs[Math.Min(3, promoImgs.Count - 1)];
        }
        else
        {
            PromoMosaicGrid.Visibility = Visibility.Collapsed;
            PromoSingleImg.Source = promoImgs.Count == 1 ? promoImgs[0] : null;
        }

        // 2. Artist Row Thumbnails
        foreach (var a in _artists.ToArray())
        {
            if (ct.IsCancellationRequested) return;
            if (a.CoverArt != null || string.IsNullOrWhiteSpace(a.CoverTrackUri)) continue;
            try
            {
                var img = await _thumbCache.GetOrLoadAsync(a.CoverTrackUri, 72, ct);
                if (!ct.IsCancellationRequested && img != null)
                    a.CoverArt = img;
            }
            catch { }
        }

        // 3. Song Row Thumbnails
        foreach (var s in _songs.ToArray())
        {
            if (ct.IsCancellationRequested) return;
            if (s.CoverArt != null || string.IsNullOrWhiteSpace(s.Track.TrackUri)) continue;
            try
            {
                var img = await _thumbCache.GetOrLoadAsync(s.Track.TrackUri, 72, ct);
                if (!ct.IsCancellationRequested && img != null)
                    s.CoverArt = img;
            }
            catch { }
        }
    }

    private GeneratedMix? BuildWrappedPlaylistMix()
    {
        if (_snapshot == null || _snapshot.TopPlaylistTracks.Count == 0)
            return null;

        string periodLabel = FormatPeriodLabel(_snapshot);
        string title = string.Format(Lang.T(StringKeys.StatsTop20TitleFormat), periodLabel);
        string durText = FormatDurationCompact(_snapshot.TotalListeningMs);
        string playsText = string.Format(Lang.T(StringKeys.StatsPlaysCountFormat), _snapshot.TotalPlays);

        return new GeneratedMix
        {
            Id = $"stats-{(int)_snapshot.PeriodKind}-{_snapshot.YearMonth ?? "current"}",
            Kind = MixKind.TopStats,
            Title = title,
            Subtitle = $"{durText} · {playsText}",
            AccentHex = "#6C7CFF",
            ReasonTags = new[] { periodLabel },
            CoverTrackUris = _snapshot.CoverTrackUris,
            Tracks = _snapshot.TopPlaylistTracks,
            TrackCount = _snapshot.TopPlaylistTracks.Count,
            TotalDurationMs = _snapshot.TopPlaylistTracks.Sum(t => Math.Max(0L, t.DurationMs)),
            GeneratedUtc = DateTimeOffset.UtcNow
        };
    }

    private string FormatPeriodLabel(ListeningStatsSnapshot snap)
    {
        if (snap.PeriodKind == StatsPeriodKind.Month && !string.IsNullOrWhiteSpace(snap.YearMonth))
        {
            if (snap.YearMonth.Length == 7 &&
                int.TryParse(snap.YearMonth.AsSpan(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) &&
                int.TryParse(snap.YearMonth.AsSpan(5, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) &&
                m is >= 1 and <= 12)
            {
                return new DateTime(y, m, 1).ToString("MMMM yyyy", GetActiveCulture());
            }
            return snap.YearMonth;
        }

        return snap.PeriodKind switch
        {
            StatsPeriodKind.LastWeek => Lang.T(StringKeys.StatsPeriodLastWeek),
            StatsPeriodKind.LastYear => Lang.T(StringKeys.StatsPeriodLastYear),
            StatsPeriodKind.AllTime => Lang.T(StringKeys.StatsPeriodAllTime),
            _ => Lang.T(StringKeys.StatsPeriodLast30Days)
        };
    }

    private static CultureInfo GetActiveCulture()
    {
        string code = LanguageManager.Instance.CurrentLanguage.Code;
        return CultureInfo.GetCultureInfo(string.Equals(code, "tr", StringComparison.OrdinalIgnoreCase) ? "tr-TR" : "en-US");
    }

    private static string FormatBucketName(TimeBucket bucket) => bucket switch
    {
        TimeBucket.Morning => Lang.T(StringKeys.StatsBucketMorning),
        TimeBucket.Afternoon => Lang.T(StringKeys.StatsBucketAfternoon),
        TimeBucket.LateNight => Lang.T(StringKeys.StatsBucketLateNight),
        _ => Lang.T(StringKeys.StatsBucketEvening)
    };

    public static string FormatDurationCompact(long ms)
    {
        if (ms <= 0) return "0m";
        var ts = TimeSpan.FromMilliseconds(ms);
        if (ts.TotalHours >= 1.0)
            return $"{(int)ts.TotalHours}h {ts.Minutes:D2}m";
        int mins = (int)ts.TotalMinutes;
        if (mins >= 1)
            return $"{mins}m";
        return $"{Math.Max(1, ts.Seconds)}s";
    }

    private void PeriodChip_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressControls || sender is not FrameworkElement { Tag: string tag }) return;

        _periodKind = tag switch
        {
            "LastWeek" => StatsPeriodKind.LastWeek,
            "LastYear" => StatsPeriodKind.LastYear,
            "AllTime" => StatsPeriodKind.AllTime,
            _ => StatsPeriodKind.Last30Days
        };
        _selectedYearMonth = null;
        _ = RefreshAsync();
    }

    private void CmbArchiveMonth_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressControls) return;
        if (CmbArchiveMonth.SelectedItem is ArchiveMonthComboItem item)
        {
            _periodKind = StatsPeriodKind.Month;
            _selectedYearMonth = item.Info.YearMonth;
            _ = RefreshAsync();
        }
    }

    private void BtnRankMode_Click(object sender, RoutedEventArgs e)
    {
        _rankMode = _rankMode == StatsRankMode.PlayTime ? StatsRankMode.PlayCount : StatsRankMode.PlayTime;
        _ = RefreshAsync();
    }

    private void ToggleExcludeSkips_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControls) return;
        _excludeEarlySkips = ToggleExcludeSkips.IsChecked == true;
        _ = RefreshAsync();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void BtnSeeAsPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var mix = BuildWrappedPlaylistMix();
        if (mix != null) SeeAsPlaylistRequested?.Invoke(mix);
    }

    private void BtnPlayTop20_Click(object sender, RoutedEventArgs e)
    {
        var mix = BuildWrappedPlaylistMix();
        if (mix != null && mix.Tracks.Count > 0)
            PlayTracksRequested?.Invoke(mix.Tracks, 0, mix.Title, "Mix");
    }

    private void BtnSaveTopPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var mix = BuildWrappedPlaylistMix();
        if (mix != null) SaveAsPlaylistRequested?.Invoke(mix);
    }

    private void ArtistRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TopArtistStatVm vm })
            OpenArtistRequested?.Invoke(vm.ArtistName);
    }

    private void ArtistRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TopArtistStatVm vm, ContextMenu: ContextMenu menu })
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        menu.Items.Add(MakeItem(Lang.T(StringKeys.StatsOpenArtist), () => OpenArtistRequested?.Invoke(vm.ArtistName)));
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxStartRadio), () => ArtistRadioRequested?.Invoke(vm.ArtistName)));
    }

    private void SongRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { Tag: TopTrackStatVm vm })
        {
            var mix = BuildWrappedPlaylistMix();
            var tracks = mix?.Tracks ?? _songs.Select(s => s.Track).ToList();
            string label = mix?.Title ?? Lang.T(StringKeys.StatsTitle);
            if (tracks.Count > 0)
            {
                int idx = Math.Clamp(vm.Index, 0, tracks.Count - 1);
                PlayTracksRequested?.Invoke(tracks, idx, label, "Mix");
            }
        }
    }

    private void SongRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TopTrackStatVm vm, ContextMenu: ContextMenu menu })
        {
            e.Handled = true;
            return;
        }

        var mix = BuildWrappedPlaylistMix();
        var allTracks = mix?.Tracks ?? _songs.Select(s => s.Track).ToList();
        string label = mix?.Title ?? Lang.T(StringKeys.StatsTitle);
        var single = new[] { vm.Track };

        menu.Items.Clear();
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxPlayNow), () => PlayTracksRequested?.Invoke(allTracks, Math.Clamp(vm.Index, 0, Math.Max(0, allTracks.Count - 1)), label, "Mix")));
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxPlayNext), () => EnqueueTracksRequested?.Invoke(single, QueueInsertMode.PlayNext, label, "Mix")));
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxAppendToQueue), () => EnqueueTracksRequested?.Invoke(single, QueueInsertMode.Append, label, "Mix")));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem(Lang.T(StringKeys.CtxStartRadio), () => StartTrackRadioRequested?.Invoke(single, vm.Title, "Track")));
    }

    private static MenuItem MakeItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }
}
