using KerkenezMusic.Core.Models;

namespace KerkenezMusic.Core.Queue;

public sealed record SourceRemovalResult(int RemovedCount, bool CurrentTrackChanged, QueueEntry? NewCurrentEntry);

public sealed class QueueEngine
{
    private readonly object _lock = new();
    private readonly List<QueueEntry> _entries = new();
    private readonly Random _rng;
    private long _nextInsertionOrder = 1;
    private string[]? _lastShuffledOrder;

    public int CurrentIndex { get; private set; } = -1;
    public bool IsShuffled { get; private set; }
    public RepeatMode RepeatMode { get; private set; } = RepeatMode.Off;

    public QueueEngine(Random? rng = null)
    {
        _rng = rng ?? Random.Shared;
    }

    public QueueEntry? CurrentEntry
    {
        get
        {
            lock (_lock)
            {
                return CurrentIndex >= 0 && CurrentIndex < _entries.Count ? _entries[CurrentIndex] : null;
            }
        }
    }

    public QueueEntry? PeekNext()
    {
        lock (_lock)
        {
            if (_entries.Count == 0) return null;
            if (RepeatMode == RepeatMode.RepeatOne && CurrentIndex >= 0 && CurrentIndex < _entries.Count)
                return _entries[CurrentIndex];

            int nextIdx = CurrentIndex + 1;
            if (nextIdx < _entries.Count) return _entries[nextIdx];
            if (RepeatMode == RepeatMode.RepeatAll) return _entries[0];
            return null;
        }
    }

    public QueueEntry? PlayNow(
        IReadOnlyList<TrackRef> tracks,
        string sourceLabel,
        string sourceKind,
        int startIndex = 0,
        bool? overrideShuffle = null)
    {
        lock (_lock)
        {
            _entries.Clear();
            CurrentIndex = -1;
            if (overrideShuffle.HasValue)
                IsShuffled = overrideShuffle.Value;

            if (tracks.Count == 0) return null;

            var batch = CreateBatch(tracks, sourceLabel, sourceKind);
            _entries.AddRange(batch);

            if (IsShuffled && _entries.Count > 1)
            {
                if (startIndex < 0)
                {
                    FisherYatesDifferent(0, _entries.Count - 1, null, _lastShuffledOrder);
                }
                else
                {
                    int clampedStart = Math.Clamp(startIndex, 0, tracks.Count - 1);
                    (_entries[0], _entries[clampedStart]) = (_entries[clampedStart], _entries[0]);
                    FisherYatesDifferent(1, _entries.Count - 1, null, _lastShuffledOrder);
                }
                CurrentIndex = 0;
                _lastShuffledOrder = _entries.Select(e => e.EntryId).ToArray();
            }
            else
            {
                int clampedStart = Math.Clamp(startIndex < 0 ? 0 : startIndex, 0, tracks.Count - 1);
                CurrentIndex = clampedStart;
                _lastShuffledOrder = null;
            }

            return _entries[CurrentIndex];
        }
    }

    public QueueEntry? PlayNext(IReadOnlyList<TrackRef> tracks, string sourceLabel, string sourceKind)
    {
        if (tracks.Count == 0) return CurrentEntry;
        lock (_lock)
        {
            var batch = CreateBatch(tracks, sourceLabel, sourceKind);
            if (_entries.Count == 0 || CurrentIndex < 0)
            {
                _entries.AddRange(batch);
                CurrentIndex = 0;
                return _entries[0];
            }

            int insertAt = Math.Clamp(CurrentIndex + 1, 0, _entries.Count);
            _entries.InsertRange(insertAt, batch);
            return CurrentEntry;
        }
    }

    public QueueEntry? Append(IReadOnlyList<TrackRef> tracks, string sourceLabel, string sourceKind)
    {
        if (tracks.Count == 0) return CurrentEntry;
        lock (_lock)
        {
            bool wasEmpty = _entries.Count == 0 || CurrentIndex < 0;
            var batch = CreateBatch(tracks, sourceLabel, sourceKind);
            _entries.AddRange(batch);
            if (wasEmpty)
            {
                CurrentIndex = 0;
                return _entries[0];
            }
            return CurrentEntry;
        }
    }

    public QueueEntry? MixAndShuffleIntoQueue(IReadOnlyList<TrackRef> tracks, string sourceLabel, string sourceKind)
    {
        if (tracks.Count == 0) return CurrentEntry;
        lock (_lock)
        {
            var batch = CreateBatch(tracks, sourceLabel, sourceKind);
            if (_entries.Count == 0 || CurrentIndex < 0)
            {
                _entries.AddRange(batch);
                if (_entries.Count > 1)
                    FisherYates(_entries, 0, _entries.Count - 1);
                CurrentIndex = 0;
                IsShuffled = true;
                return _entries[0];
            }

            int upcomingStart = CurrentIndex + 1;
            _entries.AddRange(batch);
            if (upcomingStart < _entries.Count - 1)
            {
                FisherYates(_entries, upcomingStart, _entries.Count - 1);
            }
            return CurrentEntry;
        }
    }

    public void SetShuffle(bool enabled)
    {
        lock (_lock)
        {
            if (IsShuffled == enabled) return;
            IsShuffled = enabled;

            if (_entries.Count <= 1) return;

            if (enabled)
            {
                var previousOrder = _entries.Select(e => e.EntryId).ToArray();
                if (CurrentIndex >= 0 && CurrentIndex < _entries.Count)
                {
                    if (CurrentIndex != 0)
                        (_entries[0], _entries[CurrentIndex]) = (_entries[CurrentIndex], _entries[0]);
                    CurrentIndex = 0;
                    FisherYatesDifferent(1, _entries.Count - 1, previousOrder, _lastShuffledOrder);
                }
                else
                {
                    FisherYatesDifferent(0, _entries.Count - 1, previousOrder, _lastShuffledOrder);
                }
                _lastShuffledOrder = _entries.Select(e => e.EntryId).ToArray();
            }
            else
            {
                // Restore full normal playlist order and keep CurrentIndex pointing at the active track
                string? activeId = CurrentIndex >= 0 && CurrentIndex < _entries.Count
                    ? _entries[CurrentIndex].EntryId
                    : null;

                _entries.Sort((a, b) =>
                {
                    int cmp = a.InsertionOrder.CompareTo(b.InsertionOrder);
                    return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
                });

                if (activeId != null)
                    CurrentIndex = _entries.FindIndex(e => e.EntryId == activeId);
            }
        }
    }

    public void ShuffleRemaining()
    {
        lock (_lock)
        {
            IsShuffled = true;
            if (_entries.Count <= 1) return;

            var previousOrder = _entries.Select(e => e.EntryId).ToArray();
            if (CurrentIndex >= 0 && CurrentIndex < _entries.Count)
            {
                if (CurrentIndex != 0)
                    (_entries[0], _entries[CurrentIndex]) = (_entries[CurrentIndex], _entries[0]);
                CurrentIndex = 0;
                FisherYatesDifferent(1, _entries.Count - 1, previousOrder, _lastShuffledOrder);
            }
            else
            {
                FisherYatesDifferent(0, _entries.Count - 1, previousOrder, _lastShuffledOrder);
            }
            _lastShuffledOrder = _entries.Select(e => e.EntryId).ToArray();
        }
    }

    public void SetRepeatMode(RepeatMode mode)
    {
        lock (_lock) { RepeatMode = mode; }
    }

    public RepeatMode CycleRepeatMode()
    {
        lock (_lock)
        {
            RepeatMode = RepeatMode switch
            {
                RepeatMode.Off => RepeatMode.RepeatAll,
                RepeatMode.RepeatAll => RepeatMode.RepeatOne,
                _ => RepeatMode.Off
            };
            return RepeatMode;
        }
    }

    public QueueEntry? MoveNext(bool isAutoAdvance = false)
    {
        lock (_lock)
        {
            if (_entries.Count == 0) return null;

            if (isAutoAdvance && RepeatMode == RepeatMode.RepeatOne && CurrentIndex >= 0 && CurrentIndex < _entries.Count)
                return _entries[CurrentIndex];

            if (CurrentIndex + 1 < _entries.Count)
            {
                CurrentIndex++;
                return _entries[CurrentIndex];
            }

            if (RepeatMode == RepeatMode.RepeatAll)
            {
                CurrentIndex = 0;
                return _entries[0];
            }

            return null;
        }
    }

    public QueueEntry? MovePrevious()
    {
        lock (_lock)
        {
            if (_entries.Count == 0) return null;
            if (CurrentIndex > 0)
            {
                CurrentIndex--;
                return _entries[CurrentIndex];
            }
            if (RepeatMode == RepeatMode.RepeatAll)
            {
                CurrentIndex = _entries.Count - 1;
                return _entries[CurrentIndex];
            }
            return CurrentIndex >= 0 && CurrentIndex < _entries.Count ? _entries[CurrentIndex] : null;
        }
    }

    public QueueEntry? JumpTo(int index)
    {
        lock (_lock)
        {
            if (index < 0 || index >= _entries.Count) return null;
            CurrentIndex = index;
            return _entries[CurrentIndex];
        }
    }

    public SourceRemovalResult RemoveSourceGroup(string sourceGroupId)
    {
        lock (_lock)
        {
            string? activeId = CurrentIndex >= 0 && CurrentIndex < _entries.Count
                ? _entries[CurrentIndex].EntryId
                : null;
            bool activeBelongsToGroup = activeId != null &&
                string.Equals(_entries[CurrentIndex].SourceGroupId, sourceGroupId, StringComparison.OrdinalIgnoreCase);

            int removedBeforeCurrent = 0;
            int removedTotal = 0;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_entries[i].SourceGroupId, sourceGroupId, StringComparison.OrdinalIgnoreCase))
                {
                    if (i < CurrentIndex) removedBeforeCurrent++;
                    _entries.RemoveAt(i);
                    removedTotal++;
                }
            }

            if (removedTotal == 0)
                return new SourceRemovalResult(0, false, CurrentEntry);

            if (_entries.Count == 0)
            {
                CurrentIndex = -1;
                return new SourceRemovalResult(removedTotal, activeBelongsToGroup, null);
            }

            if (activeBelongsToGroup)
            {
                int candidate = CurrentIndex - removedBeforeCurrent;
                CurrentIndex = Math.Clamp(candidate, 0, _entries.Count - 1);
                return new SourceRemovalResult(removedTotal, true, _entries[CurrentIndex]);
            }
            else if (CurrentIndex >= 0)
            {
                CurrentIndex = Math.Clamp(CurrentIndex - removedBeforeCurrent, 0, _entries.Count - 1);
            }

            return new SourceRemovalResult(removedTotal, false, CurrentEntry);
        }
    }

    public SourceRemovalResult RemoveEntries(IReadOnlyCollection<string> entryIds)
    {
        if (entryIds.Count == 0) return new SourceRemovalResult(0, false, CurrentEntry);
        var set = new HashSet<string>(entryIds, StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            bool activeRemoved = CurrentIndex >= 0 && CurrentIndex < _entries.Count && set.Contains(_entries[CurrentIndex].EntryId);
            int removedBefore = 0;
            int removedTotal = 0;

            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (set.Contains(_entries[i].EntryId))
                {
                    if (i < CurrentIndex) removedBefore++;
                    _entries.RemoveAt(i);
                    removedTotal++;
                }
            }

            if (_entries.Count == 0)
            {
                CurrentIndex = -1;
                return new SourceRemovalResult(removedTotal, activeRemoved, null);
            }

            if (activeRemoved)
            {
                CurrentIndex = Math.Clamp(CurrentIndex - removedBefore, 0, _entries.Count - 1);
                return new SourceRemovalResult(removedTotal, true, _entries[CurrentIndex]);
            }
            else if (CurrentIndex >= 0)
            {
                CurrentIndex = Math.Clamp(CurrentIndex - removedBefore, 0, _entries.Count - 1);
            }

            return new SourceRemovalResult(removedTotal, false, CurrentEntry);
        }
    }

    public void Reorder(IReadOnlyList<string> entryIds, int targetIndex)
    {
        if (entryIds.Count == 0) return;
        var set = new HashSet<string>(entryIds, StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            string? activeId = CurrentIndex >= 0 && CurrentIndex < _entries.Count
                ? _entries[CurrentIndex].EntryId
                : null;

            var moving = new List<QueueEntry>();
            int removedBeforeTarget = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (set.Contains(_entries[i].EntryId))
                {
                    moving.Add(_entries[i]);
                    if (i < targetIndex) removedBeforeTarget++;
                }
            }
            if (moving.Count == 0) return;

            _entries.RemoveAll(e => set.Contains(e.EntryId));
            int insertAt = Math.Clamp(targetIndex - removedBeforeTarget, 0, _entries.Count);
            _entries.InsertRange(insertAt, moving);

            if (activeId != null)
            {
                CurrentIndex = _entries.FindIndex(e => e.EntryId == activeId);
            }
        }
    }

    /// <summary>
    /// Maps a target visual gap index (among remaining non-moving items) to the
    /// original-list targetIndex expected by <see cref="Reorder"/>.
    /// </summary>
    public static int ComputeTargetIndexForVisualSlot(
        int totalCount,
        IReadOnlyCollection<int> movingIndices,
        int visualSlot)
    {
        if (totalCount <= 0) return 0;
        var movingSet = new HashSet<int>(movingIndices);
        var remainingIndices = new List<int>(totalCount);
        for (int i = 0; i < totalCount; i++)
        {
            if (!movingSet.Contains(i))
                remainingIndices.Add(i);
        }

        int clampedSlot = Math.Clamp(visualSlot, 0, remainingIndices.Count);
        return clampedSlot >= remainingIndices.Count
            ? totalCount
            : remainingIndices[clampedSlot];
    }

    public void MoveToPlayNext(IReadOnlyList<string> entryIds)
    {
        if (entryIds.Count == 0) return;
        var set = new HashSet<string>(entryIds, StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            if (CurrentIndex < 0 || CurrentIndex >= _entries.Count) return;
            string activeId = _entries[CurrentIndex].EntryId;
            set.Remove(activeId);
            if (set.Count == 0) return;

            var moving = _entries.Where(e => set.Contains(e.EntryId)).ToList();
            if (moving.Count == 0) return;

            _entries.RemoveAll(e => set.Contains(e.EntryId));
            CurrentIndex = _entries.FindIndex(e => e.EntryId == activeId);
            _entries.InsertRange(Math.Min(CurrentIndex + 1, _entries.Count), moving);
        }
    }

    public void ClearUpcoming()
    {
        lock (_lock)
        {
            if (_entries.Count == 0) return;
            if (CurrentIndex < 0)
            {
                _entries.Clear();
                return;
            }
            int removeStart = CurrentIndex + 1;
            if (removeStart < _entries.Count)
                _entries.RemoveRange(removeStart, _entries.Count - removeStart);
        }
    }

    public void Restore(IReadOnlyList<QueueEntry> entries, int currentIndex, bool isShuffled, RepeatMode repeatMode)
    {
        lock (_lock)
        {
            _entries.Clear();
            _entries.AddRange(entries);
            CurrentIndex = _entries.Count == 0 ? -1 : Math.Clamp(currentIndex, -1, _entries.Count - 1);
            IsShuffled = isShuffled;
            RepeatMode = repeatMode;
            long maxOrder = entries.Count > 0 ? entries.Max(e => e.InsertionOrder) : 0;
            _nextInsertionOrder = Math.Max(_nextInsertionOrder, maxOrder + 1);
        }
    }

    public QueueStateSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            var chips = BuildSourceChips();
            return new QueueStateSnapshot
            {
                Entries = _entries.ToArray(),
                CurrentIndex = CurrentIndex,
                IsShuffled = IsShuffled,
                RepeatMode = RepeatMode,
                SourceChips = chips
            };
        }
    }

    private List<QueueSourceChip> BuildSourceChips()
    {
        var orderedKeys = new List<string>();
        var map = new Dictionary<string, (string Label, string Kind, int Remaining, int Total)>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            bool isRemaining = i >= Math.Max(0, CurrentIndex);
            if (!map.TryGetValue(e.SourceGroupId, out var acc))
            {
                orderedKeys.Add(e.SourceGroupId);
                map[e.SourceGroupId] = (e.SourceLabel, e.SourceKind, isRemaining ? 1 : 0, 1);
            }
            else
            {
                map[e.SourceGroupId] = (acc.Label, acc.Kind, acc.Remaining + (isRemaining ? 1 : 0), acc.Total + 1);
            }
        }

        var chips = new List<QueueSourceChip>(orderedKeys.Count);
        foreach (var k in orderedKeys)
        {
            var v = map[k];
            chips.Add(new QueueSourceChip
            {
                SourceGroupId = k,
                SourceLabel = v.Label,
                SourceKind = v.Kind,
                RemainingCount = v.Remaining,
                TotalCount = v.Total
            });
        }
        return chips;
    }

    private List<QueueEntry> CreateBatch(IReadOnlyList<TrackRef> tracks, string sourceLabel, string sourceKind)
    {
        string groupId = $"{sourceKind}:{Guid.NewGuid():N}"[..Math.Min(20, sourceKind.Length + 13)];
        long order = _nextInsertionOrder++;
        var list = new List<QueueEntry>(tracks.Count);
        for (int i = 0; i < tracks.Count; i++)
        {
            list.Add(new QueueEntry
            {
                EntryId = Guid.NewGuid().ToString("N")[..12],
                SourceGroupId = groupId,
                SourceLabel = sourceLabel,
                SourceKind = sourceKind,
                OriginalIndex = i,
                InsertionOrder = order,
                Track = tracks[i]
            });
        }
        return list;
    }

    private void FisherYatesDifferent(int startIndex, int endIndex, string[]? avoidOrder1, string[]? avoidOrder2)
    {
        if (endIndex <= startIndex) return;

        bool Matches(string[]? candidate)
        {
            if (candidate == null || candidate.Length != _entries.Count) return false;
            for (int k = 0; k < _entries.Count; k++)
            {
                if (!string.Equals(candidate[k], _entries[k].EntryId, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        for (int attempt = 0; attempt < 8; attempt++)
        {
            FisherYates(_entries, startIndex, endIndex);
            if (!Matches(avoidOrder1) && !Matches(avoidOrder2))
                return;
        }

        // Fallback deterministic rotation/swap within [startIndex..endIndex] when attempts collide (e.g. 2 items)
        (_entries[startIndex], _entries[endIndex]) = (_entries[endIndex], _entries[startIndex]);
        if (Matches(avoidOrder1) || Matches(avoidOrder2))
        {
            if (endIndex - startIndex >= 2)
                (_entries[startIndex], _entries[startIndex + 1]) = (_entries[startIndex + 1], _entries[startIndex]);
        }
    }

    private void FisherYates(List<QueueEntry> list, int startIndex, int endIndex)
    {
        for (int i = endIndex; i > startIndex; i--)
        {
            int j = _rng.Next(startIndex, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
