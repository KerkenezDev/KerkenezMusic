using System.Windows.Media;

namespace KerkenezMusic.UI.Theme;

public static class IconFontHelper
{
    private static FontFamily? _cached;

    public static FontFamily GetIconFontFamily()
    {
        if (_cached != null) return _cached;

        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets", "Segoe UI Symbol" })
        {
            if (Fonts.SystemFontFamilies.Any(f => f.Source.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                return _cached = new FontFamily(name);
            }
        }

        return _cached = new FontFamily("Segoe UI Symbol");
    }
}
