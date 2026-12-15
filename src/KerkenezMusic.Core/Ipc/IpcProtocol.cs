using System.Text.Json;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Ipc;

public static class IpcConstants
{
    public const string PipeName = "KerkenezMusic_IPC";
    public const string TrayDaemonMutexName = @"Global\KerkenezMusic_TrayDaemon_Mutex";
    public const string MainUiMutexName = @"Global\KerkenezMusic_MainUI_Mutex";
    public const string TrayDaemonExitEventName = @"Global\KerkenezMusic_TrayDaemon_ExitEvent";
}

public static class IpcJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
}

public sealed class IpcEnvelope
{
    public string Kind { get; set; } = "request"; // request | response | event
    public string Id { get; set; } = "";
    public string Command { get; set; } = "";
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }
    public JsonElement? Payload { get; set; }
}

public static class IpcCommands
{
    public const string GetSnapshot = "get_snapshot";
    public const string PlayPause = "play_pause";
    public const string Pause = "pause";
    public const string Resume = "resume";
    public const string Stop = "stop";
    public const string Next = "next";
    public const string Previous = "previous";
    public const string Seek = "seek";
    public const string SetVolume = "set_volume";
    public const string SetMute = "set_mute";
    public const string SetShuffle = "set_shuffle";
    public const string CycleRepeat = "cycle_repeat";
    public const string SetRepeat = "set_repeat";
    public const string PlayEntryAt = "play_entry_at";

    public const string Enqueue = "enqueue";
    public const string RemoveSourceGroup = "remove_source_group";
    public const string ReorderQueue = "reorder_queue";
    public const string MoveToPlayNext = "move_to_play_next";
    public const string RemoveQueueEntries = "remove_queue_entries";
    public const string ClearUpcoming = "clear_upcoming";
    public const string ShuffleRemaining = "shuffle_remaining";

    public const string GetFolders = "get_folders";
    public const string AddFolder = "add_folder";
    public const string RemoveFolder = "remove_folder";
    public const string SetFolderRecursive = "set_folder_recursive";
    public const string SetDefaultLibraryRoot = "set_default_library_root";
    public const string RescanFolders = "rescan_folders";
    public const string GetFolderTracks = "get_folder_tracks";
    public const string SearchAllLocal = "search_all_local";
    public const string QueryLibraryCatalog = "query_library_catalog";

    public const string GetPlaylists = "get_playlists";
    public const string CreatePlaylist = "create_playlist";
    public const string RenamePlaylist = "rename_playlist";
    public const string DuplicatePlaylist = "duplicate_playlist";
    public const string DeletePlaylist = "delete_playlist";
    public const string GetPlaylistTracks = "get_playlist_tracks";
    public const string AddToPlaylist = "add_to_playlist";
    public const string RemoveFromPlaylist = "remove_from_playlist";
    public const string ReorderPlaylist = "reorder_playlist";
    public const string DeduplicatePlaylist = "deduplicate_playlist";
    public const string SaveQueueAsPlaylist = "save_queue_as_playlist";
    public const string SaveFolderAsPlaylist = "save_folder_as_playlist";
    public const string RelinkPlaylistTrack = "relink_playlist_track";
    public const string PruneUnavailablePlaylistTracks = "prune_unavailable_playlist_tracks";
    public const string ImportM3u = "import_m3u";
    public const string ExportM3u = "export_m3u";
    public const string ToggleFavorite = "toggle_favorite";
    public const string GetFavoriteUris = "get_favorite_uris";

    public const string GetActiveLyrics = "get_active_lyrics";
    public const string GetAudioDevices = "get_audio_devices";
    public const string GetSettings = "get_settings";
    public const string SaveSettings = "save_settings";
    public const string SetQueuePanelWidth = "set_queue_panel_width";
    public const string RebuildIndex = "rebuild_index";
    public const string ClearThumbCache = "clear_thumb_cache";
    public const string GetCacheStats = "get_cache_stats";

    public const string GetDaemonDiagnostics = "get_daemon_diagnostics";
    public const string GetRecentLogs = "get_recent_logs";
    public const string ShutdownDaemon = "shutdown_daemon";

    public const string GetMixesHub = "get_mixes_hub";
    public const string StartRadio = "start_radio";
    public const string SetAutoRadio = "set_auto_radio";
    public const string GetTelemetryStats = "get_telemetry_stats";
    public const string GetListeningStats = "get_listening_stats";
    public const string ClearListeningHistory = "clear_listening_history";
    public const string ReanalyzeSonicFeatures = "reanalyze_sonic_features";
}

public static class IpcEvents
{
    public const string PlaybackChanged = "playback_changed";
    public const string PositionTick = "position_tick";
    public const string QueueChanged = "queue_changed";
    public const string LibraryChanged = "library_changed";
    public const string MixesChanged = "mixes_changed";
    public const string SonicProgress = "sonic_progress";
    public const string SettingsUpdated = "settings_updated";
    public const string FavoritesChanged = "favorites_changed";
    public const string LogLine = "log_line";
}

public sealed record FullStateHydration
{
    public required PlaybackStateSnapshot Playback { get; init; }
    public required QueueStateSnapshot Queue { get; init; }
    public required AppSettings Settings { get; init; }
    public IReadOnlyList<WatchedFolder> Folders { get; init; } = Array.Empty<WatchedFolder>();
    public IReadOnlyList<PlaylistSummary> Playlists { get; init; } = Array.Empty<PlaylistSummary>();
    public IReadOnlyList<string> FavoriteTrackUris { get; init; } = Array.Empty<string>();
}

public sealed record FavoriteToggleResult(string TrackUri, bool IsFavorite, IReadOnlyList<string> FavoriteUris);

public enum QueueInsertMode
{
    PlayNow = 0,
    PlayNext = 1,
    Append = 2,
    MixAndShuffle = 3
}

public sealed record EnqueueRequest
{
    public QueueInsertMode Mode { get; init; } = QueueInsertMode.PlayNow;
    public string SourceLabel { get; init; } = "Selection";
    public string SourceKind { get; init; } = "Single";
    public string? SourceIdHint { get; init; }
    public int StartIndex { get; init; } = 0;
    public IReadOnlyList<TrackRef> Tracks { get; init; } = Array.Empty<TrackRef>();
}

public sealed record ReorderQueueRequest
{
    public IReadOnlyList<string> EntryIds { get; init; } = Array.Empty<string>();
    public int TargetIndex { get; init; }
}

public sealed record AddFolderRequest(string Path, bool Recursive = true, string? Name = null);
public sealed record SetFolderRecursiveRequest(string FolderId, bool Recursive);
public sealed record CreatePlaylistRequest(string Name);
public sealed record RenamePlaylistRequest(string OldName, string NewName);
public sealed record DuplicatePlaylistRequest(string SourceName, string NewName);
public sealed record AddToPlaylistRequest(string PlaylistName, IReadOnlyList<TrackRef> Tracks);
public sealed record RemoveFromPlaylistRequest(string PlaylistName, IReadOnlyList<int> Positions);
public sealed record ReorderPlaylistRequest(string PlaylistName, IReadOnlyList<int> SourcePositions, int TargetPosition);
public sealed record SaveFolderAsPlaylistRequest(string FolderId, string PlaylistName);
public sealed record RelinkTrackRequest(string PlaylistName, int Position, string NewPath);
public sealed record ImportM3uRequest(string M3uPath, string? PlaylistName = null);
public sealed record ExportM3uRequest(string PlaylistName, string OutputPath);

public sealed record CacheStatsInfo(long MetadataDbBytes, long ThumbCacheBytes, int IndexedTrackCount, int ThumbFileCount);
