// Dock Wave · the see-through windows along the taskbar's inner edge and along the screen's edge it sits on, the frame
// loop, and what each window draws. The port of OverlayController (Overlay.swift) for option B: the taskbar is left
// as it is, and the full-screen look stands on its inner edge (placement B1) where the Mac draws the Dock's own look.
// On the top, left or right, the same looks are laid through `Side` and turned by the renderer.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using DockWave.Core;
using static DockWave.Native;

namespace DockWave;

/// Option A (next): the Dock-style box Dock Wave draws round the taskbar's icons is one shape for the backdrop, the
/// glass and the clip, with the real Mac Dock's proportions (measured: 9 pt corners at 56 tall, 26 at 99, 45 at 150).
/// From the Mac update of 2026-12-16 (item 4), ported from its description. B1's full-screen look keeps radius 17.
public static class DockBox
{
    /// The box's corner radius for a box `h` DIPs tall.
    public static double Radius(double h) => Math.Min(h / 2, Math.Max(4, h * 0.38 - 12));
}

public sealed class OverlayController : IDisposable
{
    /// The bottom-edge look's window height (the Mac's `eh`), in DIPs. B1's window on the taskbar is the same height.
    /// ("Bottom-edge look" is the Mac's name; here it lies along whichever screen edge the taskbar is on.)
    public const double EdgeHeight = 170;

    private readonly Settings settings = Settings.Shared;
    public readonly TaskbarTracker Tracker = new();
    public IAudioSource Audio { get; private set; } = null!;
    public volatile string AudioStatus = "Starting…";
    /// Windows "Animation effects" off (SPI_GETCLIENTAREAANIMATION): comings and goings are plain fades.
    public volatile bool ReduceMotion;
    /// Raised on the frame thread when the taskbar's place changes (for "Match wallpaper behind the taskbar").
    public Action<TaskbarGeometry?>? GeometryChanged;

    // the frame thread: the windows, the surfaces and the sound all live on it
    private readonly Thread thread;
    private readonly AutoResetEvent wake = new(false);
    private readonly ConcurrentQueue<Action> posts = new();
    private readonly ManualResetEventSlim ready = new(false);
    private volatile bool quitting;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double Now => clock.Elapsed.TotalSeconds;
    private readonly StreamWriter? log;

    // the B1 window on the taskbar's inner edge (the Mac's Dock window), and the screen's edge the taskbar is on
    private LookWindow taskbarWin = null!, edgeWin = null!;
    private ILookSurface taskbarView = null!, edgeView = null!;
    /// The Dock look's second box, round the tray at the taskbar's far end: its own window and surface, shown, owned and hidden
    /// with the taskbar look's window in Dock mode.
    private LookWindow trayWin = null!;
    private ILookSurface trayView = null!;

    private bool sleeping;
    private Rgb[] baseColours = { Rgb.FromHex("8FE3FF") };
    private int frameNo;
    /// the views are showing (Dock Wave on and a taskbar found)
    private bool drawing = true;
    private TaskbarGeometry? geo;
    private double s = 1;                                  // scale vs the 47 pt Dock the looks were drawn on
    private double th = 50;                                // the bottom-edge look's height: the taskbar's, at least 44
    private double t;
    private Rgb[] colours = { Rgb.FromHex("8FE3FF"), Rgb.FromHex("8FE3FF") };
    private double lastTime = -1;
    private RECT taskbarRect;
    /// item 7 of the Mac update: 60 frames a second for 0.4 s after the taskbar's place or size changes
    private double placeChangedAt = -10;
    private double screenResetAt = -1;
    private double zCheckAt, taskbarZAt, ttbCheckAt;
    private volatile bool underTaskbar;
    /// The taskbar that owns the taskbar look's window now (zero: none). Let go whenever the look hides, so the two
    /// are tied together only while the look is on screen.
    private IntPtr ownedBy, trayOwnedBy;
    private void OwnBy(IntPtr tray)
    {
        if (tray != ownedBy)
        {
            SetWindowLongPtr(taskbarWin.Handle, GWLP_HWNDPARENT, tray);
            ownedBy = tray;
            Log(tray == IntPtr.Zero ? "taskbar look: let go of the taskbar" : "taskbar look: owned by the taskbar");
        }
        var t = trayWin.Visible ? tray : IntPtr.Zero;
        if (t != trayOwnedBy) { SetWindowLongPtr(trayWin.Handle, GWLP_HWNDPARENT, t); trayOwnedBy = t; }
    }
    /// Checked every frame: when Explorer restarts, Windows takes the looks' windows down with the old taskbar that
    /// owned them, and this makes new windows and surfaces, laid out afresh (nothing to do while they live).
    private void RenewTaskbarWindow()
    {
        if (IsWindow(taskbarWin.Handle) && IsWindow(trayWin.Handle)) return;
        Log("taskbar look: its windows went with the old taskbar, making new ones");
        foreach (var d in new IDisposable[] { taskbarView, taskbarWin, trayView, trayWin }) { try { d.Dispose(); } catch { } }
        MakeTaskbarWindows();
        ownedBy = IntPtr.Zero; dockLook = DockKind.Off; laidGroup = null; dockPlaced = false;
        taskbarRect = default;
    }
    private void MakeTaskbarWindows()
    {
        taskbarWin = new LookWindow("taskbar look") { OnDpiChanged = ScheduleScreenReset };
        taskbarView = Wiring.CreateSurface(taskbarWin.Handle);
        MakeTrayWindow();
    }
    private void MakeTrayWindow()
    {
        trayWin = new LookWindow("tray look") { OnDpiChanged = ScheduleScreenReset };
        trayView = Wiring.CreateSurface(trayWin.Handle);
        trayOwnedBy = IntPtr.Zero; laidTray = null; trayRect = default; trayFailSince = 0;
    }
    /// Shows nothing in any of the looks' windows until their next frame, and forgets the looks' own state.
    private void ClearViews() { taskbarView.Clear(); edgeView.Clear(); trayView.Clear(); }
    /// TranslucentTB is running (it clears the taskbar's background), checked every 2 s.
    private static bool TranslucentTbRunning()
    {
        var ps = System.Diagnostics.Process.GetProcessesByName("TranslucentTB");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }
    /// Where the taskbar look's window goes in the z-order: right above the taskbar, so it draws over the taskbar's
    /// icons but stays under whatever the shell opens over the taskbar (Start, search, thumbnails, jump lists, flyouts).
    /// SetWindowPos puts a window below the one given, so this is the window just above the taskbar (or, when the look
    /// is already there, the one above the look: no move).
    private IntPtr AboveTaskbar(IntPtr tray)
    {
        if (tray == IntPtr.Zero) return HWND_TOPMOST;
        var above = GetWindow(tray, GW_HWNDPREV);
        if (above == taskbarWin.Handle) above = GetWindow(above, GW_HWNDPREV);
        return above == IntPtr.Zero ? HWND_TOPMOST : above;
    }

    public OverlayController(string? logPath)
    {
        if (logPath != null) { log = new StreamWriter(logPath, false, new UTF8Encoding(false)) { AutoFlush = true }; }
        thread = new Thread(Run) { Name = "Dock Wave frames", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.Start();
        ready.Wait();
    }

    /// Runs `a` on the frame thread before its next frame (at once if it's parked, switched off).
    public void Post(Action a) { posts.Enqueue(a); wake.Set(); }
    /// Runs `f` on the frame thread and waits for its answer (for the menu and the tests; never from the frame thread).
    public T Ask<T>(Func<T> f, int timeoutMs = 2000)
    {
        T result = default!; using var done = new ManualResetEventSlim(false);
        Post(() => { try { result = f(); } finally { done.Set(); } });
        done.Wait(timeoutMs);
        return result;
    }

    private int frameErrors;
    private void Log(string s) { if (log != null) lock (log) log.WriteLine($"{Now,8:0.000}  {s}"); }

    // ---------------------------------------------------------------- the frame thread

    private void Run()
    {
        MakeTaskbarWindows();
        edgeWin = new LookWindow("bottom edge look") { OnDpiChanged = ScheduleScreenReset };
        edgeView = Wiring.CreateSurface(edgeWin.Handle);
        Audio = Wiring.CreateAudio();
        AudioStatus = Audio.Status;
        Audio.StatusChanged += st => AudioStatus = st;
        Tracker.OnChange = Update;
        refreshHz = RefreshRate();
        timer = CreateWaitableTimerEx(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        wakeHandles = new[] { wake.SafeWaitHandle.DangerousGetHandle() };
        timerHandles = new[] { timer, wakeHandles[0] };
        ready.Set();
        Log($"frame thread os id {GetCurrentThreadId()}");
        try
        {
            while (!quitting)
            {
                Pump(); Drain();
                if (quitting) break;
                if (off)
                {
                    // switched off: no frames, no taskbar checks, no sound; woken only by a post or a message
                    MsgWaitForMultipleObjectsEx(1, wakeHandles, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                    continue;
                }
                WaitTick();
                Pump(); Drain();
                if (off || quitting) continue;
                // one bad frame is logged and skipped; the loop carries on
                try { Frame(); }
                catch (Exception ex) { if (frameErrors++ < 20) Log("frame failed: " + ex); }
            }
        }
        catch (Exception ex) { Log("frame thread failed: " + ex); }
        finally
        {
            try { Audio.Stop(); } catch { }
            try { Audio.Dispose(); } catch { }
            icons?.Dispose();
            try { OwnBy(IntPtr.Zero); } catch { }
            taskbarView.Dispose(); edgeView.Dispose(); trayView.Dispose();
            taskbarWin.Dispose(); edgeWin.Dispose(); trayWin.Dispose();
            if (timer != IntPtr.Zero) CloseHandle(timer);
        }
    }

    private void Pump()
    {
        while (PeekMessage(out var m, IntPtr.Zero, 0, 0, PM_REMOVE)) { TranslateMessage(ref m); DispatchMessage(ref m); }
    }
    private void Drain() { while (posts.TryDequeue(out var a)) { try { a(); } catch (Exception ex) { Log("post failed: " + ex.Message); } } }

    // ---- pacing: one tick per refresh of the display, from the compositor's clock ----
    private double refreshHz = 60;
    private IntPtr timer;
    private IntPtr[] wakeHandles = null!, timerHandles = null!;    // what the waits wait on, made once
    private bool compositorClock = Environment.GetEnvironmentVariable("DOCKWAVE_PACING") != "timer";   // "timer": for comparing
    public long TicksClock, TicksTimeout, TicksTimer;
    private bool dwmFlushWorks = Environment.GetEnvironmentVariable("DOCKWAVE_PACING") != "timer";

    private static double RefreshRate()
    {
        var dm = new DEVMODE { dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf<DEVMODE>() };
        return EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1 ? dm.dmDisplayFrequency : 60;
    }

    private void WaitTick()
    {
        double period = 1 / refreshHz;
        var handles = wakeHandles;
        if (compositorClock)
        {
            try
            {
                // returns on the compositor's next tick (count = 1 handle, so a tick is WAIT_OBJECT_0 + 1), on a post,
                // or after a frame and a bit when the compositor is idle and doesn't tick
                uint r = DCompositionWaitForCompositorClock(1, handles, (uint)Math.Ceiling(period * 1000) + 2);
                if (r == WAIT_OBJECT_0 + 1) { TicksClock++; return; }
                if (r == WAIT_OBJECT_0) return;
                if (r == WAIT_TIMEOUT) { TicksTimeout++; return; }
                compositorClock = false;
            }
            catch (EntryPointNotFoundException) { compositorClock = false; }
            catch (DllNotFoundException) { compositorClock = false; }
            Log("compositor clock unavailable: pacing with DwmFlush / a timer");
        }
        // older Windows: DwmFlush waits for the next composition; if it comes back at once, a timer at the refresh rate
        double before = Now;
        if (dwmFlushWorks && DwmFlush() == 0 && Now - before > period * 0.5) { TicksClock++; return; }
        if (TicksTimer > 30 && TicksClock == 0) dwmFlushWorks = false;
        long due = -(long)((period - (Now - before)) * 1e7);
        if (due < 0) { SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false); MsgWaitForMultipleObjectsEx(2, timerHandles, 100, 0, 0); }
        TicksTimer++;
    }

    // ---------------------------------------------------------------- per-frame drawing

    /// After 30 s of silence it rests: the faint look stays on screen, drawn at 15 frames a second instead of 45,
    /// and comes back to full life the moment anything plays.
    /// Dock Wave switched off: no frames at all (the sound and the taskbar are not watched either); on: back at once.
    private bool off = true;
    private const double QuietPresence = 0.1;
    private double presence = QuietPresence, quietFor;
    public int Draws;

    private void Frame()
    {
        double now = Now;
        Tracker.Tick(now);
        if (log != null) trackerMs += (Now - now) * 1000;
        if (screenResetAt > 0 && now >= screenResetAt) { screenResetAt = -1; ResetForNewScreen(); }
        if (now - statusAt >= 1)
        {
            if (log != null)
            {
                QueryThreadCycleTime(GetCurrentThread(), out ulong cyc);
                double cpu = cyc / 1e6;   // millions of cycles this thread has used so far
                // what the frame thread and the whole app allocated since the last line, and the collections so far
                long mine = GC.GetAllocatedBytesForCurrentThread(), all = GC.GetTotalAllocatedBytes();
                int frames = Math.Max(1, Draws - drawsAtStatus);
                Log($"{Draws - drawsAtStatus} frames in {now - statusAt:0.00} s  frame thread {cpu - cpuAtStatus:0.0} Mcycles (tracker {trackerMs:0.0} ms, frames {frameMs:0.0} ms)  edge {edgeLook} quiet {edgeQuiet:0.00}  taskbar look {dockLook}  sleeping {sleeping}" +
                    $"  alloc {(mine - allocAtStatus) / frames} B a frame on this thread, {(all - allAllocAtStatus) / 1024} KB in all  GCs {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
                cpuAtStatus = cpu; trackerMs = 0; frameMs = 0; allocAtStatus = mine; allAllocAtStatus = all;
            }
            statusAt = now; drawsAtStatus = Draws; DebugState = BuildDebugState(now);
        }
        // at most maxFPS (45) frames a second, 15 when resting, even on a 144 Hz display; 60 for 0.4 s after the taskbar
        // moves or changes size, so the looks keep up with it
        double cap = now - placeChangedAt < 0.4 ? 60 : sleeping ? 15 : settings.MaxFPS;
        if (lastTime >= 0 && now - lastTime < 1.0 / (cap + 2)) return;
        double dt = lastTime < 0 ? 1.0 / 60 : Math.Min(0.1, now - lastTime);
        lastTime = now;
        t += dt;
        double workFrom = Now;
        try { FrameWork(now, dt); }
        finally { if (log != null) frameMs += (Now - workFrom) * 1000; }
    }

    private void FrameWork(double now, double dt)
    {
        Audio.Tick(Titles.Gain(settings.Sensitivity));
        if (geo == null || !settings.Enabled || !drawing) return;
        // full strength while anything is playing; fades out slowly only after about a second of silence
        bool playing = Audio.Loudness > 0.02;
        if (playing) quietFor = 0; else quietFor += dt;
        sleeping = quietFor > 30;
        // with no music the looks fade down to QuietPresence, the Mac's 0.1 (Zoke, 2026-12-23: "same as mac"; 0.5 from
        // 12-18 let the resting sway show too much)
        double target = quietFor > 1 ? QuietPresence : 1;
        presence += (target - presence) * (target > presence ? 0.25 : 0.03);
        frameNo++;
        if (settings.ColourMode == ColourMode.mood) ApplyMoodColour();
        // gentle drift: every other frame is plenty, except during a fade
        if (frameNo % 2 == 0 || colourFade != null) LivingColours();

        PushToRenderer(now);
        Draws++;
    }

    /// Re-lay the taskbar look's window whenever the taskbar moves, resizes, hides or shows.
    private void Update(TaskbarGeometry? g)
    {
        var old = geo;
        geo = g;
        GeometryChanged?.Invoke(g);
        Log($"taskbar {(g == null ? "none" : $"rect {g.Rect} shown {g.Shown} autoHide {g.AutoHide} visible {g.Visible} fullScreen {g.FullScreen} fullApp {g.FullApp} onScreen {g.DockOnScreen} front {g.FrontPid}")}  {Tracker.Status}");
        if (g == null || !settings.Enabled) { ApplyVisibility(); return; }
        if (old == null || old.Rect != g.Rect || old.Shown != g.Shown) placeChangedAt = Now;
        s = Math.Max(0.6, g.ThickDip / 47);
        th = Math.Max(44, g.ThickDip);
        // the look on the taskbar: B1 along its inner edge, or the Dock looks round its apps group. A switch between the
        // two puts the old one away at once; the new one comes in through its own way in (DockLook)
        bool wantDock = settings.Taskbar == TaskbarMode.keep && settings.TaskbarLook == TaskbarLook.dock;
        if (wantDock != dockMode)
        {
            dockMode = wantDock; laidGroup = null; dockPlaced = false;
            if (dockLook != DockKind.Off) { dockLook = DockKind.Off; Log("taskbar look -> off (look changed)"); }
            taskbarWin.Hide(); taskbarView.Clear(); trayWin.Hide(); trayView.Clear();
        }
        WatchIcons(dockMode && !off);
        var sd = new Side(g.Edge, g.Screen);
        icons?.SetVertical(sd.Vertical);
        // the icons are read again only when the taskbar changed size or place along the screen (not while an
        // auto-hidden one slides in or out: the icons move with it, and the boxes are laid from its rect)
        if (dockMode && (old == null || old.Edge != g.Edge || old.Shown != g.Shown || sd.Along(old.Rect) != sd.Along(g.Rect))) icons?.Poke();
        if (dockMode) { LayDock(g); LayTray(g); }
        else
        {
            // B1: the window's outer edge on the taskbar's top (its side away from the screen's edge), the screen's
            // full length, 170 DIP deep
            int h = (int)Math.Round(EdgeHeight * g.Scale), far = sd.Depth(g.Shown).Far;
            taskbarRect = sd.Rect(sd.AlongStart, sd.AlongStart + sd.AlongLen, far, far + h);
            taskbarWin.Place(taskbarRect);
        }
        ApplyVisibility();
    }

    // ---- the Dock looks round the taskbar's apps group (taskbarLook "dock"), placed as the Mac places its Dock's ----
    private IconGroupTracker? icons;
    private bool dockMode, dockPlaced;
    private (int Left, int Right)? laidGroup, laidTray;
    /// Where one Dock box goes: its window on the screen, and the box and the window's size in that window's DIPs.
    private sealed class Spot
    {
        public TaskbarEdge Edge;
        /// Along: the screen's length along the taskbar; Depth: the window's depth in from the screen's edge; Ax0: where
        /// the window starts along the screen (all DIPs). X0, Len: the box along; Y0, Thick: in from the edge.
        public double S = 1, Along, Depth, Ax0, X0, Y0, Len, Thick, Cut;
        /// The Dock's FrameState from Overlay.swift: fs false, reachW 300, the view's top-left as ox, oy. On the bottom
        /// and top the window spans the screen's width (W) and the depth (H); on the left and right the other way round.
        public void Put(FrameState f)
        {
            f.edge = Edge.ToString();
            bool v = Edge.IsVertical();
            f.W = v ? Depth : Along; f.H = v ? Along : Depth; f.ox = v ? 0 : Ax0; f.oy = v ? Ax0 : 0; f.T = Depth;
            f.x0 = X0; f.y0 = Y0; f.len = Len; f.thick = Thick; f.radius = PillRadius;
            f.fs = false; f.reachW = 300; f.scale = S; f.backdropCut = Cut;
        }
    }
    /// The screen seen from the taskbar's side: "along" runs across the screen (bottom, top) or down it (left, right),
    /// "depth" is the distance in from the screen's edge the taskbar is on. Every window and box is laid in these, so
    /// the same numbers hold on all four sides (Zoke, 2026-12-18).
    private readonly struct Side
    {
        public readonly TaskbarEdge Edge; public readonly RECT Scr;
        public Side(TaskbarEdge e, RECT scr) { Edge = e; Scr = scr; }
        public bool Vertical => Edge.IsVertical();
        public int AlongStart => Vertical ? Scr.Top : Scr.Left;
        public int AlongLen => Vertical ? Scr.Height : Scr.Width;
        /// a rect's along span on the screen
        public (int A0, int A1) Along(RECT r) => Vertical ? (r.Top, r.Bottom) : (r.Left, r.Right);
        /// a rect's depth span: its side nearest the screen's edge, and its far side
        public (int Near, int Far) Depth(RECT r) => Edge switch
        {
            TaskbarEdge.top => (r.Top - Scr.Top, r.Bottom - Scr.Top),
            TaskbarEdge.left => (r.Left - Scr.Left, r.Right - Scr.Left),
            TaskbarEdge.right => (Scr.Right - r.Right, Scr.Right - r.Left),
            _ => (Scr.Bottom - r.Bottom, Scr.Bottom - r.Top),
        };
        /// the screen rect from a0 to a1 along (screen pixels) and d0 to d1 in from the edge
        public RECT Rect(int a0, int a1, int d0, int d1) => Edge switch
        {
            TaskbarEdge.top => new RECT(a0, Scr.Top + d0, a1, Scr.Top + d1),
            TaskbarEdge.left => new RECT(Scr.Left + d0, a0, Scr.Left + d1, a1),
            TaskbarEdge.right => new RECT(Scr.Right - d1, a0, Scr.Right - d0, a1),
            _ => new RECT(a0, Scr.Bottom - d1, a1, Scr.Bottom - d0),
        };
    }
    private readonly Spot appsSpot = new(), traySpot = new();
    private RECT trayRect;
    private int trayBeat;
    private double trayFailSince;
    /// The box the looks hug, in DIPs: the same visible 4 px gap on all four sides round the icons' 40 × 40 highlight
    /// tiles (Zoke, 2026-12-16; 4 is all the bottom allows: the tiles end 4 above the screen's edge). Measured on screen
    /// at 100%: the drawn box sits about on the pill's sides and about 3 inside its top and bottom, so the pill reaches 4
    /// beyond the Start button and the last app button (each tile is 2 in from its button's side), 3 above the
    /// taskbar's top (the tiles are 4 below it) and 4 below the screen's edge (that part is cut off).
    /// Windows 11's 8 px corners (not the Mac's min(thick × 0.34, 20)).
    private const double PillOut = 4, PillRadius = 8;
    /// The pill's padding inside the taskbar, above and below the icons: in from the taskbar's top, and up from its
    /// bottom (negative: beyond the taskbar's top, and below the screen's edge).
    private const double PillPadTop = -3, PillPadBottom = -4;

    /// Follows the apps group only while the Dock look is wanted, so the B1 look and "off" cost nothing for it.
    private void WatchIcons(bool want)
    {
        if (want && icons == null) { icons = new IconGroupTracker(); Log("icon group: watching"); }
        else if (!want && icons != null) { icons.Dispose(); icons = null; laidGroup = laidTray = null; dockPlaced = false; Log("icon group: stopped"); }
    }

    /// Overlay.swift `update(geometry:)` for a bottom Dock, and the drawn area from `pushToRenderer()`: the Mac's window
    /// runs from the screen's bottom to the pill's top plus `room` (90), the screen's full width; the looks' view is
    /// only the pill and `reach` (340 × s) either side of it. On Windows the surface is the whole window, so the
    /// window itself is put where the Mac puts its view, and the full window's size goes in W and H, with the view's
    /// top-left as ox, oy, as the Mac sends them.
    private void LayDock(TaskbarGeometry g)
    {
        var grp = icons?.Group;
        laidGroup = grp;
        if (grp is not { } gr) { dockPlaced = false; return; }
        var r = Lay(g, gr, appsSpot);
        if (r != taskbarRect) Log($"dock look: group {gr.Left}..{gr.Right}  window {r}");
        taskbarRect = r;
        taskbarWin.Place(r);
        dockPlaced = r.Width > 0;
    }
    /// The same box round the tray at the taskbar's far end, following it as tray icons come and go. Side waves only with the
    /// icons aligned left (see PushToRenderer).
    private void LayTray(TaskbarGeometry g)
    {
        var grp = icons?.Tray;
        laidTray = grp;
        if (grp is not { } gr) { trayRect = default; return; }
        var r = Lay(g, gr, traySpot);
        if (r != trayRect) Log($"tray look: tray {gr.Left}..{gr.Right}  window {r}");
        trayRect = r;
        trayWin.Place(r);
    }
    /// One box round the icons from `gr.Left` to `gr.Right`: fills `sp` and returns its window on the screen.
    private RECT Lay(TaskbarGeometry g, (int Left, int Right) gr, Spot sp)
    {
        double sc = g.Scale; var sd = new Side(g.Edge, g.Screen);
        int Px(double dip) => (int)Math.Round(dip * sc);
        // where the taskbar is now: an auto-hidden one slides, and the boxes slide with it (Zoke, 2026-12-18)
        var (tbNear, tbFar) = sd.Depth(g.AutoHide ? g.Rect : g.Shown);
        // the pill: PillOut beyond the icons along; in depth, from below the screen's edge to beyond the taskbar's top
        // (as on the bottom: "top" is the taskbar's side away from the screen's edge, wherever it is)
        int a0 = gr.Left - Px(PillOut), a1 = gr.Right + Px(PillOut);
        int pNear = tbNear + Px(PillPadBottom), pFar = tbFar - Px(PillPadTop);
        const double room = 90;                                  // space beyond the Dock's outer side for halos
        int depth = pFar + Px(room);
        sp.Edge = g.Edge;
        sp.Along = sd.AlongLen / sc; sp.Depth = depth / sc;
        sp.X0 = (a0 - sd.AlongStart) / sc; sp.Y0 = pNear / sc;
        sp.Len = (a1 - a0) / sc; sp.Thick = (pFar - pNear) / sc;
        sp.Cut = Math.Max(0, pFar - tbFar) / sc;                // the part of the box beyond the taskbar's top
        // the Mac's scale from the Dock's height: here the taskbar's, so the padding round the tiles doesn't grow the
        // looks; times Zoke's size for this taskbar
        sp.S = Math.Max(0.6, g.ThickDip / 47) * settings.LookScale;
        double reach = 340 * sp.S;
        // the area either side of the pill, inside the window, made integral (CGRect.integral)
        double ax0 = Math.Floor(Math.Max(0, sp.X0 - reach)), ax1 = Math.Ceiling(Math.Min(sp.Along, sp.X0 + sp.Len + reach));
        int w0 = sd.AlongStart + Px(ax0), w1 = sd.AlongStart + Px(ax1);
        sp.Ax0 = (w0 - sd.AlongStart) / sc;
        return sd.Rect(w0, w1, 0, depth);
    }

    /// Switched off: nothing is drawn, watched or listened to. On: the sound starts and the taskbar is found again.
    private void SetOff(bool isOff)
    {
        if (isOff == off) { ApplyVisibility(); return; }
        off = isOff;
        if (isOff)
        {
            sleeping = false; ClearViews();
            WatchIcons(false);
            Audio.Stop();
            Log("switched off");
        }
        else
        {
            quietFor = 0;
            Audio.Start();
            Tracker.Reset();
            Log("switched on");
        }
        ApplyVisibility();
    }
    public bool IsSleeping => sleeping;

    private void ApplyVisibility()
    {
        drawing = settings.Enabled && geo != null && !off;
        if (drawing) return;
        // the windows come back through the looks' own ways in (EdgeLook and DockLook)
        if (edgeLook.Kind != EdgeKind.Off) { edgeLook = EdgeLook.Off; Log("edge -> off (not drawing)"); }
        if (dockLook != DockKind.Off) { dockLook = DockKind.Off; Log("taskbar look -> off (not drawing)"); }
        taskbarWin.Hide(); edgeWin.Hide(); trayWin.Hide();
        ClearViews();
    }

    /// Draws this frame: the taskbar's place and size, the live bands, the colours and the options.
    private void PushToRenderer(double now)
    {
        var g = geo;
        if (g == null) return;
        RenewTaskbarWindow();
        // the Dock look follows the apps group: re-laid the moment it moves or changes size, at 60 frames a second for
        // 0.4 s after (Mac update item 7), as for the taskbar's own moves
        if (dockMode && icons?.Group != laidGroup) { LayDock(g); placeChangedAt = now; }
        if (dockMode && icons?.Tray != laidTray) { LayTray(g); placeChangedAt = now; }
        if (!dockMode && taskbarRect.Width <= 0) return;
        if (g.Visible || g.FullApp) dockSeenAt = now;
        bool autoHide = g.AutoHide;
        if (g.FullApp) { if (fullAppSince == 0) fullAppSince = now; } else fullAppSince = 0;
        bool inFullScreen = fullAppSince > 0 && now - fullAppSince > 0.6;
        uint front = g.FrontPid;
        // held only while that same app is still full screen and the look is showing: leaving full screen with the
        // taskbar up ends it (the Mac's fix: without this check the faint look stayed frozen on the desktop).
        // An auto-hidden taskbar popping up on the desktop is held too, for as long as it stays up.
        bool stillThere = g.FullApp && edgeWin.Visible;
        bool HoldOk(EdgeLook e) => e.ForFullApp ? e.App == front && stillThere : g.AutoHide && !g.FullApp;
        switch (edgeLook.Kind)
        {
            case var _ when !settings.FullScreenEdge:
                SetEdge(EdgeLook.Off, g); break;
            case EdgeKind.Off:
                // a taskbar that's always shown means hidden = a full-screen app
                if (g.FullScreen) SetEdge(new EdgeLook(EdgeKind.Full, front, g.FullApp || !autoHide), g);
                break;
            case EdgeKind.Full:
                if (!g.FullScreen) SetEdge(HoldOk(edgeLook) ? edgeLook with { Kind = EdgeKind.DockOver } : EdgeLook.Off, g);
                break;
            case EdgeKind.DockOver:
                if (g.FullScreen) SetEdge(edgeLook with { Kind = EdgeKind.Full }, g);       // the taskbar hid again
                else if (!HoldOk(edgeLook)) SetEdge(EdgeLook.Off, g);
                break;
        }
        bool edgeOn = edgeLook.Kind != EdgeKind.Off, held = edgeLook.Kind == EdgeKind.DockOver;
        // held: the waves settle and fade out quickly (about 0.35 s), drawn behind the taskbar; back at the old pace
        edgeQuiet += ((held ? 1 : 0) - edgeQuiet) * (held ? 0.18 : 0.07);
        // the look on the taskbar's inner edge: on while the taskbar shows; it gives way while the bottom-edge look is
        // on, so the two never show together.
        // Explorer raises the taskbar over every other window whenever it's clicked, Start opens or an app opens, and
        // keeps doing it for a while; a look that raises itself back swaps places with it every frame (flicker). So
        // the taskbar look's window is owned by the taskbar while it shows: Windows keeps an owned window right above
        // its owner and carries it up with the owner, so the look rises with the taskbar at once, with nothing to
        // fight, and stays under what the shell opens over the taskbar (Start, search, flyouts). With TranslucentTB
        // clearing the taskbar, the Dock look sits right under the taskbar instead (under its icons, as the Mac's sit
        // under the Dock's), which an owned window can't, and where Explorer never pushes it anyway.
        // (looked up off the frame thread: listing the processes can take longer than a frame)
        if (dockMode && now >= ttbCheckAt)
        { ttbCheckAt = now + 2; ThreadPool.QueueUserWorkItem(_ => underTaskbar = TranslucentTbRunning()); }
        bool below = dockMode && underTaskbar;
        // an auto-hidden taskbar: the Dock looks slide out with it and are gone the moment it's off the screen (they
        // lingered half a second, then faded for a second; Zoke, 2026-12-18); the top-edge look keeps its half second
        bool slidAway = dockMode && autoHide && !g.DockOnScreen;
        bool dockOn = !inFullScreen && (!autoHide || now - dockSeenAt < 0.5) && (g.DockOnScreen || !g.FullApp) && !edgeOn
                      && (!dockMode || dockPlaced)          // the Dock look waits until the apps group is known
                      && !slidAway;
        switch (dockLook)
        {
            case DockKind.On or DockKind.Leaving when slidAway:
                dockLook = DockKind.Off; taskbarWin.Hide(); Log("taskbar look -> off (slid away with the taskbar)"); break;
            case DockKind.On when !dockOn: dockLook = DockKind.Leaving; dockLeavingSince = now; Log("taskbar look -> leaving"); break;
            case DockKind.Leaving or DockKind.Off when dockOn:
                dockLook = DockKind.On; taskbarWin.Show(below ? g.Tray : AboveTaskbar(g.Tray)); Log("taskbar look -> on"); break;
            case DockKind.Leaving when now - dockLeavingSince >= 1:
                dockLook = DockKind.Off; taskbarWin.Hide(); Log("taskbar look -> off"); break;
        }
        // the tray's box comes and goes with the apps box (Dock mode only), and only once the tray is known
        bool trayShow = dockMode && taskbarWin.Visible && trayRect.Width > 0;
        if (trayShow && !trayWin.Visible) { trayWin.Show(below ? g.Tray : AboveTaskbar(g.Tray)); Log("tray look -> on"); }
        else if (!trayShow && trayWin.Visible) { trayWin.Hide(); trayView.Clear(); Log("tray look -> off"); }
        OwnBy(taskbarWin.Visible && !below ? g.Tray : IntPtr.Zero);
        // under TranslucentTB: kept right under the taskbar (anything else between the two is left a moment)
        if (below && taskbarWin.Visible && g.Tray != IntPtr.Zero && now >= taskbarZAt)
            foreach (var w in new[] { taskbarWin, trayWin })
                if (w.Visible && GetWindow(g.Tray, GW_HWNDNEXT) != w.Handle && !TaskbarTracker.TaskbarAbove(g.Tray, w.Handle))
                { taskbarZAt = now + 0.25; w.SetZ(g.Tray); Log($"{(w == trayWin ? "tray" : "taskbar")} look: under the taskbar (TranslucentTB)"); }
        // keep the bottom-edge window at its place in the z-order (other topmost windows can be put over it later)
        if (now >= zCheckAt)
        {
            zCheckAt = now + 1;
            if (edgeWin.Visible) edgeWin.SetZ(held ? g.Tray : HWND_TOPMOST);
        }

        // the bottom-edge look: its own window along the screen's edge the taskbar is on, drawn while on
        if (edgeOn)
        {
            var ef = EdgeRect(g);
            edgeWin.Place(ef);
            double gain = 1 - edgeQuiet;
            if (edgeQuiet < 0.5) edgeBeat = Audio.OnsetCount;
            var e = edgeState;
            FillState(e);
            e.loud *= gain; e.beat = edgeBeat;
            for (int i = 0; i < e.bands.Length; i++) e.bands[i] *= gain;
            for (int i = 0; i < e.bandsL.Length; i++) e.bandsL[i] *= gain;
            for (int i = 0; i < e.bandsR.Length; i++) e.bandsR[i] *= gain;
            e.alpha *= 1 - 0.9 * edgeQuiet;     // down to the faint look of no music (0.1)
            FullScreenPlace(e, g, ef);
            edgeView.Render(e);
        }
        // B1: the full-screen look standing on the taskbar's inner edge, or the Dock looks round the apps group; drawn
        // while on and while it leaves
        if (dockLook == DockKind.Off) return;
        var d = dockState;
        FillState(d);
        d.on = dockOn;
        // with TranslucentTB clearing the taskbar, the boxes themselves are drawn too (A3, W1), under the looks
        d.backdrop = below; d.keepSides = true;
        if (dockMode) appsSpot.Put(d);
        else FullScreenPlace(d, g, taskbarRect);
        taskbarView.Render(d);
        // the tray box once stayed blank after the taskbar changed size (not seen again): a surface that keeps failing
        // for 2 s gets a new window and surface, and the failure is logged
        if (trayView.Failure is string tf)
        {
            if (trayFailSince == 0) { trayFailSince = now; Log("tray look: drawing failed: " + tf); }
            else if (now - trayFailSince > 2)
            {
                Log("tray look: still failing, making a new window");
                try { trayView.Dispose(); } catch { }
                try { trayWin.Dispose(); } catch { }
                MakeTrayWindow();
                return;
            }
        }
        else trayFailSince = 0;
        if (trayWin.Visible)
        {
            var tr = trayState;
            FillState(tr);
            // side waves only with the icons aligned left (the apps group at the screen's left edge; Zoke, 2026-12-18):
            // they spread left, the right side runs off the screen's edge. Centred, the tray box keeps the Mac's rule.
            // (on the left or right: aligned to the top)
            bool alignedLeft = icons?.Group is { } ag && ag.Left - new Side(g.Edge, g.Screen).AlongStart < 100;
            tr.on = dockOn; tr.backdrop = below; tr.keepSides = alignedLeft;
            if (settings.TrayWaves) trayBeat = tr.beat;
            else
            {
                // waves off round the tray: the box stays still, as with no music (no level, no beats)
                tr.loud = 0; tr.beat = trayBeat;
                Array.Clear(tr.bands); Array.Clear(tr.bandsL); Array.Clear(tr.bandsR);
            }
            traySpot.Put(tr);
            trayView.Render(tr);
        }
    }

    /// The Mac's bottom-edge state: a 24-wide "pill" at the middle of the window's outer edge, half the taskbar's
    /// thickness beyond it plus 12 (`edgePill` in DockTracker.swift, rounded outwards as CGRect.integral does).
    /// `win` is the look's window on the screen; on the left and right it is turned, as for the Dock looks.
    private void FullScreenPlace(FrameState f, TaskbarGeometry g, RECT win)
    {
        bool v = g.Edge.IsVertical();
        double along = (v ? win.Height : win.Width) / g.Scale, depth = (v ? win.Width : win.Height) / g.Scale;
        const double gap = 24;
        double px0 = Math.Floor(along / 2 - gap / 2), px1 = Math.Ceiling(along / 2 + gap / 2);
        double py0 = Math.Floor(-th / 2 + 12), py1 = Math.Ceiling(-th / 2 + 12 + th);
        f.edge = g.Edge.ToString(); f.ox = 0; f.oy = 0; f.W = v ? depth : along; f.H = v ? along : depth; f.fs = true;
        f.reachW = (int)(along / 2 / s); f.x0 = px0; f.y0 = py0; f.len = px1 - px0;
        f.thick = py1 - py0; f.radius = 17; f.T = depth;
    }
    /// This frame's state, the same for both places: the sound, the colours and the options (the place itself is set
    /// by FullScreenPlace). Each place keeps one FrameState and its arrays and gets it filled afresh every frame, so a
    /// frame allocates nothing; the renderer reads it only while it draws that frame.
    private readonly FrameState dockState = new(), edgeState = new(), trayState = new();
    private static readonly double[][] DefaultColours = { new double[] { 127, 212, 255 } };
    // the looks' names as the renderer takes them (the enums' own names); looked up, as ToString boxes every frame
    private static readonly string[] BarLookNames = Enum.GetNames<BarLook>(), WaveLookNames = Enum.GetNames<WaveLook>(), InsideNames = Enum.GetNames<InsideWave>();
    private void FillState(FrameState f)
    {
        f.show = true; f.on = true;
        f.alpha = presence; f.t = t; f.scale = s;
        f.loud = Audio.Loudness;
        f.bands = ToD(Audio.Bands, f.bands); f.bandsL = ToD(Audio.BandsL, f.bandsL); f.bandsR = ToD(Audio.BandsR, f.bandsR);
        if (colours.Length == 0) f.colours = DefaultColours;
        else
        {
            if (f.colours.Length != colours.Length || f.colours == DefaultColours)
            {
                f.colours = new double[colours.Length][];
                for (int i = 0; i < colours.Length; i++) f.colours[i] = new double[3];
            }
            for (int i = 0; i < colours.Length; i++)
            {
                var c = colours[i]; var o = f.colours[i];
                o[0] = (int)(c.R * 255); o[1] = (int)(c.G * 255); o[2] = (int)(c.B * 255);
            }
        }
        f.style = settings.Style == Style.bars ? "bars" : "wave";
        f.barLook = BarLookNames[(int)settings.BarLook]; f.waveLook = WaveLookNames[(int)settings.WaveLook]; f.inner = InsideNames[(int)settings.InsideWave];
        f.beat = Audio.OnsetCount; f.beatK = Audio.OnsetStrength; f.beatAt = Audio.OnsetPlace;
        f.beatSide = Audio.OnsetSide; f.centre = settings.WaveFromCentre;
        f.fsSides = settings.FsSides; f.fsLight = settings.FsLight;
        f.outside = settings.Outside; f.inside = settings.Inside; f.glass = settings.Glass;
        f.calm = ReduceMotion;
    }
    private static double[] ToD(float[] a, double[] into)
    {
        if (into.Length != a.Length) into = new double[a.Length];
        for (int i = 0; i < a.Length; i++) into[i] = a[i];
        return into;
    }

    private static RECT EdgeRect(TaskbarGeometry g)
    {
        // along the screen's edge the taskbar is on (it hides that way)
        int eh = (int)Math.Round(EdgeHeight * g.Scale);
        var sd = new Side(g.Edge, g.Screen);
        return sd.Rect(sd.AlongStart, sd.AlongStart + sd.AlongLen, 0, eh);
    }

    /// A display changed (resolution, scale, a monitor plugged in or out): once it settles, about 0.8 s later, both
    /// windows are laid out afresh, so the looks never end up drawn for the old size.
    public void ScheduleScreenReset() { var at = Now + 0.8; Post(() => screenResetAt = at); }
    private void ResetForNewScreen()
    {
        edgeWin.Hide(); edgeLook = EdgeLook.Off;          // the bottom-edge window is placed again if needed
        ClearViews();
        laidTray = null;                                // the tray's box is laid again on the next frame
        Tracker.Reset();                                 // re-published at once, which re-lays the B1 window
        Log("display changed: reset");
    }

    /// Where the bottom-edge look is. Every change goes through `SetEdge`.
    private enum EdgeKind { Off, Full, DockOver }
    /// Full: showing. DockOver: the taskbar popped up over it: held, quiet, under the taskbar.
    /// App and ForFullApp: the app it came on for, and whether that was a full-screen app (else an auto-hidden taskbar).
    private readonly record struct EdgeLook(EdgeKind Kind, uint App, bool ForFullApp)
    {
        public static readonly EdgeLook Off = new(EdgeKind.Off, 0, false);
        public override string ToString() => Kind == EdgeKind.Off ? "off" : $"{Kind.ToString().ToLowerInvariant()}(app {App}, forFullApp {ForFullApp})";
    }
    private EdgeLook edgeLook = EdgeLook.Off;
    /// The taskbar look: drawn while on, and for a second after it goes off, while it clears.
    private enum DockKind { On, Leaving, Off }
    private DockKind dockLook = DockKind.Off;
    private double dockLeavingSince;

    private void SetEdge(EdgeLook nw, TaskbarGeometry g)
    {
        bool wasOn = edgeLook.Kind != EdgeKind.Off;
        if (nw != edgeLook) Log($"edge {edgeLook} -> {nw}");
        edgeLook = nw;
        // held under a popped-up taskbar: the look sits just below the taskbar's own window, so the taskbar covers it
        bool held = nw.Kind == EdgeKind.DockOver;
        if (edgeWin.Visible) edgeWin.SetZ(held ? g.Tray : HWND_TOPMOST);
        if (wasOn == (nw.Kind != EdgeKind.Off)) return;      // showing <-> held: the same look carries on, no new entrance
        if (wasOn) { edgeView.Clear(); edgeWin.Hide(); return; }
        // turning on: the rise-in starts now, as the look lands on the screen
        edgeView.Clear();
        edgeWin.Place(EdgeRect(g));
        edgeWin.Show(held ? g.Tray : HWND_TOPMOST);
    }
    private double edgeQuiet; private int edgeBeat;
    private double fullAppSince, dockSeenAt;

    // ---------------------------------------------------------------- colours

    /// The chosen colours (a preset, gradient, custom pick or the wallpaper's). They are never shown flat:
    /// `LivingColours` turns them into a gradient whose hues and shades drift gently with time and the music.
    /// `fade`: cross-fade from what is on screen now (a new cover) instead of switching at once (a menu pick).
    public void SetColours(Rgb[] cs, bool fade = false) => Post(() => SetColoursNow(cs, fade));
    private void SetColoursNow(Rgb[] cs, bool fade)
    {
        var nw = cs.Length == 0 ? new[] { Rgb.FromHex("8FE3FF") } : cs;
        if (nw.SequenceEqual(baseColours)) return;             // the same colours again: a running fade carries on
        // the old side is what is on screen (after the drift and any fade already running); a menu pick ends a fade
        colourFade = fade && colours.Length == 3 ? ((Rgb[])colours.Clone(), t) : null;
        baseColours = nw;
        LivingColours();
    }
    private (Rgb[] from, double start)? colourFade;
    private const double ColourFadeTime = 1.5;

    private void LivingColours()
    {
        Rgb a = baseColours[0], b = baseColours.Length > 1 ? baseColours[1] : baseColours[0];
        if (baseColours.Length == 1)                           // one colour: its own lighter and deeper neighbour
        {
            var (h, sa, br) = a.Hsb();
            b = Rgb.FromHsb((h + 0.06) % 1, Math.Min(1, sa * 1.1), br * 0.88);
        }
        double lift = Audio.Loudness;
        Rgb Drift(Rgb c, double phase)
        {
            var (h, sa, br) = c.Hsb();
            double dh = 0.022 * Math.Sin(t * 0.27 + phase) + 0.012 * Bass;
            double nh = (h + dh + 1) % 1;
            return Rgb.FromHsb(nh, Math.Min(1, Math.Max(0, sa * (0.92 + 0.1 * Math.Sin(t * 0.19 + phase * 2)))),
                               Math.Min(1, br * (0.9 + 0.08 * Math.Sin(t * 0.41 + phase) + 0.08 * lift)));
        }
        if (baseColours.Length >= 3) b = baseColours[2];
        Rgb c1 = Drift(a, 0), c3 = Drift(b, 2.1);
        Rgb c2 = baseColours.Length >= 3 ? Drift(baseColours[1], 1.05) : c1.Blend(0.5, c3);   // the mix between them
        if (colourFade is { } f)
        {
            // a new cover: from the snapshot to the new colours, which keep drifting, over 1.5 s, easing in and out
            double p = (t - f.start) / ColourFadeTime;
            if (p >= 1) colourFade = null;
            else
            {
                double k = p * p * (3 - 2 * p);
                c1 = f.from[0].Blend(k, c1); c2 = f.from[1].Blend(k, c2); c3 = f.from[2].Blend(k, c3);
            }
        }
        livingColours[0] = c1; livingColours[1] = c2; livingColours[2] = c3;
        colours = livingColours;
    }
    private readonly Rgb[] livingColours = new Rgb[3], moodColours = new Rgb[2];

    // Mood: how energetic the music is (loudness and how often it beats) picks a place on a calm-to-wild
    // path of colour pairs: teal and indigo, violet and pink, rose and amber, magenta and orange. Bright,
    // treble-heavy music leans the pair warmer. Each beat gives a small hue nudge that settles back,
    // so the colour breathes with the rhythm instead of spinning round the wheel.
    private double energy = 0.2, beatRate, kick; private int lastBeat;
    private static readonly (double a, double b)[] moodPath = { (0.50, 0.68), (0.74, 0.90), (0.95, 1.10), (0.86, 1.07) };
    private void ApplyMoodColour()
    {
        if (Audio.BeatCount != lastBeat) { lastBeat = Audio.BeatCount; kick = Math.Min(0.1, kick + 0.035); beatRate += 1; }
        beatRate *= 0.995;                                           // ~beats in the last few seconds
        kick *= 0.95;
        double target = Math.Min(1, Audio.Loudness * 1.2 + Math.Min(1, beatRate / 12) * 0.5);
        energy += (target - energy) * 0.008;
        double pos = energy * (moodPath.Length - 1); int i = Math.Min(moodPath.Length - 2, (int)pos); double f = pos - i;
        double warm = (Audio.Brightness - 0.4) * 0.06;
        double h1 = moodPath[i].a * (1 - f) + moodPath[i + 1].a * f + kick - warm;
        double h2 = moodPath[i].b * (1 - f) + moodPath[i + 1].b * f + kick * 0.5 - warm;
        double sat = 0.5 + 0.38 * energy;
        static double Wrap(double h) => (h % 1 + 1) % 1;
        moodColours[0] = Rgb.FromHsb(Wrap(h1), sat, 1); moodColours[1] = Rgb.FromHsb(Wrap(h2), Math.Min(1, sat + 0.08), 0.95);
        baseColours = moodColours;
    }
    private double Bass { get { var b = Audio.Bands; double sum = 0; for (int i = 0; i < 6 && i < b.Length; i++) sum += b[i]; return sum / 6; } }

    // ---------------------------------------------------------------- from the app

    /// Dock Wave switched on or off, or any setting changed: re-lay and pick up the new settings.
    public void SettingsChanged() => Post(() =>
    {
        Tracker.Reset();
        SetOff(!settings.Enabled);
        if (!off) Update(geo);
    });
    public void SetApps(IReadOnlyCollection<string> disabled, IReadOnlyCollection<string> extra) => Post(() => Audio.SetApps(disabled, extra));
    /// Explorer restarted: the taskbar's window is new.
    public void TaskbarRecreated() => Post(() => { Tracker.Refind(); icons?.Refind(); });
    /// A taskbar setting changed (alignment, button size): the icons are followed every frame while they move.
    public void TaskbarSettingChanged() => Post(() => icons?.Follow());

    // ---------------------------------------------------------------- state, for the status file and the tests

    private double statusAt; private int drawsAtStatus;
    private double cpuAtStatus, trackerMs, frameMs;
    private long allocAtStatus, allAllocAtStatus;
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern IntPtr GetCurrentThread();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern bool QueryThreadCycleTime(IntPtr t, out ulong cycles);
        public void LogLine(string s) => Log(s);
    public volatile string DebugState = "";
    private string Failed() => (taskbarView.Failure ?? edgeView.Failure) is string f ? "  FAILED " + f : "";
    private string BuildDebugState(double now)
    {
        string Win(LookWindow w) { GetWindowRect(w.Handle, out var r); return $"{(w.Visible ? "shown" : "hidden")} {r}"; }
        return $"edge {edgeLook}  quiet {edgeQuiet:0.00}  taskbar look {dockLook}  presence {presence:0.00}  sleeping {sleeping}\n" +
               $"taskbar window {Win(taskbarWin)}  frames {taskbarView.FramesDrawn}\n" +
               $"edge window {Win(edgeWin)}  frames {edgeView.FramesDrawn}{Failed()}\n" +
               $"ticks clock {TicksClock} timeout {TicksTimeout} timer {TicksTimer}  draws {Draws}  refresh {refreshHz} Hz  fast {Tracker.Fast(now)}";
    }

    /// Everything the placement and z-order tests check, read on the frame thread.
    public string Describe() => Ask(() =>
    {
        var sb = new StringBuilder();
        var g = geo;
        sb.AppendLine($"enabled {settings.Enabled}  off {off}  drawing {drawing}  sim {Tracker.SimState}");
        sb.AppendLine(Tracker.Status);
        var tray = FindWindow("Shell_TrayWnd", null);
        GetWindowRect(tray, out var barRect);
        var abd = new APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
        SHAppBarMessage(ABM_GETTASKBARPOS, ref abd);
        sb.AppendLine($"taskbar window {barRect}  appbar {abd.rc} edge {abd.uEdge}  topmost {((long)GetWindowLongPtr(tray, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0}");
        if (g != null) sb.AppendLine($"geometry shown {g.Shown} screen {g.Screen} scale {g.Scale} thick {g.ThickDip:0.##} DIP autoHide {g.AutoHide} visible {g.Visible} fullScreen {g.FullScreen} fullApp {g.FullApp}");
        foreach (var (name, w) in new[] { ("taskbar look window", taskbarWin), ("bottom edge window", edgeWin) })
        {
            GetWindowRect(w.Handle, out var r);
            long ex = (long)GetWindowLongPtr(w.Handle, GWL_EXSTYLE);
            var above = GetWindow(w.Handle, GW_HWNDPREV);
            // what the mouse hits at the window's middle
            var mid = new POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
            var hit = WindowFromPoint(mid);
            sb.AppendLine($"{name}: visible {IsWindowVisible(w.Handle)} rect {r}  exstyle 0x{ex:X}  topmost {(ex & WS_EX_TOPMOST) != 0}  " +
                          $"just above it: {(above == tray ? "the taskbar" : $"0x{(long)above:X} {ClassName(above)}")}  " +
                          $"mouse at its middle hits: {(hit == w.Handle ? "THIS WINDOW" : $"0x{(long)hit:X} {ClassName(hit)}")}");
        }
        sb.AppendLine($"taskbarLook {settings.TaskbarLook}  dock mode {dockMode}  placed {dockPlaced}  group {icons?.Group}  tray {icons?.Tray}  tray window {trayRect} visible {trayWin.Visible} frames {trayView.FramesDrawn}{(trayView.Failure is string tf ? " FAILED " + tf : "")}  following by {icons?.How ?? "-"}  reads {icons?.Reads ?? 0}");
        sb.AppendLine($"edge {edgeLook}  quiet {edgeQuiet:0.000}  taskbar look {dockLook}  presence {presence:0.000}  sleeping {sleeping}  quietFor {quietFor:0.0}");
        sb.AppendLine($"frames drawn: taskbar look {taskbarView.FramesDrawn}  bottom edge {edgeView.FramesDrawn}  draws {Draws}");
        sb.AppendLine($"ticks: compositor clock {TicksClock}  timed out {TicksTimeout}  timer {TicksTimer}  refresh {refreshHz} Hz");
        return sb.ToString();
    }) ?? "(the frame thread didn't answer)";

    public void Dispose()
    {
        quitting = true; wake.Set();
        thread.Join(3000);
        log?.Dispose();
    }
}
