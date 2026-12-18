using System.Runtime.InteropServices;

namespace ModestyBlur;

static class Native
{
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] public static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")]
    public static extern bool StretchBlt(IntPtr dst, int dx, int dy, int dw, int dh,
                                         IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public int bmiColors;
    }

    public const int SM_CXSCREEN = 0, SM_CYSCREEN = 1;
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    public const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
    public const int HALFTONE = 4;
    public const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
}

/// Grabs the primary screen, already shrunk to the detector's size (GDI does the scaling).
/// The overlay is excluded from capture, so the black boxes never hide what's under them from the detector.
sealed unsafe class ScreenGrabber : IGrabber
{
    public int Width { get; }
    public int Height { get; }
    public int ScreenW { get; }
    public int ScreenH { get; }
    public string Kind => "GDI";
    public float LastBrightness { get; private set; }
    readonly IntPtr memDC, dib, old;
    readonly byte* bits;

    public ScreenGrabber(int width, int height)
    {
        Width = width; Height = height;
        ScreenW = Native.GetSystemMetrics(Native.SM_CXSCREEN);
        ScreenH = Native.GetSystemMetrics(Native.SM_CYSCREEN);
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        memDC = Native.CreateCompatibleDC(screen);
        var bmi = new Native.BITMAPINFO
        {
            biSize = 40, biWidth = width, biHeight = -height, // negative = top-down rows
            biPlanes = 1, biBitCount = 32,
        };
        dib = Native.CreateDIBSection(screen, ref bmi, 0, out IntPtr p, IntPtr.Zero, 0);
        bits = (byte*)p;
        old = Native.SelectObject(memDC, dib);
        Native.SetStretchBltMode(memDC, Native.HALFTONE);
        Native.SetBrushOrgEx(memDC, 0, 0, IntPtr.Zero);
        Native.ReleaseDC(IntPtr.Zero, screen);
    }

    /// Captures and writes the picture as planar RGB 0..1 into dst (3 * W * H floats).
    public bool Grab(float[] dst)
    {
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        bool ok = Native.StretchBlt(memDC, 0, 0, Width, Height, screen, 0, 0, ScreenW, ScreenH, Native.SRCCOPY);
        Native.ReleaseDC(IntPtr.Zero, screen);
        if (!ok) return false;

        int n = Width * Height;
        const float k = 1f / 255f;
        long sum = 0;
        fixed (float* d = dst)
        {
            byte* s = bits;
            for (int i = 0; i < n; i++, s += 4)
            {
                sum += s[0] + s[1] + s[2];
                d[i] = s[2] * k;         // R
                d[n + i] = s[1] * k;     // G
                d[2 * n + i] = s[0] * k; // B
            }
        }
        LastBrightness = sum / (3f * 255f * n);
        return true;
    }

    public byte[] Preview()
    {
        var b = new byte[Width * Height * 4];
        System.Runtime.InteropServices.Marshal.Copy((IntPtr)bits, b, 0, b.Length);
        return b;
    }

    public void Dispose()
    {
        Native.SelectObject(memDC, old);
        Native.DeleteObject(dib);
        Native.DeleteDC(memDC);
    }
}
