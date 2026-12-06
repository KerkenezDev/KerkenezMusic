using KerkenezMusic.Core;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Queue;

namespace KerkenezMusic.Tests;

public sealed class QueueEngineTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public QueueEngineTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicQueue_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    private static List<TrackRef> MakeTracks(string prefix, int count)
    {
        var list = new List<TrackRef>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(new TrackRef
            {
                TrackUri = $"{prefix}_{i}",
                Title = $"{prefix} Track {i}",
                Artist = "Tester"
            });
        }
        return list;
    }

    [Fact]
    public void MixAndShuffle_And_SourceChipRemoval_PreservesHistoryAndRemovesAllShuffledItems()
    {
        var q = new QueueEngine(new Random(42));
        var jazz = MakeTracks("jazz", 5);
        var gym = MakeTracks("gym", 5);
        var focus = MakeTracks("focus", 4);

        q.PlayNow(jazz, "Folder: Jazz", "Folder");
        q.MoveNext(); // CurrentIndex = 1 (jazz_1 played after jazz_0)
        q.MixAndShuffleIntoQueue(gym, "Playlist: Gym", "Playlist");
        q.MixAndShuffleIntoQueue(focus, "Folder: Focus", "Folder");

        var snap = q.GetSnapshot();
        Assert.Equal(14, snap.Entries.Count);
        Assert.Equal(3, snap.SourceChips.Count);
        Assert.Equal("jazz_0", snap.Entries[0].Track.TrackUri); // Played history preserved!
        Assert.Equal("jazz_1", snap.Entries[1].Track.TrackUri); // Active track preserved!

        // Remove Gym source chip mid-shuffle
        string gymGroupId = snap.SourceChips.First(c => c.SourceLabel == "Playlist: Gym").SourceGroupId;
        var res = q.RemoveSourceGroup(gymGroupId);
        Assert.Equal(5, res.RemovedCount);
        Assert.False(res.CurrentTrackChanged);

        var afterGymRemoved = q.GetSnapshot();
        Assert.Equal(9, afterGymRemoved.Entries.Count);
        Assert.DoesNotContain(afterGymRemoved.Entries, e => e.Track.TrackUri.StartsWith("gym_"));

        // Remove Jazz source chip (which owns current track!)
        string jazzGroupId = afterGymRemoved.SourceChips.First(c => c.SourceLabel == "Folder: Jazz").SourceGroupId;
        var res2 = q.RemoveSourceGroup(jazzGroupId);
        Assert.Equal(5, res2.RemovedCount);
        Assert.True(res2.CurrentTrackChanged);
        Assert.NotNull(res2.NewCurrentEntry);
        Assert.StartsWith("focus_", res2.NewCurrentEntry!.Track.TrackUri);
    }

    [Fact]
    public void Shuffle_ReordersEntireQueue_UnshuffleRestoresFullNormalOrder_AndReshuffleRandomizesDifferently()
    {
        var q = new QueueEngine(new Random(7));
        q.PlayNow(MakeTracks("a", 10), "Album A", "Playlist");
        q.MoveNext(); // index 1 (a_1)
        q.MoveNext(); // index 2 (a_2)

        // Turn shuffle ON: active track moves to index 0, remaining tracks reorder into a shuffled order
        q.SetShuffle(true);
        var shuffled1 = q.GetSnapshot();
        Assert.True(shuffled1.IsShuffled);
        Assert.Equal(0, shuffled1.CurrentIndex);
        Assert.Equal("a_2", shuffled1.Entries[0].Track.TrackUri);
        var shuffledOrder1 = shuffled1.Entries.Select(e => e.Track.TrackUri).ToArray();
        Assert.Equal(10, shuffledOrder1.Distinct().Count());

        // MoveNext advances along the shuffled queue order, then MovePrevious steps back
        var secondInShuffle = q.MoveNext();
        Assert.Equal(shuffledOrder1[1], secondInShuffle!.Track.TrackUri);
        var backToActive = q.MovePrevious();
        Assert.Equal("a_2", backToActive!.Track.TrackUri);

        // Turn shuffle OFF: entire queue returns to exact normal playlist order (a_0..a_9), active stays a_2 at index 2
        q.SetShuffle(false);
        var unshuffled = q.GetSnapshot();
        Assert.False(unshuffled.IsShuffled);
        Assert.Equal(2, unshuffled.CurrentIndex);
        Assert.Equal("a_2", unshuffled.Entries[unshuffled.CurrentIndex].Track.TrackUri);
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal($"a_{i}", unshuffled.Entries[i].Track.TrackUri);
        }
        Assert.Equal("a_3", q.MoveNext()!.Track.TrackUri); // next plays in normal order (index 3)

        // Reshuffle ON again: active a_3 moves to index 0 and remaining tracks get a different randomized order
        q.SetShuffle(true);
        var shuffled2 = q.GetSnapshot();
        var shuffledOrder2 = shuffled2.Entries.Select(e => e.Track.TrackUri).ToArray();
        Assert.Equal("a_3", shuffledOrder2[0]);
        Assert.NotEqual(shuffledOrder1, shuffledOrder2);

        // Explicit ShuffleRemaining keeps IsShuffled true and produces yet another distinct order
        q.ShuffleRemaining();
        var shuffledOrder3 = q.GetSnapshot().Entries.Select(e => e.Track.TrackUri).ToArray();
        Assert.True(q.IsShuffled);
        Assert.Equal("a_3", shuffledOrder3[0]);
        Assert.NotEqual(shuffledOrder2, shuffledOrder3);

        // TopBar "Shuffle All" (startIndex: -1) shuffles all entries from index 0
        var randomStart = q.PlayNow(MakeTracks("b", 8), "Album B", "Playlist", startIndex: -1, overrideShuffle: true);
        Assert.NotNull(randomStart);
        Assert.Equal(0, q.CurrentIndex);
        Assert.True(q.IsShuffled);
    }

    [Fact]
    public void Reorder_RepeatModes_And_PersistenceRoundtrip()
    {
        var q = new QueueEngine();
        q.PlayNow(MakeTracks("t", 4), "Mix", "Playlist");
        q.SetRepeatMode(RepeatMode.RepeatOne);
        Assert.Equal("t_0", q.MoveNext(isAutoAdvance: true)!.Track.TrackUri);

        q.SetRepeatMode(RepeatMode.RepeatAll);
        Assert.Equal("t_1", q.MoveNext(isAutoAdvance: true)!.Track.TrackUri);
        q.JumpTo(3);
        Assert.Equal("t_0", q.MoveNext(isAutoAdvance: true)!.Track.TrackUri);

        var snap = q.GetSnapshot();
        string lastId = snap.Entries[3].EntryId;
        q.Reorder(new[] { lastId }, 1);
        Assert.Equal(lastId, q.GetSnapshot().Entries[1].EntryId);

        var persistence = new QueuePersistence(_paths);
        persistence.Save(q.GetSnapshot(), 12345);
        var loaded = persistence.Load();
        Assert.NotNull(loaded);
        Assert.Equal(12345, loaded!.PositionMs);
        Assert.Equal(4, loaded.Entries.Count);
        Assert.Equal(RepeatMode.RepeatAll, loaded.RepeatMode);
    }

    [Fact]
    public void ComputeTargetIndexForVisualSlot_MatchesQueueEngineReorder_ForUpDownEndAndMultiSelect()
    {
        // Single-item moves: up (1 -> slot 0), down by 1 (1 -> slot 2), and very end (1 -> slot 4)
        var cases = new (int[] Moving, int VisualSlot, string[] ExpectedOrder)[]
        {
            (new[] { 1 }, 0, new[] { "q_1", "q_0", "q_2", "q_3", "q_4" }),
            (new[] { 1 }, 2, new[] { "q_0", "q_2", "q_1", "q_3", "q_4" }),
            (new[] { 1 }, 4, new[] { "q_0", "q_2", "q_3", "q_4", "q_1" }),
            // Non-contiguous multi-select {1, 3} moved across all remaining slots 0..3
            (new[] { 1, 3 }, 0, new[] { "q_1", "q_3", "q_0", "q_2", "q_4" }),
            (new[] { 1, 3 }, 1, new[] { "q_0", "q_1", "q_3", "q_2", "q_4" }),
            (new[] { 1, 3 }, 2, new[] { "q_0", "q_2", "q_1", "q_3", "q_4" }),
            (new[] { 1, 3 }, 3, new[] { "q_0", "q_2", "q_4", "q_1", "q_3" })
        };

        foreach (var (moving, slot, expected) in cases)
        {
            var q = new QueueEngine();
            q.PlayNow(MakeTracks("q", 5), "Test", "Folder");
            var snapBefore = q.GetSnapshot();
            var movingIds = moving.Select(i => snapBefore.Entries[i].EntryId).ToList();

            int targetIdx = QueueEngine.ComputeTargetIndexForVisualSlot(snapBefore.Entries.Count, moving, slot);
            q.Reorder(movingIds, targetIdx);

            var actualOrder = q.GetSnapshot().Entries.Select(e => e.Track.TrackUri).ToArray();
            Assert.Equal(expected, actualOrder);
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
