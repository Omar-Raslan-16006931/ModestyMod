using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ModestyBlur;

/// A box in screen pixels.
record struct Box(float X, float Y, float W, float H, int Class, float Score)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public float Area => W * H;

    public float IoU(Box o)
    {
        float ix = Math.Max(0, Math.Min(Right, o.Right) - Math.Max(X, o.X));
        float iy = Math.Max(0, Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y));
        float inter = ix * iy;
        return inter <= 0 ? 0 : inter / (Area + o.Area - inter);
    }
}

/// NudeNet v3 (YOLOv8) detector. Output is [1, 4 + 18, anchors]: cx, cy, w, h, then one score per class.
sealed class Detector : IDisposable
{
    public static readonly string[] Labels =
    {
        "FEMALE_GENITALIA_COVERED", "FACE_FEMALE", "BUTTOCKS_EXPOSED", "FEMALE_BREAST_EXPOSED",
        "FEMALE_GENITALIA_EXPOSED", "MALE_BREAST_EXPOSED", "ANUS_EXPOSED", "FEET_EXPOSED",
        "BELLY_COVERED", "FEET_COVERED", "ARMPITS_COVERED", "ARMPITS_EXPOSED", "FACE_MALE",
        "BELLY_EXPOSED", "MALE_GENITALIA_EXPOSED", "ANUS_COVERED", "FEMALE_BREAST_COVERED", "BUTTOCKS_COVERED",
    };

    public static readonly int[] Nudity = { 2, 3, 4, 6, 14 };      // exposed breasts, genitals, buttocks, anus
    public static readonly int[] Underwear = { 0, 15, 16, 17 };    // covered breasts/genitals/buttocks = bikini & underwear
    public static readonly int[] Shirtless = { 5 };                // male chest
    public static readonly int[] Belly = { 13 };                   // bare stomach

    readonly InferenceSession session;
    public readonly string Device;

    public Detector()
    {
        byte[] model;
        using (var s = typeof(Detector).Assembly.GetManifestResourceStream("detector.onnx")!)
        using (var ms = new MemoryStream()) { s.CopyTo(ms); model = ms.ToArray(); }

        try
        {
            var gpu = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
            gpu.AppendExecutionProvider_DML(0);
            session = new InferenceSession(model, gpu);
            Device = "GPU";
        }
        catch
        {
            var cpu = new SessionOptions { IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2) };
            session = new InferenceSession(model, cpu);
            Device = "CPU";
        }
    }

    /// input: planar RGB 0..1 of size 3*w*h. Returns boxes in screen pixels.
    public List<Box> Detect(float[] input, int w, int h, float scaleX, float scaleY, bool[] wanted, float threshold)
    {
        var tensor = new DenseTensor<float>(input, new[] { 1, 3, h, w });
        using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor("images", tensor) });
        var output = (DenseTensor<float>)results.First().AsTensor<float>();
        var o = output.Buffer.Span;
        int anchors = output.Dimensions[2];
        int classes = output.Dimensions[1] - 4;

        var found = new List<Box>();
        for (int i = 0; i < anchors; i++)
        {
            int best = -1; float bestScore = threshold;
            for (int c = 0; c < classes; c++)
            {
                if (!wanted[c]) continue;
                float s = o[(4 + c) * anchors + i];
                if (s > bestScore) { bestScore = s; best = c; }
            }
            if (best < 0) continue;

            float cx = o[i], cy = o[anchors + i], bw = o[2 * anchors + i], bh = o[3 * anchors + i];
            found.Add(new Box((cx - bw / 2) * scaleX, (cy - bh / 2) * scaleY, bw * scaleX, bh * scaleY, best, bestScore));
        }
        return Nms(found, 0.45f);
    }

    static List<Box> Nms(List<Box> boxes, float iou)
    {
        boxes.Sort((a, b) => b.Score.CompareTo(a.Score));
        var keep = new List<Box>();
        foreach (var b in boxes)
            if (!keep.Any(k => k.Class == b.Class && k.IoU(b) > iou)) keep.Add(b);
        return keep;
    }

    public void Dispose() => session.Dispose();
}

/// Keeps boxes on screen for a moment after the detector last saw them, so they don't flicker
/// or drop for a single missed frame. Boxes also follow the newest position smoothly.
sealed class Tracker
{
    sealed class Track { public Box Box; public long LastSeen; }
    readonly List<Track> tracks = new();

    public List<Box> Update(List<Box> found, long now, int holdMs)
    {
        foreach (var b in found)
        {
            Track best = null; float bestIou = 0.15f;
            foreach (var t in tracks)
            {
                float iou = t.Box.IoU(b);
                if (iou > bestIou) { bestIou = iou; best = t; }
            }
            if (best == null) tracks.Add(new Track { Box = b, LastSeen = now });
            else
            {
                // grow toward the new box fast, shrink slowly (never uncover too quickly)
                var a = best.Box;
                float x = Math.Min(b.X, Lerp(a.X, b.X, 0.5f)), y = Math.Min(b.Y, Lerp(a.Y, b.Y, 0.5f));
                float r = Math.Max(b.Right, Lerp(a.Right, b.Right, 0.5f)), bt = Math.Max(b.Bottom, Lerp(a.Bottom, b.Bottom, 0.5f));
                best.Box = new Box(x, y, r - x, bt - y, b.Class, b.Score);
                best.LastSeen = now;
            }
        }
        tracks.RemoveAll(t => now - t.LastSeen > holdMs);
        return tracks.Select(t => t.Box).ToList();
    }

    public void Clear() => tracks.Clear();

    static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
