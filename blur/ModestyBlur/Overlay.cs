using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ModestyBlur;

/// Full-screen, always-on-top, click-through window that only draws the black boxes.
/// It's hidden from screen capture, so the detector keeps seeing what's underneath.
sealed class Overlay : Window
{
    readonly Canvas canvas = new();
    readonly List<Rectangle> pool = new();
    IntPtr hwnd;
    double opacity = 1, scaleX = 1, scaleY = 1;
    int screenW, screenH;

    public Overlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Content = canvas;
        Left = 0; Top = 0; Width = 10; Height = 10;
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE,
                ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            Native.SetWindowDisplayAffinity(hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
            CoverScreen();
        };
    }

    void CoverScreen()
    {
        screenW = Native.GetSystemMetrics(Native.SM_CXSCREEN);
        screenH = Native.GetSystemMetrics(Native.SM_CYSCREEN);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, screenW, screenH, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        var dpi = VisualTreeHelper.GetDpi(this);
        scaleX = dpi.DpiScaleX; scaleY = dpi.DpiScaleY;
    }

    public void SetOpacity(double value)
    {
        opacity = value;
        foreach (var r in pool) r.Opacity = opacity;
    }

    /// boxes are in screen pixels; padding is a fraction of each box's size.
    public void Show(IReadOnlyList<Box> boxes, double padding)
    {
        if (hwnd != IntPtr.Zero)
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, screenW, screenH, Native.SWP_NOACTIVATE); // stay above the game

        while (pool.Count < boxes.Count)
        {
            var r = new Rectangle { Fill = Brushes.Black, RadiusX = 6, RadiusY = 6, Opacity = opacity, IsHitTestVisible = false };
            pool.Add(r);
            canvas.Children.Add(r);
        }
        for (int i = 0; i < pool.Count; i++)
        {
            var r = pool[i];
            if (i >= boxes.Count) { r.Visibility = Visibility.Collapsed; continue; }
            var b = boxes[i];
            double px = b.W * padding, py = b.H * padding;
            double x = Math.Max(0, b.X - px), y = Math.Max(0, b.Y - py);
            double w = Math.Min(screenW, b.Right + px) - x, h = Math.Min(screenH, b.Bottom + py) - y;
            Canvas.SetLeft(r, x / scaleX);
            Canvas.SetTop(r, y / scaleY);
            r.Width = Math.Max(1, w / scaleX);
            r.Height = Math.Max(1, h / scaleY);
            r.Visibility = Visibility.Visible;
        }
    }

    public void ClearBoxes()
    {
        foreach (var r in pool) r.Visibility = Visibility.Collapsed;
    }
}
