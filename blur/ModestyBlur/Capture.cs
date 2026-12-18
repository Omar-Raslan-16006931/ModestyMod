using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ModestyBlur;

interface IGrabber : IDisposable
{
    int Width { get; }
    int Height { get; }
    int ScreenW { get; }
    int ScreenH { get; }
    string Kind { get; }
    /// Fills dst with planar RGB 0..1. Returns false if no picture could be read.
    bool Grab(float[] dst);
    /// Average brightness of the last grab, 0..1 (≈0 means the capture came back black).
    float LastBrightness { get; }
    /// Copy of the last picture the AI looked at (BGRA, Width x Height).
    byte[] Preview();
}

/// DXGI Desktop Duplication: sees DX11/DX12 games in borderless/windowed mode (GDI often reads black there).
/// Windows marked "exclude from capture" (our overlay) are left out automatically.
sealed unsafe class DuplicationGrabber : IGrabber
{
    public int Width { get; }
    public int Height { get; }
    public int ScreenW { get; }
    public int ScreenH { get; }
    public string Kind => "Desktop Duplication";
    public float LastBrightness { get; private set; }

    readonly ID3D11Device device;
    readonly ID3D11DeviceContext ctx;
    readonly IDXGIOutputDuplication dup;
    readonly ID3D11Texture2D staging;
    readonly byte[] last;   // last frame, downscaled BGRA (reused when the screen didn't change)
    bool haveFrame;

    public DuplicationGrabber(int width, int height)
    {
        Width = width; Height = height;
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

        // find the adapter that drives the primary monitor (on laptops it's often the iGPU)
        IDXGIAdapter1 adapter = null; IDXGIOutput output = null;
        for (uint a = 0; factory.EnumAdapters1(a, out var ad).Success; a++)
        {
            for (uint o = 0; ad.EnumOutputs(o, out var op).Success; o++)
            {
                var r = op.Description.DesktopCoordinates;
                if (r.Left == 0 && r.Top == 0) { adapter = ad; output = op; break; }
                op.Dispose();
            }
            if (output != null) break;
            ad.Dispose();
        }
        if (output == null) throw new InvalidOperationException("No primary monitor found");

        var rect = output.Description.DesktopCoordinates;
        ScreenW = rect.Right - rect.Left;
        ScreenH = rect.Bottom - rect.Top;

        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_0 }, out device, out ctx).CheckError();

        using (var output1 = output.QueryInterface<IDXGIOutput1>())
            dup = output1.DuplicateOutput(device);
        output.Dispose();
        adapter.Dispose();

        staging = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)ScreenW, Height = (uint)ScreenH, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read, BindFlags = BindFlags.None,
        });
        last = new byte[width * height * 4];
    }

    public bool Grab(float[] dst)
    {
        var res = dup.AcquireNextFrame(40, out var info, out IDXGIResource frame);
        if (res.Success)
        {
            try
            {
                if (info.LastPresentTime != 0 || !haveFrame)
                {
                    using var tex = frame.QueryInterface<ID3D11Texture2D>();
                    ctx.CopyResource(staging, tex);
                    var map = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try { Downscale((byte*)map.DataPointer, (int)map.RowPitch); haveFrame = true; }
                    finally { ctx.Unmap(staging, 0); }
                }
            }
            finally { frame.Dispose(); dup.ReleaseFrame(); }
        }
        else if (res.Code != Vortice.DXGI.ResultCode.WaitTimeout.Code)
        {
            throw new InvalidOperationException("Screen capture lost (" + res + ")"); // engine recreates us
        }

        if (!haveFrame) return false;
        ToPlanar(dst);
        return true;
    }

    // 2x2-sampled shrink of the full screen into `last`
    void Downscale(byte* src, int pitch)
    {
        long sum = 0;
        fixed (byte* d0 = last)
        {
            byte* d = d0;
            for (int y = 0; y < Height; y++)
            {
                int sy0 = (int)((y + 0.25) * ScreenH / Height), sy1 = Math.Min(ScreenH - 1, (int)((y + 0.75) * ScreenH / Height));
                byte* r0 = src + sy0 * pitch, r1 = src + sy1 * pitch;
                for (int x = 0; x < Width; x++, d += 4)
                {
                    int sx0 = (int)((x + 0.25) * ScreenW / Width) * 4, sx1 = Math.Min(ScreenW - 1, (int)((x + 0.75) * ScreenW / Width)) * 4;
                    for (int c = 0; c < 3; c++)
                        d[c] = (byte)((r0[sx0 + c] + r0[sx1 + c] + r1[sx0 + c] + r1[sx1 + c]) >> 2);
                    sum += d[0] + d[1] + d[2];
                }
            }
        }
        LastBrightness = sum / (3f * 255f * Width * Height);
    }

    public byte[] Preview() => (byte[])last.Clone();

    void ToPlanar(float[] dst)
    {
        int n = Width * Height;
        const float k = 1f / 255f;
        fixed (byte* s0 = last)
        fixed (float* d = dst)
        {
            byte* s = s0;
            for (int i = 0; i < n; i++, s += 4)
            {
                d[i] = s[2] * k;
                d[n + i] = s[1] * k;
                d[2 * n + i] = s[0] * k;
            }
        }
    }

    public void Dispose()
    {
        staging?.Dispose();
        dup?.Dispose();
        ctx?.Dispose();
        device?.Dispose();
    }
}
