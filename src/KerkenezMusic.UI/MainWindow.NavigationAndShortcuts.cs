using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Navigation;
using KerkenezMusic.Core.Services;
using KerkenezMusic.UI.Controls;
using KerkenezMusic.UI.Dialogs;
using KerkenezMusic.UI.Views;
using Microsoft.Win32;

namespace KerkenezMusic.UI;

public partial class MainWindow
{
    private enum MiddleViewKind { TrackList, MixesHub, Albums, Artists, Stats, Settings }

    private static readonly CubicEase ExpandEase = new() { EasingMode = EasingMode.EaseOut };

    private readonly TopBarControl _topBar = new();
    private readonly BottomPlayerBar _bottomBar = new();
    private readonly QueuePanelControl _queuePanel = new();
    private readonly TrackListView _trackListView = new();
    private readonly LibraryBrowseView _browseView = new();
    private readonly MixesOverviewView _mixesHubView = new();
    private readonly StatsView _statsView = new();

    private ExpandedNowPlayingView? _expandedView;
    private Control? _settingsView;

    private bool _isExpanded;
    private int _expandAnimVersion;
    private MiddleViewKind _activeViewKind = MiddleViewKind.TrackList;
    private WatchedFolder? _activeFolder;
    private PlaylistSummary? _activePlaylist;
    private GeneratedMix? _activeMix;
    private IReadOnlyList<GeneratedMix> _loadedMixes = Array.Empty<GeneratedMix>();
    private IReadOnlyList<TrackRef> _loadedViewTracks = Array.Empty<TrackRef>();
    private IReadOnlyList<int> _loadedViewPositions = Array.Empty<int>();
    private HashSet<string> _favoriteUris = new(StringComparer.OrdinalIgnoreCase);
    private bool _chromeInitialized;

    private void EnsureChromeInitialized()
    {
        if (_chromeInitialized) return;
        _chromeInitialized = true;

        _bottomBar.SetThumbnailCache(_thumbCache);
        _bottomBar.UpdateQueueVisibleState(_isQueueVisible);
        _trackListView.SetThumbnailCache(_thumbCache);
        _browseView.SetThumbnailCache(_thumbCache);
        _mixesHubView.SetThumbnailCache(_thumbCache);
        _statsView.SetThumbnailCache(_thumbCache);
        _queuePanel.SetThumbnailCache(_thumbCache);

        TopBarHost.Content = _topBar;
        MiddleContentHost.Content = _trackListView;
        QueuePanelHost.Content = _queuePanel;
        BottomBarHost.Content = _bottomBar;

        WireNavigationAndPlaybackControls();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    private void WireNavigationAndPlaybackControls()
    {
        // Sidebar navigation
        Sidebar.FolderSelected += async f => await OpenFolderViewAsync(f);
        Sidebar.PlaylistSelected += async p => await OpenPlaylistViewAsync(p);
        Sidebar.MixesOverviewSelected += async () => await OpenMixesHubAsync();
        Sidebar.MixSelected += async m => await OpenMixViewAsync(m);
        Sidebar.MixPlayRequested += async m => await EnqueueCustomSourceAsync(m.Tracks, QueueInsertMode.PlayNow, 0, m.Title, "Mix");
        Sidebar.MixMixShuffleRequested += async m => await EnqueueCustomSourceAsync(m.Tracks, QueueInsertMode.MixAndShuffle, 0, m.Title, "Mix");
        Sidebar.MixSaveAsPlaylistRequested += async m => await SaveMixAsPlaylistInteractiveAsync(m);
        Sidebar.MixesRefreshRequested += async () => await RefreshMixesAsync(forceRefresh: true);
        Sidebar.AlbumsSelected += async () => await OpenCatalogBrowseViewAsync(CatalogBrowseKind.Albums);
        Sidebar.ArtistsSelected += async () => await OpenCatalogBrowseViewAsync(CatalogBrowseKind.Artists);
        Sidebar.StatsSelected += async () => await OpenStatsViewAsync();
        Sidebar.SettingsSelected += () => OpenSettingsView();

        // StatsView
        _statsView.QueryStatsRequested += async req =>
            await _ipc.SendAsync<ListeningStatsSnapshot>(IpcCommands.GetListeningStats, req) ?? new ListeningStatsSnapshot();
        _statsView.SeeAsPlaylistRequested += async mix => await OpenStatsPlaylistViewAsync(mix);
        _statsView.SaveAsPlaylistRequested += async mix => await SaveMixAsPlaylistInteractiveAsync(mix);
        _statsView.PlayTracksRequested += async (tracks, idx, label, kind) =>
            await EnqueueCustomSourceAsync(tracks, QueueInsertMode.PlayNow, idx, label, kind);
        _statsView.EnqueueTracksRequested += async (tracks, mode, label, kind) =>
            await EnqueueCustomSourceAsync(tracks, mode, 0, label, kind);
        _statsView.OpenArtistRequested += async artistName =>
        {
            await OpenCatalogBrowseViewAsync(CatalogBrowseKind.Artists);
            _browseView.TryOpenDetailByTitle(artistName);
        };
        _statsView.ArtistRadioRequested += async artistName =>
            await StartRadioInteractiveAsync(Array.Empty<string>(), artistName, "Artist");
        _statsView.StartTrackRadioRequested += async (tracks, label, kind) =>
            await StartRadioInteractiveAsync(tracks.Select(t => t.TrackUri).ToList(), label, kind);

        // Mixes Hub
        _mixesHubView.MixSelected += async m =>
        {
            Sidebar.SetActiveKey($"mix:{m.Id}");
            await OpenMixViewAsync(m);
        };
        _mixesHubView.MixEnqueueRequested += async (m, mode) =>
            await EnqueueCustomSourceAsync(m.Tracks, mode, 0, m.Title, "Mix");
        _mixesHubView.MixSaveAsPlaylistRequested += async m => await SaveMixAsPlaylistInteractiveAsync(m);
        _mixesHubView.RefreshRequested += async () => await RefreshMixesAsync(forceRefresh: true);
        _mixesHubView.ArtistRadioRequested += async artistName =>
            await StartRadioInteractiveAsync(Array.Empty<string>(), artistName, "Artist");

        // LibraryBrowseView (Albums & Artists grid + multi-filtering)
        _browseView.QueryCatalogRequested += async req =>
            await _ipc.SendAsync<LibraryCatalogSnapshot>(IpcCommands.QueryLibraryCatalog, req) ?? new LibraryCatalogSnapshot();
        _browseView.PlayTracksRequested += async (tracks, idx, label, kind) =>
            await EnqueueCustomSourceAsync(tracks, QueueInsertMode.PlayNow, idx, label, kind);
        _browseView.ShuffleTracksRequested += async (tracks, label, kind) =>
        {
            await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.SetShuffle, true);
            await EnqueueCustomSourceAsync(tracks, QueueInsertMode.PlayNow, -1, label, kind);
        };
        _browseView.EnqueueTracksRequested += async (tracks, mode, label, kind) =>
            await EnqueueCustomSourceAsync(tracks, mode, 0, label, kind);
        _browseView.StartRadioRequested += async (tracks, label, kind) =>
            await StartRadioInteractiveAsync(tracks.Select(t => t.TrackUri).ToList(), label, kind);
        _browseView.AddToExistingPlaylistRequested += async (name, tracks) =>
            await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.AddToPlaylist, new AddToPlaylistRequest(name, tracks));
        _browseView.AddToNewPlaylistRequested += async tracks => await CreateNewPlaylistInteractiveAsync(tracks);
        _browseView.ToggleFavoriteRequested += async track => await ToggleFavoriteAsync(track);

        // Bottom player bar
        _bottomBar.PlayPauseClicked += async () => await _ipc.SendAsync<PlaybackStateSnapshot>(IpcCommands.PlayPause);
        _bottomBar.NextClicked += async () => await _ipc.SendAsync<PlaybackStateSnapshot>(IpcCommands.Next);
        _bottomBar.PrevClicked += async () => await _ipc.SendAsync<PlaybackStateSnapshot>(IpcCommands.Previous);
        _bottomBar.ShuffleClicked += async () => await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.SetShuffle, !_playback.IsShuffled);
        _bottomBar.RepeatClicked += async () => await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.CycleRepeat);
        _bottomBar.SeekCommitted += ms => _ = RequestSeekAsync(ms);
        _bottomBar.VolumeChangedRequested += async vol => await _ipc.SendAsync(IpcCommands.SetVolume, vol);
        _bottomBar.MuteClicked += async () => await _ipc.SendAsync(IpcCommands.SetMute, !_playback.IsMuted);
        _bottomBar.FavoriteClicked += async () =>
        {
            var cur = _playback.CurrentEntry?.Track;
            if (cur != null) await ToggleFavoriteAsync(cur);
        };
        _bottomBar.QueueToggleClicked += () => SetQueuePanelVisible(!_isQueueVisible);
        _bottomBar.ExpandToggleClicked += ToggleExpandedNowPlaying;

        // Top bar
        _topBar.BackClicked += async () => await OpenStatsViewAsync();
        _topBar.ToggleQueueClicked += () => SetQueuePanelVisible(!_isQueueVisible);
        _topBar.SearchChanged += async (q, allLocal) => await ApplySearchAndSortAsync(q, allLocal);
        _topBar.SortChanged += (_, _) => ApplyFilterAndSortToCurrentTracks();
        _topBar.PlayAllClicked += async () => await EnqueueCurrentViewAsync(QueueInsertMode.PlayNow, 0);
        _topBar.ShuffleAllClicked += async () =>
        {
            await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.SetShuffle, true);
            await EnqueueCurrentViewAsync(QueueInsertMode.PlayNow, -1);
        };
        _topBar.MixIntoQueueClicked += async () => await EnqueueCurrentViewAsync(QueueInsertMode.MixAndShuffle, 0);
        _topBar.SaveMixPlaylistClicked += async () =>
        {
            if (_activeMix != null)
                await SaveMixAsPlaylistInteractiveAsync(_activeMix);
        };

        // TrackListView
        _trackListView.ToggleFavoriteRequested += async track => await ToggleFavoriteAsync(track);
        _trackListView.PlayRequestedAt += async (idx, tracks) => await EnqueueTracksAsync(tracks, QueueInsertMode.PlayNow, idx);
        _trackListView.PlayNextRequested += async tracks => await EnqueueTracksAsync(tracks, QueueInsertMode.PlayNext, 0);
        _trackListView.AppendRequested += async tracks => await EnqueueTracksAsync(tracks, QueueInsertMode.Append, 0);
        _trackListView.MixAndShuffleRequested += async tracks => await EnqueueTracksAsync(tracks, QueueInsertMode.MixAndShuffle, 0);
        _trackListView.StartRadioRequested += async tracks =>
        {
            if (tracks.Count > 0)
            {
                string label = tracks.Count == 1 ? tracks[0].DisplayTitle : $"{tracks.Count} Tracks";
                await StartRadioInteractiveAsync(tracks.Select(t => t.TrackUri).ToList(), label, tracks.Count == 1 ? "Track" : "Selection");
            }
        };
        _trackListView.AddToExistingPlaylistRequested += async (name, tracks) =>
            await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.AddToPlaylist, new AddToPlaylistRequest(name, tracks));
        _trackListView.AddToNewPlaylistRequested += async tracks => await CreateNewPlaylistInteractiveAsync(tracks);
        _trackListView.SaveFolderAsPlaylistRequested += async () =>
        {
            if (_activeFolder == null) return;
            var dlg = new TextInputDialog(Lang.T(StringKeys.CtxSaveFolderAsPlaylist), Lang.T(StringKeys.PromptPlaylistNameLabel), _activeFolder.Name) { Owner = this };
            if (dlg.ShowDialog() == true)
                await _ipc.SendAsync<PlaylistSummary>(IpcCommands.SaveFolderAsPlaylist, new SaveFolderAsPlaylistRequest(_activeFolder.Id, dlg.ResponseText));
        };
        _trackListView.RemoveFromPlaylistRequested += async positions =>
        {
            if (_activePlaylist == null) return;
            await _ipc.SendAsync<List<PlaylistTrackItem>>(IpcCommands.RemoveFromPlaylist, new RemoveFromPlaylistRequest(_activePlaylist.Name, positions));
            await OpenPlaylistViewAsync(_activePlaylist);
        };
        _trackListView.ReorderPlaylistRequested += async (positions, targetPos) =>
        {
            if (_activePlaylist == null) return;
            await _ipc.SendAsync<List<PlaylistTrackItem>>(IpcCommands.ReorderPlaylist, new ReorderPlaylistRequest(_activePlaylist.Name, positions, targetPos));
            await OpenPlaylistViewAsync(_activePlaylist);
        };
        _trackListView.DeduplicatePlaylistRequested += async () =>
        {
            if (_activePlaylist == null) return;
            await _ipc.SendAsync<int>(IpcCommands.DeduplicatePlaylist, _activePlaylist.Name);
            await OpenPlaylistViewAsync(_activePlaylist);
        };
        _trackListView.RelinkTrackRequested += async pos =>
        {
            if (_activePlaylist == null) return;
            var ofd = new OpenFileDialog { Title = Lang.T(StringKeys.CtxRelinkFile) };
            if (ofd.ShowDialog(this) == true)
            {
                await _ipc.SendAsync<List<PlaylistTrackItem>>(IpcCommands.RelinkPlaylistTrack, new RelinkTrackRequest(_activePlaylist.Name, pos, ofd.FileName));
                await OpenPlaylistViewAsync(_activePlaylist);
            }
        };
        _trackListView.PruneUnavailableRequested += async () =>
        {
            if (_activePlaylist == null) return;
            await _ipc.SendAsync<int>(IpcCommands.PruneUnavailablePlaylistTracks, _activePlaylist.Name);
            await OpenPlaylistViewAsync(_activePlaylist);
        };
        _trackListView.ImportM3uRequested += async () =>
        {
            var ofd = new OpenFileDialog { Filter = "M3U Playlists|*.m3u;*.m3u8" };
            if (ofd.ShowDialog(this) == true)
            {
                var summary = await _ipc.SendAsync<PlaylistSummary>(IpcCommands.ImportM3u, new ImportM3uRequest(ofd.FileName));
                if (summary != null) await OpenPlaylistViewAsync(summary);
            }
        };
        _trackListView.ExportM3uRequested += async () =>
        {
            if (_activePlaylist == null) return;
            var sfd = new SaveFileDialog { Filter = "M3U8 Playlist|*.m3u8|M3U Playlist|*.m3u", FileName = _activePlaylist.Name + ".m3u8" };
            if (sfd.ShowDialog(this) == true)
                await _ipc.SendAsync<bool>(IpcCommands.ExportM3u, new ExportM3uRequest(_activePlaylist.Name, sfd.FileName));
        };

        // QueuePanelControl
        _queuePanel.JumpToIndexRequested += async idx => await _ipc.SendAsync<PlaybackStateSnapshot>(IpcCommands.PlayEntryAt, idx);
        _queuePanel.RemoveSourceGroupRequested += async gid => await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.RemoveSourceGroup, gid);
        _queuePanel.ReorderEntriesRequested += async (ids, target) =>
            await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.ReorderQueue, new ReorderQueueRequest { EntryIds = ids, TargetIndex = target });
        _queuePanel.MoveToPlayNextRequested += async ids => await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.MoveToPlayNext, ids);
        _queuePanel.RemoveEntriesRequested += async ids => await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.RemoveQueueEntries, ids);
        _queuePanel.ShuffleRemainingRequested += async () => await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.ShuffleRemaining);
        _queuePanel.ClearUpcomingRequested += async () => await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.ClearUpcoming);
        _queuePanel.AutoRadioToggled += async enabled => await _ipc.SendAsync<bool>(IpcCommands.SetAutoRadio, enabled);
        _queuePanel.StartRadioRequested += async tr =>
            await StartRadioInteractiveAsync(new[] { tr.TrackUri }, tr.DisplayTitle, "Track");
        _queuePanel.ToggleFavoriteRequested += async tr => await ToggleFavoriteAsync(tr);
        _queuePanel.SaveQueueAsPlaylistRequested += async () =>
        {
            var dlg = new TextInputDialog(Lang.T(StringKeys.QueueSaveAsPlaylist), Lang.T(StringKeys.PromptPlaylistNameLabel), "Queue Mix") { Owner = this };
            if (dlg.ShowDialog() == true)
                await _ipc.SendAsync<PlaylistSummary>(IpcCommands.SaveQueueAsPlaylist, dlg.ResponseText);
        };
    }

    partial void OnStateHydrated(FullStateHydration h)
    {
        EnsureChromeInitialized();
        _favoriteUris = new HashSet<string>(h.FavoriteTrackUris ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        _trackListView.SetAvailablePlaylists(_playlists);
        _browseView.SetAvailableSources(_folders, _playlists);
        _bottomBar.UpdateState(_playback);
        _queuePanel.UpdateQueue(_queue);
        _queuePanel.UpdateAutoRadioState(_settings.AutoRadioOnQueueEnd);
        ApplyFavoritesToAllViews();

        _ = RestoreStartupSourceAsync();
    }

    private async Task RestoreStartupSourceAsync()
    {
        var target = StartupSourceResolver.Resolve(_playback, _queue, _folders, _playlists);

        switch (target.Kind)
        {
            case StartupTargetKind.Folder:
            {
                var folder = _folders.FirstOrDefault(f => string.Equals(f.Id, target.FolderId, StringComparison.OrdinalIgnoreCase));
                if (folder != null)
                {
                    Sidebar.SetActiveKey($"folder:{folder.Id}");
                    await OpenFolderViewAsync(folder);
                    _ = RefreshMixesAsync(forceRefresh: false);
                    return;
                }
                break;
            }
            case StartupTargetKind.Playlist:
            {
                var pl = _playlists.FirstOrDefault(p => string.Equals(p.Name, target.PlaylistName, StringComparison.OrdinalIgnoreCase));
                if (pl != null)
                {
                    Sidebar.SetActiveKey($"playlist:{pl.Name}");
                    await OpenPlaylistViewAsync(pl);
                    _ = RefreshMixesAsync(forceRefresh: false);
                    return;
                }
                break;
            }
            case StartupTargetKind.Album:
            {
                _ = RefreshMixesAsync(forceRefresh: false);
                await OpenCatalogBrowseViewAsync(CatalogBrowseKind.Albums);
                if (!string.IsNullOrWhiteSpace(target.AlbumName))
                    _browseView.TryOpenDetailByTitle(target.AlbumName, target.ArtistName);
                return;
            }
            case StartupTargetKind.Artist:
            {
                _ = RefreshMixesAsync(forceRefresh: false);
                await OpenCatalogBrowseViewAsync(CatalogBrowseKind.Artists);
                if (!string.IsNullOrWhiteSpace(target.ArtistName))
                    _browseView.TryOpenDetailByTitle(target.ArtistName);
                return;
            }
            case StartupTargetKind.Mix:
            {
                await RefreshMixesAsync(forceRefresh: false);
                var mix = FindMixByStartupLabel(target.MixLabel);
                if (mix != null)
                    await OpenMixViewAsync(mix);
                else
                    await OpenMixesHubAsync();
                return;
            }
            case StartupTargetKind.MixesHub:
            {
                await OpenMixesHubAsync();
                return;
            }
        }

        _topBar.SetHeader(Lang.T(StringKeys.AppTitle), "", showQuickActions: true);
        _ = RefreshMixesAsync(forceRefresh: false);
    }

    private GeneratedMix? FindMixByStartupLabel(string? mixLabel)
    {
        if (string.IsNullOrWhiteSpace(mixLabel) || _loadedMixes.Count == 0)
            return null;

        string trimmed = mixLabel.Trim();
        var exact = _loadedMixes.FirstOrDefault(m =>
            string.Equals(m.Title, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Id, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(MixesOverviewView.FormatMixDisplayTitle(m), trimmed, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;

        if (trimmed.Contains("Daylist", StringComparison.OrdinalIgnoreCase))
            return _loadedMixes.FirstOrDefault(m => m.Kind == MixKind.Daylist);

        if (trimmed.Contains("Rediscover", StringComparison.OrdinalIgnoreCase))
            return _loadedMixes.FirstOrDefault(m => m.Kind == MixKind.Rediscover);

        return null;
    }

    partial void OnIpcEventDispatched(string eventName, JsonElement? payload)
    {
        if (!_chromeInitialized) return;

        switch (eventName)
        {
            case IpcEvents.PlaybackChanged:
                _bottomBar.UpdateState(_playback);
                UpdateBottomBarFavoriteState();
                _expandedView?.UpdateState(_playback, _isExpanded);
                break;

            case IpcEvents.PositionTick when payload.HasValue:
                long posMs = payload.Value.TryGetProperty("positionMs", out var p) ? p.GetInt64() : 0;
                long durMs = payload.Value.TryGetProperty("durationMs", out var d) ? d.GetInt64() : 0;
                _playback = _playback with
                {
                    PositionMs = posMs,
                    DurationMs = durMs > 0 ? durMs : _playback.DurationMs
                };
                _bottomBar.UpdatePosition(posMs, durMs);
                _expandedView?.UpdateActiveLyricPosition(posMs);
                break;

            case IpcEvents.QueueChanged:
                _queuePanel.UpdateQueue(_queue);
                break;

            case IpcEvents.LibraryChanged:
                _trackListView.SetAvailablePlaylists(_playlists);
                _browseView.SetAvailableSources(_folders, _playlists);
                if (_activeViewKind == MiddleViewKind.TrackList)
                {
                    if (_activeFolder != null) _ = OpenFolderViewAsync(_activeFolder);
                    else if (_activePlaylist != null) _ = OpenPlaylistViewAsync(_activePlaylist);
                }
                else if (_activeViewKind is MiddleViewKind.Albums or MiddleViewKind.Artists)
                {
                    _ = _browseView.RefreshAsync();
                }
                break;

            case IpcEvents.SettingsUpdated:
                _queuePanel.UpdateAutoRadioState(_settings.AutoRadioOnQueueEnd);
                if (_settingsView is SettingsView sv && _activeViewKind == MiddleViewKind.Settings)
                {
                    _ = sv.RefreshFromDaemonAsync();
                }
                break;

            case IpcEvents.SonicProgress when payload.HasValue:
                int analyzed = payload.Value.TryGetProperty("analyzedCount", out var aEl) ? aEl.GetInt32() : 0;
                int total = payload.Value.TryGetProperty("totalCount", out var tEl) ? tEl.GetInt32() : 0;
                bool isRunning = payload.Value.TryGetProperty("isRunning", out var rEl) && rEl.GetBoolean();
                _mixesHubView.UpdateSonicProgress(analyzed, total, isRunning);
                break;

            case IpcEvents.FavoritesChanged when payload.HasValue:
                var favList = payload.Value.Deserialize<List<string>>(IpcJson.Options) ?? new List<string>();
                _favoriteUris = new HashSet<string>(favList, StringComparer.OrdinalIgnoreCase);
                ApplyFavoritesToAllViews();
                break;
        }
    }

    private void ApplyFavoritesToAllViews()
    {
        if (!_chromeInitialized) return;
        _trackListView.SetFavoriteUris(_favoriteUris);
        _browseView.SetFavoriteUris(_favoriteUris);
        _queuePanel.SetFavoriteUris(_favoriteUris);
        UpdateBottomBarFavoriteState();
    }

    private void UpdateBottomBarFavoriteState()
    {
        var track = _playback.CurrentEntry?.Track;
        bool hasTrack = track != null && !string.IsNullOrWhiteSpace(track.TrackUri);
        bool isFav = hasTrack && _favoriteUris.Contains(track!.TrackUri);
        _bottomBar.UpdateFavoriteState(isFav, hasTrack, track?.TrackUri);
    }

    private async Task ToggleFavoriteAsync(TrackRef track)
    {
        if (string.IsNullOrWhiteSpace(track.TrackUri)) return;

        // Optimistic UI update for zero-latency heart animation
        if (!_favoriteUris.Add(track.TrackUri))
            _favoriteUris.Remove(track.TrackUri);
        ApplyFavoritesToAllViews();

        try
        {
            var res = await _ipc.SendAsync<FavoriteToggleResult>(IpcCommands.ToggleFavorite, track);
            if (res?.FavoriteUris != null)
            {
                _favoriteUris = new HashSet<string>(res.FavoriteUris, StringComparer.OrdinalIgnoreCase);
                ApplyFavoritesToAllViews();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow", $"ToggleFavorite failed: {ex.Message}");
        }
    }

    private void CollapseExpandedIfOpen()
    {
        if (_isExpanded) SetExpandedNowPlaying(false, animate: false);
    }

    public async Task OpenFolderViewAsync(WatchedFolder folder)
    {
        CollapseExpandedIfOpen();
        _activeViewKind = MiddleViewKind.TrackList;
        _activeFolder = folder;
        _activePlaylist = null;
        _activeMix = null;
        TopBarBorder.Visibility = Visibility.Visible;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        MiddleContentHost.Content = _trackListView;

        var tracks = await _ipc.SendAsync<List<TrackRef>>(IpcCommands.GetFolderTracks, folder.Id) ?? new();
        _loadedViewTracks = tracks;
        _loadedViewPositions = Enumerable.Range(0, tracks.Count).ToArray();
        _topBar.SetHeader(folder.Name, $"{tracks.Count} tracks", showQuickActions: true);
        ApplyFilterAndSortToCurrentTracks();
    }

    public async Task OpenPlaylistViewAsync(PlaylistSummary playlist)
    {
        CollapseExpandedIfOpen();
        _activeViewKind = MiddleViewKind.TrackList;
        _activeFolder = null;
        _activePlaylist = playlist;
        _activeMix = null;
        TopBarBorder.Visibility = Visibility.Visible;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        MiddleContentHost.Content = _trackListView;

        var items = await _ipc.SendAsync<List<PlaylistTrackItem>>(IpcCommands.GetPlaylistTracks, playlist.Name) ?? new();
        _loadedViewTracks = items.Select(i => i.Track).ToList();
        _loadedViewPositions = items.Select(i => i.Position).ToList();
        string displayName = CsvPlaylistStore.IsFavoritesPlaylist(playlist.Name)
            ? Lang.T(StringKeys.PlaylistFavorites)
            : playlist.Name;
        _topBar.SetHeader(displayName, $"{items.Count} tracks", showQuickActions: true);
        ApplyFilterAndSortToCurrentTracks();
    }

    public void OpenSettingsView(string? section = null)
    {
        CollapseExpandedIfOpen();
        _activeViewKind = MiddleViewKind.Settings;
        Sidebar.SetActiveKey("settings");
        TopBarBorder.Visibility = Visibility.Collapsed;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        EnsureSettingsViewCreated(section);
        MiddleContentHost.Content = _settingsView;
    }

    public async Task OpenCatalogBrowseViewAsync(CatalogBrowseKind kind)
    {
        CollapseExpandedIfOpen();
        _activeViewKind = kind == CatalogBrowseKind.Artists ? MiddleViewKind.Artists : MiddleViewKind.Albums;
        _activeFolder = null;
        _activePlaylist = null;
        _activeMix = null;
        Sidebar.SetActiveKey(kind == CatalogBrowseKind.Artists ? "artists" : "albums");
        TopBarBorder.Visibility = Visibility.Collapsed;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        MiddleContentHost.Content = _browseView;

        _browseView.SetAvailableSources(_folders, _playlists);
        await _browseView.OpenModeAsync(kind);
    }

    public async Task OpenMixesHubAsync()
    {
        CollapseExpandedIfOpen();
        _activeViewKind = MiddleViewKind.MixesHub;
        _activeFolder = null;
        _activePlaylist = null;
        _activeMix = null;
        Sidebar.SetActiveKey("mixes");
        TopBarBorder.Visibility = Visibility.Collapsed;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        MiddleContentHost.Content = _mixesHubView;

        await RefreshMixesAsync(forceRefresh: false);
    }

    public Task OpenMixViewAsync(GeneratedMix mix)
    {
        CollapseExpandedIfOpen();
        _activeViewKind = MiddleViewKind.TrackList;
        _activeFolder = null;
        _activePlaylist = null;
        _activeMix = mix;
        Sidebar.SetActiveKey($"mix:{mix.Id}");
        TopBarBorder.Visibility = Visibility.Visible;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        MiddleContentHost.Content = _trackListView;

        _loadedViewTracks = mix.Tracks;
        _loadedViewPositions = Enumerable.Range(0, mix.Tracks.Count).ToArray();
        string countText = string.Format(Lang.T(StringKeys.BrowseTracksCount), mix.Tracks.Count);
        _topBar.SetHeader(MixesOverviewView.FormatMixDisplayTitle(mix), $"{countText} · {mix.Subtitle}", showQuickActions: true, showSaveMixButton: true);
        ApplyFilterAndSortToCurrentTracks();
        return Task.CompletedTask;
    }

    public async Task OpenStatsViewAsync()
    {
        CollapseExpandedIfOpen();
        _activeViewKind = MiddleViewKind.Stats;
        _activeFolder = null;
        _activePlaylist = null;
        _activeMix = null;
        Sidebar.SetActiveKey("stats");
        TopBarBorder.Visibility = Visibility.Collapsed;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        MiddleContentHost.Content = _statsView;

        await _statsView.RefreshAsync();
    }

    public Task OpenStatsPlaylistViewAsync(GeneratedMix statsPlaylist)
    {
        CollapseExpandedIfOpen();
        _activeViewKind = MiddleViewKind.TrackList;
        _activeFolder = null;
        _activePlaylist = null;
        _activeMix = statsPlaylist;
        Sidebar.SetActiveKey("stats");
        TopBarBorder.Visibility = Visibility.Visible;
        MiddleWorkspaceBorder.Visibility = Visibility.Visible;
        MiddleContentHost.Visibility = Visibility.Visible;
        MiddleContentHost.Content = _trackListView;

        _loadedViewTracks = statsPlaylist.Tracks;
        _loadedViewPositions = Enumerable.Range(0, statsPlaylist.Tracks.Count).ToArray();
        string countText = string.Format(Lang.T(StringKeys.BrowseTracksCount), statsPlaylist.Tracks.Count);
        _topBar.SetHeader(statsPlaylist.Title, $"{countText} · {statsPlaylist.Subtitle}", showQuickActions: true, showSaveMixButton: true, showBackButton: true);
        ApplyFilterAndSortToCurrentTracks();
        return Task.CompletedTask;
    }

    private async Task RefreshMixesAsync(bool forceRefresh)
    {
        try
        {
            var hub = await _ipc.SendAsync<MixesHubSnapshot>(IpcCommands.GetMixesHub, forceRefresh);
            if (hub == null) return;

            var localizedMixes = hub.Mixes
                .Select(m => m with { Title = MixesOverviewView.FormatMixDisplayTitle(m) })
                .ToList();
            var localizedHub = hub with { Mixes = localizedMixes };

            _loadedMixes = localizedMixes;
            Sidebar.SetMixes(localizedMixes);
            _mixesHubView.UpdateSnapshot(localizedHub);

            if (_activeMix != null)
            {
                var updated = localizedMixes.FirstOrDefault(m => string.Equals(m.Id, _activeMix.Id, StringComparison.OrdinalIgnoreCase));
                if (updated != null)
                    _activeMix = updated;
            }
        }
        catch { }
    }

    partial void OnMixesChangedEvent()
    {
        if (_chromeInitialized)
        {
            _ = RefreshMixesAsync(forceRefresh: false);
            if (_activeViewKind == MiddleViewKind.Stats)
                _ = _statsView.RefreshAsync();
        }
    }

    partial void OnLibraryListsRefreshed()
    {
        if (!_chromeInitialized) return;
        _trackListView.SetAvailablePlaylists(_playlists);
        _browseView.SetAvailableSources(_folders, _playlists);
        _ = RefreshMixesAsync(forceRefresh: false);
        if (_activeViewKind is MiddleViewKind.Albums or MiddleViewKind.Artists)
        {
            _ = _browseView.RefreshAsync();
        }
    }

    private async Task StartRadioInteractiveAsync(IReadOnlyList<string> seedTrackUris, string seedLabel, string seedKind)
    {
        await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.StartRadio, new RadioSeedRequest
        {
            SeedKind = seedKind,
            SeedLabel = seedLabel,
            SeedTrackUris = seedTrackUris,
            Count = 25,
            PlayImmediately = true
        });
    }

    private async Task SaveMixAsPlaylistInteractiveAsync(GeneratedMix mix)
    {
        if (mix.Tracks.Count == 0) return;
        var dlg = new TextInputDialog(
            Lang.T(StringKeys.MixesSaveAsPlaylist),
            Lang.T(StringKeys.PromptPlaylistNameLabel),
            MixesOverviewView.FormatMixDisplayTitle(mix)) { Owner = this };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResponseText))
        {
            await _ipc.SendAsync<PlaylistSummary>(IpcCommands.CreatePlaylist, new CreatePlaylistRequest(dlg.ResponseText));
            await _ipc.SendAsync<List<PlaylistSummary>>(IpcCommands.AddToPlaylist, new AddToPlaylistRequest(dlg.ResponseText, mix.Tracks));
        }
    }

    private void EnsureSettingsViewCreated(string? section)
    {
        if (_settingsView == null)
        {
            _settingsView = new SettingsView(this, _ipc);
        }
        if (_settingsView is SettingsView view)
        {
            _ = view.RefreshFromDaemonAsync();
            view.ScrollToSection(section);
        }
    }

    private void ToggleExpandedNowPlaying()
        => SetExpandedNowPlaying(!_isExpanded, animate: true);

    private async Task RequestSeekAsync(long targetMs)
    {
        try
        {
            long dur = _playback.DurationMs > 0 ? _playback.DurationMs : (_playback.CurrentEntry?.Track.DurationMs ?? 0);
            long clamped = dur > 0 ? Math.Clamp(targetMs, 0, dur) : Math.Max(0, targetMs);
            _playback = _playback with { PositionMs = clamped };
            await _ipc.SendAsync(IpcCommands.Seek, clamped);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow", $"Seek IPC request failed: {ex.Message}");
        }
    }

    private void SetExpandedNowPlaying(bool expand, bool animate)
    {
        if (_isExpanded == expand) return;

        _isExpanded = expand;
        int version = ++_expandAnimVersion;
        _bottomBar.UpdateExpandedState(_isExpanded);

        ExpandedOverlayHost.BeginAnimation(OpacityProperty, null);
        ExpandedOverlayTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        ExpandedOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ExpandedOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        MiddleWorkspaceBorder.BeginAnimation(OpacityProperty, null);

        if (_isExpanded)
        {
            if (_expandedView == null)
            {
                _expandedView = new ExpandedNowPlayingView();
                _expandedView.SeekToTimestampRequested += ms =>
                {
                    _bottomBar.BeginOptimisticSeek(ms);
                    _ = RequestSeekAsync(ms);
                };
                _expandedView.FetchLyricsRequested += async () =>
                    await _ipc.SendAsync<LyricsDocument>(IpcCommands.GetActiveLyrics) ?? LyricsDocument.Empty;
                _expandedView.BackRequested += () => SetExpandedNowPlaying(false, animate: true);
            }

            TopBarBorder.Visibility = Visibility.Collapsed;
            MiddleWorkspaceBorder.Visibility = Visibility.Collapsed;
            ExpandedOverlayHost.Content = _expandedView;
            ExpandedOverlayHost.Visibility = Visibility.Visible;
            _expandedView.UpdateState(_playback, isVisible: true);

            if (animate)
            {
                var dur = TimeSpan.FromMilliseconds(150);
                ExpandedOverlayHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ExpandEase });
                ExpandedOverlayTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(28.0, 0.0, dur) { EasingFunction = ExpandEase });
                ExpandedOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.98, 1.0, dur) { EasingFunction = ExpandEase });
                ExpandedOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.98, 1.0, dur) { EasingFunction = ExpandEase });
            }
            else
            {
                ExpandedOverlayHost.Opacity = 1.0;
                ExpandedOverlayTranslate.Y = 0.0;
                ExpandedOverlayScale.ScaleX = 1.0;
                ExpandedOverlayScale.ScaleY = 1.0;
            }
        }
        else
        {
            void FinishCollapse()
            {
                ExpandedOverlayHost.Visibility = Visibility.Collapsed;
                ExpandedOverlayHost.Opacity = 1.0;
                ExpandedOverlayTranslate.Y = 0.0;
                ExpandedOverlayScale.ScaleX = 1.0;
                ExpandedOverlayScale.ScaleY = 1.0;
                MiddleWorkspaceBorder.Opacity = 1.0;
                MiddleWorkspaceBorder.Visibility = Visibility.Visible;
                MiddleContentHost.Visibility = Visibility.Visible;
                TopBarBorder.Visibility = _activeViewKind == MiddleViewKind.TrackList ? Visibility.Visible : Visibility.Collapsed;
                _expandedView?.ReleaseHeavyAssets();
            }

            if (!animate)
            {
                FinishCollapse();
                return;
            }

            var dur = TimeSpan.FromMilliseconds(150);
            var fadeOut = new DoubleAnimation(0.0, dur) { EasingFunction = ExpandEase };
            fadeOut.Completed += (_, _) =>
            {
                if (version != _expandAnimVersion) return;
                FinishCollapse();
                MiddleWorkspaceBorder.BeginAnimation(
                    OpacityProperty,
                    new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(100)) { EasingFunction = ExpandEase });
            };

            ExpandedOverlayHost.BeginAnimation(OpacityProperty, fadeOut);
            ExpandedOverlayTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24.0, dur) { EasingFunction = ExpandEase });
            ExpandedOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.98, dur) { EasingFunction = ExpandEase });
            ExpandedOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.98, dur) { EasingFunction = ExpandEase });
        }
    }

    private async Task ApplySearchAndSortAsync(string query, bool allLocal)
    {
        if (allLocal && !string.IsNullOrWhiteSpace(query))
        {
            _activeViewKind = MiddleViewKind.TrackList;
            MiddleContentHost.Content = _trackListView;
            var results = await _ipc.SendAsync<List<TrackRef>>(IpcCommands.SearchAllLocal, query) ?? new();
            _trackListView.SetTracks(SortTracks(results), isCustomPlaylist: false);
            return;
        }

        if (allLocal && string.IsNullOrWhiteSpace(query))
        {
            if (_activeFolder != null) await OpenFolderViewAsync(_activeFolder);
            else if (_activePlaylist != null) await OpenPlaylistViewAsync(_activePlaylist);
            else if (_activeMix != null) await OpenMixViewAsync(_activeMix);
            return;
        }

        ApplyFilterAndSortToCurrentTracks();
    }

    private void ApplyFilterAndSortToCurrentTracks()
    {
        if (_activeViewKind != MiddleViewKind.TrackList) return;

        string q = _topBar.SearchQuery;
        var pairs = _loadedViewTracks
            .Select((t, i) => (Track: t, Pos: i < _loadedViewPositions.Count ? _loadedViewPositions[i] : i));

        if (!string.IsNullOrWhiteSpace(q))
        {
            pairs = pairs.Where(x =>
                x.Track.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Track.DisplayArtist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Track.Album.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        // Preserve custom playlist or curated mix manual order when no search filter and default sort
        bool isManualOrder = (_activePlaylist != null || _activeMix != null) && string.IsNullOrWhiteSpace(q) &&
                             _topBar.SelectedSortField == TrackSortField.TrackNumber && !_topBar.SortDescending;

        var sortedPairs = isManualOrder
            ? pairs.ToList()
            : SortPairs(pairs).ToList();

        _trackListView.SetTracks(
            sortedPairs.Select(x => x.Track).ToList(),
            _activePlaylist != null,
            sortedPairs.Select(x => x.Pos).ToList(),
            allowSaveFolderAsPlaylist: _activeFolder != null);
    }

    private IReadOnlyList<TrackRef> SortTracks(IEnumerable<TrackRef> tracks)
        => SortPairs(tracks.Select((t, i) => (t, i))).Select(x => x.Track).ToList();

    private IEnumerable<(TrackRef Track, int Pos)> SortPairs(IEnumerable<(TrackRef Track, int Pos)> src)
    {
        bool desc = _topBar.SortDescending;
        IOrderedEnumerable<(TrackRef Track, int Pos)> ordered = _topBar.SelectedSortField switch
        {
            TrackSortField.Title => desc ? src.OrderByDescending(x => x.Track.DisplayTitle, StringComparer.OrdinalIgnoreCase) : src.OrderBy(x => x.Track.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            TrackSortField.Artist => desc ? src.OrderByDescending(x => x.Track.DisplayArtist, StringComparer.OrdinalIgnoreCase) : src.OrderBy(x => x.Track.DisplayArtist, StringComparer.OrdinalIgnoreCase),
            TrackSortField.Album => desc ? src.OrderByDescending(x => x.Track.Album, StringComparer.OrdinalIgnoreCase) : src.OrderBy(x => x.Track.Album, StringComparer.OrdinalIgnoreCase),
            TrackSortField.Duration => desc ? src.OrderByDescending(x => x.Track.DurationMs) : src.OrderBy(x => x.Track.DurationMs),
            TrackSortField.DateAdded => desc ? src.OrderByDescending(x => x.Track.AddedUtc) : src.OrderBy(x => x.Track.AddedUtc),
            _ => desc ? src.OrderByDescending(x => x.Track.TrackNumber).ThenByDescending(x => x.Track.DisplayTitle) : src.OrderBy(x => x.Track.TrackNumber).ThenBy(x => x.Track.DisplayTitle)
        };
        return ordered;
    }

    private async Task EnqueueCurrentViewAsync(QueueInsertMode mode, int startIndex)
    {
        var tracks = _trackListView.GetAllTracks();
        await EnqueueTracksAsync(tracks, mode, startIndex);
    }

    private async Task EnqueueTracksAsync(IReadOnlyList<TrackRef> tracks, QueueInsertMode mode, int startIndex)
    {
        if (tracks.Count == 0) return;
        string label = _activeFolder != null ? $"Folder: {_activeFolder.Name}"
            : _activePlaylist != null ? $"Playlist: {_activePlaylist.Name}"
            : _activeMix != null ? MixesOverviewView.FormatMixDisplayTitle(_activeMix)
            : "Library";
        string kind = _activeFolder != null ? "Folder"
            : _activePlaylist != null ? "Playlist"
            : _activeMix != null ? "Mix"
            : "Single";

        await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.Enqueue, new EnqueueRequest
        {
            Mode = mode,
            SourceLabel = label,
            SourceKind = kind,
            StartIndex = startIndex,
            Tracks = tracks
        });
    }

    private async Task EnqueueCustomSourceAsync(IReadOnlyList<TrackRef> tracks, QueueInsertMode mode, int startIndex, string sourceLabel, string sourceKind)
    {
        if (tracks.Count == 0) return;
        await _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.Enqueue, new EnqueueRequest
        {
            Mode = mode,
            SourceLabel = sourceLabel,
            SourceKind = sourceKind,
            StartIndex = startIndex,
            Tracks = tracks
        });
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        bool typingInInput = Keyboard.FocusedElement is TextBoxBase or PasswordBox;

        if (ctrl && e.Key == Key.B)
        {
            Sidebar.ToggleCollapsed();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.F)
        {
            if (_activeViewKind is MiddleViewKind.Albums or MiddleViewKind.Artists)
                _browseView.FocusSearchBox();
            else
                _topBar.FocusSearchBox();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.Q)
        {
            SetQueuePanelVisible(!_isQueueVisible);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.E)
        {
            ToggleExpandedNowPlaying();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _isExpanded)
        {
            ToggleExpandedNowPlaying();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && (_activeViewKind is MiddleViewKind.Albums or MiddleViewKind.Artists) && _browseView.IsInDetailView)
        {
            _browseView.ExitDetailView();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _activeViewKind == MiddleViewKind.TrackList && _activeMix?.Kind == MixKind.TopStats)
        {
            _ = OpenStatsViewAsync();
            e.Handled = true;
            return;
        }

        if (typingInInput) return;

        switch (e.Key)
        {
            case Key.Space:
                _ = _ipc.SendAsync<PlaybackStateSnapshot>(IpcCommands.PlayPause);
                e.Handled = true;
                break;
            case Key.Left when ctrl:
                _ = _ipc.SendAsync<PlaybackStateSnapshot>(IpcCommands.Previous);
                e.Handled = true;
                break;
            case Key.Right when ctrl:
                _ = _ipc.SendAsync<PlaybackStateSnapshot>(IpcCommands.Next);
                e.Handled = true;
                break;
            case Key.Left:
            {
                long target = Math.Max(0, _playback.PositionMs - 5000);
                _bottomBar.BeginOptimisticSeek(target);
                _ = RequestSeekAsync(target);
                e.Handled = true;
                break;
            }
            case Key.Right:
            {
                long dur = _playback.DurationMs > 0 ? _playback.DurationMs : (_playback.CurrentEntry?.Track.DurationMs ?? 0);
                long target = dur > 0 ? Math.Min(dur, _playback.PositionMs + 5000) : _playback.PositionMs + 5000;
                _bottomBar.BeginOptimisticSeek(target);
                _ = RequestSeekAsync(target);
                e.Handled = true;
                break;
            }
            case Key.Up:
                _ = _ipc.SendAsync(IpcCommands.SetVolume, Math.Min(100.0, _playback.Volume + 5.0));
                e.Handled = true;
                break;
            case Key.Down:
                _ = _ipc.SendAsync(IpcCommands.SetVolume, Math.Max(0.0, _playback.Volume - 5.0));
                e.Handled = true;
                break;
            case Key.M:
                _ = _ipc.SendAsync(IpcCommands.SetMute, !_playback.IsMuted);
                e.Handled = true;
                break;
            case Key.S:
                _ = _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.SetShuffle, !_playback.IsShuffled);
                e.Handled = true;
                break;
            case Key.R:
                _ = _ipc.SendAsync<QueueStateSnapshot>(IpcCommands.CycleRepeat);
                e.Handled = true;
                break;
        }
    }

    partial void OnQueueVisibilityChanged(bool visible)
    {
        if (_chromeInitialized)
            _bottomBar.UpdateQueueVisibleState(visible);
    }

    partial void OnApplyLocalization()
    {
        if (!_chromeInitialized) return;
        _topBar.ApplyLocalization();
        _bottomBar.ApplyLocalization();
        _queuePanel.ApplyLocalization();
        _trackListView.ApplyLocalization();
        _browseView.ApplyLocalization();
        _mixesHubView.ApplyLocalization();
        _statsView.ApplyLocalization();
        if (_loadedMixes.Count > 0)
        {
            _loadedMixes = _loadedMixes
                .Select(m => m with { Title = MixesOverviewView.FormatMixDisplayTitle(m) })
                .ToList();
            Sidebar.SetMixes(_loadedMixes);
            if (_activeMix != null)
                _activeMix = _loadedMixes.FirstOrDefault(m => string.Equals(m.Id, _activeMix.Id, StringComparison.OrdinalIgnoreCase)) ?? _activeMix;
        }
        _expandedView?.ApplyLocalization();
        (_settingsView as ILocalizableView)?.ApplyLocalization();
    }
}
