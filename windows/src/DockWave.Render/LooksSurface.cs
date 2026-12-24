// Dock Wave · a see-through surface that shows one place's looks (the Dock, or the screen's bottom edge), drawn with
// Direct3D 11 and shown through DirectComposition with per-pixel alpha (LooksView in MetalRenderer.swift).
// The app makes the window (click-through, WS_EX_NOREDIRECTIONBITMAP, topmost); this only draws into it.
// Needs: Looks*.cs, Canvas.cs, GpuEngine.cs, ILookSurface (Core). Gives: LooksSurface, OffscreenLooks (RenderCheck).
using System.Diagnostics;
using System.Runtime.InteropServices;
using DockWave.Core;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace DockWave.Render;

/// What the on-screen and offscreen surfaces share: the looks, their canvas, the render targets, and drawing one
/// frame into a target.
sealed class FramePipeline : IDisposable
{
    public readonly Looks Looks = new();
    public readonly Canvas Canvas = new();
    Targets? main;
    readonly List<Targets> glass = new();
    GpuEngine? engine;            // the device the targets were made on
    double opacity = 1;

    /// Records and draws one frame (s null: nothing) for a view of pw × ph pixels at `scale` pixels per DIP, and
    /// averages it down into `dst`.
    public void Draw(GpuEngine e, FrameState? s, int pw, int ph, double scale, double now, ID3D11RenderTargetView dst)
    {
        if (e != engine) { DropTargets(); engine = e; }
        // on a 1x screen the looks are drawn at twice the size and averaged down: with 4x multisampling that is 16
        // samples a pixel, as smooth as the canvas drawing the looks were made with (4 alone left thin waves steppy)
        int ss = scale < 2 ? 2 : 1; double sc = scale * ss;
        double viewW = pw / scale, viewH = ph / scale;
        int W = (int)Math.Round(viewW * sc), H = (int)Math.Round(viewH * sc);
        Canvas.BeginFrame(W, H);
        if (s != null)
        {
            // the window's opacity follows the music's fade, except with the box under the looks: the box stays solid
            // and the looks fade themselves (Looks.DrawLooks)
            opacity = s.backdrop ? 1 : Math.Max(0, Math.Min(1, s.alpha));
            Looks.Frame(s, Canvas, sc, viewW, viewH, now);
        }
        e.Encode(Canvas, ref main, glass);
        e.DrawDown(main!.ResolveSrv, dst, pw, ph, opacity);
    }
    public void DropTargets()
    {
        main?.Dispose(); main = null;
        foreach (var g in glass) g.Dispose();
        glass.Clear();
        engine = null;
    }
    public void Dispose() => DropTargets();
}

/// The looks of one window, shown on screen through DirectComposition (LooksView on Windows).
public sealed class LooksSurface : ILookSurface
{
    readonly IntPtr hwnd;
    readonly FramePipeline pipe = new();
    GpuEngine? engine;
    IDCompositionDevice? dcomp;
    IDCompositionTarget? target;
    IDCompositionVisual? visual;
    IDXGISwapChain1? swap;
    ID3D11RenderTargetView? backRtv;
    int swapW, swapH;
    bool disposed;

    public LooksSurface(IntPtr hwnd) { this.hwnd = hwnd; }

    public int FramesDrawn { get; private set; }
    /// the clock the looks' own timings use (switches, crossfades); a test can replace it
    public Func<double> Clock { get; set; } = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    public string? Failure { get; private set; }
    /// The graphics chip drawing the looks, once it has started.
    public string? AdapterName => engine?.AdapterName;

    /// Draws one frame of state `s` (null: shows nothing).
    public void Render(FrameState? s)
    {
        if (disposed || !GetClientRect(hwnd, out var rc)) return;
        int pw = rc.right - rc.left, ph = rc.bottom - rc.top;
        if (pw < 1 || ph < 1) return;
        uint dpi = GetDpiForWindow(hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1;
        var e = GpuEngine.Shared;
        if (e == null) { Failure = GpuEngine.StartFailure; return; }
        try
        {
            if (e != engine) { DropScreen(); pipe.DropTargets(); engine = e; }
            EnsureScreen(e, pw, ph);
            pipe.Draw(e, s, pw, ph, scale, Clock(), backRtv!);
            var hr = swap!.Present(1, PresentFlags.None);
            if (hr.Failure) throw new InvalidOperationException("Present failed: 0x" + hr.Code.ToString("X8"));
            FramesDrawn++;
            Failure = null;
        }
        catch (Exception ex) { Lost(e, ex); }
    }

    /// Shows nothing until the next frame and forgets the looks' own state (used when a look is put away).
    public void Clear() { pipe.Looks.Reset(); Render(null); }

    void EnsureScreen(GpuEngine e, int pw, int ph)
    {
        if (swap == null)
        {
            // premultiplied alpha, so the looks blend over whatever is behind the window, pixel by pixel
            var desc = new SwapChainDescription1
            {
                Width = (uint)pw, Height = (uint)ph, Format = Format.B8G8R8A8_UNorm, Stereo = false, SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput, BufferCount = 2, Scaling = Scaling.Stretch, SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Premultiplied, Flags = SwapChainFlags.None,
            };
            swap = e.Factory.CreateSwapChainForComposition(e.Device, desc, null);
            dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(e.DxgiDevice);
            dcomp.CreateTargetForHwnd(hwnd, true, out target).CheckError();
            visual = dcomp.CreateVisual();
            visual.SetContent(swap).CheckError();
            target!.SetRoot(visual).CheckError();
            dcomp.Commit().CheckError();
            swapW = pw; swapH = ph;
        }
        else if (swapW != pw || swapH != ph)
        {
            // the window changed size: every reference to the old back buffer has to go before it is resized
            backRtv?.Dispose(); backRtv = null;
            e.Ctx.ClearState(); e.Ctx.Flush();
            swap.ResizeBuffers(2, (uint)pw, (uint)ph, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
            swapW = pw; swapH = ph;
        }
        if (backRtv == null)
        {
            using var bb = swap.GetBuffer<ID3D11Texture2D>(0);
            backRtv = e.Device.CreateRenderTargetView(bb, null);
        }
    }

    /// The GPU was lost (a driver update or reset) or drawing failed: say so, let everything go, and start again
    /// on the next frame (with a new device when the old one is gone).
    void Lost(GpuEngine e, Exception ex)
    {
        bool removed;
        try { removed = e.IsRemoved; } catch { removed = true; }
        Failure = (removed ? "GPU lost, starting again: " : "Drawing failed: ") + ex.Message;
        DropScreen(); pipe.DropTargets(); engine = null;
        if (removed) GpuEngine.Lose(e);
    }

    void DropScreen()
    {
        backRtv?.Dispose(); backRtv = null;
        visual?.Dispose(); visual = null;
        target?.Dispose(); target = null;
        if (dcomp != null) { dcomp.Commit(); dcomp.Dispose(); dcomp = null; }
        swap?.Dispose(); swap = null;
        swapW = swapH = 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { DropScreen(); pipe.Dispose(); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
}

/// Looks drawn offscreen through exactly the on-screen GPU path and read back (RenderCheck's port-check PNGs).
public sealed class OffscreenLooks : IDisposable
{
    readonly FramePipeline pipe = new();
    readonly int pw, ph; readonly double scale;
    GpuEngine? engine;
    ID3D11Texture2D? tex, staging;
    ID3D11RenderTargetView? rtv;

    /// A picture of pixelW × pixelH pixels at `scale` pixels per DIP (1 for a 100% screen).
    public OffscreenLooks(int pixelW, int pixelH, double scale = 1) { pw = pixelW; ph = pixelH; this.scale = scale; }
    public Func<double> Clock { get; set; } = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    public string? Failure { get; private set; }
    public string? AdapterName => engine?.AdapterName;
    public int FramesDrawn { get; private set; }

    public void Render(FrameState? s)
    {
        var e = GpuEngine.Shared;
        if (e == null) { Failure = GpuEngine.StartFailure; return; }
        if (e != engine) { Drop(); engine = e; }
        if (tex == null)
        {
            tex = e.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)pw, (uint)ph, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None));
            staging = e.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)pw, (uint)ph, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, 1, 0, ResourceOptionFlags.None));
            rtv = e.Device.CreateRenderTargetView(tex, null);
        }
        pipe.Draw(e, s, pw, ph, scale, Clock(), rtv!);
        FramesDrawn++;
    }
    public void Clear() { pipe.Looks.Reset(); Render(null); }

    /// The last frame's pixels: BGRA with premultiplied alpha, top row first, width × 4 bytes a row.
    public unsafe byte[] ReadPixels()
    {
        var e = engine ?? throw new InvalidOperationException("nothing drawn yet");
        e.Ctx.CopyResource(staging!, tex!);
        var ms = e.Ctx.Map(staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        var outp = new byte[pw * ph * 4];
        for (int y = 0; y < ph; y++)
            new ReadOnlySpan<byte>((byte*)ms.DataPointer + (long)y * ms.RowPitch, pw * 4).CopyTo(outp.AsSpan(y * pw * 4));
        e.Ctx.Unmap(staging!, 0);
        return outp;
    }

    void Drop()
    {
        rtv?.Dispose(); rtv = null; staging?.Dispose(); staging = null; tex?.Dispose(); tex = null;
        pipe.DropTargets();
    }
    public void Dispose() => Drop();
}
