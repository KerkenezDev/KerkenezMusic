using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KerkenezMusic.UI.Controls;

public partial class FavoriteHeartButton : UserControl
{
    private static readonly CubicEase EaseOut = CreateCubicEase(EasingMode.EaseOut);
    private static readonly CubicEase EaseIn = CreateCubicEase(EasingMode.EaseIn);
    private static readonly BackEase HeartPopEase = CreateBackEase();

    private static CubicEase CreateCubicEase(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    private static BackEase CreateBackEase()
    {
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.65 };
        ease.Freeze();
        return ease;
    }

    public static readonly DependencyProperty IsFavoriteProperty =
        DependencyProperty.Register(
            nameof(IsFavorite),
            typeof(bool),
            typeof(FavoriteHeartButton),
            new PropertyMetadata(false, OnIsFavoriteChanged));

    public static readonly DependencyProperty TrackKeyProperty =
        DependencyProperty.Register(
            nameof(TrackKey),
            typeof(string),
            typeof(FavoriteHeartButton),
            new PropertyMetadata("", OnTrackKeyChanged));

    public static readonly DependencyProperty IconSizeProperty =
        DependencyProperty.Register(
            nameof(IconSize),
            typeof(double),
            typeof(FavoriteHeartButton),
            new PropertyMetadata(15.0, OnIconSizeChanged));

    private string _renderedTrackKey = "";
    private bool _hasInitializedState;

    public bool IsFavorite
    {
        get => (bool)GetValue(IsFavoriteProperty);
        set => SetValue(IsFavoriteProperty, value);
    }

    public string TrackKey
    {
        get => (string)GetValue(TrackKeyProperty);
        set => SetValue(TrackKeyProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public event RoutedEventHandler? Clicked;

    public FavoriteHeartButton()
    {
        InitializeComponent();
        ApplyVisualImmediate(IsFavorite);
    }

    private static void OnIconSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FavoriteHeartButton btn && e.NewValue is double size && size > 0)
        {
            btn.IconViewport.Width = size;
            btn.IconViewport.Height = size;
        }
    }

    private static void OnTrackKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FavoriteHeartButton btn) return;
        string nextKey = e.NewValue as string ?? "";
        if (!string.Equals(btn._renderedTrackKey, nextKey, StringComparison.OrdinalIgnoreCase))
        {
            btn._renderedTrackKey = nextKey;
            btn._hasInitializedState = true;
            btn.ApplyVisualImmediate(btn.IsFavorite);
        }
    }

    private static void OnIsFavoriteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FavoriteHeartButton btn) return;
        bool nextFav = (bool)e.NewValue;

        if (!btn._hasInitializedState || !btn.IsLoaded)
        {
            btn._hasInitializedState = true;
            btn._renderedTrackKey = btn.TrackKey ?? "";
            btn.ApplyVisualImmediate(nextFav);
            return;
        }

        // Only animate if the bound track identity is unchanged (avoid animation on virtualized row recycle)
        string currentKey = btn.TrackKey ?? "";
        if (!string.Equals(btn._renderedTrackKey, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            btn._renderedTrackKey = currentKey;
            btn.ApplyVisualImmediate(nextFav);
            return;
        }

        btn.AnimateTransition(nextFav);
    }

    private void ApplyVisualImmediate(bool isFavorite)
    {
        ClearAnimations();

        if (isFavorite)
        {
            PlusPath.Opacity = 0.0;
            PlusScale.ScaleX = 0.25;
            PlusScale.ScaleY = 0.25;
            PlusRotate.Angle = 45.0;

            HeartPath.Opacity = 1.0;
            HeartScale.ScaleX = 1.0;
            HeartScale.ScaleY = 1.0;
        }
        else
        {
            PlusPath.Opacity = 1.0;
            PlusScale.ScaleX = 1.0;
            PlusScale.ScaleY = 1.0;
            PlusRotate.Angle = 0.0;

            HeartPath.Opacity = 0.0;
            HeartScale.ScaleX = 0.35;
            HeartScale.ScaleY = 0.35;
        }

        BurstRing.Opacity = 0.0;
        BurstScale.ScaleX = 0.55;
        BurstScale.ScaleY = 0.55;
    }

    private void AnimateTransition(bool toFavorite)
    {
        ClearAnimations();

        if (toFavorite)
        {
            var outDur = TimeSpan.FromMilliseconds(95);
            PlusPath.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, outDur) { EasingFunction = EaseIn });
            PlusScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.25, outDur) { EasingFunction = EaseIn });
            PlusScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.25, outDur) { EasingFunction = EaseIn });
            PlusRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0.0, 45.0, outDur) { EasingFunction = EaseIn });

            var heartScaleDur = TimeSpan.FromMilliseconds(230);
            HeartPath.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(110)) { EasingFunction = EaseOut });
            HeartScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.35, 1.0, heartScaleDur) { EasingFunction = HeartPopEase });
            HeartScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.35, 1.0, heartScaleDur) { EasingFunction = HeartPopEase });

            var burstDur = TimeSpan.FromMilliseconds(260);
            BurstRing.BeginAnimation(OpacityProperty, new DoubleAnimation(0.68, 0.0, burstDur) { EasingFunction = EaseOut });
            BurstScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.55, 1.85, burstDur) { EasingFunction = EaseOut });
            BurstScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.55, 1.85, burstDur) { EasingFunction = EaseOut });
        }
        else
        {
            var heartOutDur = TimeSpan.FromMilliseconds(110);
            HeartPath.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, heartOutDur) { EasingFunction = EaseIn });
            HeartScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.35, heartOutDur) { EasingFunction = EaseIn });
            HeartScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.35, heartOutDur) { EasingFunction = EaseIn });

            var plusInDur = TimeSpan.FromMilliseconds(180);
            PlusPath.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, plusInDur) { EasingFunction = EaseOut });
            PlusScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.5, 1.0, plusInDur) { EasingFunction = EaseOut });
            PlusScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.5, 1.0, plusInDur) { EasingFunction = EaseOut });
            PlusRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-45.0, 0.0, plusInDur) { EasingFunction = EaseOut });
        }
    }

    private void ClearAnimations()
    {
        PlusPath.BeginAnimation(OpacityProperty, null);
        PlusScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PlusScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PlusRotate.BeginAnimation(RotateTransform.AngleProperty, null);

        HeartPath.BeginAnimation(OpacityProperty, null);
        HeartScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        HeartScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        BurstRing.BeginAnimation(OpacityProperty, null);
        BurstScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        BurstScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    private void BtnRoot_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Clicked?.Invoke(this, e);
    }
}
