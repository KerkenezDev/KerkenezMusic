using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Services;
using KerkenezMusic.UI.Ipc;
using KerkenezMusic.UI.Theme;
using Microsoft.Win32;

namespace KerkenezMusic.UI.Views;

public sealed class SettingsFolderItemVm
{
    public required WatchedFolder Folder { get; init; }
    public string Id => Folder.Id;
    public string Name => Folder.Name;
    public string Path => Folder.Path;
    public bool Recursive => Folder.Recursive;
    public bool CanEditManual => !Folder.IsFromRootScan;
    public Visibility RemoveVisibility => Folder.IsFromRootScan ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RootBadgeVisibility => Folder.IsFromRootScan ? Visibility.Visible : Visibility.Collapsed;
}

public partial class SettingsView : UserControl, ILocalizableView
{
    private sealed record CrossfeedOptionItem(string Value, string Label);
    private sealed record ResponsiveRowSpec(
        FrameworkElement Label,
        FrameworkElement Control,
        double StackThreshold,
        double SideBySideWidth,
        double StackedMaxWidth,
        bool StretchWhenStacked,
        double LabelRightMargin = 16);

    private static readonly Brush ActiveNavBg = new SolidColorBrush(Color.FromArgb(0x28, 0x6C, 0x7C, 0xFF));
    private static readonly Brush ActiveBarBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0x7C, 0xFF));
    private static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Brush ErrBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x53));

    private readonly MainWindow _mainWindow;
    private readonly NamedPipeIpcClient _ipc;
    private readonly ResponsiveRowSpec[] _responsiveRows;
    private bool _isLoading;
    private int _activeCategory;

    public SettingsView(MainWindow mainWindow, NamedPipeIpcClient ipc)
    {
        _mainWindow = mainWindow;
        _ipc = ipc;
        InitializeComponent();

        _responsiveRows =
        [
            new(WindowScalingLabel, WindowScalingControl, 540, double.NaN, double.PositiveInfinity, false),
            new(LblGradientIntensity, GradIntensityControl, 480, 210, 360, true),
            new(LblLanguage, CmbLanguage, 430, 200, 280, true),
            new(LblAudioDevice, CmbAudioDevice, 540, 280, double.PositiveInfinity, true),
            new(LblReplayGain, CmbReplayGain, 430, 170, 260, true),
            new(LblPreamp, TxtPreampDb, 340, 90, 120, false),
            new(CrossfeedLabel, CmbCrossfeed, 520, 220, 300, true),
            new(LblCrossfade, TxtCrossfadeSec, 340, 90, 120, false),
            new(TxtDefaultRootFolder, DefaultRootButtons, 460, double.NaN, double.PositiveInfinity, false, LabelRightMargin: 8),
            new(PlaylistsPathLabel, BtnOpenPlaylistsFolder, 460, double.NaN, double.PositiveInfinity, false),
            new(CacheStatsLabel, CacheStatsButtons, 560, double.NaN, double.PositiveInfinity, false),
            new(TxtTelemetryStats, TelemetryButtons, 560, double.NaN, double.PositiveInfinity, false),
            new(DaemonStatusLabel, DaemonStatusButtons, 520, double.NaN, double.PositiveInfinity, false)
        ];

        var iconFont = IconFontHelper.GetIconFontFamily();
        IcoCat0.FontFamily = iconFont;
        IcoCat1.FontFamily = iconFont;
        IcoCat2.FontFamily = iconFont;
        IcoCat3.FontFamily = iconFont;
        IcoCat4.FontFamily = iconFont;

        SliderGradIntensity.ValueChanged += (_, e) =>
            TxtGradIntensityVal.Text = $"{Math.Round(e.NewValue * 100)}%";

        SizeChanged += (_, e) => UpdateResponsiveLayout(e.NewSize.Width);
        Loaded += (_, _) => UpdateResponsiveLayout(ActualWidth);

        ApplyLocalization();
        SelectCategory(0);
    }

    public void ApplyLocalization()
    {
        LblCatInterface.Text = Lang.T(StringKeys.SettingsNavInterface);
        LblCatAudio.Text = Lang.T(StringKeys.SettingsNavAudio);
        LblCatLibrary.Text = Lang.T(StringKeys.SettingsNavLibrary);
        LblCatTray.Text = Lang.T(StringKeys.SettingsNavTray);
        LblCatDiag.Text = Lang.T(StringKeys.SettingsNavDiagnostics);

        SecInterfaceTitle.Text = Lang.T(StringKeys.SettingsSecInterface);
        LblWindowScaling.Text = Lang.T(StringKeys.SettingsWindowScaling);
        LblWidthPct.Text = Lang.T(StringKeys.SettingsWidthPct);
        LblHeightPct.Text = Lang.T(StringKeys.SettingsHeightPct);
        BtnResizeNow.Content = Lang.T(StringKeys.SettingsResizeNow);
        BtnPresetDefault.Content = Lang.T(StringKeys.SettingsPresetDefault);
        BtnPresetCompact.Content = Lang.T(StringKeys.SettingsPresetCompact);
        BtnPresetLarge.Content = Lang.T(StringKeys.SettingsPresetLarge);
        BtnPresetNearMax.Content = Lang.T(StringKeys.SettingsPresetNearMax);
        ChkCollapseSidebar.Content = Lang.T(StringKeys.SettingsCollapseSidebarDefault);
        ChkShowQueueDefault.Content = Lang.T(StringKeys.SettingsShowQueueDefault);
        ChkDynamicGradient.Content = Lang.T(StringKeys.SettingsDynamicGradient);
        LblGradientIntensity.Text = Lang.T(StringKeys.SettingsGradientIntensity);
        ChkSmoothTransition.Content = Lang.T(StringKeys.SettingsSmoothTransition);
        LblLanguage.Text = Lang.T(StringKeys.SettingsLanguage);
        BtnCreateShortcuts.Content = Lang.T(StringKeys.SettingsCreateShortcuts);

        SecAudioTitle.Text = Lang.T(StringKeys.SettingsSecAudio);
        LblAudioDevice.Text = Lang.T(StringKeys.SettingsAudioDevice);
        ChkWasapiExclusive.Content = Lang.T(StringKeys.SettingsWasapiExclusive);
        TxtWasapiNote.Text = Lang.T(StringKeys.SettingsWasapiExclusiveNote);
        LblReplayGain.Text = Lang.T(StringKeys.SettingsReplayGain);
        LblPreamp.Text = Lang.T(StringKeys.SettingsReplayGainPreamp);
        ChkPreventClipping.Content = Lang.T(StringKeys.SettingsPreventClipping);
        ChkGapless.Content = Lang.T(StringKeys.SettingsGapless);
        ChkLogVolume.Content = Lang.T(StringKeys.SettingsLogVolume);
        LblCrossfeed.Text = Lang.T(StringKeys.SettingsCrossfeed);
        TxtCrossfeedNote.Text = Lang.T(StringKeys.SettingsCrossfeedNote);
        PopulateCrossfeedOptions();
        LblCrossfade.Text = Lang.T(StringKeys.SettingsCrossfade);

        SecLibraryTitle.Text = Lang.T(StringKeys.SettingsSecLibrary);
        LblDefaultRootTitle.Text = Lang.T(StringKeys.SettingsDefaultRootFolder);
        LblDefaultRootDesc.Text = Lang.T(StringKeys.SettingsDefaultRootFolderDesc);
        BtnBrowseRootFolder.Content = Lang.T(StringKeys.SettingsBrowse);
        BtnClearRootFolder.Content = Lang.T(StringKeys.SettingsClear);
        LblWatchedFoldersSub.Text = Lang.T(StringKeys.SettingsWatchedFolders);
        BtnSettingsAddFolder.Content = "+ " + Lang.T(StringKeys.NavAddFolder);
        ChkAutoWatch.Content = Lang.T(StringKeys.SettingsAutoWatch);
        LblPlaylistsPathTitle.Text = Lang.T(StringKeys.SettingsPlaylistsLocation);
        BtnOpenPlaylistsFolder.Content = Lang.T(StringKeys.SettingsOpenFolder);
        LblCacheTitle.Text = Lang.T(StringKeys.SettingsCacheStats);
        BtnRebuildIndex.Content = Lang.T(StringKeys.SettingsRebuildIndex);
        BtnClearThumbs.Content = Lang.T(StringKeys.SettingsClearThumbCache);
        LblSecRecommendations.Text = Lang.T(StringKeys.SettingsSecRecommendations);
        ChkEnableTelemetry.Content = Lang.T(StringKeys.SettingsEnableTelemetry);
        ChkEnableSonicAnalysis.Content = Lang.T(StringKeys.SettingsEnableSonicAnalysis);
        ChkAutoRadioEnd.Content = Lang.T(StringKeys.SettingsAutoRadioEnd);
        BtnReanalyzeSonic.Content = Lang.T(StringKeys.SettingsReanalyzeSonic);
        BtnClearHistory.Content = Lang.T(StringKeys.SettingsClearHistory);

        SecTrayTitle.Text = Lang.T(StringKeys.SettingsSecTrayDaemon);
        ChkKeepPlayingTray.Content = Lang.T(StringKeys.SettingsKeepPlayingInTray);
        ChkStartWithWindows.Content = Lang.T(StringKeys.SettingsStartWithWindows);
        ChkEnableSmtc.Content = Lang.T(StringKeys.SettingsEnableSmtc);
        ChkEnableNotifs.Content = Lang.T(StringKeys.SettingsEnableNotifications);
        LblDaemonStatus.Text = Lang.T(StringKeys.SettingsDaemonStatus);
        BtnRestartDaemon.Content = Lang.T(StringKeys.SettingsDaemonRestart);
        BtnStopDaemon.Content = Lang.T(StringKeys.SettingsDaemonStop);

        SecDiagTitle.Text = Lang.T(StringKeys.SettingsSecDiagnostics);
        BtnOpenAppData.Content = Lang.T(StringKeys.SettingsOpenAppData);
        BtnViewLogs.Content = Lang.T(StringKeys.SettingsViewLiveLogs);

        BtnResetDefaults.Content = Lang.T(StringKeys.SettingsResetDefaults);
        BtnSaveSettings.Content = Lang.T(StringKeys.SettingsSave);
    }

    public void ScrollToSection(string? section)
    {
        if (string.Equals(section, "Library", StringComparison.OrdinalIgnoreCase))
            SelectCategory(2);
    }

    private void CategoryNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tagStr } && int.TryParse(tagStr, out int idx))
            SelectCategory(idx);
    }

    private void SelectCategory(int index)
    {
        _activeCategory = index;
        StackPanel[] pages = { PageInterface, PageAudio, PageLibrary, PageTray, PageDiagnostics };
        Button[] navs = { NavInterface, NavAudio, NavLibrary, NavTray, NavDiagnostics };
        Border[] bars = { BarCat0, BarCat1, BarCat2, BarCat3, BarCat4 };

        for (int i = 0; i < pages.Length; i++)
        {
            bool active = i == index;
            pages[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            navs[i].Background = active ? ActiveNavBg : Brushes.Transparent;
            bars[i].Background = active ? ActiveBarBrush : Brushes.Transparent;
        }
    }

    private void UpdateResponsiveLayout(double totalWidth)
    {
        if (double.IsNaN(totalWidth) || totalWidth <= 0)
            return;

        bool compactNav = totalWidth < 740;
        Button[] navs = { NavInterface, NavAudio, NavLibrary, NavTray, NavDiagnostics };
        Border[] bars = { BarCat0, BarCat1, BarCat2, BarCat3, BarCat4 };

        if (compactNav)
        {
            NavCol.Width = new GridLength(0);
            Grid.SetRow(NavBorder, 0);
            Grid.SetRowSpan(NavBorder, 1);
            Grid.SetColumn(NavBorder, 0);
            Grid.SetColumnSpan(NavBorder, 2);
            NavBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            NavBorder.Padding = new Thickness(14, 8, 14, 6);

            NavPanel.Orientation = Orientation.Horizontal;
            NavPanel.ItemWidth = double.NaN;

            Grid.SetRow(DetailScroll, 1);
            Grid.SetRowSpan(DetailScroll, 1);
            Grid.SetColumn(DetailScroll, 0);
            Grid.SetColumnSpan(DetailScroll, 2);
            DetailScroll.Padding = totalWidth < 500
                ? new Thickness(14, 14, 14, 16)
                : new Thickness(20, 16, 20, 18);

            for (int i = 0; i < navs.Length; i++)
            {
                navs[i].Height = 30;
                navs[i].Padding = new Thickness(10, 0, 10, 0);
                navs[i].Margin = new Thickness(0, 0, 6, 4);
                bars[i].Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            NavCol.Width = new GridLength(188);
            Grid.SetRow(NavBorder, 0);
            Grid.SetRowSpan(NavBorder, 2);
            Grid.SetColumn(NavBorder, 0);
            Grid.SetColumnSpan(NavBorder, 1);
            NavBorder.BorderThickness = new Thickness(0, 0, 1, 0);
            NavBorder.Padding = new Thickness(10, 14, 10, 14);

            NavPanel.Orientation = Orientation.Vertical;
            NavPanel.ItemWidth = 168;

            Grid.SetRow(DetailScroll, 0);
            Grid.SetRowSpan(DetailScroll, 2);
            Grid.SetColumn(DetailScroll, 1);
            Grid.SetColumnSpan(DetailScroll, 1);
            DetailScroll.Padding = new Thickness(24, 20, 24, 20);

            for (int i = 0; i < navs.Length; i++)
            {
                navs[i].Height = 34;
                navs[i].Padding = new Thickness(8, 0, 8, 0);
                navs[i].Margin = i < navs.Length - 1 ? new Thickness(0, 0, 0, 3) : new Thickness(0);
                bars[i].Visibility = Visibility.Visible;
            }
        }

        double availablePaneWidth = compactNav ? totalWidth : Math.Max(0, totalWidth - 188);
        double detailWidth = Math.Min(760, Math.Max(0, availablePaneWidth - (DetailScroll.Padding.Left + DetailScroll.Padding.Right + 14)));

        foreach (var row in _responsiveRows)
        {
            bool stacked = detailWidth < row.StackThreshold;
            if (stacked)
            {
                Grid.SetRow(row.Label, 0);
                Grid.SetColumn(row.Label, 0);
                Grid.SetColumnSpan(row.Label, 2);
                row.Label.Margin = new Thickness(0, 0, 0, 8);

                Grid.SetRow(row.Control, 1);
                Grid.SetColumn(row.Control, 0);
                Grid.SetColumnSpan(row.Control, 2);
                row.Control.MaxWidth = row.StackedMaxWidth;

                if (row.StretchWhenStacked)
                {
                    row.Control.HorizontalAlignment = HorizontalAlignment.Stretch;
                    row.Control.Width = double.NaN;
                }
                else
                {
                    row.Control.HorizontalAlignment = HorizontalAlignment.Left;
                    row.Control.Width = row.SideBySideWidth;
                }
            }
            else
            {
                Grid.SetRow(row.Label, 0);
                Grid.SetColumn(row.Label, 0);
                Grid.SetColumnSpan(row.Label, 1);
                row.Label.Margin = new Thickness(0, 0, row.LabelRightMargin, 0);

                Grid.SetRow(row.Control, 0);
                Grid.SetColumn(row.Control, 1);
                Grid.SetColumnSpan(row.Control, 1);
                row.Control.MaxWidth = double.PositiveInfinity;
                row.Control.HorizontalAlignment = HorizontalAlignment.Right;
                row.Control.Width = double.IsNaN(row.SideBySideWidth)
                    ? double.NaN
                    : Math.Min(row.SideBySideWidth, Math.Max(120, detailWidth * 0.48));
            }
        }

        bool compactFooter = totalWidth < 440;
        if (compactFooter)
        {
            FooterBorder.Padding = new Thickness(14, 9, 14, 9);
            Grid.SetRow(TxtSaveStatus, 0);
            Grid.SetColumn(TxtSaveStatus, 0);
            Grid.SetColumnSpan(TxtSaveStatus, 2);
            TxtSaveStatus.Margin = new Thickness(0, 0, 0, 6);

            Grid.SetRow(FooterButtons, 1);
            Grid.SetColumn(FooterButtons, 0);
            Grid.SetColumnSpan(FooterButtons, 2);
            FooterButtons.HorizontalAlignment = HorizontalAlignment.Right;
        }
        else
        {
            FooterBorder.Padding = new Thickness(24, 11, 24, 11);
            Grid.SetRow(TxtSaveStatus, 0);
            Grid.SetColumn(TxtSaveStatus, 0);
            Grid.SetColumnSpan(TxtSaveStatus, 1);
            TxtSaveStatus.Margin = new Thickness(0, 0, 12, 0);

            Grid.SetRow(FooterButtons, 0);
            Grid.SetColumn(FooterButtons, 1);
            Grid.SetColumnSpan(FooterButtons, 1);
            FooterButtons.HorizontalAlignment = HorizontalAlignment.Right;
        }
    }

    public async Task RefreshFromDaemonAsync()
    {
        _isLoading = true;
        try
        {
            var settings = await _ipc.SendAsync<AppSettings>(IpcCommands.GetSettings) ?? _mainWindow.Settings;
            var devices = await _ipc.SendAsync<List<AudioDeviceInfo>>(IpcCommands.GetAudioDevices) ?? new();
            var folders = await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.GetFolders) ?? new();
            var stats = await _ipc.SendAsync<CacheStatsInfo>(IpcCommands.GetCacheStats);
            var diag = await _ipc.SendAsync<DaemonDiagnostics>(IpcCommands.GetDaemonDiagnostics);

            PopulateLanguages(settings.Language);

            TxtWidthPct.Text = Math.Round(settings.WindowWidthScale * 100).ToString(CultureInfo.InvariantCulture);
            TxtHeightPct.Text = Math.Round(settings.WindowHeightScale * 100).ToString(CultureInfo.InvariantCulture);
            UpdatePixelPreview();

            ChkCollapseSidebar.IsChecked = settings.CollapseSidebarByDefault;
            ChkShowQueueDefault.IsChecked = settings.ShowQueuePanelByDefault;
            ChkDynamicGradient.IsChecked = settings.EnableDynamicGradient;
            SliderGradIntensity.Value = settings.GradientIntensity;
            TxtGradIntensityVal.Text = $"{Math.Round(settings.GradientIntensity * 100)}%";
            ChkSmoothTransition.IsChecked = settings.SmoothGradientTransition;

            CmbAudioDevice.ItemsSource = devices;
            CmbAudioDevice.SelectedValue = settings.AudioDeviceId;
            if (CmbAudioDevice.SelectedIndex < 0 && devices.Count > 0) CmbAudioDevice.SelectedIndex = 0;

            ChkWasapiExclusive.IsChecked = settings.WasapiExclusive;
            CmbReplayGain.ItemsSource = new[] { "Off", "Track", "Album" };
            CmbReplayGain.SelectedItem = settings.ReplayGainMode;
            TxtPreampDb.Text = settings.ReplayGainPreampDb.ToString("0.#", CultureInfo.InvariantCulture);
            ChkPreventClipping.IsChecked = settings.PreventClipping;
            ChkGapless.IsChecked = settings.GaplessPlayback;
            ChkLogVolume.IsChecked = settings.LogarithmicVolume;
            PopulateCrossfeedOptions(settings.CrossfeedMode);
            TxtCrossfadeSec.Text = settings.CrossfadeSeconds.ToString("0.#", CultureInfo.InvariantCulture);

            TxtDefaultRootFolder.Text = settings.DefaultLibraryRootFolder;
            FoldersSettingsList.ItemsSource = folders.Select(f => new SettingsFolderItemVm { Folder = f }).ToList();
            ChkAutoWatch.IsChecked = settings.AutoWatchFolders;
            TxtPlaylistsPath.Text = AppPaths.Default.PlaylistsFolder;
            if (stats != null)
            {
                double dbMb = stats.MetadataDbBytes / (1024.0 * 1024.0);
                double thMb = stats.ThumbCacheBytes / (1024.0 * 1024.0);
                TxtCacheStats.Text = $"{stats.IndexedTrackCount} tracks indexed ({dbMb:0.00} MB) • {stats.ThumbFileCount} cached covers ({thMb:0.00} MB)";
            }

            ChkEnableTelemetry.IsChecked = settings.EnableListeningTelemetry;
            ChkEnableSonicAnalysis.IsChecked = settings.EnableSonicAnalysis;
            ChkAutoRadioEnd.IsChecked = settings.AutoRadioOnQueueEnd;
            var telStats = await _ipc.SendAsync<TasteInsights>(IpcCommands.GetTelemetryStats);
            if (telStats != null)
            {
                string runningSuffix = telStats.IsSonicAnalysisRunning ? " (analyzing...)" : "";
                TxtTelemetryStats.Text = $"{telStats.TotalPlayEvents} events • {telStats.LearnedTrackCount} tracks learned • {telStats.AnalyzedTrackCount}/{telStats.TotalLibraryTrackCount} sonic-indexed{runningSuffix}";
            }

            ChkKeepPlayingTray.IsChecked = settings.KeepPlayingInTray;
            ChkStartWithWindows.IsChecked = settings.StartDaemonWithWindows;
            ChkEnableSmtc.IsChecked = settings.EnableSmtc;
            ChkEnableNotifs.IsChecked = settings.EnableTrackNotifications;

            TxtAppVersion.Text = $"{Lang.T(StringKeys.SettingsAppVersion)}: {settings.AppVersion}";
            if (diag != null)
            {
                TxtDaemonStatus.Text = $"Running (PID {diag.ProcessId} • {diag.WorkingSetMb:0.0} MB RAM)";
                TxtEngineVersion.Text = $"{Lang.T(StringKeys.SettingsLibMpvVersion)}: {diag.LibMpvVersion}";
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Failed loading settings: {ex.Message}", isError: true);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void SetStatus(string message, bool isError = false)
    {
        TxtSaveStatus.Foreground = isError ? ErrBrush : OkBrush;
        TxtSaveStatus.Text = message;
    }

    private void PopulateCrossfeedOptions(string? selectedValue = null)
    {
        string target = selectedValue ?? (CmbCrossfeed.SelectedValue as string) ?? "Off";
        var options = new[]
        {
            new CrossfeedOptionItem("Off", Lang.T(StringKeys.SettingsCrossfeedOff)),
            new CrossfeedOptionItem("Default", Lang.T(StringKeys.SettingsCrossfeedDefault)),
            new CrossfeedOptionItem("Cmoy", Lang.T(StringKeys.SettingsCrossfeedCmoy)),
            new CrossfeedOptionItem("JanMeier", Lang.T(StringKeys.SettingsCrossfeedJanMeier))
        };
        CmbCrossfeed.ItemsSource = options;
        CmbCrossfeed.SelectedValue = target;
        if (CmbCrossfeed.SelectedIndex < 0) CmbCrossfeed.SelectedIndex = 0;
    }

    private void PopulateLanguages(string activeCode)
    {
        CmbLanguage.Items.Clear();
        foreach (var l in LanguageManager.Instance.AvailableLanguages)
            CmbLanguage.Items.Add(l);
        string target = string.IsNullOrWhiteSpace(activeCode) ? LanguageManager.Instance.CurrentLanguage.Code : activeCode;
        var match = LanguageManager.Instance.AvailableLanguages.FirstOrDefault(l => l.Code.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (match != null) CmbLanguage.SelectedItem = match;
    }

    private (double w, double h) ParseScaleInputs()
    {
        double w = double.TryParse(TxtWidthPct.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var wp) ? wp / 100.0 : 0.60;
        double h = double.TryParse(TxtHeightPct.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var hp) ? hp / 100.0 : 0.56;
        return (Math.Clamp(w, 0.30, 1.0), Math.Clamp(h, 0.30, 1.0));
    }

    private void UpdatePixelPreview()
    {
        var (w, h) = ParseScaleInputs();
        var work = _mainWindow.GetActiveMonitorWorkAreaDip();
        TxtPixelPreview.Text = $"{Math.Round(work.Width * w)} × {Math.Round(work.Height * h)} px";
    }

    private void WindowScaleInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_isLoading) UpdatePixelPreview();
    }

    private void SetPreset(double wPct, double hPct)
    {
        TxtWidthPct.Text = wPct.ToString(CultureInfo.InvariantCulture);
        TxtHeightPct.Text = hPct.ToString(CultureInfo.InvariantCulture);
        UpdatePixelPreview();
        _mainWindow.ApplyWindowScaling(wPct / 100.0, hPct / 100.0, centerOnMonitor: true);
    }

    private void BtnPresetDefault_Click(object sender, RoutedEventArgs e) => SetPreset(60, 56);
    private void BtnPresetCompact_Click(object sender, RoutedEventArgs e) => SetPreset(50, 50);
    private void BtnPresetLarge_Click(object sender, RoutedEventArgs e) => SetPreset(75, 70);
    private void BtnPresetNearMax_Click(object sender, RoutedEventArgs e) => SetPreset(95, 90);

    private void BtnResizeNow_Click(object sender, RoutedEventArgs e)
    {
        var (w, h) = ParseScaleInputs();
        _mainWindow.ApplyWindowScaling(w, h, centerOnMonitor: true);
    }

    private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (CmbLanguage.SelectedItem is ILanguage lang)
            LanguageManager.Instance.SetLanguage(lang.Code);
    }

    private void BtnCreateShortcuts_Click(object sender, RoutedEventArgs e)
    {
        bool ok = ShortcutService.CreateShortcuts(true, true);
        SetStatus(ok ? "Desktop & Start Menu shortcuts created." : "Failed creating shortcuts.", !ok);
    }

    private async void BtnBrowseRootFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFolderDialog { Title = Lang.T(StringKeys.SettingsDefaultRootFolder), Multiselect = false };
            if (dlg.ShowDialog(_mainWindow) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                SetStatus("Scanning subfolders...");
                await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.SetDefaultLibraryRoot, dlg.FolderName);
                await RefreshFromDaemonAsync();
                SetStatus("Default root folder scanned.");
            }
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void BtnClearRootFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.SetDefaultLibraryRoot, "");
            await RefreshFromDaemonAsync();
            SetStatus("Default root folder cleared.");
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void BtnSettingsAddFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _mainWindow.AddWatchedFolderInteractiveAsync();
            await RefreshFromDaemonAsync();
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void FolderRecursive_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is CheckBox cb && cb.Tag is SettingsFolderItemVm vm && vm.CanEditManual)
            {
                await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.SetFolderRecursive, new SetFolderRecursiveRequest(vm.Id, cb.IsChecked == true));
                await RefreshFromDaemonAsync();
            }
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void FolderRemove_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: SettingsFolderItemVm vm } && vm.CanEditManual)
            {
                await _ipc.SendAsync<List<WatchedFolder>>(IpcCommands.RemoveFolder, vm.Id);
                await RefreshFromDaemonAsync();
            }
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private void BtnOpenPlaylistsFolder_Click(object sender, RoutedEventArgs e)
    {
        AppPaths.Default.EnsureDirectories();
        Process.Start(new ProcessStartInfo { FileName = AppPaths.Default.PlaylistsFolder, UseShellExecute = true });
    }

    private async void BtnRebuildIndex_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TxtCacheStats.Text = "Rebuilding index...";
            await _ipc.SendAsync<CacheStatsInfo>(IpcCommands.RebuildIndex);
            await RefreshFromDaemonAsync();
            SetStatus("Index rebuilt.");
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void BtnClearThumbs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _mainWindow.ThumbCache.Clear();
            await _ipc.SendAsync<CacheStatsInfo>(IpcCommands.ClearThumbCache);
            await RefreshFromDaemonAsync();
            SetStatus("Thumbnail cache cleared.");
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void BtnRestartDaemon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            try { await _ipc.SendAsync<bool>(IpcCommands.ShutdownDaemon); } catch { }
            await Task.Delay(500);
            await _ipc.ConnectAndEnsureDaemonAsync();
            await RefreshFromDaemonAsync();
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void BtnStopDaemon_Click(object sender, RoutedEventArgs e)
    {
        try { await _ipc.SendAsync<bool>(IpcCommands.ShutdownDaemon); } catch { }
        TxtDaemonStatus.Text = "Stopped";
    }

    private void BtnOpenAppData_Click(object sender, RoutedEventArgs e)
    {
        AppPaths.Default.EnsureDirectories();
        Process.Start(new ProcessStartInfo { FileName = AppPaths.Default.AppDataFolder, UseShellExecute = true });
    }

    private void BtnViewLogs_Click(object sender, RoutedEventArgs e)
    {
        var win = new LiveLogsWindow(_ipc) { Owner = _mainWindow };
        win.Show();
    }

    private async void BtnResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var def = AppSettings.CreateDefault();
            await _ipc.SendAsync<AppSettings>(IpcCommands.SaveSettings, def);
            await RefreshFromDaemonAsync();
            SetStatus(Lang.T(StringKeys.SettingsSavedToast));
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }


    private async void BtnReanalyzeSonic_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _ipc.SendAsync<bool>(IpcCommands.ReanalyzeSonicFeatures);
            await RefreshFromDaemonAsync();
            SetStatus("Sonic re-analysis queued in background.");
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }

    private async void BtnClearHistory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (MessageBox.Show(
                _mainWindow,
                Lang.T(StringKeys.SettingsClearHistoryConfirm),
                Lang.T(StringKeys.SettingsClearHistory),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            await _ipc.SendAsync<bool>(IpcCommands.ClearListeningHistory);
            await RefreshFromDaemonAsync();
            SetStatus("Listening history cleared.");
        }
        catch (Exception ex) { SetStatus(ex.Message, isError: true); }
    }

    private async void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var (w, h) = ParseScaleInputs();
            var s = _mainWindow.Settings.Clone();
            s.WindowWidthScale = w;
            s.WindowHeightScale = h;
            s.CollapseSidebarByDefault = ChkCollapseSidebar.IsChecked == true;
            s.ShowQueuePanelByDefault = ChkShowQueueDefault.IsChecked == true;
            s.EnableDynamicGradient = ChkDynamicGradient.IsChecked == true;
            s.GradientIntensity = SliderGradIntensity.Value;
            s.SmoothGradientTransition = ChkSmoothTransition.IsChecked == true;
            s.Language = (CmbLanguage.SelectedItem as ILanguage)?.Code ?? LanguageManager.Instance.CurrentLanguage.Code;

            s.AudioDeviceId = CmbAudioDevice.SelectedValue as string ?? "auto";
            s.WasapiExclusive = ChkWasapiExclusive.IsChecked == true;
            s.ReplayGainMode = CmbReplayGain.SelectedItem as string ?? "Off";
            s.ReplayGainPreampDb = double.TryParse(TxtPreampDb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pa) ? pa : 0.0;
            s.PreventClipping = ChkPreventClipping.IsChecked == true;
            s.GaplessPlayback = ChkGapless.IsChecked == true;
            s.LogarithmicVolume = ChkLogVolume.IsChecked == true;
            s.CrossfeedMode = CmbCrossfeed.SelectedValue as string ?? "Off";
            s.CrossfadeSeconds = double.TryParse(TxtCrossfadeSec.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cf) ? cf : 0.0;

            s.DefaultLibraryRootFolder = TxtDefaultRootFolder.Text.Trim();
            s.AutoWatchFolders = ChkAutoWatch.IsChecked == true;
            s.EnableListeningTelemetry = ChkEnableTelemetry.IsChecked == true;
            s.EnableSonicAnalysis = ChkEnableSonicAnalysis.IsChecked == true;
            s.AutoRadioOnQueueEnd = ChkAutoRadioEnd.IsChecked == true;

            s.KeepPlayingInTray = ChkKeepPlayingTray.IsChecked == true;
            s.StartDaemonWithWindows = ChkStartWithWindows.IsChecked == true;
            s.EnableSmtc = ChkEnableSmtc.IsChecked == true;
            s.EnableTrackNotifications = ChkEnableNotifs.IsChecked == true;

            UninstallRegistrationService.SetStartWithWindows(s.StartDaemonWithWindows);
            await _ipc.SendAsync<AppSettings>(IpcCommands.SaveSettings, s);
            SetStatus(Lang.T(StringKeys.SettingsSavedToast));
        }
        catch (Exception ex) { SetStatus($"Failed saving settings: {ex.Message}", isError: true); }
    }
}
