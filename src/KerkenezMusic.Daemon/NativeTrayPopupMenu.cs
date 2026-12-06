using System.Runtime.InteropServices;
using KerkenezMusic.Core.Ipc;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.Core.Native;

namespace KerkenezMusic.Daemon;

public sealed class NativeTrayPopupMenu : IDisposable
{
    private const uint WM_TRAY_REFRESH = Win32Methods.WM_USER + 204;
    private static readonly UIntPtr TimerProgressId = new(1);
    private static readonly UIntPtr TimerAnimId = new(2);
    private const int PopupDipWidth = 314;

    private enum HitKind
    {
        None = 0,
        Header,
        BtnShuffle,
        BtnPrev,
        BtnPlayPause,
        BtnNext,
        BtnRepeat,
        SeekTrack,
        BtnMute,
        VolumeTrack,
        QueueRow,
        QuickPlayToggle,
        QuickPlayRow,
        BtnOpenApp,
        BtnExit
    }

    private sealed class HitRegion
    {
        public required HitKind Kind { get; init; }
        public required TrayRect Bounds { get; init; }
        public int Index { get; init; }
    }

    private readonly DaemonHost _host;
    private readonly Action _openAppAction;
    private readonly Action _exitAction;
    private readonly List<HitRegion> _hitRegions = new();
    private readonly List<TrayQuickPlayItem> _quickPlayItems = new();
    private IReadOnlyList<TrayQueueItem> _upcomingQueueItems = Array.Empty<TrayQueueItem>();
    private readonly Dictionary<int, double> _rowVisualOffsetY = new();

    private IntPtr _ownerHwnd;
    private IntPtr _popupHwnd;
    private Win32Methods.WndProcDelegate? _wndProc;
    private string _className = "";
    private UIntPtr _gdipToken;
    private bool _gdipInitialized;

    private int _dpi = 96;
    private int _clientWidthPx;
    private int _clientHeightPx;
    private TrayRect _seekTrackRect;
    private TrayRect _volumeTrackRect;
    private TrayRect _queueViewportRect;
    private TrayRect _quickPlayListRect;
    private int _queueRowH = 27;
    private int _queueRowGap = 1;
    private int _queueRowStride = 28;
    private double _queueScrollY;
    private double _queueTargetScrollY;
    private double _maxQueueScrollY;
    private string? _lastQueueActiveEntryId;

    private bool _isVisible;
    private bool _isSubscribed;
    private bool _isMouseTracked;
    private bool _isDraggingSeek;
    private bool _isDraggingVolume;
    private long _dragSeekMs;
    private double _dragVolumePct;
    private long _seekHoldUntilTick;
    private long _seekHoldTargetMs;
    private long _lastDismissTick;

    private bool _isPointerDownOnQueueRow;
    private int _pressedQueueIndex = -1;
    private NativeTrayGdi.POINT _queueDragStartPt;
    private NativeTrayGdi.POINT _lastClientPt;
    private bool _isDraggingQueue;
    private bool _isSettlingQueueDrop;
    private bool _pendingRefreshAfterDrag;
    private int _draggedUpcomingIndex = -1;
    private int _dragInsertSlot = -1;
    private double _pointerOffsetInRowY;
    private double _dragGhostY;
    private double _targetDragGhostY;
    private double _dragGhostScale = 1.0;
    private double _dropSlotY;
    private double _dropSlotOpacity;
    private long _dragAnimStartTick;
    private long _settleStartTick;
    private double _settleFromY;
    private double _settleToY;
    private double _settleFromScale = 1.0;
    private long _lastAnimTick;
    private bool _animTimerActive;

    private bool _quickPlayExpanded;
    private int _quickPlayScrollOffset;
    private int _anchorX;
    private int _anchorY;
    private int _pinnedBottomY;

    private HitKind _hoverKind;
    private int _hoverIndex = -1;
    private HitKind _pressedKind;
    private int _pressedIndex = -1;

    // Transient surface & cover resources released whenever hidden
    private IntPtr _backDc;
    private IntPtr _backBitmap;
    private int _backW;
    private int _backH;

    private string? _coverTrackUri;
    private string? _coverFilePath;
    private IntPtr _coverImage;
    private CancellationTokenSource? _coverCts;

    private int _fontDpi;
    private IntPtr _fontTitle;
    private IntPtr _fontBody;
    private IntPtr _fontSmall;
    private IntPtr _fontMicro;
    private IntPtr _fontIconLg;
    private IntPtr _fontIconMd;
    private IntPtr _fontIconSm;

    private bool _disposed;

    public bool IsVisible => _isVisible;

    public NativeTrayPopupMenu(DaemonHost host, Action openAppAction, Action exitAction)
    {
        _host = host;
        _openAppAction = openAppAction;
        _exitAction = exitAction;
    }

    public bool WasJustDismissedWithin(long windowMs)
        => Environment.TickCount64 - _lastDismissTick <= windowMs;

    public void Initialize(IntPtr ownerHwnd)
    {
        _ownerHwnd = ownerHwnd;
        EnsureGdiPlusInitialized();
        EnsurePopupWindow();
    }

    public void ShowAt(int screenX, int screenY)
    {
        if (_disposed) return;
        EnsureGdiPlusInitialized();
        EnsurePopupWindow();
        if (_popupHwnd == IntPtr.Zero) return;

        int dpi = (int)NativeTrayGdi.GetDpiForWindow(_popupHwnd);
        if (dpi <= 0) dpi = 96;
        _dpi = dpi;
        EnsureFontsForDpi(dpi);

        _anchorX = screenX;
        _anchorY = screenY;
        _quickPlayExpanded = false;
        _quickPlayScrollOffset = 0;
        _queueScrollY = 0;
        _queueTargetScrollY = 0;
        ResetQueueDragState();
        _hoverKind = HitKind.None;
        _hoverIndex = -1;
        _pressedKind = HitKind.None;
        _pressedIndex = -1;
        _isDraggingSeek = false;
        _isDraggingVolume = false;

        RebuildLayoutMetrics(dpi, _host.Queue.GetSnapshot(), out int widthPx, out int heightPx);
        var workArea = NativeTrayGdi.GetMonitorWorkArea(screenX, screenY);
        var bounds = TrayPopupLayout.ComputePopupBounds(screenX, screenY, widthPx, heightPx, workArea, S(8));
        _clientWidthPx = bounds.Width;
        _clientHeightPx = bounds.Height;
        _pinnedBottomY = bounds.Bottom;

        SubscribeHostEvents(true);
        NativeTrayGdi.SetTimer(_popupHwnd, TimerProgressId, 250, IntPtr.Zero);

        _isVisible = true;
        NativeTrayGdi.SetWindowPos(
            _popupHwnd,
            new IntPtr(-1) /* HWND_TOPMOST */,
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            NativeTrayGdi.SWP_SHOWWINDOW | NativeTrayGdi.SWP_NOOWNERZORDER);

        Win32Methods.SetForegroundWindow(_popupHwnd);
        NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
    }

    public void Hide()
    {
        if (!_isVisible && _popupHwnd == IntPtr.Zero) return;

        bool wasVisible = _isVisible;
        _isVisible = false;
        _lastDismissTick = Environment.TickCount64;
        _isDraggingSeek = false;
        _isDraggingVolume = false;
        ResetQueueDragState();
        _isMouseTracked = false;
        _hoverKind = HitKind.None;
        _hoverIndex = -1;
        _pressedKind = HitKind.None;
        _pressedIndex = -1;

        try { NativeTrayGdi.ReleaseCapture(); } catch { }

        if (_popupHwnd != IntPtr.Zero)
        {
            NativeTrayGdi.KillTimer(_popupHwnd, TimerProgressId);
            StopAnimTimer();
            if (wasVisible)
                NativeTrayGdi.ShowWindow(_popupHwnd, NativeTrayGdi.SW_HIDE);
        }

        SubscribeHostEvents(false);
        ReleaseTransientVisualResources();
    }

    internal byte[] RenderPreviewBgra(
        int dpi,
        bool expandQuickPlay,
        out int widthPx,
        out int heightPx,
        double queueScrollRows = 0,
        int? previewDragIndex = null,
        int? previewDragSlot = null)
    {
        EnsureGdiPlusInitialized();
        _dpi = dpi > 0 ? dpi : 96;
        EnsureFontsForDpi(_dpi);
        bool prevExpanded = _quickPlayExpanded;
        double prevScroll = _queueScrollY;
        double prevTargetScroll = _queueTargetScrollY;
        _quickPlayExpanded = expandQuickPlay;

        try
        {
            var snap = _host.Queue.GetSnapshot();
            RebuildLayoutMetrics(_dpi, snap, out widthPx, out heightPx);
            _clientWidthPx = widthPx;
            _clientHeightPx = heightPx;

            double requestedScroll = Math.Clamp(queueScrollRows * _queueRowStride, 0.0, _maxQueueScrollY);
            _queueScrollY = requestedScroll;
            _queueTargetScrollY = requestedScroll;

            if (previewDragIndex.HasValue && _upcomingQueueItems.Count > 1)
            {
                int safeDrag = Math.Clamp(previewDragIndex.Value, 0, _upcomingQueueItems.Count - 1);
                int safeSlot = Math.Clamp(previewDragSlot ?? safeDrag, 0, _upcomingQueueItems.Count - 1);
                _isDraggingQueue = true;
                _draggedUpcomingIndex = safeDrag;
                _dragInsertSlot = safeSlot;
                _dragGhostScale = 1.045;
                _dropSlotOpacity = 1.0;
                _dropSlotY = _queueViewportRect.Y + safeSlot * _queueRowStride - _queueScrollY;
                _dragGhostY = _dropSlotY - S(4);
                _rowVisualOffsetY.Clear();
                foreach (int i in Enumerable.Range(0, _upcomingQueueItems.Count))
                {
                    if (i == safeDrag) continue;
                    int r = i < safeDrag ? i : i - 1;
                    int newSlot = r < safeSlot ? r : r + 1;
                    _rowVisualOffsetY[i] = (newSlot - i) * _queueRowStride;
                }
            }

            IntPtr screenDc = NativeTrayGdi.GetDC(IntPtr.Zero);
            IntPtr memDc = NativeTrayGdi.CreateCompatibleDC(screenDc);
            var bmi = new NativeTrayGdi.BITMAPINFO
            {
                bmiHeader = new NativeTrayGdi.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeTrayGdi.BITMAPINFOHEADER>(),
                    biWidth = widthPx,
                    biHeight = -heightPx, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };
            IntPtr dib = NativeTrayGdi.CreateDIBSection(memDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            IntPtr oldBmp = NativeTrayGdi.SelectObject(memDc, dib);

            try
            {
                RenderToHdc(memDc, widthPx, heightPx);
                byte[] pixels = new byte[widthPx * heightPx * 4];
                Marshal.Copy(bits, pixels, 0, pixels.Length);
                for (int i = 3; i < pixels.Length; i += 4)
                    pixels[i] = 255;
                return pixels;
            }
            finally
            {
                NativeTrayGdi.SelectObject(memDc, oldBmp);
                NativeTrayGdi.DeleteObject(dib);
                NativeTrayGdi.DeleteDC(memDc);
                NativeTrayGdi.ReleaseDC(IntPtr.Zero, screenDc);
                ResetQueueDragState();
                DisposeCoverResources();
            }
        }
        finally
        {
            _quickPlayExpanded = prevExpanded;
            _queueScrollY = prevScroll;
            _queueTargetScrollY = prevTargetScroll;
        }
    }

    private void EnsureGdiPlusInitialized()
    {
        if (_gdipInitialized) return;
        var input = new NativeTrayGdi.GdiplusStartupInput { GdiplusVersion = 1 };
        if (NativeTrayGdi.GdiplusStartup(out _gdipToken, ref input, IntPtr.Zero) == 0)
            _gdipInitialized = true;
    }

    private void EnsurePopupWindow()
    {
        if (_popupHwnd != IntPtr.Zero) return;

        _className = "KerkenezMusic_TrayPopup_" + Guid.NewGuid().ToString("N");
        _wndProc = PopupWndProc;

        var wcx = new Win32Methods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Win32Methods.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = Win32Methods.GetModuleHandleW(null),
            hCursor = NativeTrayGdi.LoadCursorW(IntPtr.Zero, new IntPtr(NativeTrayGdi.IDC_ARROW)),
            lpszClassName = _className
        };

        Win32Methods.RegisterClassExW(ref wcx);
        _popupHwnd = Win32Methods.CreateWindowExW(
            NativeTrayGdi.WS_EX_TOPMOST | NativeTrayGdi.WS_EX_TOOLWINDOW,
            _className,
            "KerkenezMusicTrayPopup",
            NativeTrayGdi.WS_POPUP,
            0, 0, 314, 340,
            _ownerHwnd,
            IntPtr.Zero,
            Win32Methods.GetModuleHandleW(null),
            IntPtr.Zero);

        if (_popupHwnd != IntPtr.Zero)
            NativeTrayGdi.ApplyDarkRoundedFrame(_popupHwnd);
    }

    private void SubscribeHostEvents(bool subscribe)
    {
        if (_isSubscribed == subscribe) return;
        _isSubscribed = subscribe;
        if (subscribe)
            _host.BroadcastEvent += OnHostBroadcastEvent;
        else
            _host.BroadcastEvent -= OnHostBroadcastEvent;
    }

    private void OnHostBroadcastEvent(string eventName, object? payload)
    {
        if (!_isVisible || _popupHwnd == IntPtr.Zero) return;
        if (eventName is IpcEvents.PlaybackChanged or IpcEvents.QueueChanged)
        {
            Win32Methods.PostMessageW(_popupHwnd, WM_TRAY_REFRESH, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private IntPtr PopupWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeTrayGdi.WM_ERASEBKGND:
                return new IntPtr(1);

            case NativeTrayGdi.WM_PAINT:
                HandlePaint(hWnd);
                return IntPtr.Zero;

            case NativeTrayGdi.WM_TIMER:
                if (_isVisible)
                {
                    if ((nuint)wParam.ToInt64() == TimerAnimId.ToUInt64())
                        OnAnimTimerTick();
                    else
                        NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
                }
                return IntPtr.Zero;

            case WM_TRAY_REFRESH:
                if (_isVisible)
                {
                    if (_isDraggingQueue || _isSettlingQueueDrop)
                        _pendingRefreshAfterDrag = true;
                    else
                        ResizeAndRepaint(keepPinnedBottom: true);
                }
                return IntPtr.Zero;

            case NativeTrayGdi.WM_ACTIVATE:
                int activateState = (int)(wParam.ToInt64() & 0xFFFF);
                if (activateState == NativeTrayGdi.WA_INACTIVE && _isVisible &&
                    !_isDraggingSeek && !_isDraggingVolume && !_isDraggingQueue && !_isSettlingQueueDrop)
                {
                    Hide();
                }
                return IntPtr.Zero;

            case NativeTrayGdi.WM_SETCURSOR:
                var cursorId = (_isDraggingQueue || _hoverKind != HitKind.None) ? NativeTrayGdi.IDC_HAND : NativeTrayGdi.IDC_ARROW;
                NativeTrayGdi.SetCursor(NativeTrayGdi.LoadCursorW(IntPtr.Zero, new IntPtr(cursorId)));
                return new IntPtr(1);

            case NativeTrayGdi.WM_MOUSEMOVE:
                HandleMouseMove(hWnd, lParam);
                return IntPtr.Zero;

            case NativeTrayGdi.WM_MOUSELEAVE:
                _isMouseTracked = false;
                if (!_isDraggingSeek && !_isDraggingVolume && !_isDraggingQueue && _hoverKind != HitKind.None)
                {
                    _hoverKind = HitKind.None;
                    _hoverIndex = -1;
                    NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
                }
                return IntPtr.Zero;

            case NativeTrayGdi.WM_LBUTTONDOWN:
                HandleMouseDown(hWnd, lParam);
                return IntPtr.Zero;

            case NativeTrayGdi.WM_LBUTTONUP:
                HandleMouseUp(lParam);
                return IntPtr.Zero;

            case NativeTrayGdi.WM_CAPTURECHANGED:
                if (_isDraggingSeek || _isDraggingVolume || _isDraggingQueue)
                {
                    _isDraggingSeek = false;
                    _isDraggingVolume = false;
                    if (_isDraggingQueue)
                    {
                        ResetQueueDragState();
                        if (_pendingRefreshAfterDrag)
                        {
                            _pendingRefreshAfterDrag = false;
                            ResizeAndRepaint(keepPinnedBottom: true);
                        }
                    }
                    NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
                }
                return IntPtr.Zero;

            case NativeTrayGdi.WM_MOUSEWHEEL:
                HandleMouseWheel(hWnd, wParam, lParam);
                return IntPtr.Zero;

            case NativeTrayGdi.WM_KEYDOWN:
                HandleKeyDown((int)wParam.ToInt64());
                return IntPtr.Zero;
        }

        return Win32Methods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static (int X, int Y) ExtractSignedPoints(IntPtr lParam)
    {
        long v = lParam.ToInt64();
        return ((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    private void HandleMouseMove(IntPtr hWnd, IntPtr lParam)
    {
        if (!_isMouseTracked)
        {
            var tme = new NativeTrayGdi.TRACKMOUSEEVENT
            {
                cbSize = (uint)Marshal.SizeOf<NativeTrayGdi.TRACKMOUSEEVENT>(),
                dwFlags = NativeTrayGdi.TME_LEAVE,
                hwndTrack = hWnd
            };
            if (NativeTrayGdi.TrackMouseEvent(ref tme))
                _isMouseTracked = true;
        }

        var (px, py) = ExtractSignedPoints(lParam);
        _lastClientPt = new NativeTrayGdi.POINT { X = px, Y = py };

        if (_isDraggingSeek)
        {
            long durMs = GetActiveDurationMs();
            _dragSeekMs = TrayPopupLayout.ComputeSeekMsFromX(px, _seekTrackRect, durMs);
            NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            return;
        }

        if (_isDraggingVolume)
        {
            double vol = TrayPopupLayout.ComputeVolumeFromX(px, _volumeTrackRect);
            _dragVolumePct = vol;
            if (_host.Audio.IsMuted && vol > 0.1)
                _host.SetMute(false);
            _host.SetVolume(vol);
            NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            return;
        }

        if (_isDraggingQueue)
        {
            _targetDragGhostY = ClampQueueGhostY(py - _pointerOffsetInRowY);
            double ghostCenterInViewport = (_targetDragGhostY + _queueRowH * 0.5) - _queueViewportRect.Y;
            _dragInsertSlot = TrayPopupLayout.ComputeDragTargetSlot(ghostCenterInViewport, _queueScrollY, _queueRowStride, _upcomingQueueItems.Count);
            NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            return;
        }

        if (_isPointerDownOnQueueRow && !_isSettlingQueueDrop && _upcomingQueueItems.Count > 1 &&
            Math.Abs(py - _queueDragStartPt.Y) >= S(4))
        {
            BeginQueueDrag(px, py);
            return;
        }

        var hit = HitTest(px, py);
        HitKind nextKind = hit?.Kind ?? HitKind.None;
        int nextIdx = hit?.Index ?? -1;
        if (nextKind != _hoverKind || nextIdx != _hoverIndex)
        {
            _hoverKind = nextKind;
            _hoverIndex = nextIdx;
            NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
        }
    }

    private void HandleMouseDown(IntPtr hWnd, IntPtr lParam)
    {
        if (_isSettlingQueueDrop) return;

        var (px, py) = ExtractSignedPoints(lParam);
        _lastClientPt = new NativeTrayGdi.POINT { X = px, Y = py };
        _isPointerDownOnQueueRow = false;
        _pressedQueueIndex = -1;

        var hit = HitTest(px, py);
        if (hit == null) return;

        _pressedKind = hit.Kind;
        _pressedIndex = hit.Index;

        if (hit.Kind == HitKind.QueueRow)
        {
            _isPointerDownOnQueueRow = true;
            _pressedQueueIndex = hit.Index;
            _queueDragStartPt = new NativeTrayGdi.POINT { X = px, Y = py };
            NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            return;
        }

        if (hit.Kind == HitKind.SeekTrack)
        {
            long durMs = GetActiveDurationMs();
            if (durMs > 0)
            {
                _isDraggingSeek = true;
                _dragSeekMs = TrayPopupLayout.ComputeSeekMsFromX(px, _seekTrackRect, durMs);
                NativeTrayGdi.SetCapture(hWnd);
                NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            }
            return;
        }

        if (hit.Kind == HitKind.VolumeTrack)
        {
            _isDraggingVolume = true;
            double vol = TrayPopupLayout.ComputeVolumeFromX(px, _volumeTrackRect);
            _dragVolumePct = vol;
            if (_host.Audio.IsMuted && vol > 0.1)
                _host.SetMute(false);
            _host.SetVolume(vol);
            NativeTrayGdi.SetCapture(hWnd);
            NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            return;
        }

        NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
    }

    private void HandleMouseUp(IntPtr lParam)
    {
        var (px, py) = ExtractSignedPoints(lParam);
        _isPointerDownOnQueueRow = false;
        _pressedQueueIndex = -1;

        if (_isDraggingQueue)
        {
            _targetDragGhostY = ClampQueueGhostY(py - _pointerOffsetInRowY);
            double ghostCenterInViewport = (_targetDragGhostY + _queueRowH * 0.5) - _queueViewportRect.Y;
            _dragInsertSlot = TrayPopupLayout.ComputeDragTargetSlot(ghostCenterInViewport, _queueScrollY, _queueRowStride, _upcomingQueueItems.Count);
            BeginQueueDropSettle();
            NativeTrayGdi.ReleaseCapture();
            _pressedKind = HitKind.None;
            _pressedIndex = -1;
            NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
            return;
        }

        if (_isDraggingSeek)
        {
            _isDraggingSeek = false;
            NativeTrayGdi.ReleaseCapture();
            long durMs = GetActiveDurationMs();
            if (durMs > 0)
            {
                long target = TrayPopupLayout.ComputeSeekMsFromX(px, _seekTrackRect, durMs);
                _dragSeekMs = target;
                _seekHoldTargetMs = target;
                _seekHoldUntilTick = Environment.TickCount64 + 650;
                _host.SeekToMs(target);
            }
            _pressedKind = HitKind.None;
            _pressedIndex = -1;
            NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
            return;
        }

        if (_isDraggingVolume)
        {
            _isDraggingVolume = false;
            NativeTrayGdi.ReleaseCapture();
            double vol = TrayPopupLayout.ComputeVolumeFromX(px, _volumeTrackRect);
            _dragVolumePct = vol;
            if (_host.Audio.IsMuted && vol > 0.1)
                _host.SetMute(false);
            _host.SetVolume(vol);
            _pressedKind = HitKind.None;
            _pressedIndex = -1;
            NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
            return;
        }

        HitKind downKind = _pressedKind;
        int downIndex = _pressedIndex;
        _pressedKind = HitKind.None;
        _pressedIndex = -1;

        var hit = HitTest(px, py);
        if (hit != null && hit.Kind == downKind && hit.Index == downIndex)
        {
            ExecuteClick(hit);
        }
        else
        {
            NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
        }
    }

    private void HandleMouseWheel(IntPtr hWnd, IntPtr wParam, IntPtr lParam)
    {
        short wheelDelta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
        if (wheelDelta == 0) return;

        var (sx, sy) = ExtractSignedPoints(lParam);
        var pt = new NativeTrayGdi.POINT { X = sx, Y = sy };
        NativeTrayGdi.ScreenToClient(hWnd, ref pt);

        if (_isDraggingQueue)
        {
            if (_maxQueueScrollY > 0.5)
            {
                _queueTargetScrollY = TrayPopupLayout.ComputeQueueScrollAfterWheel(_queueTargetScrollY, _maxQueueScrollY, wheelDelta, _queueRowStride);
                double ghostCenterInViewport = (_targetDragGhostY + _queueRowH * 0.5) - _queueViewportRect.Y;
                _dragInsertSlot = TrayPopupLayout.ComputeDragTargetSlot(ghostCenterInViewport, _queueTargetScrollY, _queueRowStride, _upcomingQueueItems.Count);
                StartAnimTimer();
                NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            }
            return;
        }

        if (_upcomingQueueItems.Count > 0 && _queueViewportRect.Contains(pt.X, pt.Y))
        {
            if (_maxQueueScrollY > 0.5)
            {
                _queueTargetScrollY = TrayPopupLayout.ComputeQueueScrollAfterWheel(_queueTargetScrollY, _maxQueueScrollY, wheelDelta, _queueRowStride);
                var hoverHit = HitTest(pt.X, pt.Y);
                _hoverKind = hoverHit?.Kind ?? HitKind.None;
                _hoverIndex = hoverHit?.Index ?? -1;
                StartAnimTimer();
                NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
            }
            return;
        }

        if (_quickPlayExpanded && _quickPlayItems.Count > 5 && _quickPlayListRect.Contains(pt.X, pt.Y))
        {
            int maxScroll = Math.Max(0, _quickPlayItems.Count - 5);
            int step = wheelDelta > 0 ? -1 : 1;
            int nextScroll = Math.Clamp(_quickPlayScrollOffset + step, 0, maxScroll);
            if (nextScroll != _quickPlayScrollOffset)
            {
                _quickPlayScrollOffset = nextScroll;
                ResizeAndRepaint(keepPinnedBottom: true);
            }
            return;
        }

        var (newVol, newMuted) = TrayPopupLayout.ComputeVolumeAfterWheelDelta(_host.Audio.Volume, _host.Audio.IsMuted, wheelDelta);
        if (newMuted != _host.Audio.IsMuted)
            _host.SetMute(newMuted);
        _host.SetVolume(newVol);
        NativeTrayGdi.InvalidateRect(hWnd, IntPtr.Zero, false);
    }

    private void HandleKeyDown(int vk)
    {
        switch (vk)
        {
            case NativeTrayGdi.VK_ESCAPE:
                Hide();
                break;

            case NativeTrayGdi.VK_SPACE:
                _ = _host.PlayPauseAsync();
                NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
                break;

            case NativeTrayGdi.VK_LEFT:
            case NativeTrayGdi.VK_RIGHT:
            {
                long dur = GetActiveDurationMs();
                if (dur > 0)
                {
                    long delta = vk == NativeTrayGdi.VK_RIGHT ? 5000 : -5000;
                    long next = Math.Clamp(_host.Audio.PositionMs + delta, 0, dur);
                    _seekHoldTargetMs = next;
                    _seekHoldUntilTick = Environment.TickCount64 + 650;
                    _host.SeekToMs(next);
                    NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
                }
                break;
            }

            case NativeTrayGdi.VK_UP:
            case NativeTrayGdi.VK_DOWN:
            {
                int delta = vk == NativeTrayGdi.VK_UP ? 120 : -120;
                var (newVol, newMuted) = TrayPopupLayout.ComputeVolumeAfterWheelDelta(_host.Audio.Volume, _host.Audio.IsMuted, delta);
                if (newMuted != _host.Audio.IsMuted)
                    _host.SetMute(newMuted);
                _host.SetVolume(newVol);
                NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
                break;
            }
        }
    }

    private void ExecuteClick(HitRegion hit)
    {
        switch (hit.Kind)
        {
            case HitKind.Header:
            case HitKind.BtnOpenApp:
                Hide();
                _openAppAction();
                break;

            case HitKind.BtnShuffle:
                _host.SetShuffle(!_host.Queue.IsShuffled);
                ResizeAndRepaint(keepPinnedBottom: true);
                break;

            case HitKind.BtnPrev:
                _ = _host.PreviousTrackAsync();
                break;

            case HitKind.BtnPlayPause:
                _ = _host.PlayPauseAsync();
                break;

            case HitKind.BtnNext:
                _ = _host.NextTrackAsync();
                break;

            case HitKind.BtnRepeat:
                _host.CycleRepeatMode();
                ResizeAndRepaint(keepPinnedBottom: true);
                break;

            case HitKind.BtnMute:
                _host.SetMute(!_host.Audio.IsMuted);
                NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
                break;

            case HitKind.QueueRow:
                if (hit.Index >= 0 && hit.Index < _upcomingQueueItems.Count)
                {
                    int targetIdx = _upcomingQueueItems[hit.Index].QueueIndex;
                    _ = _host.JumpToQueueIndexAsync(targetIdx);
                }
                break;

            case HitKind.QuickPlayToggle:
                _quickPlayExpanded = !_quickPlayExpanded;
                if (_quickPlayExpanded) _quickPlayScrollOffset = 0;
                ResizeAndRepaint(keepPinnedBottom: true);
                break;

            case HitKind.QuickPlayRow:
                if (hit.Index >= 0 && hit.Index < _quickPlayItems.Count)
                {
                    var item = _quickPlayItems[hit.Index];
                    _quickPlayExpanded = false;
                    ResizeAndRepaint(keepPinnedBottom: true);
                    if (item.IsFolder) _ = _host.QuickPlayFolderAsync(item.Key);
                    else _ = _host.QuickPlayPlaylistAsync(item.Key);
                }
                break;

            case HitKind.BtnExit:
                Hide();
                _exitAction();
                break;
        }
    }

    private void ResizeAndRepaint(bool keepPinnedBottom)
    {
        if (!_isVisible || _popupHwnd == IntPtr.Zero) return;

        var snap = _host.Queue.GetSnapshot();
        RebuildLayoutMetrics(_dpi, snap, out int widthPx, out int heightPx);

        if (widthPx != _clientWidthPx || heightPx != _clientHeightPx)
        {
            var workArea = NativeTrayGdi.GetMonitorWorkArea(_anchorX, _anchorY);
            var bounds = TrayPopupLayout.ComputePopupBounds(
                _anchorX,
                _anchorY,
                widthPx,
                heightPx,
                workArea,
                S(8),
                keepPinnedBottom ? _pinnedBottomY : null);

            _clientWidthPx = bounds.Width;
            _clientHeightPx = bounds.Height;
            _pinnedBottomY = bounds.Bottom;

            NativeTrayGdi.SetWindowPos(
                _popupHwnd,
                new IntPtr(-1),
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height,
                NativeTrayGdi.SWP_NOACTIVATE | NativeTrayGdi.SWP_NOOWNERZORDER);
        }

        NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
    }

    private HitRegion? HitTest(int px, int py)
    {
        for (int i = _hitRegions.Count - 1; i >= 0; i--)
        {
            if (_hitRegions[i].Bounds.Contains(px, py))
                return _hitRegions[i];
        }

        if (_upcomingQueueItems.Count > 0 && _queueViewportRect.Contains(px, py) && _queueRowStride > 0)
        {
            double contentY = py - _queueViewportRect.Y + _queueScrollY;
            int idx = (int)Math.Floor(contentY / _queueRowStride);
            if (idx >= 0 && idx < _upcomingQueueItems.Count)
            {
                int rowTop = _queueViewportRect.Y + (int)Math.Round(idx * _queueRowStride - _queueScrollY);
                return new HitRegion
                {
                    Kind = HitKind.QueueRow,
                    Bounds = new TrayRect(_queueViewportRect.X, rowTop, _queueViewportRect.Width, _queueRowH),
                    Index = idx
                };
            }
        }

        return null;
    }

    private void BeginQueueDrag(int px, int py)
    {
        if (_pressedQueueIndex < 0 || _pressedQueueIndex >= _upcomingQueueItems.Count) return;

        _isPointerDownOnQueueRow = false;
        _isDraggingQueue = true;
        _draggedUpcomingIndex = _pressedQueueIndex;
        _dragInsertSlot = _pressedQueueIndex;
        _lastClientPt = new NativeTrayGdi.POINT { X = px, Y = py };

        double rowTopY = _queueViewportRect.Y + _draggedUpcomingIndex * _queueRowStride - _queueScrollY;
        _pointerOffsetInRowY = Math.Clamp(_queueDragStartPt.Y - rowTopY, S(4), Math.Max(S(4), _queueRowH - S(4)));
        _dragGhostY = rowTopY;
        _targetDragGhostY = ClampQueueGhostY(py - _pointerOffsetInRowY);
        _dropSlotY = rowTopY;
        _dropSlotOpacity = 1.0;
        _dragGhostScale = 1.0;
        _dragAnimStartTick = Environment.TickCount64;
        _rowVisualOffsetY.Clear();

        if (_popupHwnd != IntPtr.Zero)
            NativeTrayGdi.SetCapture(_popupHwnd);

        StartAnimTimer();
        NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);
    }

    private void BeginQueueDropSettle()
    {
        _isDraggingQueue = false;
        _isSettlingQueueDrop = true;
        _settleStartTick = Environment.TickCount64;
        _settleFromY = _dragGhostY;
        _settleFromScale = _dragGhostScale;
        _settleToY = _queueViewportRect.Y + _dragInsertSlot * _queueRowStride - _queueScrollY;
        StartAnimTimer();
    }

    private double ClampQueueGhostY(double y)
    {
        if (_queueViewportRect.Height <= 0) return y;
        double minY = _queueViewportRect.Y - S(2);
        double maxY = Math.Max(minY, _queueViewportRect.Bottom - _queueRowH + S(2));
        return Math.Clamp(y, minY, maxY);
    }

    private void StartAnimTimer()
    {
        if (_popupHwnd == IntPtr.Zero) return;
        if (!_animTimerActive)
        {
            _animTimerActive = true;
            _lastAnimTick = Environment.TickCount64;
            NativeTrayGdi.SetTimer(_popupHwnd, TimerAnimId, 16, IntPtr.Zero);
        }
        else
        {
            _lastAnimTick = Environment.TickCount64;
        }
    }

    private void StopAnimTimer()
    {
        if (_animTimerActive && _popupHwnd != IntPtr.Zero)
            NativeTrayGdi.KillTimer(_popupHwnd, TimerAnimId);
        _animTimerActive = false;
    }

    private void ResetQueueDragState()
    {
        _isPointerDownOnQueueRow = false;
        _pressedQueueIndex = -1;
        _isDraggingQueue = false;
        _isSettlingQueueDrop = false;
        _pendingRefreshAfterDrag = false;
        _draggedUpcomingIndex = -1;
        _dragInsertSlot = -1;
        _dragGhostScale = 1.0;
        _dropSlotOpacity = 0.0;
        _rowVisualOffsetY.Clear();
    }

    private void OnAnimTimerTick()
    {
        long now = Environment.TickCount64;
        double dt = Math.Clamp((now - _lastAnimTick) / 1000.0, 0.001, 0.05);
        _lastAnimTick = now;

        // Smooth wheel scroll interpolation
        double sDiff = _queueTargetScrollY - _queueScrollY;
        _queueScrollY = Math.Abs(sDiff) < 0.25
            ? _queueTargetScrollY
            : _queueScrollY + sDiff * (1.0 - Math.Exp(-24.0 * dt));

        if (_isDraggingQueue)
        {
            double vel = TrayPopupLayout.ComputeDragEdgeAutoScrollVelocity(_lastClientPt.Y, _queueViewportRect, S(18), S(240));
            if (Math.Abs(vel) > 0.5 && _maxQueueScrollY > 0.5)
            {
                double nextScroll = Math.Clamp(_queueTargetScrollY + vel * dt, 0.0, _maxQueueScrollY);
                _queueTargetScrollY = nextScroll;
                _queueScrollY = nextScroll;
            }

            double ghostCenterInViewport = (_targetDragGhostY + _queueRowH * 0.5) - _queueViewportRect.Y;
            _dragInsertSlot = TrayPopupLayout.ComputeDragTargetSlot(ghostCenterInViewport, _queueScrollY, _queueRowStride, _upcomingQueueItems.Count);

            double gDiff = _targetDragGhostY - _dragGhostY;
            _dragGhostY = Math.Abs(gDiff) < 0.2
                ? _targetDragGhostY
                : _dragGhostY + gDiff * (1.0 - Math.Exp(-30.0 * dt));

            double liftT = Math.Clamp((now - _dragAnimStartTick) / 140.0, 0.0, 1.0);
            double liftEase = 1.0 - Math.Pow(1.0 - liftT, 3.0);
            _dragGhostScale = 1.0 + 0.045 * liftEase;

            double targetSlotY = _queueViewportRect.Y + _dragInsertSlot * _queueRowStride - _queueScrollY;
            double slotDiff = targetSlotY - _dropSlotY;
            _dropSlotY = Math.Abs(slotDiff) < 0.2
                ? targetSlotY
                : _dropSlotY + slotDiff * (1.0 - Math.Exp(-26.0 * dt));

            UpdateSiblingOffsets(dt);
        }
        else if (_isSettlingQueueDrop)
        {
            double t = Math.Clamp((now - _settleStartTick) / 130.0, 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - t, 3.0);

            _settleToY = _queueViewportRect.Y + _dragInsertSlot * _queueRowStride - _queueScrollY;
            _dragGhostY = _settleFromY + (_settleToY - _settleFromY) * ease;
            _dragGhostScale = _settleFromScale + (1.0 - _settleFromScale) * ease;
            _dropSlotOpacity = Math.Clamp(1.0 - ease * 1.15, 0.0, 1.0);

            UpdateSiblingOffsets(dt);

            if (t >= 1.0)
            {
                int draggedIdx = _draggedUpcomingIndex;
                int finalSlot = _dragInsertSlot;
                TrayQueueItem? draggedItem = draggedIdx >= 0 && draggedIdx < _upcomingQueueItems.Count
                    ? _upcomingQueueItems[draggedIdx]
                    : null;

                bool changed = draggedItem != null && finalSlot >= 0 && finalSlot != draggedIdx;
                int targetQueueIdx = changed
                    ? TrayPopupLayout.ComputeReorderTargetQueueIndex(_upcomingQueueItems, draggedIdx, finalSlot)
                    : 0;

                bool refreshPending = _pendingRefreshAfterDrag;
                ResetQueueDragState();

                if (changed && draggedItem != null)
                {
                    _host.ReorderQueueEntries(new[] { draggedItem.EntryId }, targetQueueIdx);
                }
                else if (refreshPending)
                {
                    ResizeAndRepaint(keepPinnedBottom: true);
                }
            }
        }

        if (_popupHwnd != IntPtr.Zero)
            NativeTrayGdi.InvalidateRect(_popupHwnd, IntPtr.Zero, false);

        if (!_isDraggingQueue && !_isSettlingQueueDrop && Math.Abs(_queueTargetScrollY - _queueScrollY) < 0.25)
        {
            _queueScrollY = _queueTargetScrollY;
            StopAnimTimer();
        }
    }

    private void UpdateSiblingOffsets(double dt)
    {
        double lerp = 1.0 - Math.Exp(-22.0 * dt);
        for (int i = 0; i < _upcomingQueueItems.Count; i++)
        {
            if (i == _draggedUpcomingIndex) continue;
            int rank = i < _draggedUpcomingIndex ? i : i - 1;
            int targetSlot = rank < _dragInsertSlot ? rank : rank + 1;
            double desiredOffsetY = (targetSlot - i) * (double)_queueRowStride;

            double curOffset = _rowVisualOffsetY.TryGetValue(i, out double prev) ? prev : 0.0;
            double diff = desiredOffsetY - curOffset;
            double next = Math.Abs(diff) < 0.2 ? desiredOffsetY : curOffset + diff * lerp;
            _rowVisualOffsetY[i] = next;
        }
    }

    private long GetActiveDurationMs()
    {
        if (_host.Audio.DurationMs > 0) return _host.Audio.DurationMs;
        return _host.Queue.CurrentEntry?.Track.DurationMs ?? 0;
    }

    private int S(int dip) => (int)Math.Round(dip * _dpi / 96.0);
    private float Sf(float dip) => dip * _dpi / 96f;

    private void RebuildLayoutMetrics(int dpi, QueueStateSnapshot snapshot, out int widthPx, out int heightPx)
    {
        _dpi = dpi > 0 ? dpi : 96;
        _hitRegions.Clear();
        _quickPlayItems.Clear();

        _upcomingQueueItems = TrayPopupLayout.GetUpcomingQueueEntries(snapshot);
        string? activeEntryId = snapshot.CurrentIndex >= 0 && snapshot.CurrentIndex < snapshot.Entries.Count
            ? snapshot.Entries[snapshot.CurrentIndex].EntryId
            : null;
        if (!string.Equals(_lastQueueActiveEntryId, activeEntryId, StringComparison.Ordinal))
        {
            _lastQueueActiveEntryId = activeEntryId;
            _queueScrollY = 0;
            _queueTargetScrollY = 0;
        }

        foreach (var f in _host.GetFoldersWithCounts())
            _quickPlayItems.Add(new TrayQuickPlayItem(true, f.Id, f.Name, f.TrackCount));
        foreach (var p in _host.Playlists.GetPlaylists())
            _quickPlayItems.Add(new TrayQuickPlayItem(false, p.Name, p.Name, p.TrackCount));

        int padX = S(12);
        widthPx = S(PopupDipWidth);
        int innerW = widthPx - padX * 2;
        int y = S(10);

        // 1. Now Playing Header
        int headerH = S(42);
        _hitRegions.Add(new HitRegion { Kind = HitKind.Header, Bounds = new TrayRect(S(8), y, widthPx - S(16), headerH), Index = -1 });
        y += headerH + S(8);

        // 2. Transport Controls
        int transportH = S(36);
        int centerX = widthPx / 2;
        int cy = y + transportH / 2;
        int playSz = S(34);
        int stepSz = S(28);
        int modeSz = S(26);
        int gap = S(8);

        int playLeft = centerX - playSz / 2;
        int prevLeft = playLeft - gap - stepSz;
        int shufLeft = prevLeft - gap - modeSz;
        int nextLeft = playLeft + playSz + gap;
        int repLeft = nextLeft + stepSz + gap;

        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnShuffle, Bounds = new TrayRect(shufLeft, cy - modeSz / 2, modeSz, modeSz), Index = -1 });
        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnPrev, Bounds = new TrayRect(prevLeft, cy - stepSz / 2, stepSz, stepSz), Index = -1 });
        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnPlayPause, Bounds = new TrayRect(playLeft, cy - playSz / 2, playSz, playSz), Index = -1 });
        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnNext, Bounds = new TrayRect(nextLeft, cy - stepSz / 2, stepSz, stepSz), Index = -1 });
        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnRepeat, Bounds = new TrayRect(repLeft, cy - modeSz / 2, modeSz, modeSz), Index = -1 });
        y += transportH + S(4);

        // 3. Seek Slider Row
        int seekRowH = S(20);
        int timeW = S(35);
        int timeGap = S(6);
        _seekTrackRect = new TrayRect(padX + timeW + timeGap, y, Math.Max(40, innerW - (timeW + timeGap) * 2), seekRowH);
        _hitRegions.Add(new HitRegion { Kind = HitKind.SeekTrack, Bounds = _seekTrackRect, Index = -1 });
        y += seekRowH + S(6);

        // 4. Volume Slider Row
        int volRowH = S(24);
        int muteW = S(24);
        int pctW = S(34);
        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnMute, Bounds = new TrayRect(padX, y, muteW, volRowH), Index = -1 });
        _volumeTrackRect = new TrayRect(padX + muteW + S(6), y, Math.Max(40, innerW - muteW - pctW - S(12)), volRowH);
        _hitRegions.Add(new HitRegion { Kind = HitKind.VolumeTrack, Bounds = _volumeTrackRect, Index = -1 });
        y += volRowH + S(8);

        // Hairline divider
        y += S(1) + S(7);

        // 5. Queue Section (Up Next - scrollable 3-row viewport, no scrollbar)
        y += S(16) + S(4); // UP NEXT header
        _queueRowH = S(27);
        _queueRowGap = S(1);
        _queueRowStride = _queueRowH + _queueRowGap;
        if (_upcomingQueueItems.Count == 0)
        {
            _queueViewportRect = default;
            _maxQueueScrollY = 0;
            _queueScrollY = 0;
            _queueTargetScrollY = 0;
            y += S(24);
        }
        else
        {
            int visibleRows = Math.Min(3, _upcomingQueueItems.Count);
            int viewportH = visibleRows * _queueRowStride - _queueRowGap;
            _queueViewportRect = new TrayRect(S(8), y, widthPx - S(16), viewportH);
            _maxQueueScrollY = Math.Max(0.0, (_upcomingQueueItems.Count * _queueRowStride - _queueRowGap) - viewportH);
            _queueTargetScrollY = Math.Clamp(_queueTargetScrollY, 0.0, _maxQueueScrollY);
            _queueScrollY = Math.Clamp(_queueScrollY, 0.0, _maxQueueScrollY);
            y += viewportH;
        }
        y += S(6);

        // Hairline divider
        y += S(1) + S(6);

        // 6. Collapsible Compact Quick Play
        int qpToggleH = S(26);
        _hitRegions.Add(new HitRegion { Kind = HitKind.QuickPlayToggle, Bounds = new TrayRect(S(8), y, widthPx - S(16), qpToggleH), Index = -1 });
        y += qpToggleH + S(4);

        if (_quickPlayExpanded)
        {
            int qpRowH = S(26);
            int visibleCount = Math.Min(5, Math.Max(1, _quickPlayItems.Count));
            int maxScroll = Math.Max(0, _quickPlayItems.Count - 5);
            _quickPlayScrollOffset = Math.Clamp(_quickPlayScrollOffset, 0, maxScroll);

            int listH = visibleCount * qpRowH;
            _quickPlayListRect = new TrayRect(S(8), y, widthPx - S(16), listH);
            if (_quickPlayItems.Count > 0)
            {
                for (int vis = 0; vis < visibleCount; vis++)
                {
                    int idx = _quickPlayScrollOffset + vis;
                    if (idx >= _quickPlayItems.Count) break;
                    _hitRegions.Add(new HitRegion
                    {
                        Kind = HitKind.QuickPlayRow,
                        Bounds = new TrayRect(S(8), y + vis * qpRowH, widthPx - S(22), qpRowH),
                        Index = idx
                    });
                }
            }
            y += listH + S(5);
        }
        else
        {
            _quickPlayListRect = default;
        }

        // Hairline divider
        y += S(1) + S(6);

        // 7. Compact Footer (Open App | Exit)
        int footerH = S(28);
        int exitW = S(104);
        int openW = Math.Max(80, innerW - exitW - S(6));
        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnOpenApp, Bounds = new TrayRect(S(8), y, openW, footerH), Index = -1 });
        _hitRegions.Add(new HitRegion { Kind = HitKind.BtnExit, Bounds = new TrayRect(widthPx - S(8) - exitW, y, exitW, footerH), Index = -1 });
        y += footerH + S(8);

        heightPx = y;
    }

    private void HandlePaint(IntPtr hWnd)
    {
        IntPtr hdc = NativeTrayGdi.BeginPaint(hWnd, out var ps);
        try
        {
            NativeTrayGdi.GetClientRect(hWnd, out var rc);
            int w = Math.Max(1, rc.Right - rc.Left);
            int h = Math.Max(1, rc.Bottom - rc.Top);

            EnsureBackBuffer(hdc, w, h);
            RenderToHdc(_backDc, w, h);
            NativeTrayGdi.BitBlt(hdc, 0, 0, w, h, _backDc, 0, 0, NativeTrayGdi.SRCCOPY);
        }
        finally
        {
            NativeTrayGdi.EndPaint(hWnd, ref ps);
        }
    }

    private void EnsureBackBuffer(IntPtr hdc, int w, int h)
    {
        if (_backDc != IntPtr.Zero && _backW == w && _backH == h)
            return;

        ReleaseBackBuffer();
        _backDc = NativeTrayGdi.CreateCompatibleDC(hdc);
        _backBitmap = NativeTrayGdi.CreateCompatibleBitmap(hdc, w, h);
        NativeTrayGdi.SelectObject(_backDc, _backBitmap);
        _backW = w;
        _backH = h;
    }

    private void RenderToHdc(IntPtr hdc, int widthPx, int heightPx)
    {
        var snap = _host.Queue.GetSnapshot();
        RebuildLayoutMetrics(_dpi, snap, out _, out _);

        IntPtr g = IntPtr.Zero;
        if (NativeTrayGdi.GdipCreateFromHDC(hdc, out g) == 0 && g != IntPtr.Zero)
        {
            NativeTrayGdi.GdipSetSmoothingMode(g, NativeTrayGdi.SmoothingModeAntiAlias);
            NativeTrayGdi.GdipSetInterpolationMode(g, NativeTrayGdi.InterpolationModeHighQualityBicubic);
        }

        try
        {
            // Dark base background + subtle cover-color gradient wash at top
            if (g != IntPtr.Zero)
            {
                if (NativeTrayGdi.GdipCreateSolidFill(0xFF13151E, out var bgBrush) == 0 && bgBrush != IntPtr.Zero)
                {
                    NativeTrayGdi.GdipFillRectangle(g, bgBrush, 0, 0, widthPx, heightPx);
                    NativeTrayGdi.GdipDeleteBrush(bgBrush);
                }

                var palette = _host.CurrentPalette;
                if (!palette.IsFallback && _host.Audio.Status != PlaybackStatus.Stopped)
                {
                    var gradRect = new NativeTrayGdi.GpRect(0, 0, widthPx, S(148));
                    uint topTint = NativeTrayGdi.ParseHexArgb(palette.PrimaryHex, 0x42);
                    if (NativeTrayGdi.GdipCreateLineBrushFromRectI(ref gradRect, topTint, 0x0013151E, 1 /* Vertical */, 3 /* TileFlipXY */, out var gradBrush) == 0 && gradBrush != IntPtr.Zero)
                    {
                        NativeTrayGdi.GdipFillRectangle(g, gradBrush, 0, 0, widthPx, S(148));
                        NativeTrayGdi.GdipDeleteBrush(gradBrush);
                    }
                }
            }

            int padX = S(12);
            int y = S(10);

            // 1. Now Playing Header
            y = RenderHeader(hdc, g, widthPx, padX, y, snap);

            // 2. Transport Controls
            y = RenderTransport(hdc, g, widthPx, y, snap);

            // 3. Seek Bar
            y = RenderSeekSlider(hdc, g, widthPx, padX, y);

            // 4. Volume Slider
            y = RenderVolumeSlider(hdc, g, widthPx, padX, y);

            // Divider
            RenderDivider(g, padX, widthPx - padX, y);
            y += S(1) + S(7);

            // 5. Up Next (Next 3 tracks)
            y = RenderUpNext(hdc, g, widthPx, padX, y, snap);

            // Divider
            RenderDivider(g, padX, widthPx - padX, y);
            y += S(1) + S(6);

            // 6. Quick Play
            y = RenderQuickPlay(hdc, g, widthPx, padX, y);

            // Divider
            RenderDivider(g, padX, widthPx - padX, y);
            y += S(1) + S(6);

            // 7. Compact Footer
            RenderFooter(hdc, g, widthPx, y);
        }
        finally
        {
            if (g != IntPtr.Zero)
                NativeTrayGdi.GdipDeleteGraphics(g);
        }
    }

    private int RenderHeader(IntPtr hdc, IntPtr g, int widthPx, int padX, int y, QueueStateSnapshot snap)
    {
        var curTrack = _host.Queue.CurrentEntry?.Track;
        bool isActive = curTrack != null && _host.Audio.Status != PlaybackStatus.Stopped;
        var headerRect = new TrayRect(S(8), y, widthPx - S(16), S(42));

        if (_hoverKind == HitKind.Header)
            NativeTrayGdi.FillRoundedRect(g, 0x16FFFFFF, headerRect.X, headerRect.Y, headerRect.Width, headerRect.Height, Sf(7));

        int artSize = S(36);
        int artX = padX;
        int artY = y + (headerRect.Height - artSize) / 2;

        if (curTrack != null)
            EnsureCoverLoadedForTrack(curTrack.TrackUri);

        NativeTrayGdi.FillRoundedRect(g, 0x24FFFFFF, artX, artY, artSize, artSize, Sf(6));
        if (_coverImage != IntPtr.Zero)
        {
            NativeTrayGdi.DrawRoundedImage(g, _coverImage, artX, artY, artSize, artSize, Sf(6));
        }
        else
        {
            NativeTrayGdi.DrawTextClipped(hdc, "\uE8D6", _fontIconMd, 0x00AC928A, new TrayRect(artX, artY, artSize, artSize), NativeTrayGdi.DT_CENTER);
        }
        NativeTrayGdi.DrawRoundedRect(g, 0x22FFFFFF, 1f, artX, artY, artSize, artSize, Sf(6));

        int textLeft = artX + artSize + S(10);
        int arrowW = _hoverKind == HitKind.Header ? S(20) : S(4);
        int textW = Math.Max(40, widthPx - padX - textLeft - arrowW);

        string title = curTrack != null ? curTrack.DisplayTitle : Lang.T(StringKeys.AppTitle);
        string subtitle = curTrack != null
            ? (isActive ? curTrack.DisplayArtist : $"{curTrack.DisplayArtist} (Paused)")
            : Lang.T(StringKeys.PlayerIdleSubtitle);

        NativeTrayGdi.DrawTextClipped(hdc, title, _fontTitle, 0x00F9F5F4 /* BGR for #F4F5F9 */, new TrayRect(textLeft, y + S(3), textW, S(18)), NativeTrayGdi.DT_LEFT | NativeTrayGdi.DT_END_ELLIPSIS);
        NativeTrayGdi.DrawTextClipped(hdc, subtitle, _fontSmall, 0x00BEACA6 /* BGR for #A6ACBE */, new TrayRect(textLeft, y + S(21), textW, S(16)), NativeTrayGdi.DT_LEFT | NativeTrayGdi.DT_END_ELLIPSIS);

        if (_hoverKind == HitKind.Header)
        {
            NativeTrayGdi.DrawTextClipped(hdc, "\uE8A7", _fontIconSm, 0x00FFA08C, new TrayRect(widthPx - padX - S(16), y, S(16), headerRect.Height), NativeTrayGdi.DT_CENTER);
        }

        return y + headerRect.Height + S(8);
    }

    private int RenderTransport(IntPtr hdc, IntPtr g, int widthPx, int y, QueueStateSnapshot snap)
    {
        int h = S(36);
        int cy = y + h / 2;
        bool isPlaying = _host.Audio.Status == PlaybackStatus.Playing;

        foreach (var reg in _hitRegions)
        {
            if (reg.Kind is not (HitKind.BtnShuffle or HitKind.BtnPrev or HitKind.BtnPlayPause or HitKind.BtnNext or HitKind.BtnRepeat))
                continue;

            bool hovered = _hoverKind == reg.Kind;
            bool pressed = _pressedKind == reg.Kind;
            float rCx = reg.Bounds.X + reg.Bounds.Width / 2f;
            float rCy = reg.Bounds.Y + reg.Bounds.Height / 2f;

            if (reg.Kind == HitKind.BtnPlayPause)
            {
                uint bg = pressed ? 0xFFD4DAFF : (hovered ? 0xFFEEF1FF : 0xFFFFFFFF);
                NativeTrayGdi.FillCircle(g, bg, rCx, rCy, reg.Bounds.Width / 2f);
                string glyph = isPlaying ? "\uE769" : "\uE768";
                var glyphRect = isPlaying ? reg.Bounds : new TrayRect(reg.Bounds.X + S(1), reg.Bounds.Y, reg.Bounds.Width, reg.Bounds.Height);
                NativeTrayGdi.DrawTextClipped(hdc, glyph, _fontIconLg, 0x00181210, glyphRect, NativeTrayGdi.DT_CENTER);
                continue;
            }

            if (hovered || pressed)
            {
                NativeTrayGdi.FillCircle(g, pressed ? 0x36FFFFFFu : 0x20FFFFFFu, rCx, rCy, reg.Bounds.Width / 2f);
            }

            bool isActiveMode = (reg.Kind == HitKind.BtnShuffle && snap.IsShuffled) ||
                                (reg.Kind == HitKind.BtnRepeat && snap.RepeatMode != RepeatMode.Off);

            uint colorRef = isActiveMode ? 0x00FF9C8Eu : 0x00EEEDF2u;
            string icon = reg.Kind switch
            {
                HitKind.BtnShuffle => "\uE8B1",
                HitKind.BtnPrev => "\uE892",
                HitKind.BtnNext => "\uE893",
                HitKind.BtnRepeat => snap.RepeatMode == RepeatMode.RepeatOne ? "\uE8ED" : "\uE8EE",
                _ => ""
            };

            NativeTrayGdi.DrawTextClipped(hdc, icon, reg.Kind is HitKind.BtnPrev or HitKind.BtnNext ? _fontIconMd : _fontIconSm, colorRef, reg.Bounds, NativeTrayGdi.DT_CENTER);

            if (isActiveMode)
            {
                NativeTrayGdi.FillCircle(g, 0xFF8E9CFF, rCx, reg.Bounds.Bottom - Sf(2f), Sf(1.8f));
            }
        }

        return y + h + S(4);
    }

    private int RenderSeekSlider(IntPtr hdc, IntPtr g, int widthPx, int padX, int y)
    {
        long durMs = GetActiveDurationMs();
        long posMs;
        if (_isDraggingSeek)
            posMs = _dragSeekMs;
        else if (Environment.TickCount64 < _seekHoldUntilTick && Math.Abs(_host.Audio.PositionMs - _seekHoldTargetMs) > 2000)
            posMs = _seekHoldTargetMs;
        else
            posMs = durMs > 0 ? Math.Clamp(_host.Audio.PositionMs, 0, durMs) : 0;

        int timeW = S(35);
        int h = _seekTrackRect.Height;
        NativeTrayGdi.DrawTextClipped(hdc, NativeTrayGdi.FormatMs(posMs), _fontMicro, 0x00E0CEC8, new TrayRect(padX, y, timeW, h), NativeTrayGdi.DT_RIGHT);
        NativeTrayGdi.DrawTextClipped(hdc, NativeTrayGdi.FormatMs(durMs), _fontMicro, 0x00B8A8A0, new TrayRect(widthPx - padX - timeW, y, timeW, h), NativeTrayGdi.DT_LEFT);

        bool active = _isDraggingSeek || _hoverKind == HitKind.SeekTrack;
        double ratio = durMs > 0 ? Math.Clamp((double)posMs / durMs, 0.0, 1.0) : 0.0;
        RenderCapsuleSlider(g, _seekTrackRect, ratio, active, enabled: durMs > 0, accentArgb: 0xFF7F8EFF);

        return y + h + S(6);
    }

    private int RenderVolumeSlider(IntPtr hdc, IntPtr g, int widthPx, int padX, int y)
    {
        bool muted = _host.Audio.IsMuted;
        double vol = _isDraggingVolume ? _dragVolumePct : Math.Clamp(_host.Audio.Volume, 0.0, 100.0);
        int h = S(24);
        int muteW = S(24);
        int pctW = S(34);

        var muteRect = new TrayRect(padX, y, muteW, h);
        if (_hoverKind == HitKind.BtnMute)
            NativeTrayGdi.FillCircle(g, 0x20FFFFFF, muteRect.X + muteRect.Width / 2f, muteRect.Y + muteRect.Height / 2f, muteW / 2f);

        string volGlyph = (muted || vol <= 0.1) ? "\uE74F" : "\uE767";
        uint glyphColor = muted ? 0x008A8F9Eu : 0x00EEEDF2u;
        NativeTrayGdi.DrawTextClipped(hdc, volGlyph, _fontIconSm, glyphColor, muteRect, NativeTrayGdi.DT_CENTER);

        bool active = _isDraggingVolume || _hoverKind == HitKind.VolumeTrack;
        RenderCapsuleSlider(g, _volumeTrackRect, muted ? 0.0 : vol / 100.0, active, enabled: true, accentArgb: muted ? 0xFF6B728Au : 0xFF7F8EFFu);

        string pctText = muted ? "Mute" : $"{Math.Round(vol)}%";
        NativeTrayGdi.DrawTextClipped(hdc, pctText, _fontMicro, muted ? 0x008A8F9Eu : 0x00E0CEC8u, new TrayRect(widthPx - padX - pctW, y, pctW, h), NativeTrayGdi.DT_RIGHT);

        return y + h + S(8);
    }

    private void RenderCapsuleSlider(IntPtr g, TrayRect trackRect, double ratio, bool active, bool enabled, uint accentArgb)
    {
        float barH = Sf(active ? 5f : 4f);
        float barY = trackRect.Y + (trackRect.Height - barH) / 2f;
        float barR = barH / 2f;

        NativeTrayGdi.FillRoundedRect(g, 0x3AFFFFFF, trackRect.X, barY, trackRect.Width, barH, barR);
        if (!enabled) return;

        float fillW = (float)(Math.Clamp(ratio, 0.0, 1.0) * trackRect.Width);
        if (fillW > 1f)
            NativeTrayGdi.FillRoundedRect(g, accentArgb, trackRect.X, barY, fillW, barH, barR);

        float knobR = Sf(active ? 6.0f : 5.0f);
        float knobX = Math.Clamp(trackRect.X + fillW, trackRect.X + knobR, trackRect.Right - knobR);
        float knobY = trackRect.Y + trackRect.Height / 2f;
        NativeTrayGdi.FillCircle(g, 0xFFFFFFFF, knobX, knobY, knobR);
        NativeTrayGdi.DrawCircle(g, active ? 0xFFFFFFFF : 0xA06C7CFF, Sf(1.1f), knobX, knobY, knobR);
    }

    private int RenderUpNext(IntPtr hdc, IntPtr g, int widthPx, int padX, int y, QueueStateSnapshot snap)
    {
        int remaining = TrayPopupLayout.GetRemainingQueueCount(snap);
        int hdrH = S(16);
        NativeTrayGdi.DrawTextClipped(hdc, "UP NEXT", _fontMicro, 0x00927972, new TrayRect(padX, y, S(120), hdrH), NativeTrayGdi.DT_LEFT);
        if (remaining > 0)
        {
            NativeTrayGdi.DrawTextClipped(hdc, $"{remaining} left", _fontMicro, 0x00927972, new TrayRect(widthPx - padX - S(70), y, S(70), hdrH), NativeTrayGdi.DT_RIGHT);
        }
        y += hdrH + S(4);

        if (_upcomingQueueItems.Count == 0)
        {
            NativeTrayGdi.DrawTextClipped(hdc, "No upcoming tracks", _fontSmall, 0x008A7B74, new TrayRect(padX, y, widthPx - padX * 2, S(24)), NativeTrayGdi.DT_LEFT);
            return y + S(24) + S(6);
        }

        TrayRect vp = _queueViewportRect;
        bool dragging = _isDraggingQueue || _isSettlingQueueDrop;

        int savedDc = NativeTrayGdi.SaveDC(hdc);
        NativeTrayGdi.IntersectClipRect(hdc, vp.X, vp.Y, vp.Right, vp.Bottom);
        if (g != IntPtr.Zero)
            NativeTrayGdi.GdipSetClipRectI(g, vp.X, vp.Y, vp.Width, vp.Height, 0 /* CombineModeReplace */);

        try
        {
            if (dragging && _dropSlotOpacity > 0.02)
            {
                byte slotFillAlpha = (byte)Math.Clamp((int)Math.Round(0x22 * _dropSlotOpacity), 0, 255);
                byte slotBorderAlpha = (byte)Math.Clamp((int)Math.Round(0x64 * _dropSlotOpacity), 0, 255);
                uint slotFillArgb = ((uint)slotFillAlpha << 24) | 0x006C7CFFu;
                uint slotBorderArgb = ((uint)slotBorderAlpha << 24) | 0x007F8EFFu;
                float slotY = (float)_dropSlotY;
                NativeTrayGdi.FillRoundedRect(g, slotFillArgb, vp.X, slotY, vp.Width, _queueRowH, Sf(6));
                NativeTrayGdi.DrawRoundedRect(g, slotBorderArgb, 1f, vp.X, slotY, vp.Width, _queueRowH, Sf(6));
            }

            int firstVis = Math.Max(0, (int)Math.Floor(_queueScrollY / _queueRowStride) - 2);
            int lastVis = Math.Min(_upcomingQueueItems.Count - 1, (int)Math.Ceiling((_queueScrollY + vp.Height) / _queueRowStride) + 2);

            for (int i = firstVis; i <= lastVis; i++)
            {
                if (dragging && i == _draggedUpcomingIndex)
                    continue;

                var item = _upcomingQueueItems[i];
                double offset = dragging && _rowVisualOffsetY.TryGetValue(i, out double ov) ? ov : 0.0;
                int rowY = vp.Y + (int)Math.Round(i * _queueRowStride - _queueScrollY + offset);
                if (rowY + _queueRowH <= vp.Y || rowY >= vp.Bottom)
                    continue;

                int liveOrder = item.DisplayOrder;
                if (dragging && _draggedUpcomingIndex >= 0 && _dragInsertSlot >= 0)
                {
                    int rank = i < _draggedUpcomingIndex ? i : i - 1;
                    int slot = rank < _dragInsertSlot ? rank : rank + 1;
                    liveOrder = slot + 1;
                }

                var rowRect = new TrayRect(vp.X, rowY, vp.Width, _queueRowH);
                bool hovered = !dragging && _hoverKind == HitKind.QueueRow && _hoverIndex == i;
                if (hovered)
                    NativeTrayGdi.FillRoundedRect(g, 0x1CFFFFFF, rowRect.X, rowRect.Y, rowRect.Width, rowRect.Height, Sf(6));

                int numW = S(18);
                if (hovered)
                {
                    NativeTrayGdi.DrawTextClipped(hdc, "\uE768", _fontMicro, 0x00FF9C8E, new TrayRect(padX, rowY, numW, _queueRowH), NativeTrayGdi.DT_LEFT);
                }
                else
                {
                    NativeTrayGdi.DrawTextClipped(hdc, liveOrder.ToString(), _fontMicro, 0x00927972, new TrayRect(padX, rowY, numW, _queueRowH), NativeTrayGdi.DT_LEFT);
                }

                int durW = S(34);
                string durText = NativeTrayGdi.FormatMs(item.DurationMs);
                NativeTrayGdi.DrawTextClipped(hdc, durText, _fontMicro, 0x009B867D, new TrayRect(widthPx - padX - durW, rowY, durW, _queueRowH), NativeTrayGdi.DT_RIGHT);

                int txtX = padX + numW + S(2);
                int txtW = Math.Max(40, widthPx - padX - durW - S(6) - txtX);
                string lineText = string.IsNullOrWhiteSpace(item.Artist) ? item.Title : $"{item.Title}  ·  {item.Artist}";
                NativeTrayGdi.DrawTextClipped(hdc, lineText, _fontBody, hovered ? 0x00FFFFFFu : 0x00E8E2DCu, new TrayRect(txtX, rowY, txtW, _queueRowH), NativeTrayGdi.DT_LEFT | NativeTrayGdi.DT_END_ELLIPSIS);
            }
        }
        finally
        {
            if (g != IntPtr.Zero) NativeTrayGdi.GdipResetClip(g);
            NativeTrayGdi.RestoreDC(hdc, savedDc);
        }

        if (dragging && _draggedUpcomingIndex >= 0 && _draggedUpcomingIndex < _upcomingQueueItems.Count)
        {
            RenderDraggedQueueCard(hdc, g, widthPx, padX, vp, _upcomingQueueItems[_draggedUpcomingIndex]);
        }

        return vp.Bottom + S(6);
    }

    private void RenderDraggedQueueCard(IntPtr hdc, IntPtr g, int widthPx, int padX, TrayRect vp, TrayQueueItem item)
    {
        float cx = vp.X + vp.Width / 2f;
        float cy = (float)_dragGhostY + _queueRowH / 2f;
        float scaledW = vp.Width * (float)_dragGhostScale;
        float scaledH = _queueRowH * (float)_dragGhostScale;
        float cardX = cx - scaledW / 2f;
        float cardY = cy - scaledH / 2f;
        float radius = Sf(6.5f);

        // Soft layered lift shadow + dark floating card matching the main UI queue drag card
        NativeTrayGdi.FillRoundedRect(g, 0x26000000, cardX - Sf(2f), cardY + Sf(3f), scaledW + Sf(4f), scaledH + Sf(4f), radius + Sf(1.5f));
        NativeTrayGdi.FillRoundedRect(g, 0x44000000, cardX - Sf(1f), cardY + Sf(1.5f), scaledW + Sf(2f), scaledH + Sf(2f), radius + Sf(0.5f));
        NativeTrayGdi.FillRoundedRect(g, 0xF2191C27, cardX, cardY, scaledW, scaledH, radius);
        NativeTrayGdi.DrawRoundedRect(g, 0x928E9CFF, Sf(1.1f), cardX, cardY, scaledW, scaledH, radius);

        int intY = (int)Math.Round(cardY);
        int intH = Math.Max(16, (int)Math.Round(scaledH));
        int leftPad = (int)Math.Round(cardX) + (padX - vp.X);
        int rightEdge = (int)Math.Round(cardX + scaledW) - (padX - vp.X);
        int numW = S(18);
        int targetOrder = _dragInsertSlot >= 0 ? _dragInsertSlot + 1 : item.DisplayOrder;
        NativeTrayGdi.DrawTextClipped(hdc, targetOrder.ToString(), _fontMicro, 0x00FF9C8E, new TrayRect(leftPad, intY, numW, intH), NativeTrayGdi.DT_LEFT);

        int durW = S(34);
        string durText = NativeTrayGdi.FormatMs(item.DurationMs);
        NativeTrayGdi.DrawTextClipped(hdc, durText, _fontMicro, 0x00D8CFC9, new TrayRect(rightEdge - durW, intY, durW, intH), NativeTrayGdi.DT_RIGHT);

        int txtX = leftPad + numW + S(2);
        int txtW = Math.Max(40, rightEdge - durW - S(6) - txtX);
        string lineText = string.IsNullOrWhiteSpace(item.Artist) ? item.Title : $"{item.Title}  ·  {item.Artist}";
        NativeTrayGdi.DrawTextClipped(hdc, lineText, _fontBody, 0x00FFFFFF, new TrayRect(txtX, intY, txtW, intH), NativeTrayGdi.DT_LEFT | NativeTrayGdi.DT_END_ELLIPSIS);
    }

    private int RenderQuickPlay(IntPtr hdc, IntPtr g, int widthPx, int padX, int y)
    {
        int toggleH = S(26);
        var toggleRect = new TrayRect(S(8), y, widthPx - S(16), toggleH);
        bool hovered = _hoverKind == HitKind.QuickPlayToggle;
        if (hovered || _quickPlayExpanded)
            NativeTrayGdi.FillRoundedRect(g, _quickPlayExpanded ? 0x14FFFFFFu : 0x1CFFFFFFu, toggleRect.X, toggleRect.Y, toggleRect.Width, toggleRect.Height, Sf(6));

        NativeTrayGdi.DrawTextClipped(hdc, "\uE8B7", _fontIconSm, 0x00FF9C8E, new TrayRect(padX, y, S(18), toggleH), NativeTrayGdi.DT_LEFT);
        NativeTrayGdi.DrawTextClipped(hdc, Lang.T(StringKeys.TrayQuickPlay), _fontBody, 0x00F4F5F9, new TrayRect(padX + S(22), y, S(170), toggleH), NativeTrayGdi.DT_LEFT);

        if (_quickPlayItems.Count > 0)
        {
            NativeTrayGdi.DrawTextClipped(hdc, _quickPlayItems.Count.ToString(), _fontMicro, 0x00927972, new TrayRect(widthPx - padX - S(42), y, S(22), toggleH), NativeTrayGdi.DT_RIGHT);
        }
        NativeTrayGdi.DrawTextClipped(hdc, _quickPlayExpanded ? "\uE70E" : "\uE70D", _fontIconSm, 0x00B8A8A0, new TrayRect(widthPx - padX - S(16), y, S(16), toggleH), NativeTrayGdi.DT_RIGHT);

        y += toggleH + S(4);

        if (_quickPlayExpanded)
        {
            int rowH = S(26);
            int visibleCount = Math.Min(5, Math.Max(1, _quickPlayItems.Count));
            int listH = visibleCount * rowH;

            NativeTrayGdi.FillRoundedRect(g, 0x240A0B10, S(8), y, widthPx - S(16), listH, Sf(6));

            if (_quickPlayItems.Count == 0)
            {
                NativeTrayGdi.DrawTextClipped(hdc, "No folders or playlists", _fontSmall, 0x00927972, new TrayRect(padX, y, widthPx - padX * 2, rowH), NativeTrayGdi.DT_LEFT);
            }
            else
            {
                for (int vis = 0; vis < visibleCount; vis++)
                {
                    int idx = _quickPlayScrollOffset + vis;
                    if (idx >= _quickPlayItems.Count) break;
                    var item = _quickPlayItems[idx];
                    int rowY = y + vis * rowH;
                    bool rowHovered = _hoverKind == HitKind.QuickPlayRow && _hoverIndex == idx;

                    if (rowHovered)
                        NativeTrayGdi.FillRoundedRect(g, 0x1EFFFFFF, S(10), rowY + S(1), widthPx - S(24), rowH - S(2), Sf(5));

                    string ico = item.IsFolder ? "\uE8B7" : "\uE8FD";
                    uint icoColor = item.IsFolder ? 0x00FF9C8Eu : 0x0099D334u; // RGB(#8E9CFF) / RGB(#34D399) in BGR
                    NativeTrayGdi.DrawTextClipped(hdc, ico, _fontIconSm, icoColor, new TrayRect(padX + S(2), rowY, S(16), rowH), NativeTrayGdi.DT_LEFT);

                    int countW = S(28);
                    NativeTrayGdi.DrawTextClipped(hdc, item.TrackCount.ToString(), _fontMicro, 0x00927972, new TrayRect(widthPx - padX - countW - S(6), rowY, countW, rowH), NativeTrayGdi.DT_RIGHT);

                    int nameX = padX + S(22);
                    int nameW = Math.Max(40, widthPx - padX - countW - S(10) - nameX);
                    NativeTrayGdi.DrawTextClipped(hdc, item.Name, _fontSmall, 0x00EEEAE6, new TrayRect(nameX, rowY, nameW, rowH), NativeTrayGdi.DT_LEFT | NativeTrayGdi.DT_END_ELLIPSIS);
                }

                // Thin scrollbar thumb if overflowing > 5 items
                if (_quickPlayItems.Count > 5)
                {
                    float trackX = widthPx - S(13);
                    float trackY = y + Sf(4);
                    float trackH = listH - Sf(8);
                    float thumbH = Math.Max(Sf(18), trackH * (5f / _quickPlayItems.Count));
                    int maxScroll = Math.Max(1, _quickPlayItems.Count - 5);
                    float thumbY = trackY + ((float)_quickPlayScrollOffset / maxScroll) * (trackH - thumbH);
                    NativeTrayGdi.FillRoundedRect(g, 0x48FFFFFF, trackX, thumbY, Sf(3f), thumbH, Sf(1.5f));
                }
            }

            y += listH + S(5);
        }

        return y;
    }

    private void RenderFooter(IntPtr hdc, IntPtr g, int widthPx, int y)
    {
        int h = S(28);
        int exitW = S(104);
        int openW = Math.Max(80, widthPx - S(16) - exitW - S(6));

        var openRect = new TrayRect(S(8), y, openW, h);
        bool openHover = _hoverKind == HitKind.BtnOpenApp;
        if (openHover)
            NativeTrayGdi.FillRoundedRect(g, 0x1EFFFFFF, openRect.X, openRect.Y, openRect.Width, openRect.Height, Sf(6));

        NativeTrayGdi.DrawTextClipped(hdc, "\uE8A7", _fontIconSm, openHover ? 0x00FF9C8Eu : 0x00B8A8A0u, new TrayRect(openRect.X + S(6), y, S(16), h), NativeTrayGdi.DT_CENTER);
        NativeTrayGdi.DrawTextClipped(hdc, Lang.T(StringKeys.TrayOpenApp), _fontSmall, 0x00F4F5F9, new TrayRect(openRect.X + S(26), y, openRect.Width - S(30), h), NativeTrayGdi.DT_LEFT | NativeTrayGdi.DT_END_ELLIPSIS);

        var exitRect = new TrayRect(widthPx - S(8) - exitW, y, exitW, h);
        bool exitHover = _hoverKind == HitKind.BtnExit;
        if (exitHover)
            NativeTrayGdi.FillRoundedRect(g, 0x36E55353, exitRect.X, exitRect.Y, exitRect.Width, exitRect.Height, Sf(6));

        uint exitColor = exitHover ? 0x008A8AFFu : 0x00B8A8A0u;
        NativeTrayGdi.DrawTextClipped(hdc, "\uE7E8", _fontIconSm, exitColor, new TrayRect(exitRect.X + S(6), y, S(15), h), NativeTrayGdi.DT_CENTER);
        NativeTrayGdi.DrawTextClipped(hdc, Lang.T(StringKeys.TrayExitDaemon), _fontSmall, exitColor, new TrayRect(exitRect.X + S(23), y, exitRect.Width - S(27), h), NativeTrayGdi.DT_LEFT | NativeTrayGdi.DT_END_ELLIPSIS);
    }

    private static void RenderDivider(IntPtr g, int x1, int x2, int y)
        => NativeTrayGdi.DrawLine(g, 0x22FFFFFF, 1f, x1, y, x2, y);

    private void EnsureCoverLoadedForTrack(string trackUri)
    {
        bool sameTrack = string.Equals(_coverTrackUri, trackUri, StringComparison.OrdinalIgnoreCase);
        if (sameTrack && _coverImage != IntPtr.Zero)
            return;

        if (!sameTrack)
        {
            DisposeCoverResources();
            _coverTrackUri = trackUri;
        }

        string? cachedPath = _host.TryGetCachedThumbnailPath(trackUri);
        if (!string.IsNullOrEmpty(cachedPath) && File.Exists(cachedPath))
        {
            LoadCoverImageFromFile(cachedPath);
            return;
        }

        if (_coverCts != null)
            return;

        var cts = new CancellationTokenSource();
        _coverCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                string? path = await _host.EnsureThumbnailPathAsync(trackUri, cts.Token);
                if (!cts.IsCancellationRequested && !string.IsNullOrEmpty(path) && _isVisible && _popupHwnd != IntPtr.Zero)
                {
                    Win32Methods.PostMessageW(_popupHwnd, WM_TRAY_REFRESH, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch { }
        }, cts.Token);
    }

    private void LoadCoverImageFromFile(string path)
    {
        if (_coverFilePath == path && _coverImage != IntPtr.Zero) return;
        if (_coverImage != IntPtr.Zero)
        {
            NativeTrayGdi.GdipDisposeImage(_coverImage);
            _coverImage = IntPtr.Zero;
        }

        if (NativeTrayGdi.GdipLoadImageFromFile(path, out IntPtr img) == 0 && img != IntPtr.Zero)
        {
            _coverImage = img;
            _coverFilePath = path;
        }
    }

    private void EnsureFontsForDpi(int dpi)
    {
        if (_fontDpi == dpi && _fontTitle != IntPtr.Zero) return;
        ReleaseFonts();

        _fontDpi = dpi;
        string iconFace = NativeTrayGdi.ResolveIconFontName();
        _fontTitle = CreateUiFont("Segoe UI", 13.5f, NativeTrayGdi.FW_SEMIBOLD);
        _fontBody = CreateUiFont("Segoe UI", 12.5f, NativeTrayGdi.FW_NORMAL);
        _fontSmall = CreateUiFont("Segoe UI", 11.5f, NativeTrayGdi.FW_NORMAL);
        _fontMicro = CreateUiFont("Segoe UI", 10.5f, NativeTrayGdi.FW_MEDIUM);
        _fontIconLg = CreateUiFont(iconFace, 14f, NativeTrayGdi.FW_NORMAL);
        _fontIconMd = CreateUiFont(iconFace, 12.5f, NativeTrayGdi.FW_NORMAL);
        _fontIconSm = CreateUiFont(iconFace, 11f, NativeTrayGdi.FW_NORMAL);
    }

    private IntPtr CreateUiFont(string face, float dipHeight, int weight)
    {
        int heightPx = -Math.Max(8, (int)Math.Round(dipHeight * _dpi / 96.0));
        return NativeTrayGdi.CreateFontW(
            heightPx, 0, 0, 0,
            weight, 0, 0, 0,
            1 /* DEFAULT_CHARSET */, 0, 0,
            NativeTrayGdi.CLEARTYPE_QUALITY, 0,
            face);
    }

    private void ReleaseFonts()
    {
        DeleteFont(ref _fontTitle);
        DeleteFont(ref _fontBody);
        DeleteFont(ref _fontSmall);
        DeleteFont(ref _fontMicro);
        DeleteFont(ref _fontIconLg);
        DeleteFont(ref _fontIconMd);
        DeleteFont(ref _fontIconSm);
        _fontDpi = 0;
    }

    private static void DeleteFont(ref IntPtr hFont)
    {
        if (hFont != IntPtr.Zero)
        {
            NativeTrayGdi.DeleteObject(hFont);
            hFont = IntPtr.Zero;
        }
    }

    private void DisposeCoverResources()
    {
        try { _coverCts?.Cancel(); _coverCts?.Dispose(); } catch { }
        _coverCts = null;
        _coverTrackUri = null;
        _coverFilePath = null;
        if (_coverImage != IntPtr.Zero)
        {
            NativeTrayGdi.GdipDisposeImage(_coverImage);
            _coverImage = IntPtr.Zero;
        }
    }

    private void ReleaseBackBuffer()
    {
        if (_backBitmap != IntPtr.Zero)
        {
            NativeTrayGdi.DeleteObject(_backBitmap);
            _backBitmap = IntPtr.Zero;
        }
        if (_backDc != IntPtr.Zero)
        {
            NativeTrayGdi.DeleteDC(_backDc);
            _backDc = IntPtr.Zero;
        }
        _backW = 0;
        _backH = 0;
    }

    private void ReleaseTransientVisualResources()
    {
        ReleaseBackBuffer();
        DisposeCoverResources();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Hide();
        ReleaseFonts();

        if (_popupHwnd != IntPtr.Zero)
        {
            Win32Methods.DestroyWindow(_popupHwnd);
            _popupHwnd = IntPtr.Zero;
        }

        if (_gdipInitialized)
        {
            NativeTrayGdi.GdiplusShutdown(_gdipToken);
            _gdipInitialized = false;
        }
    }
}
