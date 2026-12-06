using System.Globalization;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Library;

public sealed class FolderStore
{
    private static readonly string[] Header = { "id", "name", "path", "recursive", "added_utc" };
    private readonly AppPaths _paths;
    private readonly object _lock = new();

    public FolderStore(AppPaths? paths = null)
    {
        _paths = paths ?? AppPaths.Default;
        _paths.EnsureDirectories();
    }

    public IReadOnlyList<WatchedFolder> GetFolders()
    {
        lock (_lock)
        {
            if (!File.Exists(_paths.FoldersCsvPath))
                return Array.Empty<WatchedFolder>();

            string raw = File.ReadAllText(_paths.FoldersCsvPath);
            var rows = CsvCodec.Parse(raw);
            var result = new List<WatchedFolder>();

            foreach (var row in rows)
            {
                if (row.Count == 0) continue;
                if (string.Equals(row[0].Trim(), "id", StringComparison.OrdinalIgnoreCase)) continue;

                string id = row.Count > 0 && !string.IsNullOrWhiteSpace(row[0]) ? row[0].Trim() : Guid.NewGuid().ToString("N")[..12];
                string path = row.Count > 2 ? row[2].Trim() : (row.Count == 1 ? row[0].Trim() : "");
                if (string.IsNullOrWhiteSpace(path)) continue;

                string name = row.Count > 1 && !string.IsNullOrWhiteSpace(row[1])
                    ? row[1].Trim()
                    : Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(name)) name = path;

                bool recursive = row.Count <= 3 || !bool.TryParse(row[3], out bool rec) || rec;
                DateTimeOffset added = row.Count > 4 && DateTimeOffset.TryParse(row[4], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
                    ? dt
                    : DateTimeOffset.UtcNow;

                result.Add(new WatchedFolder
                {
                    Id = id,
                    Name = name,
                    Path = Path.GetFullPath(path),
                    Recursive = recursive,
                    AddedUtc = added
                });
            }

            return result;
        }
    }

    public WatchedFolder AddFolder(string path, bool recursive = true, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Folder path cannot be empty.", nameof(path));

        string normalized = Path.GetFullPath(path.Trim());
        lock (_lock)
        {
            var folders = GetFolders().ToList();
            var existing = folders.FirstOrDefault(f => string.Equals(f.Path, normalized, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                return existing;

            string displayName = string.IsNullOrWhiteSpace(name)
                ? Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : name.Trim();
            if (string.IsNullOrWhiteSpace(displayName))
                displayName = normalized;

            var added = new WatchedFolder
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Name = displayName,
                Path = normalized,
                Recursive = recursive,
                AddedUtc = DateTimeOffset.UtcNow
            };
            folders.Add(added);
            SaveAll(folders);
            return added;
        }
    }

    public bool RemoveFolder(string folderId)
    {
        lock (_lock)
        {
            var folders = GetFolders().ToList();
            int removed = folders.RemoveAll(f => string.Equals(f.Id, folderId, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                SaveAll(folders);
                return true;
            }
            return false;
        }
    }

    public bool SetRecursive(string folderId, bool recursive)
    {
        lock (_lock)
        {
            var folders = GetFolders().ToList();
            int idx = folders.FindIndex(f => string.Equals(f.Id, folderId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            folders[idx] = folders[idx] with { Recursive = recursive };
            SaveAll(folders);
            return true;
        }
    }

    private void SaveAll(IEnumerable<WatchedFolder> folders)
    {
        var rows = new List<string?[]> { Header };
        foreach (var f in folders)
        {
            rows.Add(new string?[]
            {
                f.Id,
                f.Name,
                f.Path,
                f.Recursive ? "true" : "false",
                f.AddedUtc.ToString("O", CultureInfo.InvariantCulture)
            });
        }
        CsvCodec.WriteAtomic(_paths.FoldersCsvPath, rows);
    }
}
