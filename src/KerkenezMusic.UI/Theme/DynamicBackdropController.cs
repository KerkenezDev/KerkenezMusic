using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using KerkenezMusic.Core.Models;

namespace KerkenezMusic.UI.Theme;

public sealed class DynamicBackdropController
{
    private readonly GradientStop _stop0;
    private readonly GradientStop _stop1;
    private readonly GradientStop _stop2;

    public RadialGradientBrush Brush { get; }

    public DynamicBackdropController()
    {
        _stop0 = new GradientStop(Color.FromRgb(0x2C, 0x33, 0x59), 0.0);
        _stop1 = new GradientStop(Color.FromRgb(0x1D, 0x22, 0x3B), 0.55);
        _stop2 = new GradientStop(Color.FromRgb(0x16, 0x18, 0x26), 1.0);

        Brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.36, 0.24),
            Center = new Point(0.45, 0.36),
            RadiusX = 1.08,
            RadiusY = 1.08,
            GradientStops = new GradientStopCollection { _stop0, _stop1, _stop2 }
        };
    }

    public void ApplyPalette(DominantPalette palette, AppSettings settings)
    {
        Color c0;
        Color c1;
        Color c2;

        if (!settings.EnableDynamicGradient)
        {
            c0 = ParseOrFallback(settings.FallbackAccentHex, Color.FromRgb(0x24, 0x28, 0x3C));
            c1 = BlendTowardBase(c0, 0.52);
            c2 = BlendTowardBase(c0, 0.28);
        }
        else
        {
            double intensity = Math.Clamp(settings.GradientIntensity, 0.0, 1.0);
            var raw0 = palette.IsFallback
                ? ParseOrFallback(settings.FallbackAccentHex, ParseOrFallback(palette.PrimaryHex, Color.FromRgb(0x2C, 0x33, 0x59)))
                : ParseOrFallback(palette.PrimaryHex, Color.FromRgb(0x2C, 0x33, 0x59));
            var raw1 = palette.IsFallback
                ? BlendTowardBase(raw0, 0.56)
                : ParseOrFallback(palette.SecondaryHex, Color.FromRgb(0x1E, 0x24, 0x3D));
            var raw2 = palette.IsFallback
                ? BlendTowardBase(raw0, 0.36)
                : ParseOrFallback(palette.TertiaryHex, raw1);

            c0 = BlendTowardBase(raw0, intensity);
            c1 = BlendTowardBase(raw1, intensity * 0.78);
            c2 = BlendTowardBase(raw2, intensity * 0.56);
        }

        if (settings.SmoothGradientTransition)
        {
            var dur = new Duration(TimeSpan.FromMilliseconds(420));
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            _stop0.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(c0, dur) { EasingFunction = ease });
            _stop1.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(c1, dur) { EasingFunction = ease });
            _stop2.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(c2, dur) { EasingFunction = ease });
        }
        else
        {
            _stop0.BeginAnimation(GradientStop.ColorProperty, null);
            _stop1.BeginAnimation(GradientStop.ColorProperty, null);
            _stop2.BeginAnimation(GradientStop.ColorProperty, null);
            _stop0.Color = c0;
            _stop1.Color = c1;
            _stop2.Color = c2;
        }
    }

    private static Color BlendTowardBase(Color c, double intensity)
    {
        const byte baseR = 0x12, baseG = 0x12, baseB = 0x12;
        byte r = (byte)Math.Clamp((int)Math.Round(baseR + (c.R - baseR) * intensity), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(baseG + (c.G - baseG) * intensity), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(baseB + (c.B - baseB) * intensity), 0, 255);
        return Color.FromRgb(r, g, b);
    }

    private static Color ParseOrFallback(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
                return c;
        }
        catch { }
        return fallback;
    }
}
