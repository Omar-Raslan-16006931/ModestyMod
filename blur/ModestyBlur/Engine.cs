using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ModestyBlur;

sealed class Settings
{
    public bool Enabled { get; set; } = true;
    public double Opacity { get; set; } = 1.0;        // 0..1, 1 = solid black
    public double Padding { get; set; } = 0.20;       // extra size around each box
    public bool Nudity { get; set; } = true;
    public bool Underwear { get; set; } = true;
    public bool Shirtless { get; set; } = false;
    public bool Belly { get; set; } = false;
    public int Quality { get; set; } = 1;             // 0 fast, 1 balanced, 2 sharp
    public double Sensitivity { get; set; } = 0.65;   // 0..1, higher = more boxes
    public int MaxFps { get; set; } = 30;
    public int HoldMs { get; set; } = 450;

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModestyBlur", "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
        catch { return new Settings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // detector input sizes (multiples of 32, 16:9)
    public static readonly (int w, int h)[] Sizes = { (448, 256), (640, 352), (960, 544) };
    public float Threshold => (float)(0.60 - Sensitivity * 0.45); // 0 → 0.60, 1 → 0.15
}

/// Runs capture → detect → track on a background thread and hands boxes to the UI.
sealed class Engine : IDisposable
{
    readonly Settings s;
    readonly Action<List<Box>> onBoxes;
    readonly Action<string> onStatus;
    Thread thread;
    volatile bool running;
    public string Device { get; private set; } = "…";

    public Engine(Settings settings, Action<List<Box>> onBoxes, Action<string> onStatus)
    {
        s = settings; this.onBoxes = onBoxes; this.onStatus = onStatus;
    }

    public void Start()
    {
        running = true;
        thread = new Thread(Loop) { IsBackground = true, Name = "ModestyBlur", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    bool[] Wanted()
    {
        var w = new bool[Detector.Labels.Length];
        void On(int[] ids) { foreach (var i in ids) w[i] = true; }
        if (s.Nudity) On(Detector.Nudity);
        if (s.Underwear) On(Detector.Underwear);
        if (s.Shirtless) On(Detector.Shirtless);
        if (s.Belly) On(Detector.Belly);
        return w;
    }

    void Loop()
    {
        Detector det;
        try { det = new Detector(); Device = det.Device; }
        catch (Exception ex) { onStatus("Detector failed: " + ex.Message); return; }

        var tracker = new Tracker();
        var clock = Stopwatch.StartNew();
        ScreenGrabber grab = null; int quality = -1;
        float[] input = null;
        int frames = 0; long fpsAt = 0; bool wasOn = false;

        while (running)
        {
            long start = clock.ElapsedMilliseconds;
            try
            {
                if (!s.Enabled)
                {
                    if (wasOn) { tracker.Clear(); onBoxes(new List<Box>()); onStatus("Paused"); wasOn = false; }
                    Thread.Sleep(100);
                    continue;
                }
                wasOn = true;

                if (quality != s.Quality || grab == null)
                {
                    grab?.Dispose();
                    quality = Math.Clamp(s.Quality, 0, Settings.Sizes.Length - 1);
                    var (w, h) = Settings.Sizes[quality];
                    grab = new ScreenGrabber(w, h);
                    input = new float[3 * w * h];
                }

                if (grab.Grab(input))
                {
                    var found = det.Detect(input, grab.Width, grab.Height,
                        (float)grab.ScreenW / grab.Width, (float)grab.ScreenH / grab.Height, Wanted(), s.Threshold);
                    onBoxes(tracker.Update(found, clock.ElapsedMilliseconds, s.HoldMs));
                }

                frames++;
                if (clock.ElapsedMilliseconds - fpsAt >= 1000)
                {
                    onStatus($"Watching · {frames} fps · {Device}");
                    frames = 0; fpsAt = clock.ElapsedMilliseconds;
                }
            }
            catch (Exception ex)
            {
                onStatus("Error: " + ex.Message);
                grab?.Dispose(); grab = null;
                Thread.Sleep(500);
            }

            int budget = 1000 / Math.Clamp(s.MaxFps, 5, 60);
            int spent = (int)(clock.ElapsedMilliseconds - start);
            if (spent < budget) Thread.Sleep(budget - spent);
        }
        grab?.Dispose();
        det.Dispose();
    }

    public void Dispose()
    {
        running = false;
        thread?.Join(1000);
    }
}
