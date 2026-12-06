using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Library;

public static class LibraryCatalogAggregator
{
    private const string UnknownAlbumKey = "__unknown_album__";
    private const string UnknownArtistKey = "__unknown_artist__";

    private static readonly char[] GenreSeparators = { ';', '/', ',', '|' };

    public static IReadOnlyList<string> ParseGenres(string? rawGenre)
    {
        if (string.IsNullOrWhiteSpace(rawGenre))
            return Array.Empty<string>();

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string part in rawGenre.Split(GenreSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0) continue;
            if (seen.Add(part))
                result.Add(part);
        }

        return result;
    }

    public static IReadOnlyList<string> ParseArtists(TrackRef track)
    {
        string raw = !string.IsNullOrWhiteSpace(track.Artist)
            ? track.Artist
            : track.AlbumArtist;

        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<string>();

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0) continue;
            if (seen.Add(part))
                result.Add(part);
        }

        return result;
    }

    public static LibraryCatalogSnapshot Build(
        IReadOnlyList<(TrackRef Track, string FolderId)> indexedTracks,
        IReadOnlyDictionary<string, IReadOnlyList<TrackRef>> playlistTracks,
        CatalogFilterRequest? request = null)
    {
        request ??= new CatalogFilterRequest();

        var selectedFolders = new HashSet<string>(
            request.FolderIds.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var selectedPlaylists = new HashSet<string>(
            request.PlaylistNames.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()),
            StringComparer.OrdinalIgnoreCase);

        bool hasSourceFilter = selectedFolders.Count > 0 || selectedPlaylists.Count > 0;

        // 1. Scope tracks by selected folders & playlists (union), deduplicated by TrackUri.
        var scopedByUri = new Dictionary<string, TrackRef>(StringComparer.OrdinalIgnoreCase);

        if (!hasSourceFilter)
        {
            foreach (var (track, _) in indexedTracks)
            {
                if (string.IsNullOrWhiteSpace(track.TrackUri)) continue;
                scopedByUri.TryAdd(track.TrackUri, track);
            }

            foreach (var plTracks in playlistTracks.Values)
            {
                foreach (var track in plTracks)
                {
                    if (string.IsNullOrWhiteSpace(track.TrackUri)) continue;
                    scopedByUri.TryAdd(track.TrackUri, track);
                }
            }
        }
        else
        {
            if (selectedFolders.Count > 0)
            {
                foreach (var (track, folderId) in indexedTracks)
                {
                    if (string.IsNullOrWhiteSpace(track.TrackUri)) continue;
                    if (selectedFolders.Contains(folderId))
                        scopedByUri.TryAdd(track.TrackUri, track);
                }
            }

            if (selectedPlaylists.Count > 0)
            {
                foreach (var (playlistName, plTracks) in playlistTracks)
                {
                    if (!selectedPlaylists.Contains(playlistName)) continue;
                    foreach (var track in plTracks)
                    {
                        if (string.IsNullOrWhiteSpace(track.TrackUri)) continue;
                        scopedByUri.TryAdd(track.TrackUri, track);
                    }
                }
            }
        }

        var scopedTracks = scopedByUri.Values.ToList();
        int totalScopedTracks = scopedTracks.Count;

        // 2. Compute genre facets across the source-scoped tracks before genre/search filtering
        //    so sibling genres remain selectable while switching sources updates available genres.
        var genreCounts = new Dictionary<string, (string DisplayName, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in scopedTracks)
        {
            foreach (string g in ParseGenres(track.Genre))
            {
                if (genreCounts.TryGetValue(g, out var entry))
                    genreCounts[g] = (entry.DisplayName, entry.Count + 1);
                else
                    genreCounts[g] = (g, 1);
            }
        }

        var availableGenres = genreCounts.Values
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(x => new GenreFacet(x.DisplayName, x.Count))
            .ToList();

        // 3. Filter by selected genres (OR across selected genres, AND with source scope).
        var selectedGenres = new HashSet<string>(
            request.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var genreFilteredTracks = selectedGenres.Count == 0
            ? scopedTracks
            : scopedTracks.Where(t => ParseGenres(t.Genre).Any(selectedGenres.Contains)).ToList();

        int totalMatchingTracks = genreFilteredTracks.Count;

        // 4. Group into albums & artists.
        var albums = GroupAlbums(genreFilteredTracks);
        var artists = GroupArtists(genreFilteredTracks);

        // 5. Apply search query.
        string query = (request.SearchQuery ?? "").Trim();
        if (!string.IsNullOrEmpty(query))
        {
            albums = albums.Where(a => AlbumMatchesQuery(a, query)).ToList();
            artists = artists.Where(a => ArtistMatchesQuery(a, query)).ToList();
        }

        // 6. Sort both lists cleanly.
        albums = SortAlbums(albums, request.SortBy, request.SortDescending);
        artists = SortArtists(artists, request.SortBy, request.SortDescending);

        return new LibraryCatalogSnapshot
        {
            Albums = albums,
            Artists = artists,
            AvailableGenres = availableGenres,
            TotalMatchingTracks = totalMatchingTracks,
            TotalScopedTracks = totalScopedTracks
        };
    }

    private static List<AlbumCatalogItem> GroupAlbums(IReadOnlyList<TrackRef> tracks)
    {
        var groups = new Dictionary<string, List<TrackRef>>(StringComparer.OrdinalIgnoreCase);

        foreach (var track in tracks)
        {
            string key;
            if (string.IsNullOrWhiteSpace(track.Album))
            {
                key = UnknownAlbumKey;
            }
            else
            {
                string albumTrim = track.Album.Trim();
                string primaryArtist = GetAlbumPrimaryArtist(track);
                key = $"{albumTrim.ToLowerInvariant()}||{primaryArtist.ToLowerInvariant()}";
            }

            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<TrackRef>();
                groups[key] = list;
            }
            list.Add(track);
        }

        var result = new List<AlbumCatalogItem>(groups.Count);
        foreach (var (key, groupTracks) in groups)
        {
            var sortedTracks = groupTracks
                .OrderBy(t => t.TrackNumber <= 0 ? int.MaxValue : t.TrackNumber)
                .ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.TrackUri, StringComparer.OrdinalIgnoreCase)
                .ToList();

            bool isUnknownAlbum = string.Equals(key, UnknownAlbumKey, StringComparison.Ordinal);
            var first = sortedTracks[0];

            string artist = "";
            bool isVariousArtists = false;
            if (isUnknownAlbum)
            {
                var distinctArtists = sortedTracks
                    .Select(GetAlbumPrimaryArtist)
                    .Where(a => !string.IsNullOrWhiteSpace(a))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (distinctArtists.Count == 1)
                    artist = distinctArtists[0];
                else if (distinctArtists.Count > 1)
                    isVariousArtists = true;
            }
            else
            {
                artist = sortedTracks
                    .Select(GetAlbumPrimaryArtist)
                    .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? "";
            }

            string coverUri = sortedTracks.FirstOrDefault(t => t.HasEmbeddedArt)?.TrackUri ?? first.TrackUri;
            int year = sortedTracks.Select(t => t.Year).Where(y => y > 0).DefaultIfEmpty(0).Max();
            long totalDuration = sortedTracks.Sum(t => Math.Max(0L, t.DurationMs));
            DateTimeOffset latestAdded = sortedTracks.Max(t => t.AddedUtc);
            var genres = CollectDistinctSortedGenres(sortedTracks);

            result.Add(new AlbumCatalogItem
            {
                Key = key,
                Name = isUnknownAlbum ? "" : first.Album.Trim(),
                IsUnknownAlbum = isUnknownAlbum,
                Artist = artist,
                IsVariousArtists = isVariousArtists,
                Year = year,
                TrackCount = sortedTracks.Count,
                TotalDurationMs = totalDuration,
                LatestAddedUtc = latestAdded,
                CoverTrackUri = coverUri,
                Genres = genres,
                Tracks = sortedTracks
            });
        }

        return result;
    }

    private static List<ArtistCatalogItem> GroupArtists(IReadOnlyList<TrackRef> tracks)
    {
        var groups = new Dictionary<string, (string DisplayName, bool IsUnknown, Dictionary<string, TrackRef> TracksByUri)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var track in tracks)
        {
            var parsedArtists = ParseArtists(track);
            if (parsedArtists.Count == 0)
            {
                if (!groups.TryGetValue(UnknownArtistKey, out var entry))
                {
                    entry = ("", true, new Dictionary<string, TrackRef>(StringComparer.OrdinalIgnoreCase));
                    groups[UnknownArtistKey] = entry;
                }
                entry.TracksByUri.TryAdd(track.TrackUri, track);
            }
            else
            {
                foreach (string artistName in parsedArtists)
                {
                    string key = artistName.ToLowerInvariant();
                    if (!groups.TryGetValue(key, out var entry))
                    {
                        entry = (artistName, false, new Dictionary<string, TrackRef>(StringComparer.OrdinalIgnoreCase));
                        groups[key] = entry;
                    }
                    entry.TracksByUri.TryAdd(track.TrackUri, track);
                }
            }
        }

        var result = new List<ArtistCatalogItem>(groups.Count);
        foreach (var (key, entry) in groups)
        {
            var sortedTracks = entry.TracksByUri.Values
                .OrderBy(t => string.IsNullOrWhiteSpace(t.Album) ? 1 : 0)
                .ThenBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.TrackNumber <= 0 ? int.MaxValue : t.TrackNumber)
                .ThenBy(t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.TrackUri, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int albumCount = sortedTracks
                .Select(t => t.Album.Trim())
                .Where(a => a.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            string coverUri = sortedTracks.FirstOrDefault(t => t.HasEmbeddedArt && !string.IsNullOrWhiteSpace(t.Album))?.TrackUri
                ?? sortedTracks.FirstOrDefault(t => t.HasEmbeddedArt)?.TrackUri
                ?? sortedTracks[0].TrackUri;

            int latestYear = sortedTracks.Select(t => t.Year).Where(y => y > 0).DefaultIfEmpty(0).Max();
            long totalDuration = sortedTracks.Sum(t => Math.Max(0L, t.DurationMs));
            DateTimeOffset latestAdded = sortedTracks.Max(t => t.AddedUtc);
            var genres = CollectDistinctSortedGenres(sortedTracks);

            result.Add(new ArtistCatalogItem
            {
                Key = key,
                Name = entry.IsUnknown ? "" : entry.DisplayName,
                IsUnknownArtist = entry.IsUnknown,
                AlbumCount = albumCount,
                TrackCount = sortedTracks.Count,
                TotalDurationMs = totalDuration,
                LatestYear = latestYear,
                LatestAddedUtc = latestAdded,
                CoverTrackUri = coverUri,
                Genres = genres,
                Tracks = sortedTracks
            });
        }

        return result;
    }

    private static string GetAlbumPrimaryArtist(TrackRef track)
    {
        if (!string.IsNullOrWhiteSpace(track.AlbumArtist))
            return FirstSemicolonPart(track.AlbumArtist);
        if (!string.IsNullOrWhiteSpace(track.Artist))
            return FirstSemicolonPart(track.Artist);
        return "";
    }

    private static string FirstSemicolonPart(string raw)
    {
        int idx = raw.IndexOf(';');
        string part = idx >= 0 ? raw[..idx] : raw;
        return part.Trim();
    }

    private static IReadOnlyList<string> CollectDistinctSortedGenres(IEnumerable<TrackRef> tracks)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tracks)
        {
            foreach (string g in ParseGenres(t.Genre))
                map.TryAdd(g, g);
        }
        return map.Values.OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool AlbumMatchesQuery(AlbumCatalogItem album, string query)
    {
        if (album.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (album.Artist.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (album.Genres.Any(g => g.Contains(query, StringComparison.OrdinalIgnoreCase))) return true;
        return album.Tracks.Any(t =>
            t.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            t.DisplayArtist.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static bool ArtistMatchesQuery(ArtistCatalogItem artist, string query)
    {
        if (artist.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (artist.Genres.Any(g => g.Contains(query, StringComparison.OrdinalIgnoreCase))) return true;
        return artist.Tracks.Any(t =>
            t.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            t.Album.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private static List<AlbumCatalogItem> SortAlbums(IReadOnlyList<AlbumCatalogItem> items, CatalogSortField sortBy, bool desc)
    {
        IOrderedEnumerable<AlbumCatalogItem> ordered = sortBy switch
        {
            CatalogSortField.Artist => desc
                ? items.OrderBy(a => string.IsNullOrWhiteSpace(a.Artist) ? 1 : 0)
                    .ThenByDescending(a => a.Artist, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenByDescending(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => string.IsNullOrWhiteSpace(a.Artist) ? 1 : 0)
                    .ThenBy(a => a.Artist, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),

            CatalogSortField.TrackCount => desc
                ? items.OrderByDescending(a => a.TrackCount)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.TrackCount)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),

            CatalogSortField.Year => desc
                ? items.OrderBy(a => a.Year <= 0 ? 1 : 0)
                    .ThenByDescending(a => a.Year)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.Year <= 0 ? 1 : 0)
                    .ThenBy(a => a.Year)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),

            CatalogSortField.DateAdded => desc
                ? items.OrderByDescending(a => a.LatestAddedUtc)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.LatestAddedUtc)
                    .ThenBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),

            _ => desc
                ? items.OrderBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenByDescending(a => a.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenByDescending(a => a.Artist, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.IsUnknownAlbum ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.Artist, StringComparer.OrdinalIgnoreCase)
        };

        return ordered.ToList();
    }

    private static List<ArtistCatalogItem> SortArtists(IReadOnlyList<ArtistCatalogItem> items, CatalogSortField sortBy, bool desc)
    {
        IOrderedEnumerable<ArtistCatalogItem> ordered = sortBy switch
        {
            CatalogSortField.TrackCount => desc
                ? items.OrderByDescending(a => a.TrackCount)
                    .ThenBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.TrackCount)
                    .ThenBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),

            CatalogSortField.Year => desc
                ? items.OrderBy(a => a.LatestYear <= 0 ? 1 : 0)
                    .ThenByDescending(a => a.LatestYear)
                    .ThenBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.LatestYear <= 0 ? 1 : 0)
                    .ThenBy(a => a.LatestYear)
                    .ThenBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),

            CatalogSortField.DateAdded => desc
                ? items.OrderByDescending(a => a.LatestAddedUtc)
                    .ThenBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.LatestAddedUtc)
                    .ThenBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase),

            _ => desc
                ? items.OrderBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenByDescending(a => a.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(a => a.IsUnknownArtist ? 1 : 0)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
        };

        return ordered.ToList();
    }
}
