using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KerkenezMusic.UI.Controls;

public sealed class PlayPauseMorphIcon : FrameworkElement
{
    private static readonly CubicEase MorphEase = CreateEase();

    private static CubicEase CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    public static readonly DependencyProperty IsPlayingProperty =
        DependencyProperty.Register(
            nameof(IsPlaying),
            typeof(bool),
            typeof(PlayPauseMorphIcon),
            new PropertyMetadata(false, OnIsPlayingChanged));

    public static readonly DependencyProperty MorphProgressProperty =
        DependencyProperty.Register(
            nameof(MorphProgress),
            typeof(double),
            typeof(PlayPauseMorphIcon),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnMorphProgressChanged));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.Register(
            nameof(Fill),
            typeof(Brush),
            typeof(PlayPauseMorphIcon),
            new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly PathFigure _leftFigure;
    private readonly PathFigure _rightFigure;
    private readonly LineSegment[] _leftSegs;
    private readonly LineSegment[] _rightSegs;
    private readonly PathGeometry _geometry;
    private bool _hasRenderedOnce;

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public double MorphProgress
    {
        get => (double)GetValue(MorphProgressProperty);
        set => SetValue(MorphProgressProperty, value);
    }

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public PlayPauseMorphIcon()
    {
        Width = 16;
        Height = 16;
        IsHitTestVisible = false;

        _leftSegs = new[] { new LineSegment(), new LineSegment(), new LineSegment() };
        _rightSegs = new[] { new LineSegment(), new LineSegment(), new LineSegment() };

        _leftFigure = new PathFigure { IsClosed = true, IsFilled = true };
        foreach (var s in _leftSegs) _leftFigure.Segments.Add(s);

        _rightFigure = new PathFigure { IsClosed = true, IsFilled = true };
        foreach (var s in _rightSegs) _rightFigure.Segments.Add(s);

        _geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        _geometry.Figures.Add(_leftFigure);
        _geometry.Figures.Add(_rightFigure);

        UpdateGeometry(0.0, 16.0, 16.0);
    }

    private static void OnIsPlayingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PlayPauseMorphIcon icon) return;
        double target = (bool)e.NewValue ? 1.0 : 0.0;

        if (!icon._hasRenderedOnce && !icon.IsLoaded)
        {
            icon.BeginAnimation(MorphProgressProperty, null);
            icon.MorphProgress = target;
            return;
        }

        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = MorphEase
        };
        icon.BeginAnimation(MorphProgressProperty, anim);
    }

    private static void OnMorphProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PlayPauseMorphIcon icon)
        {
            double w = icon.ActualWidth > 0 ? icon.ActualWidth : icon.Width;
            double h = icon.ActualHeight > 0 ? icon.ActualHeight : icon.Height;
            icon.UpdateGeometry((double)e.NewValue, w, h);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateGeometry(MorphProgress, sizeInfo.NewSize.Width, sizeInfo.NewSize.Height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        _hasRenderedOnce = true;
        drawingContext.DrawGeometry(Fill, null, _geometry);
    }

    private void UpdateGeometry(double t, double width, double height)
    {
        double sx = (width > 0 ? width : 16.0) / 16.0;
        double sy = (height > 0 ? height : 16.0) / 16.0;
        double p = Math.Clamp(t, 0.0, 1.0);

        // Play (p=0) -> Pause (p=1), defined on a 16x16 coordinate grid
        // Left shape: Play left trapezoid -> Pause left bar
        _leftFigure.StartPoint = Lerp(3.4, 2.0, 3.0, 2.0, p, sx, sy);
        _leftSegs[0].Point = Lerp(9.4, 5.1, 6.5, 2.0, p, sx, sy);
        _leftSegs[1].Point = Lerp(9.4, 10.9, 6.5, 14.0, p, sx, sy);
        _leftSegs[2].Point = Lerp(3.4, 14.0, 3.0, 14.0, p, sx, sy);

        // Right shape: Play tip triangle (with slight overlap to avoid subpixel seam) -> Pause right bar
        _rightFigure.StartPoint = Lerp(9.2, 5.0, 9.5, 2.0, p, sx, sy);
        _rightSegs[0].Point = Lerp(14.6, 8.0, 13.0, 2.0, p, sx, sy);
        _rightSegs[1].Point = Lerp(14.6, 8.0, 13.0, 14.0, p, sx, sy);
        _rightSegs[2].Point = Lerp(9.2, 11.0, 9.5, 14.0, p, sx, sy);
    }

    private static Point Lerp(double x0, double y0, double x1, double y1, double t, double sx, double sy)
        => new((x0 + (x1 - x0) * t) * sx, (y0 + (y1 - y0) * t) * sy);
}
