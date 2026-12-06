using KerkenezMusic.Core.Models;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace KerkenezMusic.Core.Library;

public static class DominantColorExtractor
{
    private const int HueBins = 12;

    public static async Task<DominantPalette> ExtractFromImageBytesAsync(byte[]? imageBytes, CancellationToken ct = default)
    {
        if (imageBytes == null || imageBytes.Length == 0)
            return DominantPalette.DefaultFallback;

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(imageBytes);
                await writer.StoreAsync().AsTask(ct);
                await writer.FlushAsync().AsTask(ct);
                writer.DetachStream();
            }

            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
            var transform = new BitmapTransform
            {
                ScaledWidth = 32,
                ScaledHeight = 32,
                InterpolationMode = BitmapInterpolationMode.Linear
            };

            var pixelProvider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask(ct);

            byte[] bgra = pixelProvider.DetachPixelData();
            return ExtractFromBgra32Pixels(bgra, 32, 32);
        }
        catch
        {
            return DominantPalette.DefaultFallback;
        }
    }

    public static DominantPalette ExtractFromBgra32Pixels(ReadOnlySpan<byte> bgra, int width, int height)
    {
        int expectedLen = width * height * 4;
        if (bgra.Length < expectedLen || width <= 0 || height <= 0)
            return DominantPalette.DefaultFallback;

        Span<double> binWeight = stackalloc double[HueBins];
        Span<double> binR = stackalloc double[HueBins];
        Span<double> binG = stackalloc double[HueBins];
        Span<double> binB = stackalloc double[HueBins];

        for (int i = 0; i < expectedLen; i += 4)
        {
            byte b = bgra[i];
            byte g = bgra[i + 1];
            byte r = bgra[i + 2];

            RgbToHsl(r, g, b, out double h, out double s, out double l);

            // Skip near-pure black, near-pure white, and low-saturation grays
            if (l < 0.12 || l > 0.86 || s < 0.20)
                continue;

            int bin = Math.Clamp((int)(h / 30.0) % HueBins, 0, HueBins - 1);
            double midLightWeight = 1.0 - Math.Abs(l - 0.48);
            double weight = (0.35 + s * 0.65) * Math.Max(0.2, midLightWeight);

            binWeight[bin] += weight;
            binR[bin] += r * weight;
            binG[bin] += g * weight;
            binB[bin] += b * weight;
        }

        var ranked = new List<(int Bin, double Weight, byte R, byte G, byte B)>(HueBins);
        for (int b = 0; b < HueBins; b++)
        {
            if (binWeight[b] <= 0.01) continue;
            byte r = (byte)Math.Clamp((int)Math.Round(binR[b] / binWeight[b]), 0, 255);
            byte g = (byte)Math.Clamp((int)Math.Round(binG[b] / binWeight[b]), 0, 255);
            byte bl = (byte)Math.Clamp((int)Math.Round(binB[b] / binWeight[b]), 0, 255);
            ranked.Add((b, binWeight[b], r, g, bl));
        }

        if (ranked.Count == 0)
            return DominantPalette.DefaultFallback;

        ranked.Sort((a, b) => b.Weight.CompareTo(a.Weight));

        var primary = ranked[0];
        var secondary = ranked.FirstOrDefault(x => HueDistance(x.Bin, primary.Bin) >= 2);
        if (secondary.Weight <= 0) secondary = ranked.Count > 1 ? ranked[1] : primary;

        var tertiary = ranked.FirstOrDefault(x =>
            HueDistance(x.Bin, primary.Bin) >= 2 && HueDistance(x.Bin, secondary.Bin) >= 2);
        if (tertiary.Weight <= 0) tertiary = ranked.Count > 2 ? ranked[2] : secondary;

        return new DominantPalette
        {
            PrimaryHex = ToAmbientHex(primary.R, primary.G, primary.B),
            SecondaryHex = ToAmbientHex(secondary.R, secondary.G, secondary.B),
            TertiaryHex = ToAmbientHex(tertiary.R, tertiary.G, tertiary.B),
            IsFallback = false
        };
    }

    private static int HueDistance(int binA, int binB)
    {
        int diff = Math.Abs(binA - binB);
        return Math.Min(diff, HueBins - diff);
    }

    private static string ToAmbientHex(byte r, byte g, byte b)
    {
        // Keep ambient colors rich without blowing out into harsh neon white
        RgbToHsl(r, g, b, out double h, out double s, out double l);
        double targetL = Math.Clamp(l, 0.24, 0.46);
        double targetS = Math.Clamp(s, 0.35, 0.85);
        HslToRgb(h, targetS, targetL, out byte nr, out byte ng, out byte nb);
        return $"#{nr:X2}{ng:X2}{nb:X2}";
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;

        l = (max + min) * 0.5;
        if (d < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (Math.Abs(max - r) < 1e-6)
            h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
        else if (Math.Abs(max - g) < 1e-6)
            h = ((b - r) / d + 2.0) * 60.0;
        else
            h = ((r - g) / d + 4.0) * 60.0;
    }

    private static void HslToRgb(double h, double s, double l, out byte r, out byte g, out byte b)
    {
        if (s < 1e-6)
        {
            byte v = (byte)Math.Round(l * 255.0);
            r = g = b = v;
            return;
        }

        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        double hk = h / 360.0;

        r = (byte)Math.Clamp((int)Math.Round(HueComponent(p, q, hk + 1.0 / 3.0) * 255.0), 0, 255);
        g = (byte)Math.Clamp((int)Math.Round(HueComponent(p, q, hk) * 255.0), 0, 255);
        b = (byte)Math.Clamp((int)Math.Round(HueComponent(p, q, hk - 1.0 / 3.0) * 255.0), 0, 255);
    }

    private static double HueComponent(double p, double q, double t)
    {
        if (t < 0) t += 1.0;
        if (t > 1) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 0.5) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }
}
