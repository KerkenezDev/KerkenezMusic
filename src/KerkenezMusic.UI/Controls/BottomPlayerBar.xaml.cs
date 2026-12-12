using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KerkenezMusic.Core.Languages;
using KerkenezMusic.Core.Models;
using KerkenezMusic.UI.Services;
using KerkenezMusic.UI.Theme;

namespace KerkenezMusic.UI.Controls;

public partial class BottomPlayerBar : UserControl
{
    private static readonly Brush ActiveControlBrush = new SolidColorBrush(Color.FromRgb(0x8E, 0x9C, 0xFF));
    private static readonly Brush InactiveControlBrush = new SolidColorBrush(Color.FromRgb(0xB4, 0xBC, 0xCE));
    private static readonly Brush ThumbDefaultStroke = CreateFrozenThumbStroke();
    private static readonly CubicEase PressEase = new() { EasingMode = EasingMode.EaseOut };
    private static readonly BackEase ReleaseSpringEase = new() { EasingMode = EasingMode.EaseOut, Amplitude = 0.42 };
    private const double ThumbDiameter = 13.0;
    private const double ThumbRadius = 6.5;

    private static Brush CreateFrozenThumbStroke()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0x90, 0x6C, 0x7C, 0xFF));
        brush.Freeze();
        return brush;
    }

    private bool _isDraggingSeek;
    private bool _suppressVolumeEvent;
    private long _displayedPositionMs;
    private long _durationMs;
    private long _seekMinHoldUntilTick;
    private long _seekHoldUntilTick;
    private long _pendingSeekTargetMs;
    private string? _lastCoverTrackUri;
    private bool _hasCurrentTrack;
    private bool _isCurrentFavorite;
    private ThumbnailLruCache? _thumbCache;

    public event Action? PlayPauseClicked;
    public event Action? NextClicked;
    public event Action? PrevClicked;
    public event Action? ShuffleClicked;
    public event Action? RepeatClicked;
    public event Action<long>? SeekCommitted;
    public event Action<double>? VolumeChangedRequested;
    public event Action? MuteClicked;
    public event Action? FavoriteClicked;
    public event Action? QueueToggleClicked;
    public event Action? ExpandToggleClicked;

    public BottomPlayerBar()
    {
        InitializeComponent();
        var font = IconFontHelper.GetIconFontFamily();
        IconPlaceholder.FontFamily = font;
        IconShuffle.FontFamily = font;
        IconPrev.FontFamily = font;
        IconNext.FontFamily = font;
        IconRepeat.FontFamily = font;
        IconVolume.FontFamily = font;
        IconQueue.FontFamily = font;
        IconExpand.FontFamily = font;
        SeekPreviewPopup.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
        {
            double x = Math.Clamp(offset.X - popupSize.Width / 2.0, 0.0, Math.Max(0.0, targetSize.Width - popupSize.Width));
            double y = -popupSize.Height - 6.0;
            return new[] { new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal) };
        };
        ApplyLocalization();
    }

    public void SetThumbnailCache(ThumbnailLruCache cache) => _thumbCache = cache;

    public void ApplyLocalization()
    {
        if (string.IsNullOrEmpty(_lastCoverTrackUri))
        {
            TxtTitle.Text = Lang.T(StringKeys.PlayerIdleTitle);
            TxtArtist.Text = Lang.T(StringKeys.PlayerIdleSubtitle);
        }
        BtnPlayPause.ToolTip = Lang.T(StringKeys.TrayPlayPause);
        BtnPrev.ToolTip = Lang.T(StringKeys.TrayPrevious);
        BtnNext.ToolTip = Lang.T(StringKeys.TrayNext);
        BtnShuffle.ToolTip = Lang.T(StringKeys.TrayShuffle);
        BtnMute.ToolTip = Lang.T(StringKeys.TrayVolume);
        BtnQueue.ToolTip = Lang.T(StringKeys.TopQueueToggle);
        BtnExpand.ToolTip = Lang.T(StringKeys.PlayerExpandTooltip);
        UpdateFavoriteTooltip();
    }

    public void UpdateFavoriteState(bool isFavorite, bool hasTrack, string? trackUri)
    {
        _hasCurrentTrack = hasTrack;
        _isCurrentFavorite = isFavorite && hasTrack;
        BtnFavorite.IsEnabled = hasTrack;
        BtnFavorite.TrackKey = trackUri ?? "";
        BtnFavorite.IsFavorite = _isCurrentFavorite;
        UpdateFavoriteTooltip();
    }

    private void UpdateFavoriteTooltip()
    {
        BtnFavorite.ToolTip = !_hasCurrentTrack
            ? null
            : (_isCurrentFavorite ? Lang.T(StringKeys.FavoriteRemoveTooltip) : Lang.T(StringKeys.FavoriteAddTooltip));
    }

    public void UpdateExpandedState(bool expanded)
    {
        IconExpand.Text = expanded ? "\uE70D" : "\uE70E";
        IconExpand.Foreground = expanded ? ActiveControlBrush : InactiveControlBrush;
        BtnExpand.ToolTip = expanded ? Lang.T(StringKeys.PlayerCollapseTooltip) : Lang.T(StringKeys.PlayerExpandTooltip);
    }

    public void UpdateQueueVisibleState(bool visible)
    {
        IconQueue.Foreground = visible ? ActiveControlBrush : InactiveControlBrush;
        DotQueue.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateState(PlaybackStateSnapshot pb)
    {
        var track = pb.CurrentEntry?.Track;
        if (track == null)
        {
            _isDraggingSeek = false;
            _seekHoldUntilTick = 0;
            _seekMinHoldUntilTick = 0;
            _lastCoverTrackUri = null;
            ImgCover.Source = null;
            TxtTitle.Text = Lang.T(StringKeys.PlayerIdleTitle);
            TxtArtist.Text = Lang.T(StringKeys.PlayerIdleSubtitle);
            BadgeSource.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtTitle.Text = track.DisplayTitle;
            TxtArtist.Text = track.DisplayArtist;
            BadgeSource.Visibility = string.IsNullOrWhiteSpace(pb.Telemetry.Codec) && string.IsNullOrWhiteSpace(track.Codec)
                ? Visibility.Collapsed
                : Visibility.Visible;
            TxtSourceBadge.Text = (!string.IsNullOrWhiteSpace(pb.Telemetry.Codec) ? pb.Telemetry.Codec : track.Codec).ToUpperInvariant();

            if (!string.Equals(_lastCoverTrackUri, track.TrackUri, StringComparison.OrdinalIgnoreCase))
            {
                _seekHoldUntilTick = 0;
                _seekMinHoldUntilTick = 0;
                _lastCoverTrackUri = track.TrackUri;
                _ = LoadCoverThumbAsync(track);
            }
        }

        bool isPlaying = pb.Status == PlaybackStatus.Playing;
        IconPlayPause.IsPlaying = isPlaying;

        IconShuffle.Foreground = pb.IsShuffled ? ActiveControlBrush : InactiveControlBrush;
        DotShuffle.Visibility = pb.IsShuffled ? Visibility.Visible : Visibility.Collapsed;

        IconRepeat.Foreground = pb.RepeatMode == RepeatMode.Off ? InactiveControlBrush : ActiveControlBrush;
        DotRepeat.Visibility = pb.RepeatMode == RepeatMode.Off ? Visibility.Collapsed : Visibility.Visible;
        IconRepeat.Text = pb.RepeatMode == RepeatMode.RepeatOne ? "\uE8ED" : "\uE8EE";
        BtnRepeat.ToolTip = pb.RepeatMode switch
        {
            RepeatMode.RepeatAll => Lang.T(StringKeys.PlayerRepeatAll),
            RepeatMode.RepeatOne => Lang.T(StringKeys.PlayerRepeatOne),
            _ => Lang.T(StringKeys.PlayerRepeatOff)
        };

        IconVolume.Text = pb.IsMuted || pb.Volume <= 0.1 ? "\uE74F" : "\uE767";
        IconVolume.Foreground = pb.IsMuted ? InactiveControlBrush : Brushes.WhiteSmoke;
        _suppressVolumeEvent = true;
        SliderVolume.Value = pb.Volume;
        _suppressVolumeEvent = false;

        UpdatePosition(pb.PositionMs, pb.DurationMs);
    }

    public void BeginOptimisticSeek(long targetMs)
    {
        long clamped = _durationMs > 0 ? Math.Clamp(targetMs, 0, _durationMs) : Math.Max(0, targetMs);
        long now = Environment.TickCount64;
        _pendingSeekTargetMs = clamped;
        _seekMinHoldUntilTick = now + 220;
        _seekHoldUntilTick = now + 800;
        RenderSeekVisual(clamped);
    }

    public void UpdatePosition(long posMs, long durMs)
    {
        _durationMs = Math.Max(0, durMs);
        TxtTotal.Text = FormatMs(_durationMs);

        if (_isDraggingSeek) return;

        long now = Environment.TickCount64;
        if (now < _seekHoldUntilTick)
        {
            if (Math.Abs(posMs - _pendingSeekTargetMs) <= 2000)
            {
                if (now >= _seekMinHoldUntilTick)
                    _seekHoldUntilTick = 0;
                RenderSeekVisual(posMs);
                return;
            }
            return;
        }

        RenderSeekVisual(posMs);
    }

    private void RenderSeekVisual(long positionMs)
    {
        _displayedPositionMs = _durationMs > 0 ? Math.Clamp(positionMs, 0, _durationMs) : 0;
        TxtElapsed.Text = FormatMs(_displayedPositionMs);

        double width = SeekTrackHost.ActualWidth;
        if (width <= 0 || _durationMs <= 0)
        {
            SeekFillBar.Width = 0;
            SeekThumbTranslate.X = 0;
            return;
        }

        double ratio = Math.Clamp((double)_displayedPositionMs / _durationMs, 0.0, 1.0);
        double usable = Math.Max(0.0, width - ThumbDiameter);
        double thumbLeft = ratio * usable;
        SeekThumbTranslate.X = thumbLeft;
        SeekFillBar.Width = ratio <= 0.0
            ? 0.0
            : (ratio >= 1.0 ? width : Math.Clamp(thumbLeft + ThumbRadius, 0.0, width));
    }

    private async Task LoadCoverThumbAsync(TrackRef track)
    {
        ImgCover.Source = null;
        if (_thumbCache == null) return;
        string targetUri = track.TrackUri;
        var bmp = await _thumbCache.GetOrLoadAsync(targetUri);
        if (string.Equals(_lastCoverTrackUri, targetUri, StringComparison.OrdinalIgnoreCase))
        {
            ImgCover.Source = bmp;
        }
    }

    public static string FormatMs(long ms)
    {
        if (ms <= 0) return "0:00";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    private void NowPlayingInfo_Click(object sender, MouseButtonEventArgs e) => ExpandToggleClicked?.Invoke();
    private void BtnPlayPause_Click(object sender, RoutedEventArgs e) => PlayPauseClicked?.Invoke();

    private void AnimatePlayPauseScale(double targetScale, int durationMs, IEasingFunction easing)
    {
        var anim = new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = easing
        };
        PlayPauseScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        PlayPauseScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void BtnPlayPause_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        => AnimatePlayPauseScale(0.92, 70, PressEase);

    private void BtnPlayPause_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        => AnimatePlayPauseScale(1.0, 210, ReleaseSpringEase);

    private void BtnPlayPause_MouseLeave(object sender, MouseEventArgs e)
    {
        if (PlayPauseScale.ScaleX < 0.99)
            AnimatePlayPauseScale(1.0, 180, ReleaseSpringEase);
    }

    private void BtnPlayPause_LostMouseCapture(object sender, MouseEventArgs e)
        => AnimatePlayPauseScale(1.0, 180, ReleaseSpringEase);
    private void BtnNext_Click(object sender, RoutedEventArgs e) => NextClicked?.Invoke();
    private void BtnPrev_Click(object sender, RoutedEventArgs e) => PrevClicked?.Invoke();
    private void BtnShuffle_Click(object sender, RoutedEventArgs e) => ShuffleClicked?.Invoke();
    private void BtnRepeat_Click(object sender, RoutedEventArgs e) => RepeatClicked?.Invoke();
    private void BtnMute_Click(object sender, RoutedEventArgs e) => MuteClicked?.Invoke();
    private void BtnFavorite_Clicked(object sender, RoutedEventArgs e) => FavoriteClicked?.Invoke();
    private void BtnQueue_Click(object sender, RoutedEventArgs e) => QueueToggleClicked?.Invoke();
    private void BtnExpand_Click(object sender, RoutedEventArgs e) => ExpandToggleClicked?.Invoke();

    private long ComputeMsFromX(double x)
    {
        double usable = Math.Max(1.0, SeekTrackHost.ActualWidth - ThumbDiameter);
        double ratio = Math.Clamp((x - ThumbRadius) / usable, 0.0, 1.0);
        return (long)Math.Round(_durationMs * ratio);
    }

    private long ComputeMsFromPointer(MouseEventArgs e)
        => ComputeMsFromX(e.GetPosition(SeekTrackHost).X);

    private void UpdateSeekPreviewPopup(double pointerX, long previewMs)
    {
        if (_durationMs <= 0 || SeekTrackHost.ActualWidth <= 0)
        {
            SeekPreviewPopup.IsOpen = false;
            return;
        }

        TxtSeekPreview.Text = FormatMs(previewMs);
        SeekPreviewPopup.HorizontalOffset = Math.Clamp(pointerX, 0.0, SeekTrackHost.ActualWidth);
        SeekPreviewPopup.IsOpen = true;
    }

    private void SetThumbHoverScale(bool active)
    {
        double scale = active ? 1.18 : 1.0;
        SeekThumbScale.ScaleX = scale;
        SeekThumbScale.ScaleY = scale;
        SeekThumb.Stroke = active ? Brushes.White : ThumbDefaultStroke;
        double trackHeight = active ? 5.0 : 4.0;
        SeekTrackBg.Height = trackHeight;
        SeekFillBar.Height = trackHeight;
    }

    private void CommitSeek(long targetMs)
    {
        if (_durationMs <= 0) return;
        BeginOptimisticSeek(targetMs);
        SeekCommitted?.Invoke(_pendingSeekTargetMs);
    }

    private void SeekTrackHost_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_durationMs <= 0) return;

        _isDraggingSeek = true;
        double pointerX = e.GetPosition(SeekTrackHost).X;
        long targetMs = ComputeMsFromX(pointerX);
        RenderSeekVisual(targetMs);
        UpdateSeekPreviewPopup(pointerX, targetMs);
        SetThumbHoverScale(true);
        SeekTrackHost.CaptureMouse();
        e.Handled = true;
    }

    private void SeekTrackHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (_durationMs <= 0 || SeekTrackHost.ActualWidth <= 0)
        {
            SeekPreviewPopup.IsOpen = false;
            return;
        }

        double pointerX = e.GetPosition(SeekTrackHost).X;
        long pointerMs = ComputeMsFromX(pointerX);

        if (_isDraggingSeek)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _isDraggingSeek = false;
                if (SeekTrackHost.IsMouseCaptured) SeekTrackHost.ReleaseMouseCapture();
                CommitSeek(pointerMs);
                if (!SeekTrackHost.IsMouseOver)
                {
                    SeekPreviewPopup.IsOpen = false;
                    SetThumbHoverScale(false);
                }
                return;
            }

            RenderSeekVisual(pointerMs);
        }

        UpdateSeekPreviewPopup(pointerX, pointerMs);
    }

    private void SeekTrackHost_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSeek) return;

        long targetMs = _durationMs > 0 ? ComputeMsFromPointer(e) : 0;
        _isDraggingSeek = false;
        if (SeekTrackHost.IsMouseCaptured) SeekTrackHost.ReleaseMouseCapture();
        CommitSeek(targetMs);
        if (!SeekTrackHost.IsMouseOver)
        {
            SeekPreviewPopup.IsOpen = false;
            SetThumbHoverScale(false);
        }
        e.Handled = true;
    }

    private void SeekTrackHost_LostCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingSeek) return;

        _isDraggingSeek = false;
        CommitSeek(_displayedPositionMs);
        if (!SeekTrackHost.IsMouseOver)
        {
            SeekPreviewPopup.IsOpen = false;
            SetThumbHoverScale(false);
        }
    }

    private void SeekTrackHost_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_durationMs > 0)
            SetThumbHoverScale(true);
    }

    private void SeekTrackHost_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isDraggingSeek) return;
        SeekPreviewPopup.IsOpen = false;
        SetThumbHoverScale(false);
    }

    private void SeekTrackHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderSeekVisual(_displayedPositionMs);
    }

    private void SliderVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressVolumeEvent) return;
        VolumeChangedRequested?.Invoke(e.NewValue);
    }

    private void SliderVolume_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double next = Math.Clamp(SliderVolume.Value + (e.Delta > 0 ? 5 : -5), 0, 100);
        SliderVolume.Value = next;
        e.Handled = true;
    }
}
