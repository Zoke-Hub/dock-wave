// Dock Wave · the bar looks (Looks.swift's bars, stills 18, 19, 20): beside the Dock, inside it, and the full-
// screen visualizer. Needs: Looks.cs (sound, colour, pulses, shared shapes), Canvas. Gives: MacBar, BarsOutside,
// BarsFullScreen, BarsInside.
using System.Runtime.InteropServices;
using DockWave.Core;

namespace DockWave.Render;

public sealed partial class Looks
{
    // MARK: bars (stills 18, 19, 20; Classic is 18 without the fade and cap)
    void MacBar(string kind, double x, double yc, double w, double h, C3 c, bool fromFloor)
    {
        if (h < 0.4) return;
        double y = fromFloor ? yc - h : yc - h / 2;
        if (kind == "frosted")
        {
            // milky body: the colour washed toward white, more opaque at the top, clearer toward the foot
            static double M(double v) => Rnd(v + (255 - v) * 0.55);
            RrFill(x, y, w, h, w / 2, Paint.Linear(0, y, 0, y + h, (0, RGBA.C255(M(c.R), M(c.G), M(c.B), 0.62)), (0.55, Rgba(c, 0.34)), (1, Rgba(c, 0.18))));
            // a soft sheen down the left side, like light through frosted glass
            if (w > 3) RrFill(x, y, w, h, w / 2, Paint.Linear(x, 0, x + w, 0, (0, White(0.32)), (0.45, White(0.06)), (1, White(0))));
            // the bright edge light: strong along the top, fading down the sides
            double ew = w - 0.8, eh = h - 0.8;
            cv.StrokeRoundRect(x + 0.4, y + 0.4, ew, Math.Max(0, eh), Math.Max(0, Math.Min(Math.Min(ew / 2, ew / 2), Math.Max(0, eh) / 2)), 0.8,
                               Paint.Linear(0, y, 0, y + h, (0, White(0.9)), (0.35, White(0.35)), (1, White(0.08))));
        }
        else if (kind == "pillars")
        {
            var gp = fromFloor ? Paint.Linear(0, y, 0, y + h, (0, Rgba(c, 0)), (1, Rgba(c, 0.95)))
                               : Paint.Linear(0, y, 0, y + h, (0, Rgba(c, 0)), (0.5, Rgba(c, 1)), (1, Rgba(c, 0)));
            RrFill(x, y, w, h, w / 2, gp);
        }
        else if (kind == "dots")
        {
            double d = Math.Max(2.2, w * 0.8), step = d + 2; int n = Math.Max(1, (int)Math.Floor(h / step));
            for (int i = 0; i < n; i++)
            {
                double fi = i, fn = n;
                double yy = fromFloor ? yc - d / 2 - fi * step : yc - (fn - 1) * step / 2 + fi * step;
                double a = fromFloor ? 1 - fi / (fn + 2) : 1 - Math.Abs(fi - (fn - 1) / 2) / fn;
                cv.FillCircle(x + w / 2, yy, d / 2, Paint.Solid(Rgba(c, a)));
            }
        }
        else
        {
            RrFill(x, y, w, h, w / 2, Paint.Solid(Rgba(c, 0.95)));
        }
    }
    void BarsOutside(string kind)
    {
        cv.Save(); cv.Lighter = true;
        double halo = kind == "pillars" ? 5.0 : 2.2, haloA = kind == "pillars" ? 0.16 : 0.2;
        if (st.fs) { BarsFullScreen(kind, halo, haloA); cv.Restore(); return; }
        const int n = 16;
        foreach (int side in Sides)
        {
            SIDE = side;
            double x = side < 0 ? D.x0 + 0.5 : D.x1 - 0.5;
            for (int i = 0; i < n; i++)
            {
                double f = (double)i / (n - 1), taper = Math.Pow(1 - f, 1.8), bw = 7 - 5 * f;
                double h = Math.Min(56, (2 + 22 * taper) + Level(f * 0.8) * 50 * (0.04 + 0.96 * taper)) * BarGrow(0.25 + 0.75 * f);
                double bx = side < 0 ? x - bw : x;
                var col = MacColour(side < 0 ? 0.3 - f * 0.3 : 0.7 + f * 0.3);
                if (kind == "frosted") { cv.GlobalAlpha = haloA; RrFill(bx - halo, midY - h / 2 - halo, bw + 2 * halo, h + 2 * halo, (bw + 2 * halo) / 2, Paint.Solid(Rgba(col, 1))); cv.GlobalAlpha = 1; }
                else if (kind == "pillars") { cv.GlobalAlpha = haloA; MacBar("pillars", bx - halo / 2, midY, bw + halo, h * 1.12, col, false); cv.GlobalAlpha = 1; }
                MacBar(kind, bx, midY, bw, h, col, false);
                x += side * (bw + 3);
            }
        }
        SIDE = 0;
        cv.Restore();
    }
    /// full screen: one visualizer from the screen's centre, every bar rising from the very bottom edge; bass in
    /// the middle, treble toward both ends, the same colours on both sides
    void BarsFullScreen(string kind, double halo, double haloA)
    {
        double cx = (D.x0 + D.x1) / 2, floorY = st.T / st.scale, bw = 5.0, gap = 3.0; int n = (int)Math.Floor(st.reachW / (bw + gap));
        if (!(n > 1)) return;
        for (int i = 0; i < n; i++)
        {
            double f = (double)i / (n - 1), ends = 1 - Math.Pow(Math.Max(0, (f - 0.85) / 0.15), 2);     // only the last bars ease off
            var col = MacColour(0.5 - 0.5 * Math.Cos(f * Math.PI));
            foreach (int side in Sides)
            {
                SIDE = side; double h = Math.Max(2, (2 + Level(f) * 30) * ends) * BarGrow(f); SIDE = 0;
                double bx = side < 0 ? cx - (i + 1) * (bw + gap) + gap / 2 : cx + i * (bw + gap) + gap / 2;
                if (kind == "frosted") { cv.GlobalAlpha = haloA; RrFill(bx - halo, floorY - h - halo, bw + 2 * halo, h + 2 * halo, (bw + 2 * halo) / 2, Paint.Solid(Rgba(col, 1))); cv.GlobalAlpha = 1; }
                else if (kind == "pillars") { cv.GlobalAlpha = haloA; MacBar("pillars", bx - halo / 2, floorY, bw + halo, h * 1.12, col, true); cv.GlobalAlpha = 1; }
                MacBar(kind, bx, floorY, bw, h, col, true);
            }
        }
    }
    void BarsInside(string kind)
    {
        cv.Save(); cv.Lighter = true;
        ClipDock();
        // Mac update, item 1: thin bars, 5 wide with 3 between, as the full-screen bars: as many as fit inside the
        // Dock (its length minus 20), centred; each bar's colour and height from its place along the row
        double inner = D.x1 - D.x0 - 20, bw = 5.0, gap = 3.0;
        int m = (int)Math.Floor((inner + gap) / (bw + gap));
        double x0 = D.x0 + 10 + (inner - (m * bw + (m - 1) * gap)) / 2;
        for (int i = 0; i < m; i++)
        {
            double f = m > 1 ? (double)i / (m - 1) : 0.5;
            double h = (2 + Level(f) * 38) * BarGrow(Math.Abs(f - 0.5) * 0.5);
            cv.GlobalAlpha = 0.3 * INF;
            MacBar(kind, x0 + i * (bw + gap), D.y1 - 2, bw, h, MacColour(0.3 + 0.4 * f), true);
        }
        cv.Restore(); cv.Restore();
    }
}
