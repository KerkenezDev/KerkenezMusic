using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Queue;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Controls;

public sealed class QueueChipVm
{
    public required string SourceGroupId { get; init; }
    public required string ChipText { get; init; }
}

public sealed class QueueRowVm : INotifyPropertyChanged
{
    private static readonly Brush ActiveBg = new SolidColorBrush(Color.FromArgb(0x30, 0x6C, 0x7C, 0xFF));
    private static readonly Brush ActiveFg = new SolidColorBrush(Color.FromRgb(0x9C, 0xA8, 0xFF));
    private static readonly Brush NormalFg = new SolidColorBrush(Color.FromRgb(0xF4, 0xF5, 0xF9));

    private ImageSource? _thumbnail;
    private bool _isFavorite;

    public int Index { get; init; }
    public required QueueEntry Entry { get; init; }
    public bool IsCurrent { get; init; }
    public string Title => Entry.Track.DisplayTitle;
    public string Subtitle => $"{Entry.Track.DisplayArtist} • {Entry.SourceLabel}";
    public string DurationText => BottomPlayerBar.FormatMs(Entry.Track.DurationMs);
    public Brush ActiveRowBg => IsCurrent ? ActiveBg : Brushes.Transparent;
    public Brush TitleBrush => IsCurrent ? ActiveFg : NormalFg;
    public FontWeight TitleWeight => IsCurrent ? FontWeights.Bold : FontWeights.Normal;
    public string FavoriteTooltip => _isFavorite ? Lang.T(StringKeys.FavoriteRemoveTooltip) : Lang.T(StringKeys.FavoriteAddTooltip);

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteTooltip)));
            }
        }
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (_thumbnail != value)
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class QueuePanelControl : UserControl
{
    private static readonly CubicEase SmoothEase = new() { EasingMode = EasingMode.EaseOut };

    private readonly ObservableCollection<QueueRowVm> _rows = new();
    private readonly ObservableCollection<QueueChipVm> _chips = new();

    private bool _isPointerDownOnRow;
    private bool _isDragging;
    private bool _isSettlingDrop;
    private QueueRowVm? _pressedRow;
    private QueueRowVm? _deferredDeselectRow;
    private ListBoxItem? _pressedContainer;
    private QueueStateSnapshot? _pendingSnapshot;

    private Point _dragStartPoint;
    private Point _lastPointerPos;
    private double _pointerOffsetInCardY;
    private double _rowHeight = 46.0;
    private double _cardWidth = 260.0;

    private List<QueueRowVm> _draggedRows = new();
    private HashSet<int> _draggedIndices = new();
    private List<int> _nonDraggedIndices = new();
    private int[] _nonDraggedRank = Array.Empty<int>();
    private int _initialInsertAt;
    private int _currentInsertAt;

    private double _currentGhostY;
    private double _targetGhostY;
    private long _lastRenderTick;

    private readonly HashSet<ListBoxItem> _modifiedContainers = new();
    private readonly Dictionary<ListBoxItem, double> _containerTargetOffsetY = new();
    private ScrollViewer? _scrollViewer;
    private ThumbnailLruCache? _thumbCache;
    private CancellationTokenSource? _thumbLoadCts;
    private string? _lastActiveEntryId;
    private int _lastCurrentIndex = -1;
    private bool _lastIsShuffled;
    private HashSet<string> _favoriteUris = new(StringComparer.OrdinalIgnoreCase);

    public FontFamily IconFont { get; } = IconFontHelper.GetIconFontFamily();

    public event Action<int>? JumpToIndexRequested;
    public event Action<string>? RemoveSourceGroupRequested;
    public event Action<IReadOnlyList<string>, int>? ReorderEntriesRequested;
    public event Action<IReadOnlyList<string>>? MoveToPlayNextRequested;
    public event Action<IReadOnlyList<string>>? RemoveEntriesRequested;
    public event Action? ShuffleRemainingRequested;
    public event Action? SaveQueueAsPlaylistRequested;
    public event Action? ClearUpcomingRequested;
    public event Action<bool>? AutoRadioToggled;
    public event Action<TrackRef>? StartRadioRequested;
    public event Action<TrackRef>? ToggleFavoriteRequested;

    public QueuePanelControl()
    {
        InitializeComponent();
        var font = IconFont;
        IconAutoRadio.FontFamily = font;
        IconShuffleRem.FontFamily = font;
        IconSaveQueue.FontFamily = font;
        IconClearUp.FontFamily = font;
        DragGhostCoverPlaceholder.FontFamily = font;
        QueueList.ItemsSource = _rows;
        SourceChipsItems.ItemsSource = _chips;
        Unloaded += (_, _) =>
        {
            CancelDrag();
            _thumbLoadCts?.Cancel();
        };
        ApplyLocalization();
    }

    public void SetThumbnailCache(ThumbnailLruCache cache) => _thumbCache = cache;

    public void ApplyLocalization()
    {
        TxtQueueTitle.Text = Lang.T(StringKeys.QueueTitle);
        TxtQueueEmpty.Text = Lang.T(StringKeys.QueueEmpty);
        LblActiveSources.Text = Lang.T(StringKeys.QueueActiveSources);
        BtnShuffleRemaining.ToolTip = Lang.T(StringKeys.QueueShuffleRemaining);
        BtnSaveQueue.ToolTip = Lang.T(StringKeys.QueueSaveAsPlaylist);
        BtnClearUpcoming.ToolTip = Lang.T(StringKeys.QueueClearUpcoming);
        ToggleAutoRadio.ToolTip = Lang.T(StringKeys.QueueAutoRadioTooltip);
    }

    public void UpdateAutoRadioState(bool enabled)
    {
        ToggleAutoRadio.IsChecked = enabled;
    }

    public void SetFavoriteUris(IReadOnlySet<string> favoriteUris)
    {
        _favoriteUris = new HashSet<string>(favoriteUris, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
        {
            row.IsFavorite = _favoriteUris.Contains(row.Entry.Track.TrackUri);
        }
    }

    public void UpdateQueue(QueueStateSnapshot snapshot)
    {
        if (_isDragging || _isSettlingDrop)
        {
            _pendingSnapshot = snapshot;
            return;
        }

        ApplyQueueSnapshot(snapshot);
    }

    private void ApplyQueueSnapshot(QueueStateSnapshot snapshot)
    {
        _thumbLoadCts?.Cancel();
        _thumbLoadCts = new CancellationTokenSource();

        _chips.Clear();
        foreach (var c in snapshot.SourceChips)
        {
            _chips.Add(new QueueChipVm
            {
                SourceGroupId = c.SourceGroupId,
                ChipText = $"{c.SourceLabel} ({c.RemainingCount})"
            });
        }
        ChipsBorder.Visibility = _chips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _rows.Clear();
        for (int i = 0; i < snapshot.Entries.Count; i++)
        {
            var entry = snapshot.Entries[i];
            _rows.Add(new QueueRowVm
            {
                Index = i,
                Entry = entry,
                IsCurrent = i == snapshot.CurrentIndex,
                IsFavorite = _favoriteUris.Contains(entry.Track.TrackUri),
                Thumbnail = _thumbCache?.TryGetCached(entry.Track.TrackUri)
            });
        }
        TxtQueueEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string? activeEntryId = snapshot.CurrentIndex >= 0 && snapshot.CurrentIndex < snapshot.Entries.Count
            ? snapshot.Entries[snapshot.CurrentIndex].EntryId
            : null;
        bool shouldScrollToActive = activeEntryId != null && (
            !string.Equals(_lastActiveEntryId, activeEntryId, StringComparison.Ordinal) ||
            _lastCurrentIndex != snapshot.CurrentIndex ||
            _lastIsShuffled != snapshot.IsShuffled);

        _lastActiveEntryId = activeEntryId;
        _lastCurrentIndex = snapshot.CurrentIndex;
        _lastIsShuffled = snapshot.IsShuffled;

        if (shouldScrollToActive && snapshot.CurrentIndex >= 0 && snapshot.CurrentIndex < _rows.Count)
        {
            QueueList.ScrollIntoView(_rows[snapshot.CurrentIndex]);
        }

        _ = LoadThumbnailsGraduallyAsync(_thumbLoadCts.Token, snapshot.CurrentIndex);
    }

    private async Task LoadThumbnailsGraduallyAsync(CancellationToken ct, int currentIndex)
    {
        if (_thumbCache == null || _rows.Count == 0) return;
        var rows = _rows.ToArray();
        int anchor = currentIndex >= 0 && currentIndex < rows.Length
            ? Math.Max(0, currentIndex - 3)
            : 0;

        var ordered = rows.Skip(anchor).Concat(rows.Take(anchor).Reverse());
        foreach (var row in ordered)
        {
            if (ct.IsCancellationRequested) break;
            if (row.Thumbnail != null) continue;
            try
            {
                var img = await _thumbCache.GetOrLoadAsync(row.Entry.Track.TrackUri, ct);
                if (!ct.IsCancellationRequested && img != null)
                    row.Thumbnail = img;
            }
            catch { }
        }
    }

    private IReadOnlyList<QueueRowVm> GetSelectedRows()
        => QueueList.SelectedItems.Cast<QueueRowVm>().OrderBy(r => r.Index).ToList();

    private void RemoveSourceChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string groupId })
            RemoveSourceGroupRequested?.Invoke(groupId);
    }

    private void QueueList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_isDragging || _isSettlingDrop) return;
        if (FindVisualParent<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;

        var container = FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject);
        var vm = container?.DataContext as QueueRowVm ?? QueueList.SelectedItem as QueueRowVm;
        if (vm != null)
        {
            container ??= QueueList.ItemContainerGenerator.ContainerFromItem(vm) as ListBoxItem;
            if (container != null)
                RowPulseHelper.TriggerPlaybackConfirmPulse(container, e.GetPosition(container));
            JumpToIndexRequested?.Invoke(vm.Index);
        }
    }

    private void QueueList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDragging)
        {
            CancelDrag();
            e.Handled = true;
            return;
        }

        if (_isDragging || _isSettlingDrop) return;

        var sel = GetSelectedRows();
        if (sel.Count == 0) return;

        if (e.Key == Key.Delete)
        {
            RemoveEntriesRequested?.Invoke(sel.Select(s => s.Entry.EntryId).ToList());
            e.Handled = true;
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt && e.SystemKey is Key.Up or Key.Down)
        {
            var ids = sel.Select(s => s.Entry.EntryId).ToList();
            int target = e.SystemKey == Key.Up
                ? Math.Max(0, sel[0].Index - 1)
                : Math.Min(_rows.Count, sel[^1].Index + 2);
            ReorderEntriesRequested?.Invoke(ids, target);
            e.Handled = true;
        }
    }

    private void QueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isPointerDownOnRow = false;
        _deferredDeselectRow = null;
        _pressedRow = null;
        _pressedContainer = null;

        if (_isSettlingDrop) return;

        var src = e.OriginalSource as DependencyObject;
        if (src == null || FindVisualParent<ScrollBar>(src) != null || FindVisualParent<ButtonBase>(src) != null)
            return;

        var item = FindVisualParent<ListBoxItem>(src);
        if (item?.DataContext is not QueueRowVm vm)
            return;

        _dragStartPoint = e.GetPosition(QueueList);
        _lastPointerPos = _dragStartPoint;
        _pressedContainer = item;
        _pressedRow = vm;
        _isPointerDownOnRow = true;

        bool modifiersHeld = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        if (!modifiersHeld && item.IsSelected && QueueList.SelectedItems.Count > 1)
        {
            // Keep multi-selection intact until mouse-up so dragging multi-selected tracks works cleanly
            _deferredDeselectRow = vm;
            e.Handled = true;
        }
    }

    private void QueueList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        _lastPointerPos = e.GetPosition(QueueList);

        if (!_isDragging)
        {
            if (!_isPointerDownOnRow || _isSettlingDrop || e.LeftButton != MouseButtonState.Pressed)
                return;

            Vector diff = _dragStartPoint - _lastPointerPos;
            if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            if (_rows.Count > 1 && _pressedRow != null && _pressedContainer != null)
            {
                BeginDrag(_lastPointerPos);
                e.Handled = true;
            }
            return;
        }

        _targetGhostY = ClampGhostY(_lastPointerPos.Y - _pointerOffsetInCardY);
        UpdateTargetSlotFromPointer(animate: true);
        e.Handled = true;
    }

    private void QueueList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            _isPointerDownOnRow = false;
            if (_deferredDeselectRow != null)
            {
                var row = _deferredDeselectRow;
                _deferredDeselectRow = null;
                QueueList.SelectedItems.Clear();
                QueueList.SelectedItem = row;
            }
            return;
        }

        e.Handled = true;
        CommitDrag();
    }

    private void QueueList_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            CancelDrag();
        }
    }

    private void QueueList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_isDragging) return;
        DropSlotGhostTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        DropSlotGhostTranslate.Y = ComputeSlotViewportY(_currentInsertAt);
        UpdateSiblingTransforms(animate: false);
    }

    private void BeginDrag(Point currentPos)
    {
        _deferredDeselectRow = null;
        _scrollViewer ??= FindVisualChild<ScrollViewer>(QueueList);

        var pressedRow = _pressedRow!;
        var pressedContainer = _pressedContainer!;

        if (QueueList.SelectedItems.Contains(pressedRow))
        {
            _draggedRows = GetSelectedRows().ToList();
        }
        else
        {
            QueueList.SelectedItems.Clear();
            QueueList.SelectedItem = pressedRow;
            _draggedRows = new List<QueueRowVm> { pressedRow };
        }

        _rowHeight = pressedContainer.ActualHeight + pressedContainer.Margin.Top + pressedContainer.Margin.Bottom;
        if (_rowHeight < 28) _rowHeight = 46.0;

        double hostWidth = _scrollViewer?.ViewportWidth > 0 ? _scrollViewer.ViewportWidth : QueueList.ActualWidth;
        _cardWidth = Math.Max(120, hostWidth - 12);

        _draggedIndices = _draggedRows.Select(r => r.Index).ToHashSet();
        _nonDraggedIndices = new List<int>(_rows.Count);
        _nonDraggedRank = new int[_rows.Count];
        Array.Fill(_nonDraggedRank, -1);

        int rank = 0;
        for (int i = 0; i < _rows.Count; i++)
        {
            if (!_draggedIndices.Contains(i))
            {
                _nonDraggedRank[i] = rank++;
                _nonDraggedIndices.Add(i);
            }
        }

        int firstDraggedIndex = _draggedRows[0].Index;
        _initialInsertAt = _nonDraggedIndices.Count(idx => idx < firstDraggedIndex);
        _currentInsertAt = _initialInsertAt;

        double pressedTopY = pressedContainer.TransformToVisual(QueueList).Transform(new Point(0, 0)).Y;
        _pointerOffsetInCardY = Math.Clamp(_dragStartPoint.Y - pressedTopY, 6, _rowHeight - 6);

        // Populate lifted floating card
        DragGhostCover.Source = pressedRow.Thumbnail;
        DragGhostTitle.Text = pressedRow.Title;
        DragGhostSubtitle.Text = pressedRow.Subtitle;
        DragGhostDuration.Text = pressedRow.DurationText;
        if (_draggedRows.Count > 1)
        {
            DragGhostCountText.Text = _draggedRows.Count.ToString();
            DragGhostCountBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DragGhostCountBadge.Visibility = Visibility.Collapsed;
        }

        DragGhostCard.Width = _cardWidth;
        DropSlotGhost.Width = _cardWidth;
        DropSlotGhost.Height = Math.Max(34, _rowHeight - 2);

        _currentGhostY = pressedTopY;
        _targetGhostY = ClampGhostY(currentPos.Y - _pointerOffsetInCardY);

        ClearOverlayAnimations();
        DragGhostTranslate.Y = _currentGhostY;
        DragGhostScale.ScaleX = 1.0;
        DragGhostScale.ScaleY = 1.0;
        DropSlotGhost.Opacity = 1.0;
        DropSlotGhostTranslate.Y = ComputeSlotViewportY(_currentInsertAt);
        DragOverlayCanvas.Visibility = Visibility.Visible;

        // Fluent lift-and-grow animation
        var liftAnim = new DoubleAnimation(1.0, 1.045, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = SmoothEase
        };
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleXProperty, liftAnim);
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleYProperty, liftAnim);

        _isDragging = true;
        OverscrollBehavior.SetIsSuppressed(QueueList, true);
        _lastRenderTick = Environment.TickCount64;
        UpdateSiblingTransforms(animate: false);

        QueueList.Cursor = Cursors.SizeNS;
        QueueList.CaptureMouse();
        CompositionTarget.Rendering += OnDragRenderFrame;
    }

    private void OnDragRenderFrame(object? sender, EventArgs e)
    {
        if (!_isDragging) return;

        long now = Environment.TickCount64;
        double dt = Math.Clamp((now - _lastRenderTick) / 1000.0, 0.001, 0.05);
        _lastRenderTick = now;

        // Smooth exponential pointer tracking for the floating card
        double diff = _targetGhostY - _currentGhostY;
        _currentGhostY = Math.Abs(diff) < 0.2
            ? _targetGhostY
            : _currentGhostY + diff * (1.0 - Math.Exp(-32.0 * dt));
        DragGhostTranslate.Y = _currentGhostY;

        // Edge auto-scroll for long queues
        if (_scrollViewer != null && _scrollViewer.ScrollableHeight > 0)
        {
            const double edgeZone = 36.0;
            const double maxSpeedPxPerSec = 380.0;
            double viewH = QueueList.ActualHeight;
            double scrollDelta = 0;

            if (_lastPointerPos.Y < edgeZone)
            {
                double factor = Math.Clamp((edgeZone - _lastPointerPos.Y) / edgeZone, 0, 1);
                scrollDelta = -maxSpeedPxPerSec * factor * dt;
            }
            else if (_lastPointerPos.Y > viewH - edgeZone)
            {
                double factor = Math.Clamp((_lastPointerPos.Y - (viewH - edgeZone)) / edgeZone, 0, 1);
                scrollDelta = maxSpeedPxPerSec * factor * dt;
            }

            if (Math.Abs(scrollDelta) > 0.05)
            {
                double nextOffset = Math.Clamp(_scrollViewer.VerticalOffset + scrollDelta, 0, _scrollViewer.ScrollableHeight);
                if (Math.Abs(nextOffset - _scrollViewer.VerticalOffset) > 0.05)
                {
                    _scrollViewer.ScrollToVerticalOffset(nextOffset);
                    UpdateTargetSlotFromPointer(animate: true);
                }
            }
        }
    }

    private double ClampGhostY(double y)
    {
        double maxY = Math.Max(0, QueueList.ActualHeight - _rowHeight);
        return Math.Clamp(y, 0, maxY);
    }

    private double ComputeSlotViewportY(int insertAt)
    {
        double scrollOffset = _scrollViewer?.VerticalOffset ?? 0;
        return (insertAt * _rowHeight) - scrollOffset + 1;
    }

    private void UpdateTargetSlotFromPointer(bool animate)
    {
        double scrollOffset = _scrollViewer?.VerticalOffset ?? 0;
        double contentCenterY = scrollOffset + _targetGhostY + (_rowHeight * 0.5);
        int nextInsertAt = Math.Clamp((int)Math.Floor(contentCenterY / _rowHeight), 0, _nonDraggedIndices.Count);

        if (nextInsertAt == _currentInsertAt) return;
        _currentInsertAt = nextInsertAt;

        double targetSlotY = ComputeSlotViewportY(_currentInsertAt);
        if (animate)
        {
            var slotAnim = new DoubleAnimation(targetSlotY, TimeSpan.FromMilliseconds(135))
            {
                EasingFunction = SmoothEase
            };
            DropSlotGhostTranslate.BeginAnimation(TranslateTransform.YProperty, slotAnim);
        }
        else
        {
            DropSlotGhostTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            DropSlotGhostTranslate.Y = targetSlotY;
        }

        UpdateSiblingTransforms(animate);
    }

    private void UpdateSiblingTransforms(bool animate)
    {
        if (_rows.Count == 0 || _rowHeight <= 0) return;

        double scrollOffset = _scrollViewer?.VerticalOffset ?? 0;
        double viewportH = _scrollViewer?.ViewportHeight > 0 ? _scrollViewer.ViewportHeight : QueueList.ActualHeight;
        int firstVis = Math.Max(0, (int)Math.Floor(scrollOffset / _rowHeight) - 6);
        int lastVis = Math.Min(_rows.Count - 1, (int)Math.Ceiling((scrollOffset + viewportH) / _rowHeight) + 6);

        for (int i = firstVis; i <= lastVis; i++)
        {
            if (QueueList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
                continue;

            _modifiedContainers.Add(container);

            if (_draggedIndices.Contains(i))
            {
                container.Opacity = 0.0;
                SetContainerTranslateY(container, 0, animate: false);
                continue;
            }

            container.Opacity = 1.0;
            int r = _nonDraggedRank[i];
            int newIdx = r < _currentInsertAt ? r : r + _draggedIndices.Count;
            double targetY = (newIdx - i) * _rowHeight;
            SetContainerTranslateY(container, targetY, animate);
        }
    }

    private void SetContainerTranslateY(ListBoxItem container, double targetY, bool animate)
    {
        if (_containerTargetOffsetY.TryGetValue(container, out double prevTarget) && Math.Abs(prevTarget - targetY) < 0.1)
            return;

        _containerTargetOffsetY[container] = targetY;

        if (container.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            container.RenderTransform = tt;
        }

        if (animate)
        {
            var anim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = SmoothEase
            };
            tt.BeginAnimation(TranslateTransform.YProperty, anim);
        }
        else
        {
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.Y = targetY;
        }
    }

    private void CommitDrag()
    {
        CompositionTarget.Rendering -= OnDragRenderFrame;
        _isDragging = false;
        OverscrollBehavior.SetIsSuppressed(QueueList, false);
        _isPointerDownOnRow = false;
        QueueList.ClearValue(CursorProperty);
        if (QueueList.IsMouseCaptured) QueueList.ReleaseMouseCapture();

        _isSettlingDrop = true;
        int finalInsertAt = _currentInsertAt;
        var draggedRows = _draggedRows.ToList();
        var draggedIndices = new HashSet<int>(_draggedIndices);
        var nonDraggedIndices = _nonDraggedIndices.ToList();

        double settleY = ComputeSlotViewportY(finalInsertAt);
        var settleMove = new DoubleAnimation(_currentGhostY, settleY, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = SmoothEase
        };
        var settleScale = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = SmoothEase
        };
        var fadeSlot = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = SmoothEase
        };

        settleMove.Completed += (_, _) =>
        {
            DragOverlayCanvas.Visibility = Visibility.Collapsed;
            ClearOverlayAnimations();
            DropSlotGhost.Opacity = 1.0;
            ResetAllContainerVisuals();

            var originalIds = _rows.Select(r => r.Entry.EntryId).ToList();
            var reorderedEntries = new List<QueueEntry>(_rows.Count);
            var remainingEntries = nonDraggedIndices.Select(i => _rows[i].Entry).ToList();
            var movingEntries = draggedRows.Select(r => r.Entry).ToList();
            reorderedEntries.AddRange(remainingEntries.Take(finalInsertAt));
            reorderedEntries.AddRange(movingEntries);
            reorderedEntries.AddRange(remainingEntries.Skip(finalInsertAt));

            bool orderChanged = !originalIds.SequenceEqual(reorderedEntries.Select(e => e.EntryId));
            if (orderChanged)
            {
                int daemonTarget = QueueEngine.ComputeTargetIndexForVisualSlot(_rows.Count, draggedIndices, finalInsertAt);
                var ids = movingEntries.Select(e => e.EntryId).ToList();

                // Optimistically reorder visible list for seamless handoff before daemon broadcasts QueueChanged
                string? currentEntryId = _rows.FirstOrDefault(r => r.IsCurrent)?.Entry.EntryId;
                var existingThumbs = _rows.ToDictionary(r => r.Entry.EntryId, r => r.Thumbnail, StringComparer.OrdinalIgnoreCase);
                _rows.Clear();
                for (int i = 0; i < reorderedEntries.Count; i++)
                {
                    var entry = reorderedEntries[i];
                    existingThumbs.TryGetValue(entry.EntryId, out var existingThumb);
                    _rows.Add(new QueueRowVm
                    {
                        Index = i,
                        Entry = entry,
                        IsCurrent = currentEntryId != null && entry.EntryId == currentEntryId,
                        IsFavorite = _favoriteUris.Contains(entry.Track.TrackUri),
                        Thumbnail = _thumbCache?.TryGetCached(entry.Track.TrackUri) ?? existingThumb
                    });
                }

                ReorderEntriesRequested?.Invoke(ids, daemonTarget);
            }

            _isSettlingDrop = false;
            if (_pendingSnapshot != null)
            {
                var snap = _pendingSnapshot;
                _pendingSnapshot = null;
                ApplyQueueSnapshot(snap);
            }
        };

        DragGhostTranslate.BeginAnimation(TranslateTransform.YProperty, settleMove);
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleXProperty, settleScale);
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleYProperty, settleScale);
        DropSlotGhost.BeginAnimation(OpacityProperty, fadeSlot);
    }

    private void CancelDrag()
    {
        if (!_isDragging)
        {
            _isPointerDownOnRow = false;
            _deferredDeselectRow = null;
            return;
        }

        CompositionTarget.Rendering -= OnDragRenderFrame;
        _isDragging = false;
        OverscrollBehavior.SetIsSuppressed(QueueList, false);
        _isPointerDownOnRow = false;
        _deferredDeselectRow = null;
        QueueList.ClearValue(CursorProperty);
        if (QueueList.IsMouseCaptured) QueueList.ReleaseMouseCapture();

        DragOverlayCanvas.Visibility = Visibility.Collapsed;
        ClearOverlayAnimations();
        DropSlotGhost.Opacity = 1.0;
        ResetAllContainerVisuals();

        if (_pendingSnapshot != null)
        {
            var snap = _pendingSnapshot;
            _pendingSnapshot = null;
            ApplyQueueSnapshot(snap);
        }
    }

    private void ClearOverlayAnimations()
    {
        DragGhostTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        DropSlotGhostTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        DropSlotGhost.BeginAnimation(OpacityProperty, null);
    }

    private void ResetAllContainerVisuals()
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            if (QueueList.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem container)
                _modifiedContainers.Add(container);
        }

        foreach (var container in _modifiedContainers)
        {
            container.Opacity = 1.0;
            if (container.RenderTransform is TranslateTransform tt)
            {
                tt.BeginAnimation(TranslateTransform.YProperty, null);
                tt.Y = 0;
            }
        }

        _modifiedContainers.Clear();
        _containerTargetOffsetY.Clear();
    }

    private static T? FindVisualParent<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void QueueList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_isDragging || _isSettlingDrop)
        {
            e.Handled = true;
            return;
        }

        QueueContextMenu.Items.Clear();
        var sel = GetSelectedRows();
        if (sel.Count == 0)
        {
            e.Handled = true;
            return;
        }

        var ids = sel.Select(s => s.Entry.EntryId).ToList();
        var moveNext = new MenuItem { Header = Lang.T(StringKeys.QueueMovePlayNext) };
        moveNext.Click += (_, _) => MoveToPlayNextRequested?.Invoke(ids);
        QueueContextMenu.Items.Add(moveNext);

        var rmItem = new MenuItem { Header = Lang.T(StringKeys.QueueRemoveEntry) };
        rmItem.Click += (_, _) => RemoveEntriesRequested?.Invoke(ids);
        QueueContextMenu.Items.Add(rmItem);

        var startRadio = new MenuItem { Header = Lang.T(StringKeys.CtxStartRadio) };
        var seedTrack = sel[0].Entry.Track;
        startRadio.Click += (_, _) => StartRadioRequested?.Invoke(seedTrack);
        QueueContextMenu.Items.Add(startRadio);

        var selectedTracks = sel.Select(s => s.Entry.Track).ToList();
        bool allFavorited = selectedTracks.All(t => _favoriteUris.Contains(t.TrackUri));
        var favItem = new MenuItem
        {
            Header = allFavorited
                ? Lang.T(StringKeys.CtxRemoveFromFavorites)
                : Lang.T(StringKeys.CtxAddToFavorites)
        };
        favItem.Click += (_, _) =>
        {
            foreach (var t in selectedTracks)
            {
                bool isFav = _favoriteUris.Contains(t.TrackUri);
                if (allFavorited || !isFav)
                    ToggleFavoriteRequested?.Invoke(t);
            }
        };
        QueueContextMenu.Items.Add(favItem);

        string groupId = sel[0].Entry.SourceGroupId;
        var rmSource = new MenuItem { Header = $"{Lang.T(StringKeys.QueueRemoveSource)} ({sel[0].Entry.SourceLabel})" };
        rmSource.Click += (_, _) => RemoveSourceGroupRequested?.Invoke(groupId);
        QueueContextMenu.Items.Add(new Separator());
        QueueContextMenu.Items.Add(rmSource);
    }

    private void QueueRowFavorite_Clicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: QueueRowVm vm })
        {
            ToggleFavoriteRequested?.Invoke(vm.Entry.Track);
        }
    }

    private void ToggleAutoRadio_Click(object sender, RoutedEventArgs e)
        => AutoRadioToggled?.Invoke(ToggleAutoRadio.IsChecked == true);

    private void BtnShuffleRemaining_Click(object sender, RoutedEventArgs e) => ShuffleRemainingRequested?.Invoke();
    private void BtnSaveQueue_Click(object sender, RoutedEventArgs e) => SaveQueueAsPlaylistRequested?.Invoke();
    private void BtnClearUpcoming_Click(object sender, RoutedEventArgs e) => ClearUpcomingRequested?.Invoke();
}
