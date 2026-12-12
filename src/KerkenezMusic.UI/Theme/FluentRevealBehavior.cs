using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KerkenezMusic.UI.Theme;

public static class FluentRevealBehavior
{
    private const double SpotlightRadius = 118.0;
    private const double ProximityPadding = 10.0;
    private const double FadeDurationMs = 180.0;

    public static readonly DependencyProperty IsContainerProperty =
        DependencyProperty.RegisterAttached(
            "IsContainer",
            typeof(bool),
            typeof(FluentRevealBehavior),
            new PropertyMetadata(false, OnIsContainerChanged));

    public static readonly DependencyProperty IsRevealTargetProperty =
        DependencyProperty.RegisterAttached(
            "IsRevealTarget",
            typeof(bool),
            typeof(FluentRevealBehavior),
            new PropertyMetadata(false, OnIsRevealTargetChanged));

    public static readonly DependencyProperty IntensityProperty =
        DependencyProperty.RegisterAttached(
            "Intensity",
            typeof(double),
            typeof(FluentRevealBehavior),
            new PropertyMetadata(1.0));

    public static readonly DependencyProperty RadiusProperty =
        DependencyProperty.RegisterAttached(
            "Radius",
            typeof(double),
            typeof(FluentRevealBehavior),
            new PropertyMetadata(SpotlightRadius));

    private static readonly DependencyProperty ContainerControllerProperty =
        DependencyProperty.RegisterAttached(
            "ContainerController",
            typeof(RevealContainerController),
            typeof(FluentRevealBehavior));

    private static readonly DependencyProperty TargetStateProperty =
        DependencyProperty.RegisterAttached(
            "TargetState",
            typeof(RevealTargetState),
            typeof(FluentRevealBehavior));

    public static bool GetIsContainer(DependencyObject obj) => (bool)obj.GetValue(IsContainerProperty);
    public static void SetIsContainer(DependencyObject obj, bool value) => obj.SetValue(IsContainerProperty, value);

    public static bool GetIsRevealTarget(DependencyObject obj) => (bool)obj.GetValue(IsRevealTargetProperty);
    public static void SetIsRevealTarget(DependencyObject obj, bool value) => obj.SetValue(IsRevealTargetProperty, value);

    public static double GetIntensity(DependencyObject obj) => (double)obj.GetValue(IntensityProperty);
    public static void SetIntensity(DependencyObject obj, double value) => obj.SetValue(IntensityProperty, value);

    public static double GetRadius(DependencyObject obj) => (double)obj.GetValue(RadiusProperty);
    public static void SetRadius(DependencyObject obj, double value) => obj.SetValue(RadiusProperty, value);

    private static void OnIsContainerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement container) return;

        if ((bool)e.NewValue)
        {
            var ctrl = new RevealContainerController(container);
            container.SetValue(ContainerControllerProperty, ctrl);
            ctrl.Attach();
        }
        else if (container.GetValue(ContainerControllerProperty) is RevealContainerController oldCtrl)
        {
            oldCtrl.Detach();
            container.ClearValue(ContainerControllerProperty);
        }
    }

    private static void OnIsRevealTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border) return;

        if ((bool)e.NewValue)
        {
            var state = new RevealTargetState(border);
            border.SetValue(TargetStateProperty, state);
            state.Attach();
        }
        else if (border.GetValue(TargetStateProperty) is RevealTargetState oldState)
        {
            oldState.Detach();
            border.ClearValue(TargetStateProperty);
        }
    }

    private sealed class RevealTargetState
    {
        public Border Border { get; }
        public RadialGradientBrush BorderLight { get; }
        public RadialGradientBrush SurfaceLight { get; }
        public bool WasHovered { get; set; }

        private RevealContainerController? _owner;
        private bool _attached;

        public RevealTargetState(Border border)
        {
            Border = border;

            BorderLight = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                RadiusX = SpotlightRadius,
                RadiusY = SpotlightRadius,
                Opacity = 0.0,
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x7C, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), 0.48),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0)
                }
            };

            SurfaceLight = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                RadiusX = SpotlightRadius,
                RadiusY = SpotlightRadius,
                Opacity = 0.0,
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF), 0.52),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0)
                }
            };

            Border.BorderBrush = BorderLight;
            Border.Background = SurfaceLight;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            Border.Loaded += Border_Loaded;
            Border.Unloaded += Border_Unloaded;
            if (Border.IsLoaded)
                RegisterWithAncestor();
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            Border.Loaded -= Border_Loaded;
            Border.Unloaded -= Border_Unloaded;
            Unregister();
        }

        private void Border_Loaded(object sender, RoutedEventArgs e) => RegisterWithAncestor();
        private void Border_Unloaded(object sender, RoutedEventArgs e) => Unregister();

        private void RegisterWithAncestor()
        {
            var ctrl = FindAncestorController(Border);
            if (ReferenceEquals(_owner, ctrl)) return;

            Unregister();
            _owner = ctrl;
            _owner?.RegisterTarget(this);
        }

        private void Unregister()
        {
            ClearLighting();
            _owner?.UnregisterTarget(this);
            _owner = null;
        }

        public void SetRadius(double radius)
        {
            BorderLight.RadiusX = radius;
            BorderLight.RadiusY = radius;
            SurfaceLight.RadiusX = radius;
            SurfaceLight.RadiusY = radius;
        }

        public void SetLighting(Point localCenter, double borderAlpha, double surfaceAlpha)
        {
            BorderLight.Center = localCenter;
            BorderLight.GradientOrigin = localCenter;
            BorderLight.Opacity = borderAlpha;

            SurfaceLight.Center = localCenter;
            SurfaceLight.GradientOrigin = localCenter;
            SurfaceLight.Opacity = surfaceAlpha;
        }

        public void ClearLighting()
        {
            WasHovered = false;
            if (BorderLight.Opacity != 0.0) BorderLight.Opacity = 0.0;
            if (SurfaceLight.Opacity != 0.0) SurfaceLight.Opacity = 0.0;
        }

        private static RevealContainerController? FindAncestorController(DependencyObject start)
        {
            DependencyObject? cur = VisualTreeHelper.GetParent(start);
            while (cur != null)
            {
                if (GetIsContainer(cur) && cur.GetValue(ContainerControllerProperty) is RevealContainerController ctrl)
                    return ctrl;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }
    }

    private sealed class RevealContainerController
    {
        private readonly FrameworkElement _container;
        private readonly HashSet<RevealTargetState> _targets = new();
        private readonly HashSet<RevealTargetState> _currentlyLit = new();
        private readonly List<RevealTargetState> _scratchToDim = new();
        private readonly ScrollChangedEventHandler _scrollHandler;

        private bool _attached;
        private bool _renderingSubscribed;
        private bool _pointerInside;
        private bool _dirty;
        private bool _isFading;
        private double _alpha;
        private long _fadeStartTick;
        private Point _pointerPos;

        public RevealContainerController(FrameworkElement container)
        {
            _container = container;
            _scrollHandler = Container_ScrollChanged;
        }

        public void Attach()
        {
            if (_attached) return;
            _attached = true;
            _container.PreviewMouseMove += Container_PreviewMouseMove;
            _container.MouseLeave += Container_MouseLeave;
            _container.Unloaded += Container_Unloaded;
            _container.AddHandler(ScrollViewer.ScrollChangedEvent, _scrollHandler, handledEventsToo: true);
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            _container.PreviewMouseMove -= Container_PreviewMouseMove;
            _container.MouseLeave -= Container_MouseLeave;
            _container.Unloaded -= Container_Unloaded;
            _container.RemoveHandler(ScrollViewer.ScrollChangedEvent, _scrollHandler);
            StopRendering();
            DimAllLit();
            _targets.Clear();
        }

        public void RegisterTarget(RevealTargetState target)
        {
            target.SetRadius(Math.Max(20.0, GetRadius(_container)));
            _targets.Add(target);
        }

        public void UnregisterTarget(RevealTargetState target)
        {
            _targets.Remove(target);
            _currentlyLit.Remove(target);
        }

        private void Container_Unloaded(object sender, RoutedEventArgs e)
        {
            _pointerInside = false;
            _isFading = false;
            StopRendering();
            DimAllLit();
        }

        private void Container_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            _pointerPos = e.GetPosition(_container);
            _pointerInside = true;
            _isFading = false;
            _alpha = 1.0;
            _dirty = true;
            EnsureRendering();
        }

        private void Container_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!_pointerInside) return;
            if (Math.Abs(e.VerticalChange) < 0.1 && Math.Abs(e.HorizontalChange) < 0.1) return;

            _pointerPos = Mouse.GetPosition(_container);
            _dirty = true;
            EnsureRendering();
        }

        private void Container_MouseLeave(object sender, MouseEventArgs e)
        {
            _pointerInside = false;
            if (_currentlyLit.Count == 0)
            {
                _isFading = false;
                StopRendering();
                return;
            }

            _isFading = true;
            _fadeStartTick = Environment.TickCount64;
            EnsureRendering();
        }

        private void EnsureRendering()
        {
            if (_renderingSubscribed) return;
            _renderingSubscribed = true;
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopRendering()
        {
            if (!_renderingSubscribed) return;
            _renderingSubscribed = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (_isFading)
            {
                double elapsed = Environment.TickCount64 - _fadeStartTick;
                double t = Math.Clamp(elapsed / FadeDurationMs, 0.0, 1.0);
                _alpha = 1.0 - t;

                if (t >= 1.0)
                {
                    _isFading = false;
                    DimAllLit();
                    StopRendering();
                    return;
                }

                _dirty = true;
            }

            if (!_dirty)
            {
                if (!_pointerInside && !_isFading)
                    StopRendering();
                return;
            }

            _dirty = false;
            UpdateSpotlightFrame();
        }

        private void UpdateSpotlightFrame()
        {
            double radius = Math.Max(20.0, GetRadius(_container));
            double intensity = Math.Clamp(GetIntensity(_container), 0.0, 1.0);
            double effectiveAlpha = _alpha * intensity;
            double reach = radius + ProximityPadding;
            _scratchToDim.Clear();

            foreach (var target in _currentlyLit)
            {
                if (!target.Border.IsVisible || !target.Border.IsLoaded)
                    _scratchToDim.Add(target);
            }
            for (int i = 0; i < _scratchToDim.Count; i++)
            {
                var item = _scratchToDim[i];
                item.ClearLighting();
                _currentlyLit.Remove(item);
            }

            if (effectiveAlpha <= 0.005)
            {
                DimAllLit();
                return;
            }

            foreach (var target in _targets)
            {
                var border = target.Border;
                if (!border.IsVisible || !border.IsLoaded || border.ActualWidth <= 0 || border.ActualHeight <= 0)
                    continue;

                if (VisualTreeHelper.GetParent(border) == null || !_container.IsAncestorOf(border))
                    continue;

                Point topLeft;
                try
                {
                    topLeft = border.TranslatePoint(new Point(0, 0), _container);
                }
                catch
                {
                    continue;
                }

                double w = border.ActualWidth;
                double h = border.ActualHeight;

                bool inRange =
                    _pointerPos.X >= topLeft.X - reach &&
                    _pointerPos.X <= topLeft.X + w + reach &&
                    _pointerPos.Y >= topLeft.Y - reach &&
                    _pointerPos.Y <= topLeft.Y + h + reach;

                if (inRange)
                {
                    if (_pointerInside)
                    {
                        target.WasHovered =
                            _pointerPos.X >= topLeft.X &&
                            _pointerPos.X <= topLeft.X + w &&
                            _pointerPos.Y >= topLeft.Y &&
                            _pointerPos.Y <= topLeft.Y + h;
                    }

                    var localCenter = new Point(_pointerPos.X - topLeft.X, _pointerPos.Y - topLeft.Y);
                    double borderAlpha = target.WasHovered ? effectiveAlpha : effectiveAlpha * 0.42;
                    double surfaceAlpha = target.WasHovered ? effectiveAlpha : 0.0;
                    target.SetLighting(localCenter, borderAlpha, surfaceAlpha);
                    _currentlyLit.Add(target);
                }
                else if (_currentlyLit.Remove(target))
                {
                    target.ClearLighting();
                }
            }
        }

        private void DimAllLit()
        {
            foreach (var item in _currentlyLit)
                item.ClearLighting();
            _currentlyLit.Clear();
        }
    }
}
