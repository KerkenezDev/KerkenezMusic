using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Navigation;

public enum StartupTargetKind
{
    None = 0,
    Folder = 1,
    Playlist = 2,
    Album = 3,
    Artist = 4,
    Mix = 5,
    MixesHub = 6
}

public sealed record StartupTarget(
    StartupTargetKind Kind,
    string? FolderId = null,
    string? PlaylistName = null,
    string? AlbumName = null,
    string? ArtistName = null,
    string? MixLabel = null);

public static class StartupSourceResolver
{
    public static StartupTarget Resolve(
        PlaybackStateSnapshot playback,
        QueueStateSnapshot queue,
        IReadOnlyList<WatchedFolder> folders,
        IReadOnlyList<PlaylistSummary> playlists)
    {
        var candidates = new List<(string Kind, string Label, TrackRef? Track)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string kind, string label, TrackRef? track)
        {
            if (string.IsNullOrWhiteSpace(kind) && string.IsNullOrWhiteSpace(label)) return;
            string dedupKey = $"{kind}||{label}";
            if (seen.Add(dedupKey))
                candidates.Add((kind.Trim(), label.Trim(), track));
        }

        if (playback.CurrentEntry != null)
            AddCandidate(playback.CurrentEntry.SourceKind, playback.CurrentEntry.SourceLabel, playback.CurrentEntry.Track);

        if (queue.CurrentIndex >= 0 && queue.CurrentIndex < queue.Entries.Count)
        {
            var cur = queue.Entries[queue.CurrentIndex];
            AddCandidate(cur.SourceKind, cur.SourceLabel, cur.Track);
        }

        foreach (var chip in queue.SourceChips)
        {
            var matchingTrack = queue.Entries.FirstOrDefault(e =>
                string.Equals(e.SourceGroupId, chip.SourceGroupId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.SourceLabel, chip.SourceLabel, StringComparison.OrdinalIgnoreCase))?.Track;
            AddCandidate(chip.SourceKind, chip.SourceLabel, matchingTrack);
        }

        if (queue.Entries.Count > 0)
            AddCandidate(queue.Entries[0].SourceKind, queue.Entries[0].SourceLabel, queue.Entries[0].Track);

        bool sawRadio = false;
        foreach (var (kind, label, track) in candidates)
        {
            if (string.Equals(kind, "Folder", StringComparison.OrdinalIgnoreCase))
            {
                string folderName = StripPrefix(label, "Folder:");
                var match = folders.FirstOrDefault(f => string.Equals(f.Name, folderName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return new StartupTarget(StartupTargetKind.Folder, FolderId: match.Id);
            }
            else if (string.Equals(kind, "Playlist", StringComparison.OrdinalIgnoreCase))
            {
                string plName = StripPrefix(label, "Playlist:");
                var match = playlists.FirstOrDefault(p => string.Equals(p.Name, plName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return new StartupTarget(StartupTargetKind.Playlist, PlaylistName: match.Name);
            }
            else if (string.Equals(kind, "Album", StringComparison.OrdinalIgnoreCase))
            {
                string albumName = StripPrefix(label, "Album:");
                if (string.IsNullOrWhiteSpace(albumName) && track != null)
                    albumName = track.Album.Trim();
                if (!string.IsNullOrWhiteSpace(albumName))
                {
                    string? artistHint = track != null
                        ? (!string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.AlbumArtist : track.Artist)
                        : null;
                    return new StartupTarget(StartupTargetKind.Album, AlbumName: albumName, ArtistName: artistHint);
                }
            }
            else if (string.Equals(kind, "Artist", StringComparison.OrdinalIgnoreCase))
            {
                string artistName = StripPrefix(label, "Artist:");
                if (string.IsNullOrWhiteSpace(artistName) && track != null)
                    artistName = track.Artist.Trim();
                if (!string.IsNullOrWhiteSpace(artistName))
                    return new StartupTarget(StartupTargetKind.Artist, ArtistName: artistName);
            }
            else if (string.Equals(kind, "Mix", StringComparison.OrdinalIgnoreCase))
            {
                return new StartupTarget(StartupTargetKind.Mix, MixLabel: label);
            }
            else if (string.Equals(kind, "Radio", StringComparison.OrdinalIgnoreCase))
            {
                sawRadio = true;
            }
        }

        if (sawRadio && (folders.Count > 0 || playlists.Count > 0))
            return new StartupTarget(StartupTargetKind.MixesHub);

        if (folders.Count > 0)
            return new StartupTarget(StartupTargetKind.Folder, FolderId: folders[0].Id);
        if (playlists.Count > 0)
            return new StartupTarget(StartupTargetKind.Playlist, PlaylistName: playlists[0].Name);

        return new StartupTarget(StartupTargetKind.None);
    }

    private static string StripPrefix(string label, string prefix)
    {
        if (label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return label[prefix.Length..].Trim();
        return label.Trim();
    }
}
