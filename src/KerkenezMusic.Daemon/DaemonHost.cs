using System.Diagnostics;
using System.Text.Json;
using KerkenezMusic.Audio;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Queue;
using KerkenezMusic.Core.Recommendations;
using KerkenezMusic.Core.Services;

namespace KerkenezMusic.Daemon;

public sealed class DaemonHost : IDisposable
{
    private readonly AppPaths _paths;
    private readonly ConfigService _configService;
    private readonly IAudioBackend _audio;
    private readonly QueueEngine _queue;
    private readonly QueuePersistence _queuePersistence;
    private readonly FolderStore _folderStore;
    private readonly CsvPlaylistStore _playlistStore;
    private readonly MetadataIndexDb _indexDb;
    private readonly MetadataScanner _scanner;
    private readonly CoverArtExtractor _coverExtractor;
    private readonly LyricsService _lyricsService;
    private readonly LibraryWatcherService _watcher;
    private readonly SmtcController _smtc;
    private readonly ListeningTelemetryDb _listeningDb;
    private readonly BackgroundSonicAnalyzer _sonicAnalyzer;

    private readonly Timer _queueSaveTimer;
    private readonly SemaphoreSlim _playbackLock = new(1, 1);
    private readonly object _sessionLock = new();
    private readonly object _mixCacheLock = new();

    private PlaybackTelemetry _currentTelemetry = new();
    private DominantPalette _currentPalette = DominantPalette.DefaultFallback;
    private string? _preloadedEntryId;
    private ActiveListenSession? _activeSession;
    private TrackRef? _lastSessionTrack;
    private DateTimeOffset _lastSessionTrackEndedUtc;
    private bool _lastSessionWasEarlySkip;
    private MixesHubSnapshot? _cachedMixes;
    private TimeBucket _cachedMixBucket;
    private string _cachedMixDateKey = "";
    private int _mixRefreshSalt;
    private int _radioSeedCounter;
    private bool _disposed;

    private sealed class ActiveListenSession
    {
        public required TrackRef Track { get; init; }
        public required string SourceKind { get; init; }
        public required DateTimeOffset StartedUtc { get; init; }
        public required TimeBucket TimeBucket { get; init; }
        public required bool IsWeekend { get; init; }
        public long DurationMs { get; set; }
        public bool IsPlaying { get; set; }
        public long LastResumeTickMs { get; set; }
        public long AccumulatedPlayMs { get; set; }
        public long LastObservedPosMs { get; set; }
        public long MaxObservedPosMs { get; set; }
        public int SeekBackCount { get; set; }
        public bool HasSyncedLyrics { get; set; }
        public long LastLyricMs { get; set; }
        public int TotalLyricLines { get; set; }
        public long[] SyncedLineTimestamps { get; set; } = Array.Empty<long>();
    }

    public ConfigService ConfigService => _configService;
    public QueueEngine Queue => _queue;
    public IAudioBackend Audio => _audio;
    public FolderStore Folders => _folderStore;
    public CsvPlaylistStore Playlists => _playlistStore;
    public DominantPalette CurrentPalette => _currentPalette;

    public event Action<string, object?>? BroadcastEvent;
    public event Action<PlaybackStatus, TrackRef?>? TrayStateChanged;
    public event Action? ShutdownRequested;

    public DaemonHost(
        AppPaths? paths = null,
        IAudioBackend? audioBackend = null)
    {
        _paths = paths ?? AppPaths.Default;
        _paths.EnsureDirectories();
        AppLogger.Configure(_paths.LogsFolder);

        _configService = new ConfigService(_paths);
        LanguageManager.Instance.InitializeFromCultureOrConfig(_configService.Settings.Language);

        _audio = audioBackend ?? new LibMpvAudioBackend();
        _queue = new QueueEngine();
        _queuePersistence = new QueuePersistence(_paths);
        _folderStore = new FolderStore(_paths);
        _playlistStore = new CsvPlaylistStore(_paths);
        _playlistStore.EnsureFavoritesPlaylist();
        _indexDb = new MetadataIndexDb(_paths);
        _scanner = new MetadataScanner(_indexDb);
        _coverExtractor = new CoverArtExtractor(_paths);
        _lyricsService = new LyricsService();
        _watcher = new LibraryWatcherService(GetEffectiveWatchedFolders, () => _configService.Settings.DefaultLibraryRootFolder, _scanner);
        _smtc = new SmtcController();
        _listeningDb = new ListeningTelemetryDb(_paths);
        _sonicAnalyzer = new BackgroundSonicAnalyzer(_indexDb, () => _configService.Settings.EnableSonicAnalysis);
        _sonicAnalyzer.ProgressUpdated += () =>
        {
            BroadcastEvent?.Invoke(IpcEvents.SonicProgress, new
            {
                analyzedCount = _indexDb.GetSonicAnalyzedCount(),
                totalCount = _indexDb.GetTrackCount(),
                isRunning = _sonicAnalyzer.IsRunning
            });
        };
        _sonicAnalyzer.PassCompleted += () =>
        {
            InvalidateMixCache();
            BroadcastEvent?.Invoke(IpcEvents.MixesChanged, null);
        };

        _queueSaveTimer = new Timer(_ => SaveQueueNow(), null, Timeout.Infinite, Timeout.Infinite);

        WireAudioEvents();
        WireWatcherEvents();
        ApplyAudioSettings(_configService.Settings);
        RestorePersistedQueue();
    }

    public void InitializeWindowIntegrations(IntPtr trayHwnd)
    {
        _smtc.SetEnabled(_configService.Settings.EnableSmtc);
        _smtc.Initialize(trayHwnd);
        _smtc.PlayRequested += () => _ = ResumeOrPlayAsync();
        _smtc.PauseRequested += () => Pause();
        _smtc.NextRequested += () => _ = NextTrackAsync();
        _smtc.PreviousRequested += () => _ = PreviousTrackAsync();
        _smtc.StopRequested += () => Stop();

        _watcher.Configure(_configService.Settings.AutoWatchFolders);
        _ = RunStartupTasksAsync();
    }

    private async Task RunStartupTasksAsync()
    {
        try
        {
            await RescanAllFoldersInternalAsync();
            _sonicAnalyzer.TriggerScan();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DaemonHost", $"Startup tasks warning: {ex.Message}");
        }
    }

    private void WireAudioEvents()
    {
        _audio.PlaybackStateChanged += status =>
        {
            lock (_sessionLock)
            {
                if (_activeSession != null)
                {
                    long nowMs = Environment.TickCount64;
                    if (status == PlaybackStatus.Playing && !_activeSession.IsPlaying)
                    {
                        _activeSession.IsPlaying = true;
                        _activeSession.LastResumeTickMs = nowMs;
                    }
                    else if (status != PlaybackStatus.Playing && _activeSession.IsPlaying)
                    {
                        _activeSession.AccumulatedPlayMs += Math.Max(0, nowMs - _activeSession.LastResumeTickMs);
                        _activeSession.IsPlaying = false;
                    }
                }
            }

            var cur = _queue.CurrentEntry;
            _smtc.UpdatePlaybackState(status, cur?.Track, null);
            TrayStateChanged?.Invoke(status, cur?.Track);
            BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
        };

        _audio.TelemetryUpdated += telemetry =>
        {
            _currentTelemetry = telemetry;
            BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
        };

        _audio.PositionChanged += (posMs, durMs) =>
        {
            lock (_sessionLock)
            {
                if (_activeSession != null)
                {
                    if (durMs > 0) _activeSession.DurationMs = durMs;
                    if (posMs >= 0)
                    {
                        _activeSession.LastObservedPosMs = posMs;
                        if (posMs > _activeSession.MaxObservedPosMs)
                            _activeSession.MaxObservedPosMs = posMs;
                    }
                }
            }

            if (durMs > 20_000 && (durMs - posMs) <= 15_500)
            {
                _ = TryPreloadNextAsync();
            }
        };

        _audio.TrackEnded += (wasError, errMsg) =>
        {
            _ = HandleTrackEndedAsync(wasError, errMsg);
        };

        _audio.BackendError += err => AppLogger.Warn("AudioBackend", err);

        AppLogger.LogAdded += entry => BroadcastEvent?.Invoke(IpcEvents.LogLine, entry);
    }

    private void WireWatcherEvents()
    {
        _watcher.LibraryUpdated += () =>
        {
            InvalidateMixCache();
            BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
            BroadcastEvent?.Invoke(IpcEvents.MixesChanged, null);
            _sonicAnalyzer.TriggerScan();
        };
    }

    private void RestorePersistedQueue()
    {
        var saved = _queuePersistence.Load();
        if (saved != null && saved.Entries.Count > 0)
        {
            _queue.Restore(saved.Entries, saved.CurrentIndex, saved.IsShuffled, saved.RepeatMode);
        }
    }

    private void ApplyAudioSettings(AppSettings s)
    {
        _audio.SetVolume(s.Volume, s.LogarithmicVolume);
        _audio.SetMute(s.IsMuted);
        _audio.SetAudioDevice(s.AudioDeviceId);
        _audio.SetWasapiExclusive(s.WasapiExclusive);
        var rg = s.ReplayGainMode switch
        {
            "Track" => ReplayGainMode.Track,
            "Album" => ReplayGainMode.Album,
            _ => ReplayGainMode.Off
        };
        _audio.SetReplayGain(rg, s.ReplayGainPreampDb, s.PreventClipping);
        _audio.SetGapless(s.GaplessPlayback);
        _audio.SetCrossfade(s.CrossfadeSeconds);
        var crossfeed = s.CrossfeedMode switch
        {
            "Default" => CrossfeedMode.Default,
            "Cmoy" => CrossfeedMode.Cmoy,
            "JanMeier" => CrossfeedMode.JanMeier,
            _ => CrossfeedMode.Off
        };
        _audio.SetCrossfeed(crossfeed);
    }

    public PlaybackStateSnapshot BuildPlaybackSnapshot()
    {
        var cur = _queue.CurrentEntry;
        return new PlaybackStateSnapshot
        {
            Status = _audio.Status,
            CurrentEntry = cur,
            PositionMs = _audio.PositionMs,
            DurationMs = _audio.DurationMs > 0 ? _audio.DurationMs : (cur?.Track.DurationMs ?? 0),
            Volume = _audio.Volume,
            IsMuted = _audio.IsMuted,
            IsShuffled = _queue.IsShuffled,
            RepeatMode = _queue.RepeatMode,
            Telemetry = _currentTelemetry,
            Palette = _currentPalette
        };
    }

    public FullStateHydration BuildFullHydration()
    {
        var folders = GetFoldersWithCounts();
        var playlists = _playlistStore.GetPlaylists();
        return new FullStateHydration
        {
            Playback = BuildPlaybackSnapshot(),
            Queue = _queue.GetSnapshot(),
            Settings = _configService.Settings.Clone(),
            Folders = folders,
            Playlists = playlists,
            FavoriteTrackUris = _playlistStore.GetFavoriteTrackUris().ToList()
        };
    }

    public IReadOnlyList<WatchedFolder> GetEffectiveWatchedFolders()
    {
        var list = new List<WatchedFolder>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string root = _configService.Settings.DefaultLibraryRootFolder;
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    string norm = Path.GetFullPath(subDir);
                    if (!seenPaths.Add(norm)) continue;
                    string name = Path.GetFileName(norm);
                    list.Add(new WatchedFolder
                    {
                        Id = "root:" + name,
                        Name = name,
                        Path = norm,
                        Recursive = true,
                        IsFromRootScan = true
                    });
                }

                bool hasDirectAudio = Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly)
                    .Any(f => MetadataScanner.SupportedExtensions.Contains(Path.GetExtension(f)));
                if (hasDirectAudio)
                {
                    string normRoot = Path.GetFullPath(root);
                    if (seenPaths.Add(normRoot))
                    {
                        string rootName = Path.GetFileName(normRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        if (string.IsNullOrWhiteSpace(rootName)) rootName = normRoot;
                        list.Add(new WatchedFolder
                        {
                            Id = "root:__self__",
                            Name = rootName,
                            Path = normRoot,
                            Recursive = false,
                            IsFromRootScan = true
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DaemonHost", $"Failed enumerating root folder '{root}': {ex.Message}");
            }
        }

        foreach (var f in _folderStore.GetFolders())
        {
            string norm = Path.GetFullPath(f.Path);
            if (seenPaths.Add(norm))
                list.Add(f);
        }

        return list;
    }

    public IReadOnlyList<WatchedFolder> GetFoldersWithCounts()
    {
        return GetEffectiveWatchedFolders()
            .Select(f => f with { TrackCount = _indexDb.GetTrackCount(f.Id) })
            .ToList();
    }

    public async Task PlayPauseAsync()
    {
        if (_audio.Status == PlaybackStatus.Playing)
        {
            Pause();
        }
        else if (_audio.Status == PlaybackStatus.Paused)
        {
            _audio.Resume();
        }
        else
        {
            var cur = _queue.CurrentEntry ?? _queue.JumpTo(0);
            if (cur != null) await PlayEntryAsync(cur);
        }
    }

    public async Task ResumeOrPlayAsync()
    {
        if (_audio.Status == PlaybackStatus.Paused)
            _audio.Resume();
        else if (_audio.Status == PlaybackStatus.Stopped)
        {
            var cur = _queue.CurrentEntry ?? _queue.JumpTo(0);
            if (cur != null) await PlayEntryAsync(cur);
        }
    }

    public void Pause() => _audio.Pause();

    public void Stop()
    {
        FlushListeningSession(PlaybackEndReason.Stopped);
        _audio.Stop();
        _preloadedEntryId = null;
        _currentPalette = DominantPalette.DefaultFallback;
        _smtc.UpdatePlaybackState(PlaybackStatus.Stopped, _queue.CurrentEntry?.Track, null);
        TrayStateChanged?.Invoke(PlaybackStatus.Stopped, _queue.CurrentEntry?.Track);
        BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
    }

    public async Task NextTrackAsync()
    {
        FlushListeningSession(PlaybackEndReason.ManualNext);
        var next = _queue.MoveNext(isAutoAdvance: false);
        if (next != null)
        {
            await PlayEntryAsync(next);
        }
        else if (_configService.Settings.AutoRadioOnQueueEnd && await TryAppendAutoRadioAndAdvanceAsync())
        {
            // Auto-Radio appended & started playback
        }
        else
        {
            Stop();
        }
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
    }

    public async Task PreviousTrackAsync()
    {
        if (_audio.PositionMs > 4000)
        {
            SeekToMs(0);
            return;
        }

        FlushListeningSession(PlaybackEndReason.ManualPrevious);
        var prev = _queue.MovePrevious();
        if (prev != null)
        {
            await PlayEntryAsync(prev);
        }
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
    }

    public async Task JumpToQueueIndexAsync(int index)
    {
        FlushListeningSession(PlaybackEndReason.ManualJump);
        var jumped = _queue.JumpTo(index);
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
        if (jumped != null) await PlayEntryAsync(jumped);
    }

    public void ReorderQueueEntries(IReadOnlyList<string> entryIds, int targetIndex)
    {
        _queue.Reorder(entryIds, targetIndex);
        _audio.ClearPreloadedNext();
        _preloadedEntryId = null;
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
    }

    public void SeekToMs(long seekMs)
    {
        long target = Math.Max(0, seekMs);
        lock (_sessionLock)
        {
            if (_activeSession != null)
            {
                if (target + 5_000 < _activeSession.LastObservedPosMs && _activeSession.IsPlaying)
                    _activeSession.SeekBackCount++;
                _activeSession.LastObservedPosMs = target;
            }
        }
        _audio.Seek(TimeSpan.FromMilliseconds(target));
        BroadcastEvent?.Invoke(IpcEvents.PositionTick, new
        {
            positionMs = _audio.PositionMs,
            durationMs = _audio.DurationMs
        });
    }

    public string? TryGetCachedThumbnailPath(string trackUri)
    {
        if (string.IsNullOrWhiteSpace(trackUri)) return null;
        string path = _coverExtractor.GetThumbnailCachePath(trackUri);
        return File.Exists(path) ? path : null;
    }

    public Task<string?> EnsureThumbnailPathAsync(string trackUri, CancellationToken ct = default)
        => string.IsNullOrWhiteSpace(trackUri)
            ? Task.FromResult<string?>(null)
            : _coverExtractor.GetOrCreateThumbnailPathAsync(trackUri, 48, ct);

    public async Task QuickPlayFolderAsync(string folderId)
    {
        var folder = GetEffectiveWatchedFolders().FirstOrDefault(f => f.Id == folderId);
        if (folder == null) return;
        var tracks = _indexDb.GetTracksByFolder(folder.Id);
        if (tracks.Count == 0) return;

        var entry = _queue.PlayNow(tracks, $"Folder: {folder.Name}", "Folder", 0);
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
        if (entry != null) await PlayEntryAsync(entry);
    }

    public async Task QuickPlayPlaylistAsync(string playlistName)
    {
        var tracks = _playlistStore.GetTracks(playlistName, _indexDb.GetByPath).Select(x => x.Track).ToList();
        if (tracks.Count == 0) return;

        var entry = _queue.PlayNow(tracks, $"Playlist: {playlistName}", "Playlist", 0);
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
        if (entry != null) await PlayEntryAsync(entry);
    }

    public void SetVolume(double vol)
    {
        double clamped = Math.Clamp(vol, 0, 100);
        _configService.Settings.Volume = clamped;
        _audio.SetVolume(clamped, _configService.Settings.LogarithmicVolume);
        _configService.SaveConfig();
        BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
    }

    public void SetMute(bool muted)
    {
        _configService.Settings.IsMuted = muted;
        _audio.SetMute(muted);
        _configService.SaveConfig();
        BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
    }

    public void SetShuffle(bool enabled)
    {
        _queue.SetShuffle(enabled);
        _audio.ClearPreloadedNext();
        _preloadedEntryId = null;
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
        BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
    }

    public void SetRepeatMode(RepeatMode mode)
    {
        _queue.SetRepeatMode(mode);
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
        BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
    }

    public RepeatMode CycleRepeatMode()
    {
        var mode = _queue.CycleRepeatMode();
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
        BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
        return mode;
    }

    private async Task HandleTrackEndedAsync(bool wasError, string? errMsg)
    {
        FlushListeningSession(wasError ? PlaybackEndReason.Error : PlaybackEndReason.Completed);

        var next = _queue.MoveNext(isAutoAdvance: true);
        if (next != null)
        {
            await PlayEntryAsync(next);
        }
        else if (!wasError && _configService.Settings.AutoRadioOnQueueEnd && await TryAppendAutoRadioAndAdvanceAsync())
        {
            // Auto-Radio queued & started seamlessly
        }
        else
        {
            Stop();
        }
        ScheduleQueueSave();
        BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
    }

    private async Task PlayEntryAsync(QueueEntry entry)
    {
        await _playbackLock.WaitAsync();
        try
        {
            FlushListeningSession(PlaybackEndReason.ManualJump);
            _preloadedEntryId = null;

            if (string.IsNullOrWhiteSpace(entry.Track.TrackUri) || !File.Exists(entry.Track.TrackUri))
            {
                AppLogger.Warn("DaemonHost", $"Local track file not found for '{entry.Track.DisplayTitle}'.");
                return;
            }

            await _audio.LoadAndPlayAsync(new AudioSource { Uri = entry.Track.TrackUri });
            BeginListeningSession(entry);

            byte[]? coverBytes = _coverExtractor.ExtractFullResolutionBytes(entry.Track.TrackUri);
            _currentPalette = await DominantColorExtractor.ExtractFromImageBytesAsync(coverBytes);
            _smtc.UpdatePlaybackState(PlaybackStatus.Playing, entry.Track, coverBytes);
            TrayStateChanged?.Invoke(PlaybackStatus.Playing, entry.Track);

            if (_configService.Settings.EnableTrackNotifications)
            {
                NotificationService.ShowTrackNotification(entry.Track.DisplayTitle, entry.Track.DisplayArtist);
            }

            BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
        }
        finally
        {
            _playbackLock.Release();
        }
    }

    private async Task TryPreloadNextAsync()
    {
        if (!_configService.Settings.GaplessPlayback) return;
        var next = _queue.PeekNext();
        if (next == null || next.EntryId == _preloadedEntryId) return;

        _preloadedEntryId = next.EntryId;
        if (!string.IsNullOrWhiteSpace(next.Track.TrackUri) && File.Exists(next.Track.TrackUri))
        {
            await _audio.PreloadNextAsync(new AudioSource { Uri = next.Track.TrackUri });
        }
    }

    public async Task<object?> HandleIpcCommandAsync(string command, JsonElement? payload)
    {
        switch (command)
        {
            case IpcCommands.GetSnapshot:
                return BuildFullHydration();

            case IpcCommands.PlayPause:
                await PlayPauseAsync();
                return BuildPlaybackSnapshot();

            case IpcCommands.Pause:
                Pause();
                return BuildPlaybackSnapshot();

            case IpcCommands.Resume:
                await ResumeOrPlayAsync();
                return BuildPlaybackSnapshot();

            case IpcCommands.Stop:
                Stop();
                return BuildPlaybackSnapshot();

            case IpcCommands.Next:
                await NextTrackAsync();
                return BuildPlaybackSnapshot();

            case IpcCommands.Previous:
                await PreviousTrackAsync();
                return BuildPlaybackSnapshot();

            case IpcCommands.Seek:
                long seekMs = payload?.GetInt64() ?? 0;
                SeekToMs(seekMs);
                return null;

            case IpcCommands.SetVolume:
                SetVolume(payload?.GetDouble() ?? 80.0);
                return null;

            case IpcCommands.SetMute:
                SetMute(payload?.GetBoolean() ?? false);
                return null;

            case IpcCommands.SetShuffle:
                SetShuffle(payload?.GetBoolean() ?? false);
                return _queue.GetSnapshot();

            case IpcCommands.CycleRepeat:
                CycleRepeatMode();
                return _queue.GetSnapshot();

            case IpcCommands.SetRepeat:
                SetRepeatMode((RepeatMode)(payload?.GetInt32() ?? 0));
                return _queue.GetSnapshot();

            case IpcCommands.PlayEntryAt:
                int idx = payload?.GetInt32() ?? 0;
                await JumpToQueueIndexAsync(idx);
                return BuildPlaybackSnapshot();

            case IpcCommands.Enqueue:
                var enq = Deserialize<EnqueueRequest>(payload)!;
                QueueEntry? active = enq.Mode switch
                {
                    QueueInsertMode.PlayNow => _queue.PlayNow(enq.Tracks, enq.SourceLabel, enq.SourceKind, enq.StartIndex),
                    QueueInsertMode.PlayNext => _queue.PlayNext(enq.Tracks, enq.SourceLabel, enq.SourceKind),
                    QueueInsertMode.MixAndShuffle => _queue.MixAndShuffleIntoQueue(enq.Tracks, enq.SourceLabel, enq.SourceKind),
                    _ => _queue.Append(enq.Tracks, enq.SourceLabel, enq.SourceKind)
                };
                ScheduleQueueSave();
                BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
                if ((enq.Mode == QueueInsertMode.PlayNow || _audio.Status == PlaybackStatus.Stopped) && active != null)
                {
                    await PlayEntryAsync(active);
                }
                return _queue.GetSnapshot();

            case IpcCommands.RemoveSourceGroup:
                string groupId = payload?.GetString() ?? "";
                var remRes = _queue.RemoveSourceGroup(groupId);
                ScheduleQueueSave();
                BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
                if (remRes.CurrentTrackChanged)
                {
                    if (remRes.NewCurrentEntry != null) await PlayEntryAsync(remRes.NewCurrentEntry);
                    else Stop();
                }
                return _queue.GetSnapshot();

            case IpcCommands.ReorderQueue:
                var reqOrder = Deserialize<ReorderQueueRequest>(payload)!;
                ReorderQueueEntries(reqOrder.EntryIds, reqOrder.TargetIndex);
                return _queue.GetSnapshot();

            case IpcCommands.MoveToPlayNext:
                var moveIds = Deserialize<List<string>>(payload) ?? new();
                _queue.MoveToPlayNext(moveIds);
                _audio.ClearPreloadedNext();
                _preloadedEntryId = null;
                ScheduleQueueSave();
                BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
                return _queue.GetSnapshot();

            case IpcCommands.RemoveQueueEntries:
                var delIds = Deserialize<List<string>>(payload) ?? new();
                var delRes = _queue.RemoveEntries(delIds);
                ScheduleQueueSave();
                BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
                if (delRes.CurrentTrackChanged)
                {
                    if (delRes.NewCurrentEntry != null) await PlayEntryAsync(delRes.NewCurrentEntry);
                    else Stop();
                }
                return _queue.GetSnapshot();

            case IpcCommands.ClearUpcoming:
                _queue.ClearUpcoming();
                _audio.ClearPreloadedNext();
                ScheduleQueueSave();
                BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
                return _queue.GetSnapshot();

            case IpcCommands.ShuffleRemaining:
                _queue.ShuffleRemaining();
                _audio.ClearPreloadedNext();
                _preloadedEntryId = null;
                ScheduleQueueSave();
                BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
                BroadcastEvent?.Invoke(IpcEvents.PlaybackChanged, BuildPlaybackSnapshot());
                return _queue.GetSnapshot();

            case IpcCommands.GetFolders:
                return GetFoldersWithCounts();

            case IpcCommands.AddFolder:
                var addF = Deserialize<AddFolderRequest>(payload)!;
                var addedFolder = _folderStore.AddFolder(addF.Path, addF.Recursive, addF.Name);
                await _scanner.ScanFolderAsync(addedFolder);
                _watcher.RefreshWatchers();
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return GetFoldersWithCounts();

            case IpcCommands.RemoveFolder:
                string rmFid = payload?.GetString() ?? "";
                _folderStore.RemoveFolder(rmFid);
                _indexDb.DeleteByFolder(rmFid);
                _watcher.RefreshWatchers();
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return GetFoldersWithCounts();

            case IpcCommands.SetFolderRecursive:
                var recReq = Deserialize<SetFolderRecursiveRequest>(payload)!;
                _folderStore.SetRecursive(recReq.FolderId, recReq.Recursive);
                var updatedF = _folderStore.GetFolders().FirstOrDefault(f => f.Id == recReq.FolderId);
                if (updatedF != null) await _scanner.ScanFolderAsync(updatedF);
                _watcher.RefreshWatchers();
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return GetFoldersWithCounts();

            case IpcCommands.SetDefaultLibraryRoot:
                string newRoot = (payload?.GetString() ?? "").Trim();
                _configService.Settings.DefaultLibraryRootFolder = newRoot;
                _configService.SaveConfig();
                _indexDb.DeleteByFolderPrefix("root:");
                await RescanAllFoldersInternalAsync();
                _watcher.RefreshWatchers();
                BroadcastEvent?.Invoke(IpcEvents.SettingsUpdated, _configService.Settings.Clone());
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return GetFoldersWithCounts();

            case IpcCommands.RescanFolders:
                await RescanAllFoldersInternalAsync();
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return GetFoldersWithCounts();

            case IpcCommands.GetFolderTracks:
                string fid = payload?.GetString() ?? "";
                return _indexDb.GetTracksByFolder(fid);

            case IpcCommands.SearchAllLocal:
                string q = payload?.GetString() ?? "";
                return _indexDb.SearchLocal(q);

            case IpcCommands.QueryLibraryCatalog:
                var catReq = Deserialize<CatalogFilterRequest>(payload) ?? new CatalogFilterRequest();
                return BuildLibraryCatalog(catReq);

            case IpcCommands.GetPlaylists:
                return _playlistStore.GetPlaylists();

            case IpcCommands.CreatePlaylist:
                var cp = Deserialize<CreatePlaylistRequest>(payload)!;
                var createdP = _playlistStore.CreatePlaylist(cp.Name);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return createdP;

            case IpcCommands.RenamePlaylist:
                var rp = Deserialize<RenamePlaylistRequest>(payload)!;
                _playlistStore.RenamePlaylist(rp.OldName, rp.NewName);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return _playlistStore.GetPlaylists();

            case IpcCommands.DuplicatePlaylist:
                var dp = Deserialize<DuplicatePlaylistRequest>(payload)!;
                var duped = _playlistStore.DuplicatePlaylist(dp.SourceName, dp.NewName);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return duped;

            case IpcCommands.DeletePlaylist:
                string delP = payload?.GetString() ?? "";
                _playlistStore.DeletePlaylist(delP);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return _playlistStore.GetPlaylists();

            case IpcCommands.GetPlaylistTracks:
                string pName = payload?.GetString() ?? "";
                return _playlistStore.GetTracks(pName, _indexDb.GetByPath);

            case IpcCommands.AddToPlaylist:
                var atp = Deserialize<AddToPlaylistRequest>(payload)!;
                _playlistStore.AddTracks(atp.PlaylistName, atp.Tracks);
                BroadcastPlaylistMutationEffects(atp.PlaylistName);
                return _playlistStore.GetPlaylists();

            case IpcCommands.RemoveFromPlaylist:
                var rfp = Deserialize<RemoveFromPlaylistRequest>(payload)!;
                _playlistStore.RemoveTracks(rfp.PlaylistName, rfp.Positions);
                BroadcastPlaylistMutationEffects(rfp.PlaylistName);
                return _playlistStore.GetTracks(rfp.PlaylistName, _indexDb.GetByPath);

            case IpcCommands.ReorderPlaylist:
                var rop = Deserialize<ReorderPlaylistRequest>(payload)!;
                _playlistStore.ReorderTracks(rop.PlaylistName, rop.SourcePositions, rop.TargetPosition);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return _playlistStore.GetTracks(rop.PlaylistName, _indexDb.GetByPath);

            case IpcCommands.DeduplicatePlaylist:
                string dedupName = payload?.GetString() ?? "";
                int deduped = _playlistStore.Deduplicate(dedupName);
                BroadcastPlaylistMutationEffects(dedupName);
                return deduped;

            case IpcCommands.SaveQueueAsPlaylist:
                string sqName = payload?.GetString() ?? "Queue";
                var savedQ = _playlistStore.SaveTracksAsPlaylist(sqName, _queue.GetSnapshot().Entries.Select(e => e.Track));
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return savedQ;

            case IpcCommands.SaveFolderAsPlaylist:
                var sfap = Deserialize<SaveFolderAsPlaylistRequest>(payload)!;
                var fTracks = _indexDb.GetTracksByFolder(sfap.FolderId);
                var savedF = _playlistStore.SaveTracksAsPlaylist(sfap.PlaylistName, fTracks);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return savedF;

            case IpcCommands.RelinkPlaylistTrack:
                var rel = Deserialize<RelinkTrackRequest>(payload)!;
                _playlistStore.RelinkTrack(rel.PlaylistName, rel.Position, rel.NewPath, _indexDb.GetByPath);
                BroadcastPlaylistMutationEffects(rel.PlaylistName);
                return _playlistStore.GetTracks(rel.PlaylistName, _indexDb.GetByPath);

            case IpcCommands.PruneUnavailablePlaylistTracks:
                string pruneName = payload?.GetString() ?? "";
                int pruned = _playlistStore.PruneUnavailable(pruneName);
                BroadcastPlaylistMutationEffects(pruneName);
                return pruned;

            case IpcCommands.ImportM3u:
                var imp = Deserialize<ImportM3uRequest>(payload)!;
                var impSummary = _playlistStore.ImportM3u(imp.M3uPath, imp.PlaylistName, _indexDb.GetByPath);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return impSummary;

            case IpcCommands.ExportM3u:
                var exp = Deserialize<ExportM3uRequest>(payload)!;
                _playlistStore.ExportM3u(exp.PlaylistName, exp.OutputPath);
                return true;

            case IpcCommands.GetFavoriteUris:
                return _playlistStore.GetFavoriteTrackUris().ToList();

            case IpcCommands.ToggleFavorite:
                var favTrack = Deserialize<TrackRef>(payload)!;
                var favRes = _playlistStore.ToggleFavorite(favTrack);
                InvalidateMixCache();
                BroadcastEvent?.Invoke(IpcEvents.FavoritesChanged, favRes.FavoriteUris);
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                BroadcastEvent?.Invoke(IpcEvents.MixesChanged, null);
                return favRes;

            case IpcCommands.GetActiveLyrics:
                var curTrack = _queue.CurrentEntry?.Track;
                if (curTrack == null)
                    return LyricsDocument.Empty;
                return _lyricsService.LoadOnDemand(curTrack.TrackUri);

            case IpcCommands.GetAudioDevices:
                return _audio.GetAudioDevices();

            case IpcCommands.GetSettings:
                return _configService.Settings.Clone();

            case IpcCommands.SaveSettings:
                var newSettings = Deserialize<AppSettings>(payload)!;
                bool sonicToggledOn = !_configService.Settings.EnableSonicAnalysis && newSettings.EnableSonicAnalysis;
                _configService.SaveConfig(newSettings);
                LanguageManager.Instance.InitializeFromCultureOrConfig(newSettings.Language);
                ApplyAudioSettings(newSettings);
                _smtc.SetEnabled(newSettings.EnableSmtc);
                _watcher.Configure(newSettings.AutoWatchFolders);
                if (!newSettings.EnableSonicAnalysis) _sonicAnalyzer.StopCurrentRun();
                else if (sonicToggledOn) _sonicAnalyzer.TriggerScan(immediate: true);
                BroadcastEvent?.Invoke(IpcEvents.SettingsUpdated, _configService.Settings.Clone());
                return _configService.Settings.Clone();

            case IpcCommands.SetQueuePanelWidth:
                double qWidth = Math.Clamp(Math.Round(payload?.GetDouble() ?? 360.0), 240.0, 620.0);
                _configService.Settings.QueuePanelWidth = qWidth;
                _configService.SaveConfig();
                return qWidth;

            case IpcCommands.RebuildIndex:
                _indexDb.ClearAll();
                await RescanAllFoldersInternalAsync();
                BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
                return GetCacheStatsInternal();

            case IpcCommands.ClearThumbCache:
                _coverExtractor.ClearCache();
                return GetCacheStatsInternal();

            case IpcCommands.GetCacheStats:
                return GetCacheStatsInternal();

            case IpcCommands.GetDaemonDiagnostics:
                return BuildDiagnostics();

            case IpcCommands.GetRecentLogs:
                return AppLogger.GetRecentEntries();

            case IpcCommands.ShutdownDaemon:
                SaveQueueNow();
                ShutdownRequested?.Invoke();
                return true;

            case IpcCommands.GetMixesHub:
                bool forceRefresh = payload.HasValue && payload.Value.ValueKind == JsonValueKind.True;
                return BuildMixesHubSnapshot(forceRefresh);

            case IpcCommands.StartRadio:
                var radioReq = Deserialize<RadioSeedRequest>(payload) ?? new RadioSeedRequest();
                return await StartRadioAsync(radioReq);

            case IpcCommands.SetAutoRadio:
                bool autoRadio = payload.HasValue && payload.Value.GetBoolean();
                _configService.Settings.AutoRadioOnQueueEnd = autoRadio;
                _configService.SaveConfig();
                BroadcastEvent?.Invoke(IpcEvents.SettingsUpdated, _configService.Settings.Clone());
                return autoRadio;

            case IpcCommands.GetTelemetryStats:
                return BuildTasteInsightsSnapshot();

            case IpcCommands.GetListeningStats:
                var statsReq = Deserialize<ListeningStatsRequest>(payload) ?? new ListeningStatsRequest();
                return _listeningDb.QueryStats(statsReq, _indexDb.GetByPath, DateTimeOffset.UtcNow);

            case IpcCommands.ClearListeningHistory:
                _listeningDb.ClearAll();
                InvalidateMixCache();
                BroadcastEvent?.Invoke(IpcEvents.MixesChanged, null);
                return true;

            case IpcCommands.ReanalyzeSonicFeatures:
                _indexDb.ClearSonicFeatures();
                _sonicAnalyzer.TriggerScan(immediate: true);
                InvalidateMixCache();
                BroadcastEvent?.Invoke(IpcEvents.MixesChanged, null);
                return true;

            default:
                throw new InvalidOperationException($"Unknown IPC command '{command}'.");
        }
    }

    private async Task RescanAllFoldersInternalAsync()
    {
        var effective = GetEffectiveWatchedFolders();
        foreach (var f in effective)
        {
            await _scanner.ScanFolderAsync(f);
        }
    }

    private LibraryCatalogSnapshot BuildLibraryCatalog(CatalogFilterRequest req)
    {
        var activeFolderIds = GetEffectiveWatchedFolders()
            .Select(f => f.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var indexed = _indexDb.GetAllTracksWithFolderId()
            .Where(x => activeFolderIds.Contains(x.FolderId))
            .ToList();

        var playlistMap = new Dictionary<string, IReadOnlyList<TrackRef>>(StringComparer.OrdinalIgnoreCase);
        if (req.PlaylistNames.Count > 0)
        {
            foreach (string name in req.PlaylistNames)
            {
                if (string.IsNullOrWhiteSpace(name) || playlistMap.ContainsKey(name))
                    continue;
                var items = _playlistStore.GetTracks(name, _indexDb.GetByPath);
                playlistMap[name] = items.Select(i => i.Track).ToList();
            }
        }
        else if (req.FolderIds.Count == 0)
        {
            foreach (var pl in _playlistStore.GetPlaylists())
            {
                var items = _playlistStore.GetTracks(pl.Name, _indexDb.GetByPath);
                playlistMap[pl.Name] = items.Select(i => i.Track).ToList();
            }
        }

        return LibraryCatalogAggregator.Build(indexed, playlistMap, req);
    }

    private void BeginListeningSession(QueueEntry entry)
    {
        if (!_configService.Settings.EnableListeningTelemetry)
            return;

        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        DateTime nowLocal = nowUtc.ToLocalTime().DateTime;
        var session = new ActiveListenSession
        {
            Track = entry.Track,
            SourceKind = string.IsNullOrWhiteSpace(entry.SourceKind) ? "Single" : entry.SourceKind,
            StartedUtc = nowUtc,
            TimeBucket = TimeBucketHelper.FromLocalTime(nowLocal),
            IsWeekend = nowLocal.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
            DurationMs = entry.Track.DurationMs,
            IsPlaying = true,
            LastResumeTickMs = Environment.TickCount64
        };

        lock (_sessionLock)
        {
            _activeSession = session;
        }

        // Populate synced lyric timings off-thread so track start stays instantaneous
        string trackUri = entry.Track.TrackUri;
        _ = Task.Run(() => PopulateSessionLyricTimings(session, trackUri));
    }

    private void PopulateSessionLyricTimings(ActiveListenSession session, string trackUri)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(trackUri) || !File.Exists(trackUri)) return;
            var fi = new FileInfo(trackUri);
            var cached = _listeningDb.GetCachedLyricTiming(trackUri);

            if (cached != null &&
                cached.FileSizeBytes == fi.Length &&
                cached.LastWriteUtcTicks == fi.LastWriteTimeUtc.Ticks &&
                !cached.HasSyncedLyrics)
            {
                return;
            }

            var doc = _lyricsService.LoadOnDemand(trackUri);
            bool synced = doc.HasLyrics && doc.IsSynced && doc.Lines.Count > 0;
            long[] timestamps = synced ? doc.Lines.Select(l => l.TimestampMs).OrderBy(t => t).ToArray() : Array.Empty<long>();
            long lastMs = timestamps.Length > 0 ? timestamps[^1] : 0;

            _listeningDb.UpsertLyricTiming(new CachedLyricTiming(
                trackUri,
                fi.Length,
                fi.LastWriteTimeUtc.Ticks,
                synced,
                lastMs,
                timestamps.Length));

            if (!synced) return;

            lock (_sessionLock)
            {
                if (ReferenceEquals(_activeSession, session))
                {
                    session.HasSyncedLyrics = true;
                    session.LastLyricMs = lastMs;
                    session.TotalLyricLines = timestamps.Length;
                    session.SyncedLineTimestamps = timestamps;
                }
            }
        }
        catch
        {
        }
    }

    private void FlushListeningSession(PlaybackEndReason reason)
    {
        ActiveListenSession? session;
        lock (_sessionLock)
        {
            session = _activeSession;
            _activeSession = null;
        }

        if (session == null || !_configService.Settings.EnableListeningTelemetry)
            return;

        if (session.IsPlaying)
        {
            session.AccumulatedPlayMs += Math.Max(0, Environment.TickCount64 - session.LastResumeTickMs);
            session.IsPlaying = false;
        }

        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        long durMs = session.DurationMs > 0 ? session.DurationMs : session.Track.DurationMs;
        int heardLines = 0;
        if (session.HasSyncedLyrics && session.SyncedLineTimestamps.Length > 0)
        {
            long maxPos = session.MaxObservedPosMs;
            foreach (long ts in session.SyncedLineTimestamps)
            {
                if (ts <= maxPos + 600) heardLines++;
                else break;
            }
        }

        var ev = new TrackListeningEvent
        {
            TrackUri = session.Track.TrackUri,
            Title = session.Track.DisplayTitle,
            Artist = session.Track.Artist,
            Album = session.Track.Album,
            SourceKind = session.SourceKind,
            DurationMs = durMs,
            ActivePlayMs = session.AccumulatedPlayMs,
            ExitPositionMs = session.LastObservedPosMs,
            MaxPositionMs = session.MaxObservedPosMs,
            SeekBackCount = session.SeekBackCount,
            HasSyncedLyrics = session.HasSyncedLyrics,
            LastLyricMs = session.LastLyricMs,
            TotalLyricLines = session.TotalLyricLines,
            HeardLyricLines = heardLines,
            EndReason = reason,
            StartedUtc = session.StartedUtc,
            EndedUtc = nowUtc,
            TimeBucket = session.TimeBucket,
            IsWeekend = session.IsWeekend
        };

        var eval = CompletionScorer.Evaluate(ev);
        _listeningDb.RecordEvent(ev, eval);

        // Co-occurrence graph edge when transitioning within a 30-min listening session without early skips
        if (_lastSessionTrack != null &&
            !_lastSessionWasEarlySkip &&
            !eval.IsEarlySkip &&
            (ev.StartedUtc - _lastSessionTrackEndedUtc) <= TimeSpan.FromMinutes(30) &&
            (eval.CountsAsCompleted || eval.EffectiveCompletion >= 0.45))
        {
            double edgeWeight = eval.CountsAsCompleted ? 1.0 : 0.5;
            _listeningDb.RecordSessionTransition(_lastSessionTrack, session.Track, edgeWeight, nowUtc);
        }

        _lastSessionTrack = session.Track;
        _lastSessionTrackEndedUtc = nowUtc;
        _lastSessionWasEarlySkip = eval.IsEarlySkip;
        InvalidateMixCache();
    }

    private void BroadcastPlaylistMutationEffects(string playlistName)
    {
        BroadcastEvent?.Invoke(IpcEvents.LibraryChanged, null);
        if (CsvPlaylistStore.IsFavoritesPlaylist(playlistName))
        {
            InvalidateMixCache();
            BroadcastEvent?.Invoke(IpcEvents.FavoritesChanged, _playlistStore.GetFavoriteTrackUris().ToList());
            BroadcastEvent?.Invoke(IpcEvents.MixesChanged, null);
        }
    }

    private void InvalidateMixCache()
    {
        lock (_mixCacheLock)
        {
            _cachedMixes = null;
        }
    }

    private RecommendationContext BuildRecommendationContext()
    {
        var activeFolderIds = GetEffectiveWatchedFolders()
            .Select(f => f.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var indexed = _indexDb.GetAllTracksWithFolderId()
            .Where(x => activeFolderIds.Contains(x.FolderId))
            .ToList();

        var playlistMap = new Dictionary<string, IReadOnlyList<TrackRef>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pl in _playlistStore.GetPlaylists())
        {
            var items = _playlistStore.GetTracks(pl.Name, _indexDb.GetByPath);
            playlistMap[pl.Name] = items.Select(i => i.Track).ToList();
        }

        return new RecommendationContext
        {
            IndexedTracks = indexed,
            PlaylistTracks = playlistMap,
            TrackStats = _listeningDb.GetAllTrackStats(),
            TrackEdges = _listeningDb.GetTrackCoOccurrences(),
            ArtistEdges = _listeningDb.GetArtistCoOccurrences(),
            SonicFeatures = _indexDb.GetAllSonicFeatures(),
            FavoriteTrackUris = _playlistStore.GetFavoriteTrackUris(),
            TotalPlayEvents = _listeningDb.GetTotalEventCount(),
            IsSonicAnalysisRunning = _sonicAnalyzer.IsRunning
        };
    }

    private MixesHubSnapshot BuildMixesHubSnapshot(bool forceRefresh)
    {
        DateTime localNow = DateTime.Now;
        string dateKey = localNow.ToString("yyyy-MM-dd");
        TimeBucket bucket = TimeBucketHelper.FromLocalTime(localNow);

        lock (_mixCacheLock)
        {
            if (forceRefresh)
            {
                _mixRefreshSalt++;
                _cachedMixes = null;
            }

            if (_cachedMixes != null &&
                string.Equals(_cachedMixDateKey, dateKey, StringComparison.Ordinal) &&
                _cachedMixBucket == bucket)
            {
                return _cachedMixes;
            }
        }

        var ctx = BuildRecommendationContext();
        int salt;
        lock (_mixCacheLock) salt = _mixRefreshSalt;

        var snap = RecommendationEngine.GenerateMixesHub(ctx, localNow, salt);
        lock (_mixCacheLock)
        {
            _cachedMixes = snap;
            _cachedMixDateKey = dateKey;
            _cachedMixBucket = bucket;
        }
        return snap;
    }

    private TasteInsights BuildTasteInsightsSnapshot()
    {
        var hub = BuildMixesHubSnapshot(forceRefresh: false);
        return hub.Insights with
        {
            TotalPlayEvents = _listeningDb.GetTotalEventCount(),
            AnalyzedTrackCount = _indexDb.GetSonicAnalyzedCount(),
            IsSonicAnalysisRunning = _sonicAnalyzer.IsRunning
        };
    }

    private async Task<QueueStateSnapshot> StartRadioAsync(RadioSeedRequest req)
    {
        var ctx = BuildRecommendationContext();
        int salt = Interlocked.Increment(ref _radioSeedCounter);
        var tracks = RecommendationEngine.GenerateRadio(ctx, req, salt);
        if (tracks.Count > 0)
        {
            string label = string.IsNullOrWhiteSpace(req.SeedLabel) ? "Radio" : $"Radio: {req.SeedLabel}";
            var active = req.PlayImmediately
                ? _queue.PlayNow(tracks, label, "Radio", 0)
                : _queue.Append(tracks, label, "Radio");

            ScheduleQueueSave();
            BroadcastEvent?.Invoke(IpcEvents.QueueChanged, _queue.GetSnapshot());
            if (req.PlayImmediately && active != null)
                await PlayEntryAsync(active);
        }
        return _queue.GetSnapshot();
    }

    private async Task<bool> TryAppendAutoRadioAndAdvanceAsync()
    {
        try
        {
            var snapshot = _queue.GetSnapshot();
            if (snapshot.Entries.Count == 0) return false;

            var tail = snapshot.Entries[^1].Track;
            var recentExcludes = _listeningDb.GetRecentPlayedUris(40)
                .Concat(snapshot.Entries.Select(e => e.Track.TrackUri))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var ctx = BuildRecommendationContext();
            int salt = Interlocked.Increment(ref _radioSeedCounter);
            var continuation = RecommendationEngine.GenerateRadio(ctx, new RadioSeedRequest
            {
                SeedKind = "AutoRadio",
                SeedLabel = tail.DisplayTitle,
                SeedTrackUris = new[] { tail.TrackUri },
                ExcludeTrackUris = recentExcludes,
                Count = 10,
                PlayImmediately = false
            }, salt);

            if (continuation.Count == 0) return false;

            _queue.Append(continuation, "Auto-Radio", "Radio");
            var next = _queue.MoveNext(isAutoAdvance: true);
            if (next != null)
            {
                await PlayEntryAsync(next);
                return true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug("DaemonHost", $"Auto-Radio fallback skipped: {ex.Message}");
        }
        return false;
    }

    private CacheStatsInfo GetCacheStatsInternal()
    {
        var (cnt, bytes) = _coverExtractor.GetCacheStats();
        return new CacheStatsInfo(_indexDb.GetDatabaseFileSizeBytes(), bytes, _indexDb.GetTrackCount(), cnt);
    }

    public DaemonDiagnostics BuildDiagnostics()
    {
        using var proc = Process.GetCurrentProcess();
        var asms = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetName().Name ?? "")
            .Where(n => !string.IsNullOrEmpty(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n)
            .ToList();

        return new DaemonDiagnostics
        {
            ProcessId = proc.Id,
            WorkingSetMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1),
            PrivateMemoryMb = Math.Round(proc.PrivateMemorySize64 / (1024.0 * 1024.0), 1),
            LibMpvVersion = _audio.GetBackendVersion(),
            AppVersion = _configService.Settings.AppVersion,
            LoadedAssemblyCount = asms.Count,
            LoadedAssemblyNames = asms
        };
    }

    private static T? Deserialize<T>(JsonElement? el)
        => el.HasValue ? JsonSerializer.Deserialize<T>(el.Value.GetRawText(), IpcJson.Options) : default;

    private void ScheduleQueueSave()
    {
        try { _queueSaveTimer.Change(1200, Timeout.Infinite); } catch { }
    }

    public void SaveQueueNow()
    {
        if (_disposed) return;
        _queuePersistence.Save(_queue.GetSnapshot(), _audio.PositionMs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        FlushListeningSession(PlaybackEndReason.Stopped);
        _sonicAnalyzer.Dispose();
        _queueSaveTimer.Dispose();
        _queuePersistence.Save(_queue.GetSnapshot(), _audio.PositionMs);
        _watcher.Dispose();
        _smtc.Dispose();
        _audio.Dispose();
        _playbackLock.Dispose();
    }
}
