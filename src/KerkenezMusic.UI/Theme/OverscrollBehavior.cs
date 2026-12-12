using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace KerkenezMusic.UI.Theme;

public static class OverscrollBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(OverscrollBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty IsSuppressedProperty =
        DependencyProperty.RegisterAttached(
            "IsSuppressed",
            typeof(bool),
            typeof(OverscrollBehavior),
            new PropertyMetadata(false, OnIsSuppressedChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(OverscrollState),
            typeof(OverscrollBehavior));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    public static bool GetIsSuppressed(DependencyObject obj) => (bool)obj.GetValue(IsSuppressedProperty);
    public static void SetIsSuppressed(DependencyObject obj, bool value) => obj.SetValue(IsSuppressedProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;

        if ((bool)e.NewValue)
        {
            var state = new OverscrollState(fe);
            fe.SetValue(StateProperty, state);
            state.Attach();
        }
        else if (fe.GetValue(StateProperty) is OverscrollState oldState)
        {
            oldState.Detach();
            fe.ClearValue(StateProperty);
        }
    }

    private static void OnIsSuppressedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement fe && fe.GetValue(StateProperty) is OverscrollState state)
        {
            if ((bool)e.NewValue)
                state.ResetImmediate();
        }
    }

    private sealed class OverscrollState
    {
        private const double MaxPullPx = 34.0;
        private const double DampingScale = 220.0;
        private static readonly BackEase SnapBackEase = CreateSnapEase();

        private readonly FrameworkElement _host;
        private readonly DispatcherTimer _snapTimer;
        private ScrollViewer? _scrollViewer;
        private FrameworkElement? _presenter;
        private TranslateTransform? _translate;
        private double _impulse;
        private bool _isAttached;
        private bool _eventsHooked;

        private static BackEase CreateSnapEase()
        {
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
            ease.Freeze();
            return ease;
        }

        public OverscrollState(FrameworkElement host)
        {
            _host = host;
            _snapTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(105)
            };
            _snapTimer.Tick += (_, _) =>
            {
                _snapTimer.Stop();
                SnapBack();
            };
        }

        public void Attach()
        {
            if (_isAttached) return;
            _isAttached = true;
            _host.Loaded += Host_Loaded;
            _host.Unloaded += Host_Unloaded;
            if (_host.IsLoaded)
                HookVisuals();
        }

        public void Detach()
        {
            if (!_isAttached) return;
            _isAttached = false;
            _host.Loaded -= Host_Loaded;
            _host.Unloaded -= Host_Unloaded;
            UnhookVisuals();
        }

        private void Host_Loaded(object sender, RoutedEventArgs e) => HookVisuals();
        private void Host_Unloaded(object sender, RoutedEventArgs e) => UnhookVisuals();

        private void HookVisuals()
        {
            if (_eventsHooked) return;

            _scrollViewer = _host as ScrollViewer ?? FindVisualChild<ScrollViewer>(_host);
            if (_scrollViewer == null) return;

            _presenter = _scrollViewer.Template?.FindName("PART_ScrollContentPresenter", _scrollViewer) as FrameworkElement
                         ?? FindVisualChild<ScrollContentPresenter>(_scrollViewer);
            if (_presenter == null) return;

            _translate = EnsureTranslateTransform(_presenter);

            _host.PreviewMouseWheel += Host_PreviewMouseWheel;
            _scrollViewer.ManipulationBoundaryFeedback += ScrollViewer_ManipulationBoundaryFeedback;
            _eventsHooked = true;
        }

        private void UnhookVisuals()
        {
            _snapTimer.Stop();
            if (_eventsHooked)
            {
                _host.PreviewMouseWheel -= Host_PreviewMouseWheel;
                if (_scrollViewer != null)
                    _scrollViewer.ManipulationBoundaryFeedback -= ScrollViewer_ManipulationBoundaryFeedback;
                _eventsHooked = false;
            }
            ResetImmediate();
            _scrollViewer = null;
            _presenter = null;
            _translate = null;
        }

        public void ResetImmediate()
        {
            _snapTimer.Stop();
            _impulse = 0;
            if (_translate != null)
            {
                _translate.BeginAnimation(TranslateTransform.YProperty, null);
                _translate.Y = 0;
            }
        }

        private void Host_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (GetIsSuppressed(_host) || _scrollViewer == null || _translate == null)
                return;

            // Ignore zoom gestures
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                return;

            double delta = e.Delta;
            if (Math.Abs(delta) < 0.01) return;

            double step = delta * 0.42;

            // If currently pulled, let opposing wheel unwind pull smoothly first
            if (_impulse > 0.5 && step < 0)
            {
                _impulse = Math.Max(0, _impulse + step);
                ApplyDampedTranslation();
                if (_impulse > 0.5)
                {
                    _snapTimer.Stop();
                    _snapTimer.Start();
                    e.Handled = true;
                }
                else
                {
                    _snapTimer.Stop();
                    _translate.Y = 0;
                }
                return;
            }

            if (_impulse < -0.5 && step > 0)
            {
                _impulse = Math.Min(0, _impulse + step);
                ApplyDampedTranslation();
                if (_impulse < -0.5)
                {
                    _snapTimer.Stop();
                    _snapTimer.Start();
                    e.Handled = true;
                }
                else
                {
                    _snapTimer.Stop();
                    _translate.Y = 0;
                }
                return;
            }

            bool atTop = _scrollViewer.VerticalOffset <= 0.5;
            bool atBottom = _scrollViewer.ScrollableHeight <= 0.5 ||
                            _scrollViewer.VerticalOffset >= _scrollViewer.ScrollableHeight - 0.5;

            if ((step > 0 && atTop) || (step < 0 && atBottom))
            {
                _impulse = Math.Clamp(_impulse + step, -700.0, 700.0);
                ApplyDampedTranslation();
                _snapTimer.Stop();
                _snapTimer.Start();
                e.Handled = true;
            }
        }

        private void ScrollViewer_ManipulationBoundaryFeedback(object? sender, ManipulationBoundaryFeedbackEventArgs e)
        {
            if (GetIsSuppressed(_host) || _translate == null) return;

            double ty = e.BoundaryFeedback.Translation.Y;
            if (Math.Abs(ty) > 0.01)
            {
                _impulse = Math.Clamp(_impulse + ty * 1.4, -700.0, 700.0);
                ApplyDampedTranslation();
                _snapTimer.Stop();
                _snapTimer.Start();
                e.Handled = true;
            }
        }

        private void ApplyDampedTranslation()
        {
            if (_translate == null) return;
            _translate.BeginAnimation(TranslateTransform.YProperty, null);

            double absImp = Math.Abs(_impulse);
            double damped = absImp < 0.25
                ? 0.0
                : Math.Sign(_impulse) * MaxPullPx * (1.0 - Math.Exp(-absImp / DampingScale));
            _translate.Y = damped;
        }

        private void SnapBack()
        {
            _impulse = 0;
            if (_translate == null) return;
            if (Math.Abs(_translate.Y) < 0.2)
            {
                _translate.Y = 0;
                return;
            }

            var anim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(250))
            {
                EasingFunction = SnapBackEase
            };
            _translate.BeginAnimation(TranslateTransform.YProperty, anim);
        }

        private static TranslateTransform EnsureTranslateTransform(FrameworkElement target)
        {
            if (target.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
                return existing;

            if (target.RenderTransform is TransformGroup group && !group.IsFrozen)
            {
                foreach (var child in group.Children)
                {
                    if (child is TranslateTransform t && !t.IsFrozen)
                        return t;
                }
                var added = new TranslateTransform();
                group.Children.Add(added);
                return added;
            }

            var tt = new TranslateTransform();
            if (target.RenderTransform != null && target.RenderTransform != Transform.Identity)
            {
                var tg = new TransformGroup();
                tg.Children.Add(target.RenderTransform);
                tg.Children.Add(tt);
                target.RenderTransform = tg;
            }
            else
            {
                target.RenderTransform = tt;
            }
            return tt;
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
    }
}
