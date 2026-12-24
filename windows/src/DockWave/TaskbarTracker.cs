// Dock Wave · finds the taskbar (the Windows stand-in for the Dock): where it is, whether it auto-hides, whether
// it's showing now, and whether a full-screen app is in front. The port of DockTracker.swift for option B.
// Needs: Native.cs. Gives: TaskbarTracker, TaskbarGeometry, TaskbarEdge, Foreground, Simulation (the tests' states).
using System.Runtime.InteropServices;
using static DockWave.Native;

namespace DockWave;

/// The names are also the renderer's edge names (FrameState.edge).
public enum TaskbarEdge { left, top, right, bottom }
public static class TaskbarEdges
{
    /// A taskbar down the left or right of the screen: its icons run top to bottom.
    public static bool IsVertical(this TaskbarEdge e) => e is TaskbarEdge.left or TaskbarEdge.right;
}

/// The taskbar's state, in physical pixels of the main display. Compared field by field: a change is published.
public sealed record TaskbarGeometry(
    TaskbarEdge Edge,
    RECT Rect,            // the taskbar's window now (an auto-hidden one slides off the screen)
    RECT Shown,           // where it sits while it's showing
    RECT Screen,          // the main display
    double Scale,         // pixels per DIP on the main display
    bool AutoHide,
    bool Visible,         // showing, with no full-screen app in front
    bool FullScreen,      // the bottom-edge look is on (the taskbar is hidden and the option is on)
    bool FullApp,         // a full-screen app or video is in front
    bool DockOnScreen,    // the taskbar is on the screen: not slid away, not under a full-screen app
    uint FrontPid,        // the app in front (the taskbar's own windows, Start and search are skipped)
    IntPtr Tray)
{
    public double ThickPx => Edge.IsVertical() ? Shown.Width : Shown.Height;
    public double ThickDip => ThickPx / Scale;
}

/// The window in front, as the Mac's "frontmost application": the taskbar, Start, search and the other shell
/// surfaces that pop up over an app don't count, so an app stays "in front" while the taskbar is up over it.
public static class Foreground
{
    public static volatile IntPtr LastApp;
    private static readonly uint ownPid = (uint)Environment.ProcessId;
    private static readonly HashSet<string> shellClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame", "TaskListThumbnailWnd",
        "Windows.UI.Core.CoreWindow", LookWindow.ClassName,
    };
    private static readonly HashSet<string> shellExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellExperienceHost.exe", "ShellHost.exe", "LockApp.exe",
        // the screenshot overlay (Win+Shift+S, Print Screen): full screen, but not an app (Zoke, 2026-12-18)
        "ScreenClippingHost.exe", "SnippingTool.exe",
    };
    public static bool IsShell(IntPtr h)
    {
        if (h == IntPtr.Zero) return true;
        if (shellClasses.Contains(ClassName(h))) return true;
        uint pid = WindowPid(h);
        if (pid == ownPid) return true;
        return shellExes.Contains(Path.GetFileName(ProcessPath(pid)));
    }
    public static bool IsDesktop(IntPtr h) { var c = ClassName(h); return c == "Progman" || c == "WorkerW"; }
    public static void Note(IntPtr h) { if (h != IntPtr.Zero && !IsShell(h)) LastApp = h; }
}

/// `--simulate "autohide-hidden:4,autohide-shown:3,..."`: plays taskbar states the test can't make on a PC in use
/// (auto-hide, full-screen apps, a taskbar on another edge) through the real code paths. Each step holds for its
/// seconds; the last holds until quit.
public sealed class Simulation
{
    public const uint SimPid = 0xFFFFFFF0;
    private readonly (string state, double secs)[] steps;
    private double start = -1;
    public Simulation(string spec)
    {
        steps = spec.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            var parts = p.Split(':'); return (parts[0].Trim(), parts.Length > 1 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 1e9);
        }).ToArray();
    }
    public string StateAt(double now)
    {
        if (start < 0) start = now;
        double t = now - start;
        foreach (var (state, secs) in steps) { if (t < secs) return state; t -= secs; }
        return steps.Length > 0 ? steps[^1].state : "normal";
    }
}

public sealed class TaskbarTracker
{
    public TaskbarGeometry? Geometry { get; private set; }
    /// Called on the frame thread with each new state (null: no taskbar on the main display).
    public Action<TaskbarGeometry?>? OnChange;
    /// The menu's status line for the taskbar, kept current.
    public volatile string Status = "Taskbar: looking…";
    public volatile bool StatusOk;
    public Simulation? Sim;
    public string SimState { get; private set; } = "";

    private readonly Settings settings = Settings.Shared;
    private IntPtr tray;
    private bool edgeMode;
    private double? pendingSince;
    private double lastPoll = -1, lastPointer = -1, fastUntil;
    private int qunsState; private double qunsAt = -1;
    private APPBARDATA appbar; private bool appbarAutoHide; private double appbarAt = -1;
    private RECT lastCur;

    /// Explorer restarted (TaskbarCreated): find the taskbar's window again.
    public void Refind() { tray = IntPtr.Zero; lastPoll = -1; appbarAt = -1; }
    /// Forget the last state so the next poll publishes afresh (after a display change or a settings change).
    public void Reset() { Geometry = null; lastPoll = -1; appbarAt = -1; }

    /// Called every frame-loop tick. The pointer is checked every tick (60 a second at most): the moment it reaches
    /// the taskbar, the taskbar is tracked every tick, and for 0.6 s after it leaves; 10 times a second otherwise.
    /// This also catches an auto-hidden taskbar popping up.
    public void Tick(double now)
    {
        if (lastPointer < 0 || now - lastPointer >= 1 / 62.0)
        {
            lastPointer = now;
            if (Geometry is { } g && GetCursorPos(out var p) && Reach(g).Contains(p.X, p.Y)) fastUntil = now + 0.6;
        }
        bool fast = now < fastUntil;
        if (lastPoll < 0 || now - lastPoll >= (fast ? 1 / 62.0 : 0.1 - 0.004)) { lastPoll = now; Poll(now); }
    }
    public bool Fast(double now) => now < fastUntil;

    /// Where the pointer counts as "at the taskbar": the Mac's reach round the Dock (40 beyond each end, 4 below,
    /// up to 2.4 times its height), round the taskbar's shown place.
    private static RECT Reach(TaskbarGeometry g)
    {
        var s = g.Shown; int th = (int)g.ThickPx;
        return g.Edge switch
        {
            TaskbarEdge.bottom => new RECT(s.Left - 40, s.Bottom + 4 - (int)(th * 2.4), s.Right + 40, s.Bottom + 4),
            TaskbarEdge.top => new RECT(s.Left - 40, s.Top - 4, s.Right + 40, s.Top - 4 + (int)(th * 2.4)),
            TaskbarEdge.left => new RECT(s.Left - 4, s.Top - 40, s.Left - 4 + (int)(th * 2.4), s.Bottom + 40),
            _ => new RECT(s.Right + 4 - (int)(th * 2.4), s.Top - 40, s.Right + 4, s.Bottom + 40),
        };
    }

    private void Poll(double now)
    {
        if (tray == IntPtr.Zero || !IsWindow(tray)) tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero && Sim == null) { SetStatus("Taskbar: not found", false); Publish(null); return; }

        // the taskbar's edge and its auto-hide setting are asked of Explorer (a round trip to its process) once a
        // second, and at once while the taskbar's window moves (auto-hide switched on or off slides it: no second's
        // wait before the looks follow); its window's place, read every poll, is what moves
        GetWindowRect(tray, out var cur);
        bool moved = cur != lastCur; lastCur = cur;
        // while it moves (an auto-hidden taskbar sliding), it's followed every tick, not 10 times a second, so the
        // boxes slide with it smoothly
        if (moved) fastUntil = Math.Max(fastUntil, now + 0.3);
        if (appbarAt < 0 || now - appbarAt >= 1 || (moved && now - appbarAt >= 0.05))
        {
            appbarAt = now;
            appbar = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
            SHAppBarMessage(ABM_GETTASKBARPOS, ref appbar);
            var abs = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
            appbarAutoHide = ((long)SHAppBarMessage(ABM_GETSTATE, ref abs) & ABS_AUTOHIDE) != 0;
        }
        var abd = appbar;
        bool autoHide = appbarAutoHide;
        var monH = tray != IntPtr.Zero ? MonitorFromWindow(tray, MONITOR_DEFAULTTOPRIMARY) : PrimaryMonitor();
        var mon = MonitorRect(monH);
        double scale = MonitorScale(monH);
        var edge = abd.uEdge switch { ABE_LEFT => TaskbarEdge.left, ABE_TOP => TaskbarEdge.top, ABE_RIGHT => TaskbarEdge.right, _ => TaskbarEdge.bottom };
        if (cur.Width <= 0 || cur.Height <= 0) cur = abd.rc;
        if (cur.Width <= 0 || cur.Height <= 0) cur = new RECT(mon.Left, mon.Bottom - (int)Math.Round(48 * scale), mon.Right, mon.Bottom);

        // the app in front, and whether it's full screen
        Foreground.Note(GetForegroundWindow());
        IntPtr front = Foreground.LastApp;
        uint frontPid = front != IntPtr.Zero ? WindowPid(front) : 0;
        bool fullApp = IsFullScreenApp(front, monH, mon, now);
        bool covered = fullApp && !TaskbarAbove(tray, front);
        bool offScreen;

        if (Sim != null)
        {
            SimState = Sim.StateAt(now);
            frontPid = Simulation.SimPid;
            (autoHide, offScreen, fullApp, covered) = SimState switch
            {
                "autohide-hidden" => (true, true, false, false),
                "autohide-shown" => (true, false, false, false),
                "fullscreen" => (false, false, true, true),           // a full-screen app covers the taskbar
                "fullscreen-shown" => (false, false, true, false),    // the taskbar is up over that full-screen app
                "fullscreen-left" => (false, false, false, false),    // the app left full screen
                _ => (false, false, false, false),
            };
            edge = SimState switch { "left" => TaskbarEdge.left, "right" => TaskbarEdge.right, "top" => TaskbarEdge.top, _ => TaskbarEdge.bottom };
            if (edge != TaskbarEdge.bottom || abd.uEdge != ABE_BOTTOM)
                cur = edge switch
                {
                    TaskbarEdge.left => new RECT(mon.Left, mon.Top, mon.Left + cur.Height, mon.Bottom),
                    TaskbarEdge.right => new RECT(mon.Right - cur.Height, mon.Top, mon.Right, mon.Bottom),
                    TaskbarEdge.top => new RECT(mon.Left, mon.Top, mon.Right, mon.Top + cur.Height),
                    _ => cur,
                };
            if (offScreen) cur = edge switch                                    // slid away, 2 px left showing
            {
                TaskbarEdge.top => new RECT(cur.Left, mon.Top + 2 - cur.Height, cur.Right, mon.Top + 2),
                TaskbarEdge.left => new RECT(mon.Left + 2 - cur.Width, cur.Top, mon.Left + 2, cur.Bottom),
                TaskbarEdge.right => new RECT(mon.Right - 2, cur.Top, mon.Right - 2 + cur.Width, cur.Bottom),
                _ => new RECT(cur.Left, mon.Bottom - 2, cur.Right, mon.Bottom - 2 + cur.Height),
            };
        }
        else
        {
            // only a taskbar that's really off the screen counts as hidden (an auto-hidden one leaves a sliver of a few
            // pixels); never its size or its share of the screen
            int onPart = edge switch
            {
                TaskbarEdge.bottom or TaskbarEdge.top => Math.Min(cur.Bottom, mon.Bottom) - Math.Max(cur.Top, mon.Top),
                _ => Math.Min(cur.Right, mon.Right) - Math.Max(cur.Left, mon.Left),
            };
            offScreen = onPart <= 3;
        }

        int thick = edge is TaskbarEdge.bottom or TaskbarEdge.top ? cur.Height : cur.Width;
        // where it sits while showing: an auto-hidden one is measured against the screen's edge, as it slides
        var shown = !autoHide && Sim == null ? cur : edge switch
        {
            TaskbarEdge.bottom => new RECT(mon.Left, mon.Bottom - thick, mon.Right, mon.Bottom),
            TaskbarEdge.top => new RECT(mon.Left, mon.Top, mon.Right, mon.Top + thick),
            TaskbarEdge.left => new RECT(mon.Left, mon.Top, mon.Left + thick, mon.Bottom),
            _ => new RECT(mon.Right - thick, mon.Top, mon.Right, mon.Bottom),
        };
        if (shown.Width <= 0 || shown.Height <= 0) shown = cur;

        bool dockOnScreen = !offScreen && !covered;
        bool visible = dockOnScreen && !fullApp;
        // the bottom-edge look: only while the taskbar is really off the screen, or under a full-screen app
        bool wantEdge = !dockOnScreen && settings.FullScreenEdge;
        if (wantEdge != edgeMode)
        {
            pendingSince ??= now;
            // back on the screen: the bottom-edge look gives way at once (it waited 0.2 s), so the taskbar's looks
            // come back with the taskbar (Zoke, 2026-12-18)
            if (now - pendingSince.Value >= (wantEdge ? (fullApp ? 0 : 0.4) : 0)) { edgeMode = wantEdge; pendingSince = null; }
        }
        else pendingSince = null;

        // any side (Zoke, 2026-12-18: Windows 11's Settings now offer top, left and right): the looks follow it there
        string sim = Sim != null ? $" (simulated: {SimState})" : "";
        SetStatus(FoundLine(edge, autoHide) + sim, true);
        Publish(new TaskbarGeometry(edge, cur, shown, mon, scale, autoHide, visible, edgeMode, fullApp, dockOnScreen, frontPid, tray));
    }

    private void SetStatus(string s, bool ok) { Status = s; StatusOk = ok; }

    private void Publish(TaskbarGeometry? g)
    {
        if (Equals(g, Geometry)) return;
        Geometry = g;
        OnChange?.Invoke(g);
    }

    /// The app in front has a window covering the whole main display (a full-screen video, game or app), or the
    /// shell itself says a full-screen app or a presentation is running there. A maximized window isn't full screen.
    private bool IsFullScreenApp(IntPtr front, IntPtr monH, RECT mon, double now)
    {
        if (front != IntPtr.Zero && IsWindow(front) && IsWindowVisible(front) && !IsIconic(front) && !IsCloaked(front)
            && !Foreground.IsDesktop(front) && MonitorFromWindow(front, MONITOR_DEFAULTTONEAREST) == monH)
        {
            var r = FrameRect(front);
            if (r.Width >= mon.Width - 1 && r.Height >= mon.Height - 1 && !IsZoomed(front)) return true;
        }
        // the shell's own answer, read at most twice a second
        if (qunsAt < 0 || now - qunsAt > 0.5) { qunsAt = now; qunsState = SHQueryUserNotificationState(out int q) == 0 ? q : 0; }
        if (qunsState is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE)
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || Foreground.IsShell(fg) || MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST) != monH) return false;
            // "busy" lingers for a while after the screenshot overlay closes: then only a window that really fills the
            // screen counts (an exclusive full-screen game or a presentation are taken at the shell's word)
            if (qunsState == QUNS_BUSY) { var fr = FrameRect(fg); return fr.Width >= mon.Width - 1 && fr.Height >= mon.Height - 1; }
            return true;
        }
        return false;
    }

    /// The taskbar is above that window in the z-order (it popped up over the full-screen app, e.g. with the Win key).
    internal static bool TaskbarAbove(IntPtr tray, IntPtr window)
    {
        if (tray == IntPtr.Zero || window == IntPtr.Zero) return false;
        int guard = 0;
        for (var h = GetWindow(tray, GW_HWNDPREV); h != IntPtr.Zero && guard < 4096; h = GetWindow(h, GW_HWNDPREV), guard++)
            if (h == window) return false;     // the window is above the taskbar
        return true;
    }

    /// The taskbar's status for the menu when Dock Wave is off and the tracker isn't running.
    public static (string line, bool ok) DescribeNow()
    {
        var t = FindWindow("Shell_TrayWnd", null);
        if (t == IntPtr.Zero) return ("Taskbar: not found", false);
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = t };
        SHAppBarMessage(ABM_GETTASKBARPOS, ref abd);
        var edge = abd.uEdge switch { ABE_LEFT => TaskbarEdge.left, ABE_TOP => TaskbarEdge.top, ABE_RIGHT => TaskbarEdge.right, _ => TaskbarEdge.bottom };
        var abs = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = t };
        bool ah = ((long)SHAppBarMessage(ABM_GETSTATE, ref abs) & ABS_AUTOHIDE) != 0;
        return (FoundLine(edge, ah), true);
    }

    /// "Taskbar: found", with "hides itself" and the side when it isn't the bottom, for the menu and the status.
    private static string FoundLine(TaskbarEdge edge, bool autoHide)
    {
        var notes = new List<string>();
        if (autoHide) notes.Add("hides itself");
        if (edge != TaskbarEdge.bottom) notes.Add($"on the {edge}");
        return notes.Count == 0 ? "Taskbar: found" : $"Taskbar: found ({string.Join(", ", notes)})";
    }
}
