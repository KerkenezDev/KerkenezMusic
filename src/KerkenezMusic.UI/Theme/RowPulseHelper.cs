using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KerkenezMusic.UI.Theme;

public static class RowPulseHelper
{
    private static readonly CubicEase PulseEase = CreateEase();

    private static CubicEase CreateEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    public static void TriggerPlaybackConfirmPulse(ListBoxItem? container, Point clickPosInContainer)
    {
        if (container == null) return;
        container.ApplyTemplate();

        var bd = container.Template?.FindName("Bd", container) as Border;
        var itemScale = container.Template?.FindName("ItemScale", container) as ScaleTransform;
        var pulseOverlay = container.Template?.FindName("PulseOverlay", container) as Border;

        if (itemScale != null)
        {
            var scaleAnim = new DoubleAnimation(0.985, 1.0, TimeSpan.FromMilliseconds(195))
            {
                EasingFunction = PulseEase
            };
            itemScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
            itemScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        }

        if (pulseOverlay != null)
        {
            double maxRadius = Math.Max(180.0, Math.Max(container.ActualWidth, 180.0) * 0.68);
            var waveBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = clickPosInContainer,
                GradientOrigin = clickPosInContainer,
                RadiusX = 24,
                RadiusY = 24,
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x52, 0x8E, 0x9C, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x24, 0x6C, 0x7C, 0xFF), 0.55),
                    new GradientStop(Color.FromArgb(0x00, 0x6C, 0x7C, 0xFF), 1.0)
                }
            };

            var borderPulse = new SolidColorBrush(Color.FromArgb(0xAA, 0x8E, 0x9C, 0xFF));
            pulseOverlay.Background = waveBrush;
            pulseOverlay.BorderBrush = borderPulse;

            var dur = TimeSpan.FromMilliseconds(210);
            var radAnim = new DoubleAnimation(24.0, maxRadius, dur) { EasingFunction = PulseEase };
            waveBrush.BeginAnimation(RadialGradientBrush.RadiusXProperty, radAnim);
            waveBrush.BeginAnimation(RadialGradientBrush.RadiusYProperty, radAnim);

            var opAnim = new DoubleAnimation(1.0, 0.0, dur) { EasingFunction = PulseEase };
            pulseOverlay.BeginAnimation(UIElement.OpacityProperty, opAnim);
        }
        else if (bd != null)
        {
            var flash = new DoubleAnimation(0.75, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = PulseEase };
            bd.BeginAnimation(UIElement.OpacityProperty, flash);
        }
    }
}
