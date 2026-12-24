// RenderCheck: draws Dock Wave's looks through the Windows renderer (DockWave.Render), for the port check and a live
// cost check.
//   RenderCheck png <out folder>   the five port-check cases as transparent 1920×1080 PNGs (drawn 2×, averaged down),
//                                  each with the FrameState of its last frame as JSON beside it; never overwrites
//   RenderCheck live <seconds>     one click-through, topmost window along the bottom of the screen, just above the
//                                  taskbar, running case 1 with moving fake sound; prints fps, CPU and memory, closes
// Needs: DockWave.Render (OffscreenLooks, LooksSurface). Gives: a console tool only.
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using DockWave.Core;
using DockWave.Render;

static class Program
{
    static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));      // per-monitor v2, as the app
        if (args.Length >= 2 && args[0] == "png") return Png(args[1]);
        if (args.Length >= 1 && args[0] == "live") return Live(args.Length >= 2 ? double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 10);
        Console.Error.WriteLine("RenderCheck png <out folder> | RenderCheck live <seconds>");
        return 2;
    }

    // ---- the mock-up script's sound and places (Work\Mock-up scripts\build_stills.py) ----
    const double W = 1920, H = 1080;
    static readonly double[][] MacLight = { new double[] { 127, 212, 255 }, new double[] { 184, 146, 255 }, new double[] { 255, 143, 203 } };   // 7FD4FF B892FF FF8FCB
    static readonly (double at, double k, double place, int side)[] Beats =
    {
        (0.0, .9, .05, 0), (.45, .6, .45, -1), (.9, .95, .08, 0), (1.2, .5, .85, 1), (1.35, .7, .4, 1),
        (1.8, .9, .06, 0), (2.1, .55, .8, -1), (2.25, .65, .5, 0), (2.62, 1.0, .05, 0), (2.8, .6, .7, 1),
    };

    /// One frame of sound_frames(): 48 bands (the script's 0..100, divided by 100 here), the stereo sides, loudness
    /// and the beat. `loop` counts whole 3 s passes, so the live run's beat counter keeps rising.
    static void Sound(FrameState s, double t, double tb, int loop)
    {
        int n = 0;
        while (n < Beats.Length && Beats[n].at <= tb + 1e-9) n++;
        var b = Beats[Math.Max(0, n - 1)];
        var bands = new double[48]; var bl = new double[48]; var br = new double[48];
        double sw = .12 * Math.Sin(t * 1.3);
        for (int i = 0; i < 48; i++)
        {
            double u = i / 47.0;
            double v = .62 * Math.Pow(1 - u, 1.4) + .12 + .08 * Math.Sin(u * 14 + t * 3.1) + .06 * Math.Sin(u * 31 - t * 4.7);
            v += .25 * Math.Exp(-((tb - b.at) * 6)) * Math.Exp(-((u - b.place) * (u - b.place)) / .02);
            double r = Math.Round(100 * Math.Max(0, Math.Min(1, v)), 2);
            bands[i] = r / 100; bl[i] = Math.Round(r * (1 + sw), 2) / 100; br[i] = Math.Round(r * (1 - sw), 2) / 100;
        }
        s.t = t; s.bands = bands; s.bandsL = bl; s.bandsR = br; s.loud = .55 + .15 * Math.Sin(t * 2.2);
        s.beat = loop * Beats.Length + (n > 0 ? n - 1 : 0); s.beatK = b.k; s.beatAt = b.place; s.beatSide = b.side;
    }

    /// render_look()'s base state.
    static FrameState Base() => new()
    {
        colours = MacLight.Select(c => (double[])c.Clone()).ToArray(), alpha = 1, show = true, on = true, style = "wave", waveLook = "silk",
        barLook = "frosted", inner = "rim", edge = "bottom", ox = 0, oy = 0, W = W, H = H, outside = true, inside = true, glass = true,
        fsSides = true, fsLight = true, centre = false, calm = false, reachW = 300,
    };
    /// the script's `fs` place: the screen's bottom edge, 48 px thick (the taskbar's height)
    static void FullScreen(FrameState s, double edgeThick = 48)
    {
        s.fs = true; s.x0 = W / 2; s.len = 0; s.y0 = -edgeThick / 2 + 12; s.thick = edgeThick; s.radius = 17;
        s.scale = Math.Max(.6, edgeThick / 47); s.T = H;
    }
    /// dock_geo(boxA2): the A2 pill round Start and the app buttons, from captures\taskbar.json:
    /// boxA2 = (846, 1035, 1075, 1077). The radius is the Mac update's (item 4), max(4, h × 0.38 − 12) and at most
    /// h / 2, in place of the script's min(h × 0.34, 20): the app now sends the Dock box's real corners.
    static void PillA2(FrameState s)
    {
        double x0 = 846, y0 = 1035, x1 = 1075, y1 = 1077, thick = y1 - y0;
        s.fs = false; s.x0 = x0; s.len = x1 - x0; s.y0 = H - y1; s.thick = thick; s.T = H;
        s.radius = Math.Min(Math.Max(4, thick * 0.38 - 12), thick / 2); s.scale = Math.Max(.6, thick / 47);
    }

    // ---- a) the port-check PNGs ----
    static int Png(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var cases = new (string name, Action<FrameState> place)[]
        {
            ("c1_fullscreen_silk_edge-light", s => { FullScreen(s); s.style = "wave"; s.waveLook = "silk"; s.fsLight = true; }),
            ("c2_A2_silk_rim_glass", s => { PillA2(s); s.style = "wave"; s.waveLook = "silk"; s.inner = "rim"; s.inside = true; s.glass = true; }),
            ("c3_A2_layered_rim_glass", s => { PillA2(s); s.style = "wave"; s.waveLook = "layered"; s.inner = "rim"; s.inside = true; s.glass = true; }),
            ("c4_A2_bars_frosted_inside", s => { PillA2(s); s.style = "bars"; s.barLook = "frosted"; s.inside = true; }),
            ("c5_fullscreen_bars_classic", s => { FullScreen(s); s.style = "bars"; s.barLook = "classic"; }),
        };
        foreach (var (name, _) in cases)
            foreach (var ext in new[] { ".png", ".json" })
                if (File.Exists(Path.Combine(outDir, name + ext))) { Console.Error.WriteLine($"{name}{ext} exists: use a new round folder (renders are never overwritten)"); return 1; }
        var json = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };
        foreach (var (name, place) in cases)
        {
            // a fresh surface per case, as a fresh LooksView: its first frame is drawn settled, with no way in
            using var img = new OffscreenLooks((int)W, (int)H, 1);
            double now = 0; img.Clock = () => now;
            FrameState? last = null;
            for (int f = 0; f <= 90; f++)                      // sound_frames(): 3 s at 30 fps, every frame played
            {
                var s = Base(); place(s);
                double t = f / 30.0; Sound(s, t, t, 0); now = t;
                img.Render(s);
                if (img.Failure != null) { Console.Error.WriteLine($"{name}: {img.Failure}"); return 1; }
                last = s;
            }
            var px = img.ReadPixels();
            WritePng(Path.Combine(outDir, name + ".png"), (int)W, (int)H, px);
            using (var fsj = new FileStream(Path.Combine(outDir, name + ".json"), FileMode.CreateNew))
                JsonSerializer.Serialize(fsj, last, json);
            long lit = 0; for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) lit++;
            Console.WriteLine($"{name}.png  {lit} lit pixels  ({img.AdapterName})");
        }
        return 0;
    }

    /// A transparent PNG from BGRA premultiplied pixels (straight alpha in the file, as a canvas's toDataURL gives).
    static void WritePng(string path, int w, int h, byte[] bgraPremul)
    {
        using var file = new FileStream(path, FileMode.CreateNew);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        BE(ihdr, 0, (uint)w); BE(ihdr, 4, (uint)h); ihdr[8] = 8; ihdr[9] = 6;     // 8-bit RGBA
        Chunk(file, "IHDR", ihdr);
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true))
        {
            var row = new byte[w * 4 + 1];
            for (int y = 0; y < h; y++)
            {
                row[0] = 0;
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4; byte a = bgraPremul[i + 3];
                    byte Un(byte c) => a == 0 ? (byte)0 : (byte)Math.Min(255, (int)Math.Round(c * 255.0 / a));
                    row[1 + x * 4] = Un(bgraPremul[i + 2]); row[2 + x * 4] = Un(bgraPremul[i + 1]); row[3 + x * 4] = Un(bgraPremul[i]); row[4 + x * 4] = a;
                }
                z.Write(row);
            }
        }
        Chunk(file, "IDAT", ms.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }
    static void BE(byte[] b, int at, uint v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }
    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n => { uint c = (uint)n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; return c; }).ToArray();
    static void Chunk(Stream s, string type, byte[] data)
    {
        var head = new byte[8]; BE(head, 0, (uint)data.Length);
        for (int i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
        uint crc = 0xFFFFFFFF;
        foreach (var b in head.AsSpan(4)) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        var tail = new byte[4]; BE(tail, 0, crc ^ 0xFFFFFFFF);
        s.Write(head); s.Write(data); s.Write(tail);
    }

    // ---- b) the live test ----
    static int Live(double seconds)
    {
        const int EdgeH = 170;                       // the bottom-edge window's height, as Overlay.swift's edge window
        RECT work = default; SystemParametersInfoW(0x0030 /* SPI_GETWORKAREA */, 0, ref work, 0);
        int ww = work.right - work.left;
        wndProc = DefWindowProcW;                        // kept alive while the window lives
        var hInst = GetModuleHandleW(null);
        var wc = new WNDCLASSEXW { cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc), hInstance = hInst, lpszClassName = "DockWaveRenderCheck" };
        if (RegisterClassExW(ref wc) == 0) { Console.Error.WriteLine("RegisterClassEx failed"); return 1; }
        // click-through and never focused: layered + transparent; no redirection bitmap: DirectComposition draws it
        const uint exStyle = 0x00080000 /*LAYERED*/ | 0x00000020 /*TRANSPARENT*/ | 0x00000008 /*TOPMOST*/ | 0x00000080 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/ | 0x00200000 /*NOREDIRECTIONBITMAP*/;
        var hwnd = CreateWindowExW(exStyle, "DockWaveRenderCheck", "Dock Wave RenderCheck", 0x80000000 /*WS_POPUP*/, work.left, work.bottom - EdgeH, ww, EdgeH, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) { Console.Error.WriteLine("CreateWindowEx failed: " + Marshal.GetLastWin32Error()); return 1; }
        SetLayeredWindowAttributes(hwnd, 0, 255, 2 /*LWA_ALPHA*/);
        ShowWindow(hwnd, 4 /*SW_SHOWNOACTIVATE*/);

        var surface = new LooksSurface(hwnd);
        var proc = Process.GetCurrentProcess();
        var timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /*HIGH_RESOLUTION*/, 0x1F0003);
        const double maxFps = 45;                     // Overlay.swift's frame cap while music plays
        double scale = 48.0 / 47;
        var clock = Stopwatch.StartNew();
        double next = 0; int frames = 0, framesAfterWarm = 0; double renderMs = 0;
        TimeSpan cpuWarm = TimeSpan.Zero; double wallWarm = 0; bool warm = false;
        surface.Clear();                               // the rise-in plays, as when the look lands on the screen
        try
        {
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1 /*PM_REMOVE*/)) { TranslateMessage(ref msg); DispatchMessageW(ref msg); }
                double t = clock.Elapsed.TotalSeconds;
                if (!warm && t >= 1) { warm = true; proc.Refresh(); cpuWarm = proc.TotalProcessorTime; wallWarm = t; }
                // case 1, live: the bottom-edge window as Overlay.swift fills it in (T = the window's height; the
                // waves reach half the screen width)
                var s = Base(); FullScreen(s); s.W = ww; s.H = EdgeH; s.T = EdgeH; s.x0 = ww / 2.0; s.reachW = (int)(ww / 2 / scale);
                int loop = (int)(t / 3); Sound(s, t, t - loop * 3, loop);
                long r0 = Stopwatch.GetTimestamp();
                surface.Render(s);
                double ms = (Stopwatch.GetTimestamp() - r0) * 1000.0 / Stopwatch.Frequency;
                frames++; if (warm) { framesAfterWarm++; renderMs += ms; }
                if (surface.Failure != null) Console.Error.WriteLine("surface: " + surface.Failure);
                next += 1.0 / maxFps;
                double wait = next - clock.Elapsed.TotalSeconds;
                if (wait < -0.1) next = clock.Elapsed.TotalSeconds;          // fell far behind: don't try to catch up
                if (wait > 0)
                {
                    if (timer != IntPtr.Zero) { long due = -(long)(wait * 1e7); SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false); WaitForSingleObject(timer, 0xFFFFFFFF); }
                    else Thread.Sleep(TimeSpan.FromSeconds(wait));
                }
            }
            proc.Refresh();
            double wall = clock.Elapsed.TotalSeconds - wallWarm;
            double cpu = (proc.TotalProcessorTime - cpuWarm).TotalSeconds;
            Console.WriteLine($"adapter      {surface.AdapterName}");
            Console.WriteLine($"window       {ww}x{EdgeH} at y {work.bottom - EdgeH}, frames drawn {surface.FramesDrawn}");
            Console.WriteLine($"fps          {framesAfterWarm / wall:F1} (cap {maxFps})");
            Console.WriteLine($"CPU          {100 * cpu / wall:F1} % of one core (after the first second)");
            Console.WriteLine($"frame work   {renderMs / Math.Max(1, framesAfterWarm):F2} ms a frame on the frame thread");
            Console.WriteLine($"working set  {proc.WorkingSet64 / 1048576.0:F1} MB (peak {proc.PeakWorkingSet64 / 1048576.0:F1} MB, private {proc.PrivateMemorySize64 / 1048576.0:F1} MB)");
            Console.WriteLine($"failure      {surface.Failure ?? "none"}");
        }
        finally
        {
            surface.Dispose();
            DestroyWindow(hwnd);
            UnregisterClassW("DockWaveRenderCheck", hInst);
            if (timer != IntPtr.Zero) CloseHandle(timer);
        }
        return 0;
    }

    // ---- Win32 ----
    delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    static WndProc? wndProc;
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint param, ref RECT rect, uint winIni);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClassW(string cls, IntPtr hInst);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr hInst, IntPtr param);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWaitableTimerExW(IntPtr attrs, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr completion, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}
