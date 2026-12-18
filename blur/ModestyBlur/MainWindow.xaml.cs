using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace ModestyBlur;

public partial class MainWindow : Window
{
    readonly Settings s = Settings.Load();
    readonly Overlay overlay = new();
    Engine engine;
    List<Box> pending;
    int drawQueued;
    const int HotkeyId = 7, VK_F7 = 0x76, WM_HOTKEY = 0x0312;

    Brush B(string key) => (Brush)FindResource(key);

    public MainWindow()
    {
        InitializeComponent();
        BuildPanels();

        MasterToggle.IsChecked = s.Enabled;
        MasterToggle.Checked += (_, _) => SetEnabled(true);
        MasterToggle.Unchecked += (_, _) => SetEnabled(false);

        Loaded += (_, _) =>
        {
            overlay.Show();
            overlay.SetOpacity(s.Opacity);
            UpdateHero();
            engine = new Engine(s, OnBoxes, OnStatus);
            engine.PreviewReady += OnPreview;
            engine.Start();
        };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(h).AddHook(WndProc);
            if (!Native.RegisterHotKey(h, HotkeyId, 0x4000 /* no repeat */, VK_F7))
                DeviceText.Text = "F7 is taken by another app";
        };
        Closed += (_, _) =>
        {
            Native.UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
            engine?.Dispose();
            s.Save();
            overlay.Close();
        };
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_HOTKEY && w.ToInt32() == HotkeyId)
        {
            MasterToggle.IsChecked = !s.Enabled;
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ---------------- engine → UI ----------------
    void OnBoxes(List<Box> boxes)
    {
        pending = boxes;
        if (Interlocked.Exchange(ref drawQueued, 1) == 1) return; // a draw is already on its way
        Dispatcher.BeginInvoke(() =>
        {
            drawQueued = 0;
            if (s.Enabled) overlay.Show(pending, s.Padding);
            else overlay.ClearBoxes();
        });
    }

    void OnStatus(string text) => Dispatcher.BeginInvoke(() =>
    {
        StatusText.Text = text.StartsWith("Watching") ? "On" : text;
        StatusDot.Fill = text.StartsWith("Watching") ? B("Good") : text.StartsWith("Paused") ? B("Text3") : B("Warn");
        if (text.StartsWith("Watching")) DeviceText.Text = text.Substring("Watching · ".Length);
    });

    // ---------------- "what the AI sees" ----------------
    readonly System.Windows.Controls.Image previewImg = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, Stretch = Stretch.Uniform };
    System.Windows.Media.Imaging.WriteableBitmap previewBmp;

    void OnPreview(byte[] bgra, int w, int h) => Dispatcher.BeginInvoke(() =>
    {
        if (previewBmp == null || previewBmp.PixelWidth != w || previewBmp.PixelHeight != h)
        {
            previewBmp = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            previewImg.Source = previewBmp;
        }
        previewBmp.WritePixels(new Int32Rect(0, 0, w, h), bgra, w * 4, 0);
    });

    void SetPreview(bool on)
    {
        if (engine != null) engine.WantPreview = on;
        previewImg.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    void SetEnabled(bool on)
    {
        s.Enabled = on;
        if (!on) overlay.ClearBoxes();
        UpdateHero();
        s.Save();
    }

    void UpdateHero()
    {
        HeroTitle.Text = s.Enabled ? "Cover on" : "Cover off";
        if (!s.Enabled) { StatusText.Text = "Paused"; StatusDot.Fill = B("Text3"); }
    }

    // ---------------- panels ----------------
    void BuildPanels()
    {
        LookPanel.Children.Add(SliderRow("Box opacity", "100% is solid black", 0, 100, s.Opacity * 100, v => $"{v:0}%",
            v => { s.Opacity = v / 100; overlay.SetOpacity(s.Opacity); }, false));
        LookPanel.Children.Add(SliderRow("Box size", "Extra room around what's covered", 0, 60, s.Padding * 100, v => $"+{v:0}%",
            v => s.Padding = v / 100, true));

        CoverPanel.Children.Add(ToggleRow("Nudity", "Bare chests, private parts and butts", s.Nudity, v => s.Nudity = v, false));
        CoverPanel.Children.Add(ToggleRow("Underwear and bikinis", "Covers bras, briefs and swimwear too", s.Underwear, v => s.Underwear = v, false));
        CoverPanel.Children.Add(ToggleRow("Shirtless men", "Covers bare male chests", s.Shirtless, v => s.Shirtless = v, false));
        CoverPanel.Children.Add(ToggleRow("Bare belly", "Covers crop tops and bare stomachs", s.Belly, v => s.Belly = v, true));

        DetectPanel.Children.Add(QualityRow());
        DetectPanel.Children.Add(SliderRow("Sensitivity", "Higher catches more, but may cover things it shouldn't", 0, 100, s.Sensitivity * 100, v => $"{v:0}%",
            v => s.Sensitivity = v / 100, false));
        DetectPanel.Children.Add(SliderRow("Speed", "Checks per second. Lower saves GPU for the game", 10, 60, s.MaxFps, v => $"{v:0}/s",
            v => s.MaxFps = (int)v, false));
        DetectPanel.Children.Add(SliderRow("Keep boxes for", "Stops boxes blinking when a frame is missed", 100, 1500, s.HoldMs, v => $"{v:0} ms",
            v => s.HoldMs = (int)v, false));

        var check = new StackPanel();
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Texts("Show what the AI sees", "If this stays black, the game is in exclusive fullscreen"));
        var cb = new CheckBox { Style = (Style)FindResource("Toggle"), VerticalAlignment = VerticalAlignment.Center };
        cb.Checked += (_, _) => SetPreview(true);
        cb.Unchecked += (_, _) => SetPreview(false);
        Grid.SetColumn(cb, 1);
        g.Children.Add(cb);
        check.Children.Add(g);
        check.Children.Add(previewImg);
        DetectPanel.Children.Add(Shell(check, true));
    }

    Border Shell(UIElement content, bool last) => new()
    {
        Child = content,
        Padding = new Thickness(16, 12, 16, 12),
        BorderBrush = B("Line"),
        BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1),
    };

    StackPanel Texts(string title, string sub)
    {
        var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        p.Children.Add(new TextBlock { Text = title, Foreground = B("Text1") });
        p.Children.Add(new TextBlock { Text = sub, Foreground = B("Text2"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        return p;
    }

    UIElement ToggleRow(string title, string sub, bool value, Action<bool> set, bool last)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Texts(title, sub));
        var cb = new CheckBox { Style = (Style)FindResource("Toggle"), IsChecked = value, VerticalAlignment = VerticalAlignment.Center };
        cb.Checked += (_, _) => { set(true); s.Save(); };
        cb.Unchecked += (_, _) => { set(false); s.Save(); };
        Grid.SetColumn(cb, 1);
        g.Children.Add(cb);
        return Shell(g, last);
    }

    UIElement SliderRow(string title, string sub, double min, double max, double value, Func<double, string> fmt, Action<double> set, bool last)
    {
        var p = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Texts(title, sub));
        var val = new TextBlock { Text = fmt(value), Foreground = B("Text1"), VerticalAlignment = VerticalAlignment.Top };
        val.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        Grid.SetColumn(val, 1);
        head.Children.Add(val);
        p.Children.Add(head);

        var sl = new Slider { Minimum = min, Maximum = max, Value = value, Margin = new Thickness(0, 8, 0, 0), LargeChange = (max - min) / 10 };
        sl.ValueChanged += (_, e) => { set(e.NewValue); val.Text = fmt(e.NewValue); };
        sl.LostMouseCapture += (_, _) => s.Save();
        p.Children.Add(sl);
        return Shell(p, last);
    }

    UIElement QualityRow()
    {
        var p = new StackPanel();
        p.Children.Add(Texts("Quality", "Sharp spots small or far-away people but uses more GPU"));
        var seg = new Border { Background = (Brush)new BrushConverter().ConvertFrom("#26262A"), CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        string[] names = { "Fast", "Balanced", "Sharp" };
        for (int i = 0; i < names.Length; i++)
        {
            int q = i;
            var rb = new RadioButton { Content = names[i], GroupName = "q", Style = (Style)FindResource("Seg"), IsChecked = s.Quality == i };
            rb.Checked += (_, _) => { s.Quality = q; s.Save(); };
            row.Children.Add(rb);
        }
        seg.Child = row;
        p.Children.Add(seg);
        return Shell(p, false);
    }

    // ---------------- window chrome ----------------
    void TitleBar_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
