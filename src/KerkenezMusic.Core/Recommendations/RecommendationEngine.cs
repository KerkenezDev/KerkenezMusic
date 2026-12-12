using KerkenezMusic.Core.Library;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Recommendations;

public sealed record RecommendationContext
{
    public IReadOnlyList<(TrackRef Track, string FolderId)> IndexedTracks { get; init; } = Array.Empty<(TrackRef, string)>();
    public IReadOnlyDictionary<string, IReadOnlyList<TrackRef>> PlaylistTracks { get; init; } =
        new Dictionary<string, IReadOnlyList<TrackRef>>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, TrackAffinityStats> TrackStats { get; init; } =
        new Dictionary<string, TrackAffinityStats>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<CoOccurrenceEdge> TrackEdges { get; init; } = Array.Empty<CoOccurrenceEdge>();
    public IReadOnlyList<CoOccurrenceEdge> ArtistEdges { get; init; } = Array.Empty<CoOccurrenceEdge>();
    public IReadOnlyDictionary<string, TrackSonicFeatures> SonicFeatures { get; init; } =
        new Dictionary<string, TrackSonicFeatures>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> FavoriteTrackUris { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public int TotalPlayEvents { get; init; }
    public bool IsSonicAnalysisRunning { get; init; }
}

public static class RecommendationEngine
{
    private static readonly string[] MixAccents = { "#6C7CFF", "#E06C9F", "#34D399", "#F59E0B" };

    private sealed class TrackNode
    {
        public required TrackRef Track { get; init; }
        public HashSet<string> FolderIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> PlaylistNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> Artists { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
        public TrackAffinityStats? Stats { get; init; }
        public TrackSonicFeatures? Sonic { get; init; }
        public Dictionary<string, double> TrackNeighbors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public double AffinityScore { get; init; }
        public bool IsFavorite { get; init; }
    }

    private sealed class GraphData
    {
        public required List<TrackNode> Nodes { get; init; }
        public required Dictionary<string, TrackNode> ByUri { get; init; }
        public required Dictionary<string, Dictionary<string, double>> ArtistNeighbors { get; init; }
    }

    public static MixesHubSnapshot GenerateMixesHub(
        RecommendationContext ctx,
        DateTime localNow,
        int refreshSalt = 0)
    {
        var graph = BuildGraph(ctx);
        var timeBucket = TimeBucketHelper.FromLocalTime(localNow);
        int dateSeed = DateOnly.FromDateTime(localNow).DayNumber;
        var rng = new Random(HashCode.Combine(dateSeed, refreshSalt, 7919));

        var insights = BuildTasteInsights(graph, ctx, timeBucket);
        if (graph.Nodes.Count == 0)
        {
            return new MixesHubSnapshot
            {
                Mixes = Array.Empty<GeneratedMix>(),
                Insights = insights,
                DateKey = localNow.ToString("yyyy-MM-dd"),
                RefreshSalt = refreshSalt
            };
        }

        var mixes = new List<GeneratedMix>();
        var utcNow = DateTimeOffset.UtcNow;

        // 1. Daylist tailored to current time-of-day bucket
        var daylist = BuildDaylist(graph, timeBucket, rng, utcNow);
        if (daylist.TrackCount > 0)
            mixes.Add(daylist);

        // 2. Daily Mix 1..K vibe clusters
        int clusterCount = graph.Nodes.Count switch
        {
            < 6 => 1,
            < 18 => 2,
            < 45 => 3,
            _ => 4
        };

        var dailyMixes = BuildDailyMixClusters(graph, clusterCount, rng, utcNow);
        mixes.AddRange(dailyMixes);

        // 3. Rediscover / Forgotten Gems
        var rediscover = BuildRediscoverMix(graph, rng, utcNow);
        if (rediscover != null && rediscover.TrackCount >= Math.Min(3, graph.Nodes.Count))
            mixes.Add(rediscover);

        return new MixesHubSnapshot
        {
            Mixes = mixes,
            Insights = insights,
            DateKey = localNow.ToString("yyyy-MM-dd"),
            RefreshSalt = refreshSalt
        };
    }

    public static IReadOnlyList<TrackRef> GenerateRadio(
        RecommendationContext ctx,
        RadioSeedRequest request,
        int seedSalt = 0)
    {
        var graph = BuildGraph(ctx);
        if (graph.Nodes.Count == 0) return Array.Empty<TrackRef>();

        var rng = new Random(HashCode.Combine(DateTime.UtcNow.DayOfYear, seedSalt, request.SeedLabel ?? "", 4127));

        var excluded = new HashSet<string>(
            request.ExcludeTrackUris.Where(u => !string.IsNullOrWhiteSpace(u)),
            StringComparer.OrdinalIgnoreCase);

        var seedUris = request.SeedTrackUris
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var seedNodes = new List<TrackNode>();
        foreach (string uri in seedUris)
        {
            if (graph.ByUri.TryGetValue(uri, out var node))
                seedNodes.Add(node);
        }

        // Artist fallback if exact seed track URIs aren't in library map
        if (seedNodes.Count == 0 && !string.IsNullOrWhiteSpace(request.SeedLabel))
        {
            seedNodes = graph.Nodes
                .Where(n => n.Artists.Any(a => string.Equals(a, request.SeedLabel, StringComparison.OrdinalIgnoreCase)) ||
                            string.Equals(n.Track.Album, request.SeedLabel, StringComparison.OrdinalIgnoreCase))
                .Take(8)
                .ToList();
        }

        if (seedNodes.Count == 0)
            seedNodes = graph.Nodes.OrderByDescending(n => n.IsFavorite).ThenByDescending(n => n.AffinityScore).Take(3).ToList();

        var seedSet = seedNodes.Select(s => s.Track.TrackUri).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int targetCount = Math.Clamp(request.Count, 1, 60);

        var scored = new List<(TrackNode Node, double Score)>();
        foreach (var node in graph.Nodes)
        {
            if (excluded.Contains(node.Track.TrackUri)) continue;
            if (string.Equals(request.SeedKind, "Track", StringComparison.OrdinalIgnoreCase) &&
                seedSet.Contains(node.Track.TrackUri))
                continue;

            double simSum = 0.0;
            double maxSim = 0.0;
            foreach (var seed in seedNodes)
            {
                double s = ComputeSimilarity(node, seed, graph.ArtistNeighbors);
                simSum += s;
                if (s > maxSim) maxSim = s;
            }
            double meanSim = simSum / Math.Max(1, seedNodes.Count);
            double affinityFactor = Math.Clamp(node.AffinityScore * 0.08, -0.35, 0.45);
            double favBoost = node.IsFavorite ? 0.18 : 0.0;
            double jitter = (rng.NextDouble() - 0.5) * 0.14;
            double score = (0.60 * maxSim) + (0.40 * meanSim) + affinityFactor + favBoost + jitter;

            scored.Add((node, score));
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));

        var chosen = new List<TrackRef>(targetCount);
        var chosenUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Start a Single-Track Radio with the seed track first when initiating immediate playback.
        if (string.Equals(request.SeedKind, "Track", StringComparison.OrdinalIgnoreCase) &&
            request.PlayImmediately &&
            seedNodes.Count == 1 &&
            !excluded.Contains(seedNodes[0].Track.TrackUri))
        {
            chosen.Add(seedNodes[0].Track);
            chosenUris.Add(seedNodes[0].Track.TrackUri);
        }

        // Epsilon-greedy fill with artist & album cooldowns to keep queue diverse.
        var recentArtists = new Queue<string>();
        var recentAlbums = new Queue<string>();
        if (chosen.Count > 0)
            RecordCooldown(graph.ByUri[chosen[0].TrackUri], recentArtists, recentAlbums);

        var pool = new List<TrackNode>(scored.Select(s => s.Node));
        while (chosen.Count < targetCount && pool.Count > 0)
        {
            int pickIdx = -1;
            bool explore = rng.NextDouble() < 0.18 && pool.Count > 4;

            if (explore)
            {
                int cap = Math.Min(pool.Count, Math.Max(6, pool.Count / 2));
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    int idx = rng.Next(0, cap);
                    if (!HitsCooldown(pool[idx], recentArtists, recentAlbums))
                    {
                        pickIdx = idx;
                        break;
                    }
                }
            }

            if (pickIdx < 0)
            {
                for (int i = 0; i < pool.Count; i++)
                {
                    if (!HitsCooldown(pool[i], recentArtists, recentAlbums))
                    {
                        pickIdx = i;
                        break;
                    }
                }
            }

            if (pickIdx < 0) pickIdx = 0;

            var picked = pool[pickIdx];
            pool.RemoveAt(pickIdx);
            if (chosenUris.Add(picked.Track.TrackUri))
            {
                chosen.Add(picked.Track);
                RecordCooldown(picked, recentArtists, recentAlbums);
            }
        }

        return chosen;
    }

    private static GraphData BuildGraph(RecommendationContext ctx)
    {
        var byUri = new Dictionary<string, TrackNode>(StringComparer.OrdinalIgnoreCase);

        var favoriteUris = new HashSet<string>(ctx.FavoriteTrackUris, StringComparer.OrdinalIgnoreCase);
        if (ctx.PlaylistTracks.TryGetValue(CsvPlaylistStore.FavoritesPlaylistName, out var favPlaylistTracks))
        {
            foreach (var ft in favPlaylistTracks)
            {
                if (!string.IsNullOrWhiteSpace(ft.TrackUri))
                    favoriteUris.Add(ft.TrackUri);
            }
        }

        var favArtistCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var favGenreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var countedFavUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void CollectFavoriteTaste(TrackRef tr)
        {
            if (string.IsNullOrWhiteSpace(tr.TrackUri) || !favoriteUris.Contains(tr.TrackUri) || !countedFavUris.Add(tr.TrackUri))
                return;
            foreach (string a in LibraryCatalogAggregator.ParseArtists(tr))
                favArtistCounts[a] = favArtistCounts.GetValueOrDefault(a) + 1;
            foreach (string g in LibraryCatalogAggregator.ParseGenres(tr.Genre))
                favGenreCounts[g] = favGenreCounts.GetValueOrDefault(g) + 1;
        }

        foreach (var (track, _) in ctx.IndexedTracks)
            CollectFavoriteTaste(track);
        foreach (var (_, tracks) in ctx.PlaylistTracks)
        {
            foreach (var tr in tracks)
                CollectFavoriteTaste(tr);
        }

        void EnsureNode(TrackRef tr, string? folderId, string? playlistName)
        {
            if (string.IsNullOrWhiteSpace(tr.TrackUri)) return;
            if (!byUri.TryGetValue(tr.TrackUri, out var node))
            {
                ctx.TrackStats.TryGetValue(tr.TrackUri, out var stats);
                ctx.SonicFeatures.TryGetValue(tr.TrackUri, out var sonic);
                var artists = LibraryCatalogAggregator.ParseArtists(tr);
                var genres = LibraryCatalogAggregator.ParseGenres(tr.Genre);
                bool isFav = favoriteUris.Contains(tr.TrackUri);

                double baseAff = 0.0;
                if (stats != null)
                {
                    baseAff = stats.WeightedAffinity - (stats.EarlySkipCount * 0.15);
                }

                if (isFav)
                {
                    baseAff = Math.Max(baseAff + 2.5, 1.5 - ((stats?.EarlySkipCount ?? 0) * 0.15));
                }
                else if (favoriteUris.Count > 0)
                {
                    int artistHits = 0;
                    foreach (string a in artists) artistHits += favArtistCounts.GetValueOrDefault(a);
                    int genreHits = 0;
                    foreach (string g in genres) genreHits += favGenreCounts.GetValueOrDefault(g);
                    baseAff += Math.Min(0.35, (artistHits * 0.18) + (genreHits * 0.08));
                }

                node = new TrackNode
                {
                    Track = tr,
                    Artists = artists,
                    Genres = genres,
                    Stats = stats,
                    Sonic = sonic,
                    AffinityScore = baseAff,
                    IsFavorite = isFav
                };
                byUri[tr.TrackUri] = node;
            }
            if (!string.IsNullOrWhiteSpace(folderId))
                node.FolderIds.Add(folderId);
            if (!string.IsNullOrWhiteSpace(playlistName))
                node.PlaylistNames.Add(playlistName);
        }

        foreach (var (track, folderId) in ctx.IndexedTracks)
            EnsureNode(track, folderId, null);

        foreach (var (plName, tracks) in ctx.PlaylistTracks)
        {
            foreach (var tr in tracks)
                EnsureNode(tr, null, plName);
        }

        foreach (var edge in ctx.TrackEdges)
        {
            if (byUri.TryGetValue(edge.KeyA, out var na) && byUri.TryGetValue(edge.KeyB, out var nb))
            {
                na.TrackNeighbors[nb.Track.TrackUri] = edge.Weight;
                nb.TrackNeighbors[na.Track.TrackUri] = edge.Weight;
            }
        }

        var artistNeighbors = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
        foreach (var edge in ctx.ArtistEdges)
        {
            AddArtistEdge(artistNeighbors, edge.KeyA, edge.KeyB, edge.Weight);
            AddArtistEdge(artistNeighbors, edge.KeyB, edge.KeyA, edge.Weight);
        }

        var nodes = byUri.Values
            .OrderBy(n => n.Track.TrackUri, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new GraphData
        {
            Nodes = nodes,
            ByUri = byUri,
            ArtistNeighbors = artistNeighbors
        };
    }

    private static void AddArtistEdge(
        Dictionary<string, Dictionary<string, double>> map,
        string from,
        string to,
        double weight)
    {
        if (!map.TryGetValue(from, out var inner))
        {
            inner = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            map[from] = inner;
        }
        inner[to] = weight;
    }

    private static double ComputeSimilarity(
        TrackNode a,
        TrackNode b,
        Dictionary<string, Dictionary<string, double>> artistNeighbors)
    {
        if (string.Equals(a.Track.TrackUri, b.Track.TrackUri, StringComparison.OrdinalIgnoreCase))
            return 1.0;

        // 1. Co-occurrence graph similarity
        double graphSim = 0.0;
        if (a.TrackNeighbors.TryGetValue(b.Track.TrackUri, out double tWeight))
            graphSim = Math.Max(graphSim, 1.0 - Math.Exp(-tWeight / 2.5));

        double maxArtistEdge = 0.0;
        foreach (string aa in a.Artists)
        {
            if (!artistNeighbors.TryGetValue(aa, out var map)) continue;
            foreach (string ba in b.Artists)
            {
                if (map.TryGetValue(ba, out double w) && w > maxArtistEdge)
                    maxArtistEdge = w;
            }
        }
        if (maxArtistEdge > 0)
            graphSim = Math.Max(graphSim, 0.72 * (1.0 - Math.Exp(-maxArtistEdge / 3.0)));

        // 2. Curated library priors (same artist, genre overlap, shared playlist/folder, year)
        double priorSim = 0.0;
        if (SharesAnyIgnoreCase(a.Artists, b.Artists))
            priorSim += 0.45;
        if (!string.IsNullOrWhiteSpace(a.Track.Album) &&
            string.Equals(a.Track.Album, b.Track.Album, StringComparison.OrdinalIgnoreCase))
            priorSim += 0.15;

        double genreJaccard = ComputeJaccard(a.Genres, b.Genres);
        priorSim += 0.38 * genreJaccard;

        if (SharesNonFavoritesPlaylist(a.PlaylistNames, b.PlaylistNames))
            priorSim += 0.25;
        if (SharesAnyIgnoreCase(a.FolderIds, b.FolderIds))
            priorSim += 0.16;

        if (a.Track.Year > 1900 && b.Track.Year > 1900)
        {
            int diff = Math.Abs(a.Track.Year - b.Track.Year);
            if (diff <= 5) priorSim += 0.08 * (1.0 - diff / 6.0);
        }
        priorSim = Math.Clamp(priorSim, 0.0, 1.0);

        // 3. Sonic similarity (energy, brightness, dynamics, frequency balance, tempo)
        if (a.Sonic != null && b.Sonic != null)
        {
            double sonicSim = ComputeSonicSimilarity(a.Sonic, b.Sonic);
            return Math.Clamp((0.36 * graphSim) + (0.36 * sonicSim) + (0.28 * priorSim), 0.0, 1.0);
        }

        return Math.Clamp((0.46 * graphSim) + (0.54 * priorSim), 0.0, 1.0);
    }

    private static double ComputeSonicSimilarity(TrackSonicFeatures a, TrackSonicFeatures b)
    {
        double dRms = a.RmsEnergy - b.RmsEnergy;
        double dDyn = a.DynamicRange - b.DynamicRange;
        double dCent = a.SpectralCentroid - b.SpectralCentroid;
        double dRoll = a.SpectralRolloff - b.SpectralRolloff;
        double dLow = a.LowBandRatio - b.LowBandRatio;
        double dMid = a.MidBandRatio - b.MidBandRatio;
        double dHigh = a.HighBandRatio - b.HighBandRatio;
        double dFlux = a.SpectralFlux - b.SpectralFlux;
        double dBpm = (a.TempoBpm - b.TempoBpm) / 60.0;

        double distSq =
            (dRms * dRms * 1.6) +
            (dDyn * dDyn * 1.1) +
            (dCent * dCent * 1.8) +
            (dRoll * dRoll * 1.2) +
            (dLow * dLow * 1.1) +
            (dMid * dMid * 0.9) +
            (dHigh * dHigh * 1.2) +
            (dFlux * dFlux * 1.2) +
            (dBpm * dBpm * 0.55 * Math.Min(a.TempoConfidence, b.TempoConfidence));

        return Math.Exp(-distSq * 2.2);
    }

    private static GeneratedMix BuildDaylist(GraphData graph, TimeBucket bucket, Random rng, DateTimeOffset utcNow)
    {
        int targetCount = Math.Min(25, graph.Nodes.Count);
        var scored = new List<(TrackNode Node, double Score)>(graph.Nodes.Count);

        foreach (var node in graph.Nodes)
        {
            double bucketScore = node.Stats?.GetBucketScore(bucket) ?? 0.0;
            double coldMoodBias = ComputeColdTimeMoodBias(node, bucket);
            double globalAff = node.AffinityScore * 0.25;
            double favBoost = node.IsFavorite ? 0.65 : 0.0;
            double jitter = (rng.NextDouble() - 0.5) * 0.45;
            scored.Add((node, (bucketScore * 1.45) + coldMoodBias + globalAff + favBoost + jitter));
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        var selected = SelectWithCooldown(scored.Select(s => s.Node).ToList(), targetCount);

        string bucketTag = bucket switch
        {
            TimeBucket.Morning => "Morning",
            TimeBucket.Afternoon => "Afternoon",
            TimeBucket.Evening => "Evening",
            _ => "Late Night"
        };

        string title = bucket switch
        {
            TimeBucket.Morning => "Morning Daylist",
            TimeBucket.Afternoon => "Afternoon Daylist",
            TimeBucket.Evening => "Evening Daylist",
            _ => "Late Night Daylist"
        };

        string moodTag = DescribeMoodTag(selected);
        var topArtists = TopArtistsFromNodes(selected, 2);
        var reasonTags = new List<string> { bucketTag };
        if (!string.IsNullOrEmpty(moodTag)) reasonTags.Add(moodTag);
        reasonTags.AddRange(topArtists);

        return CreateMixObject(
            id: "daylist",
            kind: MixKind.Daylist,
            title: title,
            subtitle: BuildMixSubtitle(topArtists, moodTag, bucketTag),
            accentHex: "#38BDF8",
            reasonTags: reasonTags,
            nodes: selected,
            utcNow: utcNow);
    }

    private static double ComputeColdTimeMoodBias(TrackNode node, TimeBucket bucket)
    {
        if (node.Sonic == null) return 0.0;
        return bucket switch
        {
            TimeBucket.Morning => (0.35 * node.Sonic.DynamicRange) + (0.25 * (1.0 - node.Sonic.HighBandRatio)),
            TimeBucket.Afternoon => (0.40 * node.Sonic.RmsEnergy) + (0.30 * node.Sonic.SpectralFlux),
            TimeBucket.Evening => (0.35 * node.Sonic.MidBandRatio) + (0.25 * node.Sonic.RmsEnergy),
            TimeBucket.LateNight => (0.45 * (1.0 - node.Sonic.RmsEnergy)) + (0.35 * (1.0 - node.Sonic.SpectralFlux)),
            _ => 0.0
        };
    }

    private static List<GeneratedMix> BuildDailyMixClusters(
        GraphData graph,
        int clusterCount,
        Random rng,
        DateTimeOffset utcNow)
    {
        var nodes = graph.Nodes;
        int k = Math.Clamp(clusterCount, 1, Math.Min(4, nodes.Count));

        // 1. K-Medoids++ furthest-first initialization weighted by positive affinity
        var medoids = new List<TrackNode>(k);
        var first = nodes
            .OrderByDescending(n => n.AffinityScore + rng.NextDouble() * 0.6)
            .First();
        medoids.Add(first);

        while (medoids.Count < k)
        {
            TrackNode? bestCand = null;
            double bestDistScore = -1.0;

            foreach (var cand in nodes)
            {
                if (medoids.Contains(cand)) continue;
                double maxSimToMedoid = medoids.Max(m => ComputeSimilarity(cand, m, graph.ArtistNeighbors));
                double dist = 1.0 - maxSimToMedoid;
                double affBoost = 1.0 + Math.Clamp(cand.AffinityScore * 0.08, -0.3, 0.5);
                double score = dist * affBoost + rng.NextDouble() * 0.05;
                if (score > bestDistScore)
                {
                    bestDistScore = score;
                    bestCand = cand;
                }
            }

            if (bestCand == null) break;
            medoids.Add(bestCand);
        }

        // 2. Two K-Medoids assignment & refinement iterations
        var assignments = new List<TrackNode>[medoids.Count];
        for (int iter = 0; iter < 2; iter++)
        {
            for (int c = 0; c < medoids.Count; c++)
                assignments[c] = new List<TrackNode>();

            foreach (var node in nodes)
            {
                int bestC = 0;
                double bestSim = -1.0;
                for (int c = 0; c < medoids.Count; c++)
                {
                    double sim = ComputeSimilarity(node, medoids[c], graph.ArtistNeighbors);
                    if (sim > bestSim)
                    {
                        bestSim = sim;
                        bestC = c;
                    }
                }
                assignments[bestC].Add(node);
            }

            if (iter == 0)
            {
                for (int c = 0; c < medoids.Count; c++)
                {
                    if (assignments[c].Count <= 2) continue;
                    TrackNode bestMedoid = medoids[c];
                    double bestCentrality = -1.0;
                    foreach (var cand in assignments[c].Take(40))
                    {
                        double centrality = assignments[c].Take(40).Average(other => ComputeSimilarity(cand, other, graph.ArtistNeighbors));
                        if (centrality > bestCentrality)
                        {
                            bestCentrality = centrality;
                            bestMedoid = cand;
                        }
                    }
                    medoids[c] = bestMedoid;
                }
            }
        }

        // Order clusters consistently by strongest cluster presence
        var orderedClusters = assignments
            .Select((items, idx) => (Items: items, Medoid: medoids[idx]))
            .Where(c => c.Items.Count > 0)
            .OrderByDescending(c => c.Items.Count + Math.Max(0, c.Items.Sum(i => Math.Max(0, i.AffinityScore))))
            .ToList();

        var mixes = new List<GeneratedMix>(orderedClusters.Count);
        var usedGlobal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int targetPerMix = Math.Clamp(nodes.Count >= 20 ? 20 : Math.Max(4, nodes.Count / Math.Max(1, orderedClusters.Count)), 1, 25);

        for (int i = 0; i < orderedClusters.Count; i++)
        {
            var cluster = orderedClusters[i];
            var ranked = cluster.Items
                .OrderByDescending(n =>
                    (0.58 * ComputeSimilarity(n, cluster.Medoid, graph.ArtistNeighbors)) +
                    (0.26 * Math.Clamp(n.AffinityScore * 0.12, -0.4, 0.6)) +
                    (n.IsFavorite ? 0.20 : 0.0) +
                    (rng.NextDouble() * 0.16))
                .ToList();

            // Inject ~20% underplayed discovery tracks near the cluster centroid
            var underplayed = ranked
                .Where(n => (n.Stats?.PlayCount ?? 0) <= 1)
                .Take(Math.Max(1, targetPerMix / 5))
                .ToList();

            var combinedCandidates = ranked
                .Where(n => !usedGlobal.Contains(n.Track.TrackUri))
                .Concat(ranked.Where(n => usedGlobal.Contains(n.Track.TrackUri)))
                .ToList();

            var selected = SelectWithCooldownAndDiscovery(combinedCandidates, underplayed, targetPerMix);
            foreach (var s in selected) usedGlobal.Add(s.Track.TrackUri);

            var topArtists = TopArtistsFromNodes(selected, 3);
            var topGenres = TopGenresFromNodes(selected, 2);
            string moodTag = DescribeMoodTag(selected);

            var reasonTags = new List<string>();
            reasonTags.AddRange(topArtists.Take(2));
            reasonTags.AddRange(topGenres.Take(1));
            if (!string.IsNullOrEmpty(moodTag)) reasonTags.Add(moodTag);

            mixes.Add(CreateMixObject(
                id: $"daily-{i + 1}",
                kind: MixKind.DailyMix,
                title: $"Daily Mix {i + 1}",
                subtitle: BuildMixSubtitle(topArtists, topGenres.FirstOrDefault() ?? moodTag, "Library Vibe"),
                accentHex: MixAccents[i % MixAccents.Length],
                reasonTags: reasonTags,
                nodes: selected,
                utcNow: utcNow));
        }

        return mixes;
    }

    private static GeneratedMix? BuildRediscoverMix(GraphData graph, Random rng, DateTimeOffset utcNow)
    {
        if (graph.Nodes.Count == 0) return null;

        int targetCount = Math.Min(20, graph.Nodes.Count);
        var scored = new List<(TrackNode Node, double Score)>();

        foreach (var node in graph.Nodes)
        {
            int skipGrace = node.IsFavorite ? 5 : 2;
            if ((node.Stats?.EarlySkipCount ?? 0) > (node.Stats?.CompleteCount ?? 0) + skipGrace)
                continue;

            double ageDays = node.Stats?.LastPlayedUtc is { } lp
                ? Math.Max(0.0, (utcNow - lp).TotalDays)
                : 45.0; // Unplayed track treated as ripe for rediscovery

            double ageScore = Math.Min(60.0, ageDays) / 60.0;
            double qualityScore = node.Stats != null && node.Stats.CompleteCount > 0
                ? 0.60 + Math.Min(0.40, node.Stats.WeightedAffinity * 0.08)
                : 0.35;
            if (node.IsFavorite)
                qualityScore = Math.Min(1.25, qualityScore + 0.35);

            // Strongly prefer completed favorites unplayed for >=14 days over recently played songs
            double recencyPenalty = ageDays < 3.0 ? -0.75 : (ageDays < 14.0 ? -0.25 : 0.0);
            double score = (0.55 * ageScore) + (0.45 * qualityScore) + recencyPenalty + (rng.NextDouble() * 0.12);
            scored.Add((node, score));
        }

        if (scored.Count == 0) return null;

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        var selected = SelectWithCooldown(scored.Select(s => s.Node).ToList(), targetCount);
        var topArtists = TopArtistsFromNodes(selected, 2);
        var tags = new List<string> { "Forgotten Gems" };
        tags.AddRange(topArtists);

        return CreateMixObject(
            id: "rediscover",
            kind: MixKind.Rediscover,
            title: "Rediscover",
            subtitle: topArtists.Count > 0
                ? $"Forgotten favorites & deep cuts · {string.Join(", ", topArtists)}"
                : "Forgotten favorites & unplayed library gems",
            accentHex: "#F59E0B",
            reasonTags: tags,
            nodes: selected,
            utcNow: utcNow);
    }

    private static List<TrackNode> SelectWithCooldown(List<TrackNode> candidates, int limit)
    {
        var chosen = new List<TrackNode>(Math.Min(limit, candidates.Count));
        var pool = new List<TrackNode>(candidates);
        var recentArtists = new Queue<string>();
        var recentAlbums = new Queue<string>();

        while (chosen.Count < limit && pool.Count > 0)
        {
            int idx = pool.FindIndex(n => !HitsCooldown(n, recentArtists, recentAlbums));
            if (idx < 0) idx = 0;

            var pick = pool[idx];
            pool.RemoveAt(idx);
            chosen.Add(pick);
            RecordCooldown(pick, recentArtists, recentAlbums);
        }

        return chosen;
    }

    private static List<TrackNode> SelectWithCooldownAndDiscovery(
        List<TrackNode> ranked,
        List<TrackNode> discovery,
        int limit)
    {
        var chosen = new List<TrackNode>(Math.Min(limit, ranked.Count));
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pool = new List<TrackNode>(ranked);
        var recentArtists = new Queue<string>();
        var recentAlbums = new Queue<string>();
        int discIdx = 0;

        while (chosen.Count < limit && pool.Count > 0)
        {
            TrackNode? pick = null;
            // Every 5th slot tries an underplayed discovery track if available
            if (chosen.Count % 5 == 4 && discIdx < discovery.Count)
            {
                while (discIdx < discovery.Count)
                {
                    var d = discovery[discIdx++];
                    if (!used.Contains(d.Track.TrackUri) && !HitsCooldown(d, recentArtists, recentAlbums))
                    {
                        pick = d;
                        pool.Remove(d);
                        break;
                    }
                }
            }

            if (pick == null)
            {
                int idx = pool.FindIndex(n => !used.Contains(n.Track.TrackUri) && !HitsCooldown(n, recentArtists, recentAlbums));
                if (idx < 0) idx = pool.FindIndex(n => !used.Contains(n.Track.TrackUri));
                if (idx < 0) break;

                pick = pool[idx];
                pool.RemoveAt(idx);
            }

            if (used.Add(pick.Track.TrackUri))
            {
                chosen.Add(pick);
                RecordCooldown(pick, recentArtists, recentAlbums);
            }
        }

        return chosen;
    }

    private static bool HitsCooldown(TrackNode node, Queue<string> recentArtists, Queue<string> recentAlbums)
    {
        foreach (string a in node.Artists)
        {
            if (recentArtists.Contains(a, StringComparer.OrdinalIgnoreCase))
                return true;
        }
        if (!string.IsNullOrWhiteSpace(node.Track.Album) &&
            recentAlbums.Contains(node.Track.Album, StringComparer.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static void RecordCooldown(TrackNode node, Queue<string> recentArtists, Queue<string> recentAlbums)
    {
        foreach (string a in node.Artists)
        {
            recentArtists.Enqueue(a);
            while (recentArtists.Count > 2) recentArtists.Dequeue();
        }
        if (!string.IsNullOrWhiteSpace(node.Track.Album))
        {
            recentAlbums.Enqueue(node.Track.Album);
            while (recentAlbums.Count > 2) recentAlbums.Dequeue();
        }
    }

    private static GeneratedMix CreateMixObject(
        string id,
        MixKind kind,
        string title,
        string subtitle,
        string accentHex,
        IReadOnlyList<string> reasonTags,
        IReadOnlyList<TrackNode> nodes,
        DateTimeOffset utcNow)
    {
        var tracks = nodes.Select(n => n.Track).ToList();
        var coverUris = new List<string>(4);
        var seenAlbumsOrArtists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Prefer tracks with embedded art from distinct albums for the 2x2 collage
        foreach (var n in nodes.OrderByDescending(x => x.Track.HasEmbeddedArt))
        {
            string key = !string.IsNullOrWhiteSpace(n.Track.Album)
                ? n.Track.Album
                : n.Track.DisplayArtist;
            if (seenAlbumsOrArtists.Add(key))
            {
                coverUris.Add(n.Track.TrackUri);
                if (coverUris.Count == 4) break;
            }
        }
        if (coverUris.Count == 0 && tracks.Count > 0)
            coverUris.Add(tracks[0].TrackUri);

        return new GeneratedMix
        {
            Id = id,
            Kind = kind,
            Title = title,
            Subtitle = subtitle,
            AccentHex = accentHex,
            ReasonTags = reasonTags.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList(),
            CoverTrackUris = coverUris,
            Tracks = tracks,
            TrackCount = tracks.Count,
            TotalDurationMs = tracks.Sum(t => Math.Max(0L, t.DurationMs)),
            GeneratedUtc = utcNow
        };
    }

    private static TasteInsights BuildTasteInsights(GraphData graph, RecommendationContext ctx, TimeBucket bucket)
    {
        var artistScores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var genreScores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        int learnedCount = 0;

        foreach (var n in graph.Nodes)
        {
            if (n.Stats is { PlayCount: > 0 }) learnedCount++;
            double weight = 1.0 + Math.Max(0.0, n.AffinityScore) + (n.IsFavorite ? 2.0 : 0.0);

            foreach (string a in n.Artists)
                artistScores[a] = artistScores.GetValueOrDefault(a) + weight;

            foreach (string g in n.Genres)
                genreScores[g] = genreScores.GetValueOrDefault(g) + weight;
        }

        return new TasteInsights
        {
            TotalPlayEvents = ctx.TotalPlayEvents,
            LearnedTrackCount = learnedCount,
            AnalyzedTrackCount = graph.Nodes.Count(n => n.Sonic != null),
            TotalLibraryTrackCount = graph.Nodes.Count,
            IsSonicAnalysisRunning = ctx.IsSonicAnalysisRunning,
            CurrentTimeBucket = bucket,
            TopArtists = artistScores.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).Take(6).ToList(),
            TopGenres = genreScores.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).Take(6).ToList()
        };
    }

    private static List<string> TopArtistsFromNodes(IEnumerable<TrackNode> nodes, int count)
    {
        var counts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes)
        {
            foreach (string a in n.Artists)
                counts[a] = counts.GetValueOrDefault(a) + 1.0 + Math.Max(0, n.AffinityScore * 0.25);
        }
        return counts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).Take(count).ToList();
    }

    private static List<string> TopGenresFromNodes(IEnumerable<TrackNode> nodes, int count)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes)
        {
            foreach (string g in n.Genres)
                counts[g] = counts.GetValueOrDefault(g) + 1;
        }
        return counts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).Take(count).ToList();
    }

    private static string DescribeMoodTag(IEnumerable<TrackNode> nodes)
    {
        var withSonic = nodes.Where(n => n.Sonic != null).ToList();
        if (withSonic.Count == 0) return "";

        float avgEnergy = withSonic.Average(n => n.Sonic!.RmsEnergy);
        float avgCent = withSonic.Average(n => n.Sonic!.SpectralCentroid);
        float avgBpm = withSonic.Average(n => n.Sonic!.TempoBpm);

        if (avgEnergy >= 0.42f && avgCent >= 0.25f) return "Heavy & High-Energy";
        if (avgEnergy <= 0.22f) return "Chill & Mellow";
        if (avgBpm >= 132f) return "Upbeat & Driving";
        return "Balanced Dynamics";
    }

    private static string BuildMixSubtitle(List<string> artists, string tag1, string fallback)
    {
        var parts = new List<string>();
        if (artists.Count > 0) parts.Add(string.Join(", ", artists));
        if (!string.IsNullOrWhiteSpace(tag1)) parts.Add(tag1);
        return parts.Count > 0 ? string.Join(" · ", parts) : fallback;
    }

    private static bool SharesNonFavoritesPlaylist(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return false;
        foreach (string item in a)
        {
            if (!CsvPlaylistStore.IsFavoritesPlaylist(item) &&
                b.Contains(item, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool SharesAnyIgnoreCase(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return false;
        foreach (string item in a)
        {
            if (b.Contains(item, StringComparer.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static double ComputeJaccard(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0.0;
        int intersection = 0;
        var setA = a.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var setB = b.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string g in setA)
        {
            if (setB.Contains(g)) intersection++;
        }
        int union = setA.Count + setB.Count - intersection;
        return union > 0 ? intersection / (double)union : 0.0;
    }
}
