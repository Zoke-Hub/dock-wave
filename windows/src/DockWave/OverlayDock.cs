// Dock Wave · where the boxes round the taskbar's apps group and its tray go, on whichever side the taskbar is.
// Needs: IconGroupTracker (the icons' span), TaskbarGeometry, Settings (bar size). Gives the frame loop in
// Overlay.cs: Spot, Side, WatchIcons, LayDock, LayTray.
using DockWave.Core;
using static DockWave.Native;

namespace DockWave;

public sealed partial class OverlayController
{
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
        if (want && icons == null) { icons = new IconGroupTracker(Log); Log("icon group: watching"); }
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
}
