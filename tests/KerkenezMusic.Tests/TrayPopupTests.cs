using KerkenezMusic.Audio;
using KerkenezMusic.Core;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Daemon;

namespace KerkenezMusic.Tests;

public sealed class TrayPopupTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;

    public TrayPopupTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "KerkenezMusicTray_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_root, Path.Combine(_root, "temp"));
        _paths.EnsureDirectories();
    }

    private static QueueStateSnapshot MakeSnapshot(int count, int currentIndex, RepeatMode repeat = RepeatMode.Off)
    {
        var entries = new List<QueueEntry>(count);
        for (int i = 0; i < count; i++)
        {
            entries.Add(new QueueEntry
            {
                EntryId = $"e_{i}",
                SourceGroupId = "sg1",
                SourceLabel = "Folder: Music",
                SourceKind = "Folder",
                OriginalIndex = i,
                InsertionOrder = 1,
                Track = new TrackRef
                {
                    TrackUri = $"track_{i}.flac",
                    Title = $"Track {i}",
                    Artist = $"Artist {i}",
                    DurationMs = (i + 1) * 60_000L
                }
            });
        }

        return new QueueStateSnapshot
        {
            Entries = entries,
            CurrentIndex = currentIndex,
            RepeatMode = repeat
        };
    }

    [Fact]
    public void GetNextQueueEntries_ReturnsUpToThreeUpcomingTracks_AndWrapsOnRepeatAll()
    {
        // Normal middle position: returns next 3 strictly after CurrentIndex
        var snap = MakeSnapshot(8, currentIndex: 2);
        var next3 = TrayPopupLayout.GetNextQueueEntries(snap, 3);
        Assert.Equal(3, next3.Count);
        Assert.Equal(new[] { 3, 4, 5 }, next3.Select(x => x.QueueIndex).ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, next3.Select(x => x.DisplayOrder).ToArray());

        // Near end without RepeatAll: returns only remaining track
        var nearEnd = MakeSnapshot(5, currentIndex: 3);
        var next1 = TrayPopupLayout.GetNextQueueEntries(nearEnd, 3);
        Assert.Single(next1);
        Assert.Equal(4, next1[0].QueueIndex);

        // Near end with RepeatAll: wraps around without duplicating CurrentIndex
        var wrapped = TrayPopupLayout.GetNextQueueEntries(MakeSnapshot(5, currentIndex: 3, RepeatMode.RepeatAll), 3);
        Assert.Equal(3, wrapped.Count);
        Assert.Equal(new[] { 4, 0, 1 }, wrapped.Select(x => x.QueueIndex).ToArray());

        // Small RepeatAll queue (2 items, current=1): wraps cleanly to 0 only once
        var tinyWrapped = TrayPopupLayout.GetNextQueueEntries(MakeSnapshot(2, currentIndex: 1, RepeatMode.RepeatAll), 3);
        Assert.Single(tinyWrapped);
        Assert.Equal(0, tinyWrapped[0].QueueIndex);

        // Idle queue (CurrentIndex = -1): previews first 3
        var idle = TrayPopupLayout.GetNextQueueEntries(MakeSnapshot(5, currentIndex: -1), 3);
        Assert.Equal(new[] { 0, 1, 2 }, idle.Select(x => x.QueueIndex).ToArray());
    }

    [Fact]
    public void ComputeVolumeAfterWheelDelta_AdjustsSteps_Clamps_AndAutoUnmutes()
    {
        // Scroll up from 50 muted -> 55 unmuted
        var (v1, m1) = TrayPopupLayout.ComputeVolumeAfterWheelDelta(50, isMuted: true, wheelDelta: 120);
        Assert.Equal(55, v1);
        Assert.False(m1);

        // Scroll down at upper bound 100 -> 95
        var (v2, m2) = TrayPopupLayout.ComputeVolumeAfterWheelDelta(100, isMuted: false, wheelDelta: -120);
        Assert.Equal(95, v2);
        Assert.False(m2);

        // Multi-detent scroll up clamps at 100
        var (v3, m3) = TrayPopupLayout.ComputeVolumeAfterWheelDelta(90, isMuted: false, wheelDelta: 360);
        Assert.Equal(100, v3);
        Assert.False(m3);

        // Scroll down to 0 -> mutes at 0
        var (v4, m4) = TrayPopupLayout.ComputeVolumeAfterWheelDelta(3, isMuted: false, wheelDelta: -120);
        Assert.Equal(0, v4);
        Assert.True(m4);

        // High-res wheel delta (< 120) still moves by 1 step
        var (v5, m5) = TrayPopupLayout.ComputeVolumeAfterWheelDelta(40, isMuted: false, wheelDelta: 60);
        Assert.Equal(45, v5);
        Assert.False(m5);
    }

    [Fact]
    public void ComputeSeekAndVolumeFromX_MapsEndpointsAndMidpointsAccurately()
    {
        var rect = new TrayRect(100, 10, 200, 20);

        Assert.Equal(0, TrayPopupLayout.ComputeSeekMsFromX(50, rect, 180_000));
        Assert.Equal(90_000, TrayPopupLayout.ComputeSeekMsFromX(200, rect, 180_000));
        Assert.Equal(180_000, TrayPopupLayout.ComputeSeekMsFromX(350, rect, 180_000));

        Assert.Equal(0.0, TrayPopupLayout.ComputeVolumeFromX(90, rect));
        Assert.Equal(50.0, TrayPopupLayout.ComputeVolumeFromX(200, rect));
        Assert.Equal(100.0, TrayPopupLayout.ComputeVolumeFromX(310, rect));
    }

    [Fact]
    public void ComputePopupBounds_StaysInsideWorkArea_AndPinsBottomWhenExpanding()
    {
        var workArea = new TrayRect(0, 0, 1920, 1032);

        // Right/bottom corner near taskbar: opens above anchor and clamps to right margin
        var collapsed = TrayPopupLayout.ComputePopupBounds(1900, 1020, 314, 290, workArea, 8);
        Assert.Equal(1920 - 8 - 314, collapsed.X);
        Assert.Equal(1020 - 8 - 290, collapsed.Y);
        Assert.True(collapsed.Right <= workArea.Right - 8);
        Assert.True(collapsed.Bottom <= workArea.Bottom - 8);

        // Expanding Quick Play grows upward preserving pinnedBottomY
        var expanded = TrayPopupLayout.ComputePopupBounds(1900, 1020, 314, 420, workArea, 8, collapsed.Bottom);
        Assert.Equal(collapsed.Bottom, expanded.Bottom);
        Assert.Equal(collapsed.Bottom - 420, expanded.Y);
    }

    [Fact]
    public async Task NativeTrayPopupMenu_RendersOffscreenWithoutLoadingGuiAssemblies()
    {
        using var mockAudio = new MockAudioBackend();
        using var host = new DaemonHost(_paths, mockAudio);

        var tracks = Enumerable.Range(1, 8).Select(i => new TrackRef
        {
            TrackUri = $"song_{i}.flac",
            Title = $"Dream Theater Song {i}",
            Artist = "Dream Theater",
            Album = "Octavarium",
            DurationMs = 240_000
        }).ToList();

        host.Queue.PlayNow(tracks, "Folder: Prog", "Folder", 0);
        await mockAudio.LoadAndPlayAsync(new AudioSource { Uri = "song_1.flac" });

        using var popup = new NativeTrayPopupMenu(host, () => { }, () => { });

        byte[] collapsedPixels = popup.RenderPreviewBgra(96, expandQuickPlay: false, out int cw, out int ch);
        Assert.True(cw >= 300 && ch >= 220);
        Assert.Equal(cw * ch * 4, collapsedPixels.Length);
        Assert.Contains(collapsedPixels, b => b != 0);

        byte[] scrolledPixels = popup.RenderPreviewBgra(96, expandQuickPlay: false, out int sw, out int sh, queueScrollRows: 2.0);
        Assert.Equal(cw, sw);
        Assert.Equal(ch, sh);
        Assert.False(collapsedPixels.SequenceEqual(scrolledPixels));

        byte[] draggingPixels = popup.RenderPreviewBgra(96, expandQuickPlay: false, out int dw, out int dh, queueScrollRows: 1.0, previewDragIndex: 1, previewDragSlot: 3);
        Assert.Equal(cw, dw);
        Assert.Equal(ch, dh);
        Assert.False(scrolledPixels.SequenceEqual(draggingPixels));

        byte[] expandedPixels = popup.RenderPreviewBgra(96, expandQuickPlay: true, out int ew, out int eh);
        Assert.Equal(cw, ew);
        Assert.True(eh > ch, $"Expected expanded height ({eh}) > collapsed height ({ch})");
        Assert.Equal(ew * eh * 4, expandedPixels.Length);

        var loadedNames = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetName().Name ?? "")
            .ToArray();

        Assert.DoesNotContain("PresentationFramework", loadedNames, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("PresentationCore", loadedNames, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("System.Windows.Forms", loadedNames, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("System.Drawing", loadedNames, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetUpcomingQueueEntries_ReturnsAllUpcomingInOrder()
    {
        var snap = MakeSnapshot(7, currentIndex: 1);
        var upcoming = TrayPopupLayout.GetUpcomingQueueEntries(snap);
        Assert.Equal(5, upcoming.Count);
        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, upcoming.Select(u => u.QueueIndex).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, upcoming.Select(u => u.DisplayOrder).ToArray());
        Assert.Equal(new[] { "e_2", "e_3", "e_4", "e_5", "e_6" }, upcoming.Select(u => u.EntryId).ToArray());
    }

    [Fact]
    public void ComputeQueueScrollAfterWheel_ScrollsAndClamps()
    {
        double stride = 28.0;
        double maxScroll = 4 * stride; // 7 upcoming items -> 4 rows scrollable

        Assert.Equal(stride, TrayPopupLayout.ComputeQueueScrollAfterWheel(0, maxScroll, -120, stride));
        Assert.Equal(0.0, TrayPopupLayout.ComputeQueueScrollAfterWheel(0, maxScroll, 120, stride));
        Assert.Equal(maxScroll, TrayPopupLayout.ComputeQueueScrollAfterWheel(3 * stride, maxScroll, -240, stride));
        Assert.Equal(2 * stride, TrayPopupLayout.ComputeQueueScrollAfterWheel(3 * stride, maxScroll, 60, stride));
    }

    [Fact]
    public void ComputeDragTargetSlot_And_EdgeAutoScrollVelocity()
    {
        Assert.Equal(0, TrayPopupLayout.ComputeDragTargetSlot(-20, 0, 28, 6));
        Assert.Equal(3, TrayPopupLayout.ComputeDragTargetSlot(42, 56, 28, 6)); // (56 + 42) / 28 = 3
        Assert.Equal(5, TrayPopupLayout.ComputeDragTargetSlot(120, 200, 28, 6));

        var vp = new TrayRect(8, 200, 298, 83);
        Assert.True(TrayPopupLayout.ComputeDragEdgeAutoScrollVelocity(204, vp, 18, 240) < 0);
        Assert.Equal(0.0, TrayPopupLayout.ComputeDragEdgeAutoScrollVelocity(242, vp, 18, 240));
        Assert.True(TrayPopupLayout.ComputeDragEdgeAutoScrollVelocity(280, vp, 18, 240) > 0);
        Assert.Equal(-360.0, TrayPopupLayout.ComputeDragEdgeAutoScrollVelocity(170, vp, 18, 240));
        Assert.Equal(360.0, TrayPopupLayout.ComputeDragEdgeAutoScrollVelocity(310, vp, 18, 240));
    }

    [Fact]
    public void ComputeReorderTargetQueueIndex_MatchesQueueEngineReorder_ForUpDownTopAndBottom()
    {
        var cases = new (int DragUpcomingIdx, int TargetSlot, string[] ExpectedFullOrder)[]
        {
            // Full queue: t_0, [current: t_1], upcoming: t_2(0), t_3(1), t_4(2), t_5(3), t_6(4)
            (0, 2, new[] { "t_0", "t_1", "t_3", "t_4", "t_2", "t_5", "t_6" }), // move t_2 down to slot 2
            (0, 4, new[] { "t_0", "t_1", "t_3", "t_4", "t_5", "t_6", "t_2" }), // move t_2 to very bottom
            (3, 0, new[] { "t_0", "t_1", "t_5", "t_2", "t_3", "t_4", "t_6" }), // move t_5 to very top
            (4, 1, new[] { "t_0", "t_1", "t_2", "t_6", "t_3", "t_4", "t_5" })  // move t_6 up to slot 1
        };

        var tracks = Enumerable.Range(0, 7).Select(i => new TrackRef
        {
            TrackUri = $"t_{i}",
            Title = $"Track {i}",
            Artist = "Tester"
        }).ToList();

        foreach (var (dragUpcomingIdx, targetSlot, expectedFull) in cases)
        {
            var q = new KerkenezMusic.Core.Queue.QueueEngine();
            q.PlayNow(tracks, "Mix", "Folder", startIndex: 1); // current = t_1 at index 1
            var upcoming = TrayPopupLayout.GetUpcomingQueueEntries(q.GetSnapshot());
            string movedEntryId = upcoming[dragUpcomingIdx].EntryId;

            int reorderTarget = TrayPopupLayout.ComputeReorderTargetQueueIndex(upcoming, dragUpcomingIdx, targetSlot);
            q.Reorder(new[] { movedEntryId }, reorderTarget);

            var actualOrder = q.GetSnapshot().Entries.Select(e => e.Track.TrackUri).ToArray();
            Assert.Equal(expectedFull, actualOrder);
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
