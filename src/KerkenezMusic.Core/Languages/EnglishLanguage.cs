namespace KerkenezMusic.Core.Languages;

public sealed class EnglishLanguage : BaseLanguage
{
    public override string Code => "en";
    public override string Name => "English";
    public override string EnglishName => "English";
    public override string FlagEmoji => "🇬🇧";

    protected override void InitTranslations()
    {
        Set(StringKeys.AppTitle, "Kerkenez Music");
        Set(StringKeys.NavFolders, "Folders");
        Set(StringKeys.NavPlaylists, "Playlists");
        Set(StringKeys.NavMixes, "Mixes");
        Set(StringKeys.NavAlbums, "Albums");
        Set(StringKeys.NavArtists, "Artists");
        Set(StringKeys.NavStats, "Stats");
        Set(StringKeys.NavSettings, "Settings");
        Set(StringKeys.NavAddFolder, "Add Folder");
        Set(StringKeys.NavSetRootFolder, "Set Root Folder...");
        Set(StringKeys.NavNewPlaylist, "New Playlist");
        Set(StringKeys.NavToggleSidebarTooltip, "Toggle Sidebar (Ctrl+B)");

        Set(StringKeys.TopSearchPlaceholder, "Search tracks, artists, albums (Ctrl+F)...");
        Set(StringKeys.TopSearchAllLocal, "All Library");
        Set(StringKeys.TopSortBy, "Sort");
        Set(StringKeys.TopPlayAll, "Play All");
        Set(StringKeys.TopShuffle, "Shuffle");
        Set(StringKeys.TopMixIntoQueue, "Mix Into Queue");
        Set(StringKeys.TopQueueToggle, "Queue (Ctrl+Q)");
        Set(StringKeys.TopSelectedCount, "{0} selected");
        Set(StringKeys.SelectionClearTooltip, "Clear selection");
        Set(StringKeys.PlaylistFavorites, "Favorites");
        Set(StringKeys.FavoriteAddTooltip, "Add to Favorites");
        Set(StringKeys.FavoriteRemoveTooltip, "Remove from Favorites");

        Set(StringKeys.SortTrackNumber, "Track #");
        Set(StringKeys.SortTitle, "Title");
        Set(StringKeys.SortArtist, "Artist");
        Set(StringKeys.SortAlbum, "Album");
        Set(StringKeys.SortDuration, "Duration");
        Set(StringKeys.SortDateAdded, "Date Added");
        Set(StringKeys.SortName, "Name");
        Set(StringKeys.SortTrackCount, "Track Count");
        Set(StringKeys.SortYear, "Year");

        Set(StringKeys.BrowseSearchAlbums, "Search albums, artists, genres...");
        Set(StringKeys.BrowseSearchArtists, "Search artists, albums, genres...");
        Set(StringKeys.BrowseFilters, "Filters");
        Set(StringKeys.BrowseClearFilters, "Clear");
        Set(StringKeys.BrowseFilterFolders, "Folders");
        Set(StringKeys.BrowseFilterPlaylists, "Playlists");
        Set(StringKeys.BrowseFilterGenres, "Genres");
        Set(StringKeys.BrowseNoGenres, "No genre metadata in current selection");
        Set(StringKeys.BrowseAllLibrary, "Full Library");
        Set(StringKeys.BrowseFiltered, "Filtered");
        Set(StringKeys.BrowseEmptyAlbums, "No albums match the current filters.");
        Set(StringKeys.BrowseEmptyArtists, "No artists match the current filters.");
        Set(StringKeys.BrowseUnknownAlbum, "Unknown Album");
        Set(StringKeys.BrowseUnknownArtist, "Unknown Artist");
        Set(StringKeys.BrowseVariousArtists, "Various Artists");
        Set(StringKeys.BrowseTracksCount, "{0} tracks");
        Set(StringKeys.BrowseAlbumsCount, "{0} albums");
        Set(StringKeys.BrowseArtistsCount, "{0} artists");
        Set(StringKeys.BrowseBackToAlbums, "Albums");
        Set(StringKeys.BrowseBackToArtists, "Artists");

        Set(StringKeys.ColTitle, "Title");
        Set(StringKeys.ColArtist, "Artist");
        Set(StringKeys.ColAlbum, "Album");
        Set(StringKeys.ColDuration, "Duration");
        Set(StringKeys.ColFormat, "Format");
        Set(StringKeys.TrackUnavailable, "Unavailable");

        Set(StringKeys.CtxPlayNow, "Play Now");
        Set(StringKeys.CtxPlayNext, "Play Next");
        Set(StringKeys.CtxAppendToQueue, "Append to Queue");
        Set(StringKeys.CtxMixAndShuffle, "Mix & Shuffle Into Queue");
        Set(StringKeys.CtxStartRadio, "Start Radio");
        Set(StringKeys.CtxAddToPlaylist, "Add to Playlist");
        Set(StringKeys.CtxAddToFavorites, "Add to Favorites");
        Set(StringKeys.CtxRemoveFromFavorites, "Remove from Favorites");
        Set(StringKeys.CtxSaveFolderAsPlaylist, "Save Folder as Playlist");
        Set(StringKeys.CtxRemoveFromPlaylist, "Remove from Playlist");
        Set(StringKeys.CtxDeduplicate, "Deduplicate Tracks");
        Set(StringKeys.CtxRelinkFile, "Relink Missing File...");
        Set(StringKeys.CtxPruneUnavailable, "Prune Unavailable Tracks");
        Set(StringKeys.CtxImportM3u, "Import M3U / M3U8...");
        Set(StringKeys.CtxExportM3u, "Export M3U8...");
        Set(StringKeys.CtxRenamePlaylist, "Rename Playlist...");
        Set(StringKeys.CtxDuplicatePlaylist, "Duplicate Playlist...");
        Set(StringKeys.CtxDeletePlaylist, "Delete Playlist");
        Set(StringKeys.CtxRemoveFolder, "Remove Watched Folder");
        Set(StringKeys.CtxRescanFolder, "Rescan Folder");

        Set(StringKeys.QueueTitle, "Playback Queue");
        Set(StringKeys.QueueEmpty, "Queue is empty. Pick a folder or playlist to start playing.");
        Set(StringKeys.QueueActiveSources, "Active Sources");
        Set(StringKeys.QueueSaveAsPlaylist, "Save Queue as Playlist");
        Set(StringKeys.QueueShuffleRemaining, "Shuffle Remaining");
        Set(StringKeys.QueueClearUpcoming, "Clear Upcoming");
        Set(StringKeys.QueueMovePlayNext, "Move to Play Next");
        Set(StringKeys.QueueRemoveEntry, "Remove from Queue");
        Set(StringKeys.QueueRemoveSource, "Remove Entire Source from Queue");
        Set(StringKeys.QueueAutoRadioTooltip, "Auto-Radio: continue with similar tracks when queue ends");

        Set(StringKeys.MixesRefresh, "Refresh Mixes");
        Set(StringKeys.MixesSaveAsPlaylist, "Save Mix as Playlist");
        Set(StringKeys.MixesDaylistMorning, "Morning Daylist");
        Set(StringKeys.MixesDaylistAfternoon, "Afternoon Daylist");
        Set(StringKeys.MixesDaylistEvening, "Evening Daylist");
        Set(StringKeys.MixesDaylistLateNight, "Late Night Daylist");
        Set(StringKeys.MixesDailyMixTitle, "Daily Mix {0}");
        Set(StringKeys.MixesRediscoverTitle, "Rediscover");
        Set(StringKeys.MixesEmpty, "Add a music folder to start generating personalized mixes.");
        Set(StringKeys.MixesTasteInsights, "Taste Insights");
        Set(StringKeys.MixesTopArtists, "Top Artists");
        Set(StringKeys.MixesTopGenres, "Top Genres");

        Set(StringKeys.StatsTitle, "Listening Stats");
        Set(StringKeys.StatsPeriodLastWeek, "Last 7 Days");
        Set(StringKeys.StatsPeriodLast30Days, "Last 30 Days");
        Set(StringKeys.StatsPeriodLastYear, "Last Year");
        Set(StringKeys.StatsPeriodAllTime, "All Time");
        Set(StringKeys.StatsArchivePlaceholder, "Monthly Archive");
        Set(StringKeys.StatsRankByTime, "By Time");
        Set(StringKeys.StatsRankByPlays, "By Plays");
        Set(StringKeys.StatsExcludeSkips, "Hide Skips");
        Set(StringKeys.StatsKpiTotalTime, "Listening Time");
        Set(StringKeys.StatsKpiTotalPlays, "Total Plays");
        Set(StringKeys.StatsKpiUniqueLibrary, "Explored");
        Set(StringKeys.StatsKpiPeakTime, "Peak Vibe");
        Set(StringKeys.StatsTopArtists, "Most Listened Artists");
        Set(StringKeys.StatsTopSongs, "Most Listened Songs");
        Set(StringKeys.StatsSeeAsPlaylist, "See as a Playlist");
        Set(StringKeys.StatsPlayTop20, "Play Top 20");
        Set(StringKeys.StatsSaveTopPlaylist, "Save as Playlist");
        Set(StringKeys.StatsTop20Badge, "TOP 20 WRAPPED");
        Set(StringKeys.StatsTop20TitleFormat, "Top 20 · {0}");
        Set(StringKeys.StatsEmptyTitle, "No listening data for this period yet.");
        Set(StringKeys.StatsEmptySubtitle, "Play a few tracks and your Wrapped stats, top artists, and Top 20 playlist will appear here.");
        Set(StringKeys.StatsPlaysCountFormat, "{0} plays");
        Set(StringKeys.StatsCompletedPctFormat, "{0}% completed");
        Set(StringKeys.StatsArchiveBadge, "Monthly Archive");
        Set(StringKeys.StatsBackToStats, "Stats");
        Set(StringKeys.StatsOpenArtist, "Open Artist");
        Set(StringKeys.StatsBucketMorning, "Morning");
        Set(StringKeys.StatsBucketAfternoon, "Afternoon");
        Set(StringKeys.StatsBucketEvening, "Evening");
        Set(StringKeys.StatsBucketLateNight, "Late Night");

        Set(StringKeys.SettingsSecRecommendations, "Mixes, Telemetry & Sonic Analysis");
        Set(StringKeys.SettingsEnableTelemetry, "Enable local listening telemetry (powers Daily Mixes, Daylist & Radio)");
        Set(StringKeys.SettingsEnableSonicAnalysis, "Analyze audio mood & tempo in background (idle CPU)");
        Set(StringKeys.SettingsAutoRadioEnd, "Auto-Radio: continue playing similar tracks when queue ends");
        Set(StringKeys.SettingsReanalyzeSonic, "Re-analyze Audio");
        Set(StringKeys.SettingsClearHistory, "Reset Listening History");
        Set(StringKeys.SettingsClearHistoryConfirm, "Erase all recorded listening telemetry and reset taste weights?");

        Set(StringKeys.PlayerIdleTitle, "Nothing Playing");
        Set(StringKeys.PlayerIdleSubtitle, "Select a track to begin");
        Set(StringKeys.PlayerExpandTooltip, "Open Expanded Now Playing View (Ctrl+E)");
        Set(StringKeys.PlayerCollapseTooltip, "Close Expanded View (Esc)");
        Set(StringKeys.PlayerRepeatOff, "Repeat: Off");
        Set(StringKeys.PlayerRepeatAll, "Repeat: All");
        Set(StringKeys.PlayerRepeatOne, "Repeat: One");

        Set(StringKeys.NowPlayingTechnicalDetails, "Track & Audio Telemetry");
        Set(StringKeys.NowPlayingBackToLibrary, "← Back to Library");
        Set(StringKeys.NowPlayingLyrics, "Lyrics");
        Set(StringKeys.NowPlayingNoLyrics, "No embedded or sidecar (.lrc) lyrics found for this track.");
        Set(StringKeys.NowPlayingCodec, "Codec");
        Set(StringKeys.NowPlayingBitrate, "Bitrate");
        Set(StringKeys.NowPlayingSampleRate, "Sample Rate");
        Set(StringKeys.NowPlayingBitDepth, "Bit Depth");
        Set(StringKeys.NowPlayingChannels, "Channels");
        Set(StringKeys.NowPlayingFileSize, "File Size");

        Set(StringKeys.SettingsTitle, "Settings");
        Set(StringKeys.SettingsSave, "Save Settings");
        Set(StringKeys.SettingsResetDefaults, "Reset Defaults");
        Set(StringKeys.SettingsSavedToast, "Settings saved and applied.");

        Set(StringKeys.SettingsNavInterface, "Interface");
        Set(StringKeys.SettingsNavAudio, "Audio & Output");
        Set(StringKeys.SettingsNavLibrary, "Library");
        Set(StringKeys.SettingsNavTray, "Tray & Daemon");
        Set(StringKeys.SettingsNavDiagnostics, "Diagnostics");

        Set(StringKeys.SettingsSecInterface, "Interface & Layout");
        Set(StringKeys.SettingsWindowScaling, "Default Launch Window Scaling");
        Set(StringKeys.SettingsWidthPct, "Width %");
        Set(StringKeys.SettingsHeightPct, "Height %");
        Set(StringKeys.SettingsResizeNow, "Resize Active Window Now");
        Set(StringKeys.SettingsPresetDefault, "60% × 56% Default");
        Set(StringKeys.SettingsPresetCompact, "50% × 50% Compact");
        Set(StringKeys.SettingsPresetLarge, "75% × 70% Large");
        Set(StringKeys.SettingsPresetNearMax, "95% × 90% Near Max");
        Set(StringKeys.SettingsCollapseSidebarDefault, "Collapse left sidebar by default");
        Set(StringKeys.SettingsShowQueueDefault, "Show right Queue panel by default");
        Set(StringKeys.SettingsDynamicGradient, "Enable dynamic cover-art radial gradient");
        Set(StringKeys.SettingsGradientIntensity, "Gradient ambient intensity");
        Set(StringKeys.SettingsSmoothTransition, "Smooth color crossfade transitions");
        Set(StringKeys.SettingsLanguage, "Language");
        Set(StringKeys.SettingsCreateShortcuts, "Add Desktop & Start Menu Shortcuts");

        Set(StringKeys.SettingsSecAudio, "Audio & Output (libmpv / WASAPI)");
        Set(StringKeys.SettingsAudioDevice, "WASAPI Output Device");
        Set(StringKeys.SettingsWasapiExclusive, "WASAPI Exclusive Mode (bit-perfect)");
        Set(StringKeys.SettingsWasapiExclusiveNote, "Takes exclusive control of the selected audio device for lowest latency; other apps cannot play audio simultaneously.");
        Set(StringKeys.SettingsReplayGain, "ReplayGain Mode");
        Set(StringKeys.SettingsReplayGainPreamp, "ReplayGain Pre-Amp (dB)");
        Set(StringKeys.SettingsPreventClipping, "Prevent clipping");
        Set(StringKeys.SettingsGapless, "Gapless playback");
        Set(StringKeys.SettingsCrossfade, "Crossfade duration (seconds)");
        Set(StringKeys.SettingsCrossfeed, "Crossfeed DSP (BS2B)");
        Set(StringKeys.SettingsCrossfeedNote, "Blends stereo channels for natural speaker-like soundstage on headphones.");
        Set(StringKeys.SettingsCrossfeedOff, "Off");
        Set(StringKeys.SettingsCrossfeedDefault, "Default (700 Hz / 4.5 dB)");
        Set(StringKeys.SettingsCrossfeedCmoy, "Chu Moy (700 Hz / 6.0 dB)");
        Set(StringKeys.SettingsCrossfeedJanMeier, "Jan Meier (650 Hz / 9.5 dB)");
        Set(StringKeys.SettingsLogVolume, "Use logarithmic volume curve");

        Set(StringKeys.SettingsSecLibrary, "Library & CSV Playlists");
        Set(StringKeys.SettingsDefaultRootFolder, "Default Music Root Folder");
        Set(StringKeys.SettingsDefaultRootFolderDesc, "Every subfolder inside this directory is automatically scanned and shown as a playlist under Folders.");
        Set(StringKeys.SettingsBrowse, "Browse...");
        Set(StringKeys.SettingsClear, "Clear");
        Set(StringKeys.SettingsWatchedFolders, "Watched Local Folders");
        Set(StringKeys.SettingsAutoWatch, "Automatically watch folders for file changes");
        Set(StringKeys.SettingsPlaylistsLocation, "Unencrypted CSV Playlists Folder");
        Set(StringKeys.SettingsOpenFolder, "Open Folder");
        Set(StringKeys.SettingsCacheStats, "Metadata Index & Thumbnail Cache");
        Set(StringKeys.SettingsRebuildIndex, "Rebuild Index");
        Set(StringKeys.SettingsClearThumbCache, "Clear Thumbnail Cache");

        Set(StringKeys.SettingsSecTrayDaemon, "System Tray, Daemon & Startup");
        Set(StringKeys.SettingsKeepPlayingInTray, "Keep playing in background system tray (0-UI mode) when window closes");
        Set(StringKeys.SettingsStartWithWindows, "Start system tray daemon with Windows");
        Set(StringKeys.SettingsEnableSmtc, "Enable Windows SMTC & hardware media keys");
        Set(StringKeys.SettingsEnableNotifications, "Show subtle Windows notification on track change");
        Set(StringKeys.SettingsDaemonStatus, "Daemon Status");
        Set(StringKeys.SettingsDaemonRestart, "Restart Daemon");
        Set(StringKeys.SettingsDaemonStop, "Stop Daemon");

        Set(StringKeys.SettingsSecDiagnostics, "Diagnostics & About");
        Set(StringKeys.SettingsAppVersion, "App Version");
        Set(StringKeys.SettingsLibMpvVersion, "Audio Engine");
        Set(StringKeys.SettingsOpenAppData, "Open AppData Folder");
        Set(StringKeys.SettingsViewLiveLogs, "View Live Logs");

        Set(StringKeys.PromptShortcutsTitle, "Create Shortcuts?");
        Set(StringKeys.PromptShortcutsMessage, "Would you like to add Kerkenez Music shortcuts to your Desktop and Start Menu?");
        Set(StringKeys.PromptNewPlaylistTitle, "New Playlist");
        Set(StringKeys.PromptPlaylistNameLabel, "Playlist Name");
        Set(StringKeys.PromptRenamePlaylistTitle, "Rename Playlist");
        Set(StringKeys.LiveLogsTitle, "Kerkenez Music — Live Logs");

        Set(StringKeys.TrayOpenApp, "Open Kerkenez Music");
        Set(StringKeys.TrayPlayPause, "Play / Pause");
        Set(StringKeys.TrayNext, "Next Track");
        Set(StringKeys.TrayPrevious, "Previous Track");
        Set(StringKeys.TrayStop, "Stop");
        Set(StringKeys.TrayShuffle, "Shuffle");
        Set(StringKeys.TrayRepeat, "Repeat");
        Set(StringKeys.TrayVolume, "Volume");
        Set(StringKeys.TrayQuickPlay, "Quick Play");
        Set(StringKeys.TrayExitDaemon, "Exit Daemon");
    }
}
