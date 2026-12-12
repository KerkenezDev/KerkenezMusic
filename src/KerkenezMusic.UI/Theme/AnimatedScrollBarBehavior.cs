using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KerkenezMusic.UI.Theme;

public static class AnimatedScrollBarBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(AnimatedScrollBarBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(ScrollBarAnimState),
            typeof(AnimatedScrollBarBehavior));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollBar sb) return;

        if ((bool)e.NewValue)
        {
            var state = new ScrollBarAnimState(sb);
            sb.SetValue(StateProperty, state);
            state.Attach();
        }
        else if (sb.GetValue(StateProperty) is ScrollBarAnimState oldState)
        {
            oldState.Detach();
            sb.ClearValue(StateProperty);
        }
    }

    private sealed class ScrollBarAnimState
    {
        private static readonly CubicEase ThumbEase = CreateEase();

        private readonly ScrollBar _scrollBar;
        private Track? _track;
        private Thumb? _nativeThumb;
        private Border? _visualThumb;
        private TranslateTransform? _thumbTranslate;

        private bool _attached;
        private bool _hasInitialized;
        private double _lastMax = double.NaN;
        private double _lastViewport = double.NaN;
        private double _lastRenderedY = double.NaN;
        private double _lastRenderedLen = double.NaN;
        private bool _isHorizontal;

        private static CubicEase CreateEase()
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }

        public ScrollBarAnimState(ScrollBar scrollBar)
        {
            _scrollBar = scrollBar;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            _scrollBar.Loaded += ScrollBar_Loaded;
            _scrollBar.Unloaded += ScrollBar_Unloaded;
            if (_scrollBar.IsLoaded)
                HookTemplateParts();
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            _scrollBar.Loaded -= ScrollBar_Loaded;
            _scrollBar.Unloaded -= ScrollBar_Unloaded;
            UnhookTemplateParts();
        }

        private void ScrollBar_Loaded(object sender, RoutedEventArgs e) => HookTemplateParts();
        private void ScrollBar_Unloaded(object sender, RoutedEventArgs e) => UnhookTemplateParts();

        private void HookTemplateParts()
        {
            _scrollBar.ApplyTemplate();
            var tmpl = _scrollBar.Template;
            if (tmpl == null) return;

            _track = tmpl.FindName("PART_Track", _scrollBar) as Track;
            _nativeThumb = _track?.Thumb;
            _visualThumb = tmpl.FindName("PART_AnimatedThumb", _scrollBar) as Border;
            _thumbTranslate = tmpl.FindName("PART_ThumbTranslate", _scrollBar) as TranslateTransform;

            if (_track == null || _nativeThumb == null || _visualThumb == null || _thumbTranslate == null)
                return;

            _isHorizontal = _scrollBar.Orientation == Orientation.Horizontal;
            _hasInitialized = false;
            _scrollBar.LayoutUpdated += ScrollBar_LayoutUpdated;
            _scrollBar.SizeChanged += ScrollBar_SizeChanged;
            SyncVisualThumb(allowAnimate: false);
        }

        private void UnhookTemplateParts()
        {
            _scrollBar.LayoutUpdated -= ScrollBar_LayoutUpdated;
            _scrollBar.SizeChanged -= ScrollBar_SizeChanged;
            _track = null;
            _nativeThumb = null;
            _visualThumb = null;
            _thumbTranslate = null;
            _hasInitialized = false;
        }

        private void ScrollBar_SizeChanged(object sender, SizeChangedEventArgs e)
            => SyncVisualThumb(allowAnimate: false);

        private void ScrollBar_LayoutUpdated(object? sender, EventArgs e)
            => SyncVisualThumb(allowAnimate: true);

        private void SyncVisualThumb(bool allowAnimate)
        {
            if (_track == null || _nativeThumb == null || _visualThumb == null || _thumbTranslate == null)
                return;

            if (!_scrollBar.IsVisible || _track.ActualWidth <= 0 || _track.ActualHeight <= 0)
                return;

            double targetLen = _isHorizontal ? _nativeThumb.ActualWidth : _nativeThumb.ActualHeight;
            if (targetLen <= 0.5 || double.IsNaN(targetLen))
            {
                _visualThumb.Visibility = Visibility.Collapsed;
                return;
            }
            _visualThumb.Visibility = Visibility.Visible;

            Point offsetInTrack;
            try
            {
                offsetInTrack = _nativeThumb.TranslatePoint(new Point(0, 0), _track);
            }
            catch
            {
                return;
            }

            double targetPos = _isHorizontal ? offsetInTrack.X : offsetInTrack.Y;
            double max = _scrollBar.Maximum;
            double viewport = _scrollBar.ViewportSize;

            bool metricsChanged = _hasInitialized &&
                                  (Math.Abs(max - _lastMax) > 0.5 || Math.Abs(viewport - _lastViewport) > 0.5);

            bool sameVisual = _hasInitialized &&
                              Math.Abs(targetPos - _lastRenderedY) < 0.25 &&
                              Math.Abs(targetLen - _lastRenderedLen) < 0.25;

            _lastMax = max;
            _lastViewport = viewport;

            if (sameVisual) return;

            _lastRenderedY = targetPos;
            _lastRenderedLen = targetLen;

            bool shouldAnimate = allowAnimate && _hasInitialized && metricsChanged && !_nativeThumb.IsDragging;
            _hasInitialized = true;

            var posProp = _isHorizontal ? TranslateTransform.XProperty : TranslateTransform.YProperty;
            var lenProp = _isHorizontal ? FrameworkElement.WidthProperty : FrameworkElement.HeightProperty;

            if (shouldAnimate)
            {
                var dur = TimeSpan.FromMilliseconds(165);
                _thumbTranslate.BeginAnimation(posProp, new DoubleAnimation(targetPos, dur) { EasingFunction = ThumbEase });
                _visualThumb.BeginAnimation(lenProp, new DoubleAnimation(targetLen, dur) { EasingFunction = ThumbEase });
            }
            else
            {
                _thumbTranslate.BeginAnimation(posProp, null);
                _visualThumb.BeginAnimation(lenProp, null);
                if (_isHorizontal)
                {
                    _thumbTranslate.X = targetPos;
                    _visualThumb.Width = targetLen;
                }
                else
                {
                    _thumbTranslate.Y = targetPos;
                    _visualThumb.Height = targetLen;
                }
            }
        }
    }
}
