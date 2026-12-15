namespace KerkenezMusic.Core.Languages;

public sealed class TurkishLanguage : BaseLanguage
{
    public override string Code => "tr";
    public override string Name => "Türkçe";
    public override string EnglishName => "Turkish";
    public override string FlagEmoji => "🇹🇷";

    protected override void InitTranslations()
    {
        Set(StringKeys.AppTitle, "Kerkenez Müzik");
        Set(StringKeys.NavFolders, "Klasörler");
        Set(StringKeys.NavPlaylists, "Çalma Listeleri");
        Set(StringKeys.NavMixes, "Karışımlar");
        Set(StringKeys.NavAlbums, "Albümler");
        Set(StringKeys.NavArtists, "Sanatçılar");
        Set(StringKeys.NavStats, "İstatistikler");
        Set(StringKeys.NavSettings, "Ayarlar");
        Set(StringKeys.NavAddFolder, "Klasör Ekle");
        Set(StringKeys.NavSetRootFolder, "Kök Klasör Seç...");
        Set(StringKeys.NavNewPlaylist, "Yeni Liste");
        Set(StringKeys.NavToggleSidebarTooltip, "Kenar Çubuğunu Aç/Kapat (Ctrl+B)");

        Set(StringKeys.TopSearchPlaceholder, "Parça, sanatçı, albüm ara (Ctrl+F)...");
        Set(StringKeys.TopSearchAllLocal, "Tüm Kütüphane");
        Set(StringKeys.TopSortBy, "Sırala");
        Set(StringKeys.TopPlayAll, "Tümünü Çal");
        Set(StringKeys.TopShuffle, "Karıştır");
        Set(StringKeys.TopMixIntoQueue, "Kuyruğa Karıştır");
        Set(StringKeys.TopQueueToggle, "Kuyruk (Ctrl+Q)");
        Set(StringKeys.TopSelectedCount, "{0} seçili");
        Set(StringKeys.SelectionClearTooltip, "Seçimi temizle");
        Set(StringKeys.PlaylistFavorites, "Favoriler");
        Set(StringKeys.FavoriteAddTooltip, "Favorilere Ekle");
        Set(StringKeys.FavoriteRemoveTooltip, "Favorilerden Çıkar");

        Set(StringKeys.SortTrackNumber, "Parça No");
        Set(StringKeys.SortTitle, "Başlık");
        Set(StringKeys.SortArtist, "Sanatçı");
        Set(StringKeys.SortAlbum, "Albüm");
        Set(StringKeys.SortDuration, "Süre");
        Set(StringKeys.SortDateAdded, "Eklenme Tarihi");
        Set(StringKeys.SortName, "Ad");
        Set(StringKeys.SortTrackCount, "Parça Sayısı");
        Set(StringKeys.SortYear, "Yıl");

        Set(StringKeys.BrowseSearchAlbums, "Albüm, sanatçı, tür ara...");
        Set(StringKeys.BrowseSearchArtists, "Sanatçı, albüm, tür ara...");
        Set(StringKeys.BrowseFilters, "Filtreler");
        Set(StringKeys.BrowseClearFilters, "Temizle");
        Set(StringKeys.BrowseFilterFolders, "Klasörler");
        Set(StringKeys.BrowseFilterPlaylists, "Çalma Listeleri");
        Set(StringKeys.BrowseFilterGenres, "Türler");
        Set(StringKeys.BrowseNoGenres, "Mevcut seçimde tür meta verisi yok");
        Set(StringKeys.BrowseAllLibrary, "Tüm Kütüphane");
        Set(StringKeys.BrowseFiltered, "Filtrelendi");
        Set(StringKeys.BrowseEmptyAlbums, "Mevcut filtrelere uyan albüm bulunamadı.");
        Set(StringKeys.BrowseEmptyArtists, "Mevcut filtrelere uyan sanatçı bulunamadı.");
        Set(StringKeys.BrowseUnknownAlbum, "Bilinmeyen Albüm");
        Set(StringKeys.BrowseUnknownArtist, "Bilinmeyen Sanatçı");
        Set(StringKeys.BrowseVariousArtists, "Çeşitli Sanatçılar");
        Set(StringKeys.BrowseTracksCount, "{0} parça");
        Set(StringKeys.BrowseAlbumsCount, "{0} albüm");
        Set(StringKeys.BrowseArtistsCount, "{0} sanatçı");
        Set(StringKeys.BrowseBackToAlbums, "Albümler");
        Set(StringKeys.BrowseBackToArtists, "Sanatçılar");

        Set(StringKeys.ColTitle, "Başlık");
        Set(StringKeys.ColArtist, "Sanatçı");
        Set(StringKeys.ColAlbum, "Albüm");
        Set(StringKeys.ColDuration, "Süre");
        Set(StringKeys.ColFormat, "Biçim");
        Set(StringKeys.TrackUnavailable, "Kullanılamıyor");

        Set(StringKeys.CtxPlayNow, "Şimdi Çal");
        Set(StringKeys.CtxPlayNext, "Sıradaki Olarak Çal");
        Set(StringKeys.CtxAppendToQueue, "Kuyruğa Ekle");
        Set(StringKeys.CtxMixAndShuffle, "Kuyruğa Karıştır ve Çal");
        Set(StringKeys.CtxStartRadio, "Radyo Başlat");
        Set(StringKeys.CtxAddToPlaylist, "Çalma Listesine Ekle");
        Set(StringKeys.CtxAddToFavorites, "Favorilere Ekle");
        Set(StringKeys.CtxRemoveFromFavorites, "Favorilerden Çıkar");
        Set(StringKeys.CtxSaveFolderAsPlaylist, "Klasörü Çalma Listesi Olarak Kaydet");
        Set(StringKeys.CtxRemoveFromPlaylist, "Çalma Listesinden Kaldır");
        Set(StringKeys.CtxDeduplicate, "Yinelenenleri Kaldır");
        Set(StringKeys.CtxRelinkFile, "Eksik Dosyayı Yeniden Bağla...");
        Set(StringKeys.CtxPruneUnavailable, "Bulunamayan Parçaları Temizle");
        Set(StringKeys.CtxImportM3u, "M3U / M3U8 İçe Aktar...");
        Set(StringKeys.CtxExportM3u, "M3U8 Dışa Aktar...");
        Set(StringKeys.CtxRenamePlaylist, "Listeyi Yeniden Adlandır...");
        Set(StringKeys.CtxDuplicatePlaylist, "Listeyi Çoğalt...");
        Set(StringKeys.CtxDeletePlaylist, "Listeyi Sil");
        Set(StringKeys.CtxRemoveFolder, "İzlenen Klasörü Kaldır");
        Set(StringKeys.CtxRescanFolder, "Klasörü Yeniden Tara");

        Set(StringKeys.QueueTitle, "Çalma Kuyruğu");
        Set(StringKeys.QueueEmpty, "Kuyruk boş. Çalmaya başlamak için bir klasör veya çalma listesi seçin.");
        Set(StringKeys.QueueActiveSources, "Etkin Kaynaklar");
        Set(StringKeys.QueueSaveAsPlaylist, "Kuyruğu Liste Olarak Kaydet");
        Set(StringKeys.QueueShuffleRemaining, "Kalanı Karıştır");
        Set(StringKeys.QueueClearUpcoming, "Sıradakileri Temizle");
        Set(StringKeys.QueueMovePlayNext, "Sıradaki Olarak Taşı");
        Set(StringKeys.QueueRemoveEntry, "Kuyruktan Kaldır");
        Set(StringKeys.QueueRemoveSource, "Tüm Kaynağı Kuyruktan Kaldır");
        Set(StringKeys.QueueAutoRadioTooltip, "Otomatik Radyo: kuyruk bitince benzer parçalarla devam et");

        Set(StringKeys.MixesRefresh, "Karışımları Yenile");
        Set(StringKeys.MixesSaveAsPlaylist, "Karışımı Liste Olarak Kaydet");
        Set(StringKeys.MixesDaylistMorning, "Sabah Daylist");
        Set(StringKeys.MixesDaylistAfternoon, "Öğleden Sonra Daylist");
        Set(StringKeys.MixesDaylistEvening, "Akşam Daylist");
        Set(StringKeys.MixesDaylistLateNight, "Gece Geç Saat Daylist");
        Set(StringKeys.MixesDailyMixTitle, "Günlük Karışım {0}");
        Set(StringKeys.MixesRediscoverTitle, "Yeniden Keşfet");
        Set(StringKeys.MixesEmpty, "Kişiselleştirilmiş karışımlar oluşturmak için bir müzik klasörü ekleyin.");
        Set(StringKeys.MixesTasteInsights, "Dinleme Profili");
        Set(StringKeys.MixesTopArtists, "Öne Çıkan Sanatçılar");
        Set(StringKeys.MixesTopGenres, "Öne Çıkan Türler");

        Set(StringKeys.StatsTitle, "Dinleme İstatistikleri");
        Set(StringKeys.StatsPeriodLastWeek, "Son 7 Gün");
        Set(StringKeys.StatsPeriodLast30Days, "Son 30 Gün");
        Set(StringKeys.StatsPeriodLastYear, "Son 1 Yıl");
        Set(StringKeys.StatsPeriodAllTime, "Tüm Zamanlar");
        Set(StringKeys.StatsArchivePlaceholder, "Aylık Arşiv");
        Set(StringKeys.StatsRankByTime, "Süreye Göre");
        Set(StringKeys.StatsRankByPlays, "Çalmaya Göre");
        Set(StringKeys.StatsExcludeSkips, "Atlananları Gizle");
        Set(StringKeys.StatsKpiTotalTime, "Dinleme Süresi");
        Set(StringKeys.StatsKpiTotalPlays, "Toplam Çalma");
        Set(StringKeys.StatsKpiUniqueLibrary, "Keşfedilen");
        Set(StringKeys.StatsKpiPeakTime, "En Aktif Zaman");
        Set(StringKeys.StatsTopArtists, "En Çok Dinlenen Sanatçılar");
        Set(StringKeys.StatsTopSongs, "En Çok Dinlenen Parçalar");
        Set(StringKeys.StatsSeeAsPlaylist, "Çalma Listesi Olarak Gör");
        Set(StringKeys.StatsPlayTop20, "İlk 20'yi Çal");
        Set(StringKeys.StatsSaveTopPlaylist, "Çalma Listesi Olarak Kaydet");
        Set(StringKeys.StatsTop20Badge, "EN İYİ 20 ÖZET");
        Set(StringKeys.StatsTop20TitleFormat, "İlk 20 · {0}");
        Set(StringKeys.StatsEmptyTitle, "Bu dönem için henüz dinleme verisi yok.");
        Set(StringKeys.StatsEmptySubtitle, "Birkaç parça dinledikten sonra özet istatistiklerin, favori sanatçıların ve İlk 20 listen burada görünecek.");
        Set(StringKeys.StatsPlaysCountFormat, "{0} çalma");
        Set(StringKeys.StatsCompletedPctFormat, "%{0} tamamlandı");
        Set(StringKeys.StatsArchiveBadge, "Aylık Arşiv");
        Set(StringKeys.StatsBackToStats, "İstatistikler");
        Set(StringKeys.StatsOpenArtist, "Sanatçıyı Aç");
        Set(StringKeys.StatsBucketMorning, "Sabah");
        Set(StringKeys.StatsBucketAfternoon, "Öğleden Sonra");
        Set(StringKeys.StatsBucketEvening, "Akşam");
        Set(StringKeys.StatsBucketLateNight, "Gece");

        Set(StringKeys.SettingsSecRecommendations, "Karışımlar, Telemetri ve Ses Analizi");
        Set(StringKeys.SettingsEnableTelemetry, "Yerel dinleme telemetrisini etkinleştir (Karışımlar ve Radyo için)");
        Set(StringKeys.SettingsEnableSonicAnalysis, "Arka planda ses havası ve tempo analizi yap (boşta CPU)");
        Set(StringKeys.SettingsAutoRadioEnd, "Otomatik Radyo: kuyruk bitince benzer parçalar çal");
        Set(StringKeys.SettingsReanalyzeSonic, "Sesi Yeniden Analiz Et");
        Set(StringKeys.SettingsClearHistory, "Dinleme Geçmişini Sıfırla");
        Set(StringKeys.SettingsClearHistoryConfirm, "Kaydedilen tüm dinleme telemetrisi silinsin ve öneri ağırlıkları sıfırlansın mı?");

        Set(StringKeys.PlayerIdleTitle, "Çalan Parça Yok");
        Set(StringKeys.PlayerIdleSubtitle, "Başlamak için bir parça seçin");
        Set(StringKeys.PlayerExpandTooltip, "Genişletilmiş Görünümü Aç (Ctrl+E)");
        Set(StringKeys.PlayerCollapseTooltip, "Genişletilmiş Görünümü Kapat (Esc)");
        Set(StringKeys.PlayerRepeatOff, "Tekrar: Kapalı");
        Set(StringKeys.PlayerRepeatAll, "Tekrar: Tümü");
        Set(StringKeys.PlayerRepeatOne, "Tekrar: Tek Parça");

        Set(StringKeys.NowPlayingTechnicalDetails, "Parça ve Ses Teknik Bilgileri");
        Set(StringKeys.NowPlayingBackToLibrary, "← Kütüphaneye Dön");
        Set(StringKeys.NowPlayingLyrics, "Şarkı Sözleri");
        Set(StringKeys.NowPlayingNoLyrics, "Bu parça için gömülü veya .lrc şarkı sözü bulunamadı.");
        Set(StringKeys.NowPlayingCodec, "Kodek");
        Set(StringKeys.NowPlayingBitrate, "Bit Hızı");
        Set(StringKeys.NowPlayingSampleRate, "Örnekleme Hızı");
        Set(StringKeys.NowPlayingBitDepth, "Bit Derinliği");
        Set(StringKeys.NowPlayingChannels, "Kanallar");
        Set(StringKeys.NowPlayingFileSize, "Dosya Boyutu");

        Set(StringKeys.SettingsTitle, "Ayarlar");
        Set(StringKeys.SettingsSave, "Ayarları Kaydet");
        Set(StringKeys.SettingsResetDefaults, "Varsayılanlara Sıfırla");
        Set(StringKeys.SettingsSavedToast, "Ayarlar kaydedildi ve uygulandı.");

        Set(StringKeys.SettingsNavInterface, "Arayüz");
        Set(StringKeys.SettingsNavAudio, "Ses ve Çıkış");
        Set(StringKeys.SettingsNavLibrary, "Kütüphane");
        Set(StringKeys.SettingsNavTray, "Tepsi ve Servis");
        Set(StringKeys.SettingsNavDiagnostics, "Tanılama");

        Set(StringKeys.SettingsSecInterface, "Arayüz ve Düzen");
        Set(StringKeys.SettingsWindowScaling, "Varsayılan Pencere Ölçeği");
        Set(StringKeys.SettingsWidthPct, "Genişlik %");
        Set(StringKeys.SettingsHeightPct, "Yükseklik %");
        Set(StringKeys.SettingsResizeNow, "Aktif Pencereyi Şimdi Boyutlandır");
        Set(StringKeys.SettingsPresetDefault, "%60 × %56 Varsayılan");
        Set(StringKeys.SettingsPresetCompact, "%50 × %50 Küçük");
        Set(StringKeys.SettingsPresetLarge, "%75 × %70 Büyük");
        Set(StringKeys.SettingsPresetNearMax, "%95 × %90 Tam Ekran Yakını");
        Set(StringKeys.SettingsCollapseSidebarDefault, "Açılışta sol kenar çubuğunu daralt");
        Set(StringKeys.SettingsShowQueueDefault, "Açılışta sağ Kuyruk panelini göster");
        Set(StringKeys.SettingsDynamicGradient, "Dinamik albüm kapağı radyal gradyanını etkinleştir");
        Set(StringKeys.SettingsGradientIntensity, "Gradyan ortam yoğunluğu");
        Set(StringKeys.SettingsSmoothTransition, "Yumuşak renk geçiş animasyonları");
        Set(StringKeys.SettingsLanguage, "Dil");
        Set(StringKeys.SettingsCreateShortcuts, "Masaüstü ve Başlat Menüsü Kısayolları Ekle");

        Set(StringKeys.SettingsSecAudio, "Ses ve Çıkış (libmpv / WASAPI)");
        Set(StringKeys.SettingsAudioDevice, "WASAPI Çıkış Aygıtı");
        Set(StringKeys.SettingsWasapiExclusive, "WASAPI Özel Mod (bit-kusursuz)");
        Set(StringKeys.SettingsWasapiExclusiveNote, "En düşük gecikme için ses aygıtını özel olarak kullanır; diğer uygulamalar aynı anda ses çalamaz.");
        Set(StringKeys.SettingsReplayGain, "ReplayGain Modu");
        Set(StringKeys.SettingsReplayGainPreamp, "ReplayGain Ön Yükseltme (dB)");
        Set(StringKeys.SettingsPreventClipping, "Kırpılmayı (clipping) önle");
        Set(StringKeys.SettingsGapless, "Boşluksuz (gapless) çalma");
        Set(StringKeys.SettingsCrossfade, "Çapraz geçiş süresi (saniye)");
        Set(StringKeys.SettingsCrossfeed, "Crossfeed DSP (BS2B)");
        Set(StringKeys.SettingsCrossfeedNote, "Kulaklıklarda doğal hoparlör sahnesi için stereo kanalları dengeli biçimde harmanlar.");
        Set(StringKeys.SettingsCrossfeedOff, "Kapalı");
        Set(StringKeys.SettingsCrossfeedDefault, "Varsayılan (700 Hz / 4.5 dB)");
        Set(StringKeys.SettingsCrossfeedCmoy, "Chu Moy (700 Hz / 6.0 dB)");
        Set(StringKeys.SettingsCrossfeedJanMeier, "Jan Meier (650 Hz / 9.5 dB)");
        Set(StringKeys.SettingsLogVolume, "Logaritmik ses eğrisi kullan");

        Set(StringKeys.SettingsSecLibrary, "Kütüphane ve CSV Çalma Listeleri");
        Set(StringKeys.SettingsDefaultRootFolder, "Varsayılan Müzik Kök Klasörü");
        Set(StringKeys.SettingsDefaultRootFolderDesc, "Bu dizin içindeki her alt klasör otomatik taranır ve Klasörler altında ayrı liste olarak gösterilir.");
        Set(StringKeys.SettingsBrowse, "Gözat...");
        Set(StringKeys.SettingsClear, "Temizle");
        Set(StringKeys.SettingsWatchedFolders, "İzlenen Yerel Klasörler");
        Set(StringKeys.SettingsAutoWatch, "Klasörlerdeki dosya değişikliklerini otomatik izle");
        Set(StringKeys.SettingsPlaylistsLocation, "Şifresiz CSV Çalma Listeleri Klasörü");
        Set(StringKeys.SettingsOpenFolder, "Klasörü Aç");
        Set(StringKeys.SettingsCacheStats, "Meta Veri Dizini ve Kapak Önbelleği");
        Set(StringKeys.SettingsRebuildIndex, "Dizini Yeniden Oluştur");
        Set(StringKeys.SettingsClearThumbCache, "Küçük Resim Önbelleğini Temizle");

        Set(StringKeys.SettingsSecTrayDaemon, "Sistem Tepsisi, Arka Plan ve Başlangıç");
        Set(StringKeys.SettingsKeepPlayingInTray, "Pencere kapatıldığında sistem tepsisinde (0-UI modu) çalmaya devam et");
        Set(StringKeys.SettingsStartWithWindows, "Sistem tepsisi servisini Windows ile başlat");
        Set(StringKeys.SettingsEnableSmtc, "Windows SMTC ve donanım medya tuşlarını etkinleştir");
        Set(StringKeys.SettingsEnableNotifications, "Parça değişiminde Windows bildirimi göster");
        Set(StringKeys.SettingsDaemonStatus, "Servis Durumu");
        Set(StringKeys.SettingsDaemonRestart, "Servisi Yeniden Başlat");
        Set(StringKeys.SettingsDaemonStop, "Servisi Durdur");

        Set(StringKeys.SettingsSecDiagnostics, "Tanılama ve Hakkında");
        Set(StringKeys.SettingsAppVersion, "Uygulama Sürümü");
        Set(StringKeys.SettingsLibMpvVersion, "Ses Motoru");
        Set(StringKeys.SettingsOpenAppData, "AppData Klasörünü Aç");
        Set(StringKeys.SettingsViewLiveLogs, "Canlı Günlükleri Görüntüle");

        Set(StringKeys.PromptShortcutsTitle, "Kısayollar Oluşturulsun mu?");
        Set(StringKeys.PromptShortcutsMessage, "Masaüstü ve Başlat Menüsüne Kerkenez Müzik kısayolları eklensin mi?");
        Set(StringKeys.PromptNewPlaylistTitle, "Yeni Çalma Listesi");
        Set(StringKeys.PromptPlaylistNameLabel, "Liste Adı");
        Set(StringKeys.PromptRenamePlaylistTitle, "Listeyi Yeniden Adlandır");
        Set(StringKeys.LiveLogsTitle, "Kerkenez Müzik — Canlı Günlükler");

        Set(StringKeys.TrayOpenApp, "Kerkenez Müziği Aç");
        Set(StringKeys.TrayPlayPause, "Çal / Duraklat");
        Set(StringKeys.TrayNext, "Sonraki Parça");
        Set(StringKeys.TrayPrevious, "Önceki Parça");
        Set(StringKeys.TrayStop, "Durdur");
        Set(StringKeys.TrayShuffle, "Karıştır");
        Set(StringKeys.TrayRepeat, "Tekrarla");
        Set(StringKeys.TrayVolume, "Ses Düzeyi");
        Set(StringKeys.TrayQuickPlay, "Hızlı Çal");
        Set(StringKeys.TrayExitDaemon, "Arka Plan Servisinden Çık");
    }
}
