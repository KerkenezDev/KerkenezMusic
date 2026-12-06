using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Daemon;

public sealed record TrayQueueItem(string EntryId, int QueueIndex, int DisplayOrder, string Title, string Artist, long DurationMs);

public sealed record TrayQuickPlayItem(bool IsFolder, string Key, string Name, int TrackCount);

public readonly record struct TrayRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Contains(int px, int py)
        => Width > 0 && Height > 0 && px >= X && px < Right && py >= Y && py < Bottom;
}

public static class TrayPopupLayout
{
    public static IReadOnlyList<TrayQueueItem> GetNextQueueEntries(QueueStateSnapshot snapshot, int maxCount = 3)
    {
        if (snapshot.Entries.Count == 0 || maxCount <= 0)
            return Array.Empty<TrayQueueItem>();

        var result = new List<TrayQueueItem>(Math.Min(maxCount, snapshot.Entries.Count));
        int currentIdx = snapshot.CurrentIndex;

        if (currentIdx < 0 || currentIdx >= snapshot.Entries.Count)
        {
            int count = Math.Min(maxCount, snapshot.Entries.Count);
            for (int i = 0; i < count; i++)
            {
                var e = snapshot.Entries[i];
                var tr = e.Track;
                result.Add(new TrayQueueItem(e.EntryId, i, i + 1, tr.DisplayTitle, tr.DisplayArtist, tr.DurationMs));
            }
            return result;
        }

        for (int i = currentIdx + 1; i < snapshot.Entries.Count && result.Count < maxCount; i++)
        {
            var e = snapshot.Entries[i];
            var tr = e.Track;
            result.Add(new TrayQueueItem(e.EntryId, i, result.Count + 1, tr.DisplayTitle, tr.DisplayArtist, tr.DurationMs));
        }

        if (snapshot.RepeatMode == RepeatMode.RepeatAll && result.Count < maxCount)
        {
            for (int i = 0; i < currentIdx && result.Count < maxCount; i++)
            {
                var e = snapshot.Entries[i];
                var tr = e.Track;
                result.Add(new TrayQueueItem(e.EntryId, i, result.Count + 1, tr.DisplayTitle, tr.DisplayArtist, tr.DurationMs));
            }
        }

        return result;
    }

    public static IReadOnlyList<TrayQueueItem> GetUpcomingQueueEntries(QueueStateSnapshot snapshot)
    {
        if (snapshot.Entries.Count == 0)
            return Array.Empty<TrayQueueItem>();

        int startIdx = snapshot.CurrentIndex < 0 || snapshot.CurrentIndex >= snapshot.Entries.Count
            ? 0
            : snapshot.CurrentIndex + 1;

        if (startIdx >= snapshot.Entries.Count)
            return Array.Empty<TrayQueueItem>();

        int count = snapshot.Entries.Count - startIdx;
        var result = new List<TrayQueueItem>(count);
        for (int i = startIdx; i < snapshot.Entries.Count; i++)
        {
            var e = snapshot.Entries[i];
            var tr = e.Track;
            result.Add(new TrayQueueItem(e.EntryId, i, result.Count + 1, tr.DisplayTitle, tr.DisplayArtist, tr.DurationMs));
        }
        return result;
    }

    public static int GetRemainingQueueCount(QueueStateSnapshot snapshot)
    {
        if (snapshot.Entries.Count == 0) return 0;
        if (snapshot.CurrentIndex < 0 || snapshot.CurrentIndex >= snapshot.Entries.Count)
            return snapshot.Entries.Count;
        return Math.Max(0, snapshot.Entries.Count - (snapshot.CurrentIndex + 1));
    }

    public static double ComputeQueueScrollAfterWheel(double currentTargetScrollY, double maxScrollY, int wheelDelta, double rowStridePx)
    {
        if (maxScrollY <= 0.0 || wheelDelta == 0 || rowStridePx <= 0.0)
            return Math.Clamp(currentTargetScrollY, 0.0, Math.Max(0.0, maxScrollY));

        int steps = wheelDelta / 120;
        if (steps == 0)
            steps = wheelDelta > 0 ? 1 : -1;

        return Math.Clamp(currentTargetScrollY - steps * rowStridePx, 0.0, maxScrollY);
    }

    public static int ComputeDragTargetSlot(double ghostCenterYInViewport, double scrollY, double rowStridePx, int itemCount)
    {
        if (itemCount <= 1 || rowStridePx <= 0.0) return 0;
        return Math.Clamp((int)Math.Floor((scrollY + ghostCenterYInViewport) / rowStridePx), 0, itemCount - 1);
    }

    public static double ComputeDragEdgeAutoScrollVelocity(double pointerY, TrayRect viewport, double edgeZonePx, double maxSpeedPxPerSec)
    {
        if (viewport.Height <= 0 || edgeZonePx <= 0.0 || maxSpeedPxPerSec <= 0.0)
            return 0.0;

        if (pointerY < viewport.Y + edgeZonePx)
        {
            double depth = (viewport.Y + edgeZonePx - pointerY) / edgeZonePx;
            double factor = Math.Clamp(depth, 0.0, 1.5);
            return -maxSpeedPxPerSec * factor;
        }

        if (pointerY > viewport.Bottom - edgeZonePx)
        {
            double depth = (pointerY - (viewport.Bottom - edgeZonePx)) / edgeZonePx;
            double factor = Math.Clamp(depth, 0.0, 1.5);
            return maxSpeedPxPerSec * factor;
        }

        return 0.0;
    }

    public static int ComputeReorderTargetQueueIndex(
        IReadOnlyList<TrayQueueItem> upcomingItems,
        int draggedUpcomingIndex,
        int targetUpcomingSlot)
    {
        if (upcomingItems.Count == 0) return 0;
        int safeDragged = Math.Clamp(draggedUpcomingIndex, 0, upcomingItems.Count - 1);

        var remaining = new List<TrayQueueItem>(upcomingItems.Count - 1);
        for (int i = 0; i < upcomingItems.Count; i++)
        {
            if (i != safeDragged)
                remaining.Add(upcomingItems[i]);
        }

        if (remaining.Count == 0)
            return upcomingItems[safeDragged].QueueIndex;

        int clampedSlot = Math.Clamp(targetUpcomingSlot, 0, remaining.Count);
        return clampedSlot >= remaining.Count
            ? remaining[^1].QueueIndex + 1
            : remaining[clampedSlot].QueueIndex;
    }

    public static long ComputeSeekMsFromX(int pointerX, TrayRect trackRect, long durationMs)
    {
        if (durationMs <= 0 || trackRect.Width <= 0) return 0;
        double ratio = Math.Clamp((double)(pointerX - trackRect.X) / trackRect.Width, 0.0, 1.0);
        return (long)Math.Round(durationMs * ratio);
    }

    public static double ComputeVolumeFromX(int pointerX, TrayRect trackRect)
    {
        if (trackRect.Width <= 0) return 0.0;
        double ratio = Math.Clamp((double)(pointerX - trackRect.X) / trackRect.Width, 0.0, 1.0);
        return Math.Round(ratio * 100.0, 1);
    }

    public static (double NewVolume, bool NewMuted) ComputeVolumeAfterWheelDelta(double currentVolume, bool isMuted, int wheelDelta)
    {
        if (wheelDelta == 0) return (Math.Clamp(currentVolume, 0.0, 100.0), isMuted);

        int steps = wheelDelta / 120;
        if (steps == 0)
            steps = wheelDelta > 0 ? 1 : -1;

        double nextVol = Math.Clamp(Math.Round(currentVolume + steps * 5.0), 0.0, 100.0);
        bool nextMuted = wheelDelta > 0 ? false : (nextVol <= 0.0 ? true : isMuted);
        return (nextVol, nextMuted);
    }

    public static TrayRect ComputePopupBounds(
        int anchorX,
        int anchorY,
        int widthPx,
        int heightPx,
        TrayRect workArea,
        int marginPx,
        int? pinnedBottomY = null)
    {
        int maxW = Math.Max(1, workArea.Width - marginPx * 2);
        int maxH = Math.Max(1, workArea.Height - marginPx * 2);
        int w = Math.Min(widthPx, maxW);
        int h = Math.Min(heightPx, maxH);

        int minX = workArea.X + marginPx;
        int maxX = Math.Max(minX, workArea.Right - marginPx - w);
        int x = Math.Clamp(anchorX - w / 2, minX, maxX);

        int minY = workArea.Y + marginPx;
        int maxY = Math.Max(minY, workArea.Bottom - marginPx - h);

        int y;
        if (pinnedBottomY.HasValue)
        {
            y = Math.Clamp(pinnedBottomY.Value - h, minY, maxY);
        }
        else if (anchorY - marginPx - h >= minY)
        {
            y = anchorY - marginPx - h;
        }
        else if (anchorY + marginPx + h <= workArea.Bottom - marginPx)
        {
            y = anchorY + marginPx;
        }
        else
        {
            y = maxY;
        }

        return new TrayRect(x, y, w, h);
    }
}
