using System.Collections.Concurrent;
using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Daemon;

public sealed class LibraryWatcherService : IDisposable
{
    private readonly Func<IReadOnlyList<WatchedFolder>> _foldersProvider;
    private readonly Func<string> _rootFolderProvider;
    private readonly MetadataScanner _scanner;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<string, WatchedFolder> _dirtyFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _debounceTimer;
    private bool _enabled = true;
    private volatile bool _rootDirty;
    private bool _disposed;

    public event Action? LibraryUpdated;

    public LibraryWatcherService(
        Func<IReadOnlyList<WatchedFolder>> foldersProvider,
        Func<string> rootFolderProvider,
        MetadataScanner scanner)
    {
        _foldersProvider = foldersProvider;
        _rootFolderProvider = rootFolderProvider;
        _scanner = scanner;
        _debounceTimer = new Timer(OnDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Configure(bool enabled)
    {
        _enabled = enabled;
        RefreshWatchers();
    }

    public void RefreshWatchers()
    {
        ClearWatchers();
        if (!_enabled || _disposed) return;

        string root = _rootFolderProvider();
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            try
            {
                var rootWatcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName,
                    EnableRaisingEvents = true
                };
                rootWatcher.Created += (_, _) => MarkRootDirty();
                rootWatcher.Deleted += (_, _) => MarkRootDirty();
                rootWatcher.Renamed += (_, _) => MarkRootDirty();
                _watchers.Add(rootWatcher);
            }
            catch { }
        }

        foreach (var folder in _foldersProvider())
        {
            if (!Directory.Exists(folder.Path)) continue;
            try
            {
                var fsw = new FileSystemWatcher(folder.Path)
                {
                    IncludeSubdirectories = folder.Recursive,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                fsw.Created += (_, e) => OnFsChanged(folder, e.FullPath);
                fsw.Deleted += (_, e) => OnFsChanged(folder, e.FullPath);
                fsw.Changed += (_, e) => OnFsChanged(folder, e.FullPath);
                fsw.Renamed += (_, e) => OnFsChanged(folder, e.FullPath);
                _watchers.Add(fsw);
            }
            catch { }
        }
    }

    private void MarkRootDirty()
    {
        _rootDirty = true;
        try { _debounceTimer.Change(750, Timeout.Infinite); } catch { }
    }

    private void OnFsChanged(WatchedFolder folder, string fullPath)
    {
        string ext = Path.GetExtension(fullPath);
        if (!string.IsNullOrEmpty(ext) && !MetadataScanner.SupportedExtensions.Contains(ext))
            return;

        _dirtyFolders[folder.Id] = folder;
        try { _debounceTimer.Change(750, Timeout.Infinite); } catch { }
    }

    private async void OnDebounceElapsed(object? state)
    {
        if (_disposed) return;
        bool changed = false;

        if (_rootDirty)
        {
            _rootDirty = false;
            RefreshWatchers();
            foreach (var folder in _foldersProvider().Where(f => f.IsFromRootScan))
            {
                try
                {
                    var res = await _scanner.ScanFolderAsync(folder);
                    if (res.UpdatedOrAdded > 0 || res.Removed > 0)
                        changed = true;
                }
                catch { }
            }
            changed = true;
        }

        if (!_dirtyFolders.IsEmpty)
        {
            var items = _dirtyFolders.Values.ToList();
            _dirtyFolders.Clear();
            foreach (var folder in items)
            {
                try
                {
                    var res = await _scanner.ScanFolderAsync(folder);
                    if (res.UpdatedOrAdded > 0 || res.Removed > 0)
                        changed = true;
                }
                catch { }
            }
        }

        if (changed)
            LibraryUpdated?.Invoke();
    }

    private void ClearWatchers()
    {
        foreach (var w in _watchers)
        {
            try { w.Dispose(); } catch { }
        }
        _watchers.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer.Dispose();
        ClearWatchers();
    }
}
