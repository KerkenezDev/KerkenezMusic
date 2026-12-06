using System.Globalization;
using System.Runtime.InteropServices;

namespace KerkenezMusic.Daemon;

internal static class NativeTrayGdi
{
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_VISIBLE = 0x10000000;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_TOPMOST = 0x00000008;

    public const int SW_HIDE = 0;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_SHOW = 5;

    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    public const uint WM_PAINT = 0x000F;
    public const uint WM_ERASEBKGND = 0x0014;
    public const uint WM_ACTIVATE = 0x0006;
    public const uint WM_SETCURSOR = 0x0020;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_TIMER = 0x0113;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_MOUSEWHEEL = 0x020A;
    public const uint WM_MOUSELEAVE = 0x02A3;
    public const uint WM_CAPTURECHANGED = 0x0215;

    public const int WA_INACTIVE = 0;

    public const int VK_ESCAPE = 0x1B;
    public const int VK_SPACE = 0x20;
    public const int VK_LEFT = 0x25;
    public const int VK_UP = 0x26;
    public const int VK_RIGHT = 0x27;
    public const int VK_DOWN = 0x28;

    public const int IDC_ARROW = 32512;
    public const int IDC_HAND = 32649;

    public const uint TME_LEAVE = 0x00000002;
    public const int TRANSPARENT = 1;
    public const uint SRCCOPY = 0x00CC0020;

    public const uint DT_LEFT = 0x00000000;
    public const uint DT_CENTER = 0x00000001;
    public const uint DT_RIGHT = 0x00000002;
    public const uint DT_VCENTER = 0x00000004;
    public const uint DT_SINGLELINE = 0x00000020;
    public const uint DT_NOPREFIX = 0x00000800;
    public const uint DT_END_ELLIPSIS = 0x00008000;

    public const int FW_NORMAL = 400;
    public const int FW_MEDIUM = 500;
    public const int FW_SEMIBOLD = 600;
    public const int FW_BOLD = 700;
    public const byte CLEARTYPE_QUALITY = 5;

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWCP_ROUND = 2;

    public const int SmoothingModeAntiAlias = 4;
    public const int InterpolationModeHighQualityBicubic = 7;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[]? rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors0;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GpRect
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;

        public GpRect(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    public static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll")]
    public static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    public static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int DrawTextW(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFontW(
        int cHeight, int cWidth, int cEscapement, int cOrientation,
        int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut,
        uint iCharSet, uint iOutPrecision, uint iClipPrecision,
        uint iQuality, uint iPitchAndFamily, string pszFaceName);

    [DllImport("gdi32.dll")]
    public static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    public static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("gdi32.dll")]
    public static extern int SaveDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RestoreDC(IntPtr hdc, int nSavedDC);

    [DllImport("gdi32.dll")]
    public static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("gdiplus.dll")]
    public static extern int GdiplusStartup(out UIntPtr token, ref GdiplusStartupInput input, IntPtr output);

    [DllImport("gdiplus.dll")]
    public static extern void GdiplusShutdown(UIntPtr token);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateFromHDC(IntPtr hdc, out IntPtr graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteGraphics(IntPtr graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetSmoothingMode(IntPtr graphics, int smoothingMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetInterpolationMode(IntPtr graphics, int interpolationMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateSolidFill(uint color, out IntPtr brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreateLineBrushFromRectI(ref GpRect rect, uint color1, uint color2, int mode, int wrapMode, out IntPtr lineGradient);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeleteBrush(IntPtr brush);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreatePen1(uint color, float width, int unit, out IntPtr pen);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeletePen(IntPtr pen);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillRectangle(IntPtr graphics, IntPtr brush, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillEllipse(IntPtr graphics, IntPtr brush, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawEllipse(IntPtr graphics, IntPtr pen, float x, float y, float width, float height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawLine(IntPtr graphics, IntPtr pen, float x1, float y1, float x2, float y2);

    [DllImport("gdiplus.dll")]
    public static extern int GdipCreatePath(int brushMode, out IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipAddPathArc(IntPtr path, float x, float y, float width, float height, float startAngle, float sweepAngle);

    [DllImport("gdiplus.dll")]
    public static extern int GdipClosePathFigure(IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipFillPath(IntPtr graphics, IntPtr brush, IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawPath(IntPtr graphics, IntPtr pen, IntPtr path);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetClipPath(IntPtr graphics, IntPtr path, int combineMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipSetClipRectI(IntPtr graphics, int x, int y, int width, int height, int combineMode);

    [DllImport("gdiplus.dll")]
    public static extern int GdipResetClip(IntPtr graphics);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDeletePath(IntPtr path);

    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)]
    public static extern int GdipLoadImageFromFile(string filename, out IntPtr image);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDrawImageRectI(IntPtr graphics, IntPtr image, int x, int y, int width, int height);

    [DllImport("gdiplus.dll")]
    public static extern int GdipDisposeImage(IntPtr image);

    public static void ApplyDarkRoundedFrame(IntPtr hWnd)
    {
        try
        {
            int dark = 1;
            _ = DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int round = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            int borderColorRef = 0x0044322E; // subtle dark slate border (#2E3244 in COLORREF 0x00BBGGRR)
            _ = DwmSetWindowAttribute(hWnd, DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
        }
        catch { }
    }

    public static TrayRect GetMonitorWorkArea(int x, int y)
    {
        var pt = new POINT { X = x, Y = y };
        IntPtr hMon = MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (hMon != IntPtr.Zero && GetMonitorInfoW(hMon, ref mi))
        {
            return new TrayRect(
                mi.rcWork.Left,
                mi.rcWork.Top,
                mi.rcWork.Right - mi.rcWork.Left,
                mi.rcWork.Bottom - mi.rcWork.Top);
        }

        return new TrayRect(0, 0, 1920, 1040);
    }

    public static string ResolveIconFontName()
    {
        try
        {
            string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (!string.IsNullOrEmpty(fontsDir) && File.Exists(Path.Combine(fontsDir, "SegoeIcons.ttf")))
                return "Segoe Fluent Icons";
        }
        catch { }
        return "Segoe MDL2 Assets";
    }

    public static IntPtr CreateRoundedRectPath(float x, float y, float w, float h, float radius)
    {
        if (GdipCreatePath(0, out var path) != 0 || path == IntPtr.Zero)
            return IntPtr.Zero;

        float r = Math.Max(0.5f, Math.Min(radius, Math.Min(w, h) * 0.5f));
        float d = r * 2f;

        GdipAddPathArc(path, x, y, d, d, 180f, 90f);
        GdipAddPathArc(path, x + w - d, y, d, d, 270f, 90f);
        GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0f, 90f);
        GdipAddPathArc(path, x, y + h - d, d, d, 90f, 90f);
        GdipClosePathFigure(path);
        return path;
    }

    public static void FillRoundedRect(IntPtr graphics, uint argb, float x, float y, float w, float h, float radius)
    {
        if (graphics == IntPtr.Zero || w <= 0 || h <= 0) return;
        IntPtr brush = IntPtr.Zero;
        IntPtr path = IntPtr.Zero;
        try
        {
            if (GdipCreateSolidFill(argb, out brush) != 0 || brush == IntPtr.Zero) return;
            path = CreateRoundedRectPath(x, y, w, h, radius);
            if (path != IntPtr.Zero)
                GdipFillPath(graphics, brush, path);
        }
        finally
        {
            if (path != IntPtr.Zero) GdipDeletePath(path);
            if (brush != IntPtr.Zero) GdipDeleteBrush(brush);
        }
    }

    public static void DrawRoundedRect(IntPtr graphics, uint argb, float strokeWidth, float x, float y, float w, float h, float radius)
    {
        if (graphics == IntPtr.Zero || w <= 0 || h <= 0) return;
        IntPtr pen = IntPtr.Zero;
        IntPtr path = IntPtr.Zero;
        try
        {
            if (GdipCreatePen1(argb, strokeWidth, 2 /* UnitPixel */, out pen) != 0 || pen == IntPtr.Zero) return;
            path = CreateRoundedRectPath(x, y, w, h, radius);
            if (path != IntPtr.Zero)
                GdipDrawPath(graphics, pen, path);
        }
        finally
        {
            if (path != IntPtr.Zero) GdipDeletePath(path);
            if (pen != IntPtr.Zero) GdipDeletePen(pen);
        }
    }

    public static void FillCircle(IntPtr graphics, uint argb, float cx, float cy, float radius)
    {
        if (graphics == IntPtr.Zero || radius <= 0) return;
        if (GdipCreateSolidFill(argb, out var brush) != 0 || brush == IntPtr.Zero) return;
        try
        {
            GdipFillEllipse(graphics, brush, cx - radius, cy - radius, radius * 2f, radius * 2f);
        }
        finally
        {
            GdipDeleteBrush(brush);
        }
    }

    public static void DrawCircle(IntPtr graphics, uint argb, float strokeWidth, float cx, float cy, float radius)
    {
        if (graphics == IntPtr.Zero || radius <= 0) return;
        if (GdipCreatePen1(argb, strokeWidth, 2 /* UnitPixel */, out var pen) != 0 || pen == IntPtr.Zero) return;
        try
        {
            GdipDrawEllipse(graphics, pen, cx - radius, cy - radius, radius * 2f, radius * 2f);
        }
        finally
        {
            GdipDeletePen(pen);
        }
    }

    public static void DrawLine(IntPtr graphics, uint argb, float strokeWidth, float x1, float y1, float x2, float y2)
    {
        if (graphics == IntPtr.Zero) return;
        if (GdipCreatePen1(argb, strokeWidth, 2 /* UnitPixel */, out var pen) != 0 || pen == IntPtr.Zero) return;
        try
        {
            GdipDrawLine(graphics, pen, x1, y1, x2, y2);
        }
        finally
        {
            GdipDeletePen(pen);
        }
    }

    public static void DrawRoundedImage(IntPtr graphics, IntPtr image, int x, int y, int width, int height, float radius)
    {
        if (graphics == IntPtr.Zero || image == IntPtr.Zero || width <= 0 || height <= 0) return;
        IntPtr clipPath = CreateRoundedRectPath(x, y, width, height, radius);
        if (clipPath == IntPtr.Zero) return;
        try
        {
            GdipSetClipPath(graphics, clipPath, 0 /* CombineModeReplace */);
            GdipDrawImageRectI(graphics, image, x, y, width, height);
            GdipResetClip(graphics);
        }
        finally
        {
            GdipDeletePath(clipPath);
        }
    }

    public static void DrawTextClipped(IntPtr hdc, string text, IntPtr font, uint colorRef, TrayRect rect, uint alignFlags)
    {
        if (hdc == IntPtr.Zero || string.IsNullOrEmpty(text) || rect.Width <= 0 || rect.Height <= 0) return;
        IntPtr prevFont = font != IntPtr.Zero ? SelectObject(hdc, font) : IntPtr.Zero;
        try
        {
            SetBkMode(hdc, TRANSPARENT);
            SetTextColor(hdc, colorRef);
            var rc = new RECT { Left = rect.X, Top = rect.Y, Right = rect.Right, Bottom = rect.Bottom };
            DrawTextW(hdc, text, text.Length, ref rc, alignFlags | DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
        }
        finally
        {
            if (prevFont != IntPtr.Zero) SelectObject(hdc, prevFont);
        }
    }

    public static uint ParseHexArgb(string? hex, byte alpha)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            string s = hex.Trim().TrimStart('#');
            if (s.Length == 8) s = s[2..];
            if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                return ((uint)alpha << 24) | (rgb & 0x00FFFFFF);
            }
        }
        return ((uint)alpha << 24) | 0x002C3359;
    }

    public static string FormatMs(long ms)
    {
        if (ms <= 0) return "0:00";
        var ts = TimeSpan.FromMilliseconds(ms);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }
}
