// Dock Wave · the wave looks (Looks.swift's waves, stills 15, 16, 17, and the flowy rim of still 14).
// Needs: Looks.cs (sound, colour, pulses, shared shapes, point buffers), Canvas. Gives the wave drawing that
// Looks.Frame calls.
using System.Runtime.InteropServices;
using DockWave.Core;

namespace DockWave.Render;

public sealed partial class Looks
{
    // MARK: waves (stills 15, 16, 17; the flowy rim of still 14 in the new light)
    double Envelope(double k, double len)
    {
        double u = k / len;
        if (st.fs) return Math.Pow(Math.Max(0, 1 - u * u), 1.6);
        double e = Math.Min(1, k / 26); return Math.Pow(Math.Max(0, 1 - u), 1.6) * (e * e * (3 - 2 * e));
    }
    double REV = 1;        // how far a look has grown in or out at the Dock (0...1)
    // while a look comes in or goes at the Dock, its side waves are shorter and lower: they grow out of the
    // Dock's ends and shrink back into them
    double GrowLen() => st.fs ? st.reachW : 300 * (0.06 + 0.94 * EaseOut(REV));
    double GrowAmp() => st.fs ? 0.6 : Math.Pow(REV, 0.8);
    double GrowFade() => st.fs ? 1 : Clamp01(REV * 2.2);
    double INF = 1;        // how far the light inside the Dock has faded in (0...1)
    double FRONT = 1;      // full screen arriving: how far the wave has been drawn out from the centre (0...1)
    double SPARK_IN = 1;   // the spark's own ease-in (size and brightness)
    double FrontLen(double len) => len * FRONT;
    double FrontGain(double k, double len) => FRONT >= 1 ? 1 : Math.Pow(Clamp01((FrontLen(len) - k) / 110), 1.5);
    void FrontSparks(double start, double len)
    {
        if (FRONT >= 1) return;
        double L = FrontLen(len), fade = (1 - FRONT * FRONT) * SPARK_IN, rad = 16 * (0.15 + 0.85 * SPARK_IN);
        cv.Save(); cv.Lighter = true;
        for (int q = 0; q < 2; q++)
        {
            double x = q == 0 ? start - L : start + L;
            double a35 = Rnd(200 * fade) / 255;
            cv.FillRect(x - rad, midY - rad, rad * 2, rad * 2, Paint.Radial(x, midY, rad, (0, White(0.95 * fade)), (0.35, Rgba(MAC[0], a35)), (1, Rgba(Mac(1), 0))));
            // a short bright streak trailing back toward the centre
            cv.StrokePolyline(Line(x, midY, start, midY), 1.6,
                              Paint.Linear(x, 0, start, 0, (0, White(0.6 * fade)), (Math.Min(1, 60 / Math.Max(1, L)), White(0))));
        }
        cv.Restore();
    }
    void SiriSide()
    {
        cv.Save(); cv.Lighter = true;
        double len = GrowLen();
        var layers = siriLayers;
        layers[0] = (MAC[0], 22, 0.050, 0.0, Band(0.08), 2.6, 0, 0.3); layers[1] = (Mac(1), 17, 0.067, 1.7, Band(0.4), 3.3, 0.25, 0.65);
        layers[2] = (Mac(2), 13, 0.083, 3.1, Band(0.75), 4.0, 0.55, 1);
        int nPieces = Pieces();
        for (int pi = 0; pi < nPieces; pi++)
        {
            var pc = pieceBuf[pi];
            var wp = Place(siriPts[pi], len, st.fs ? FrontLen(len) : 0, pc.side);
            for (int j = 0; j < layers.Length; j++)
            {
                var (col, amp0, fr, ph, lv, sp, lo, hi) = layers[j];
                double amp = amp0 * (0.3 + 1.15 * Math.Max(lv, react * 0.75)) * GrowAmp();
                double breathe = 0.55 + 0.45 * Math.Sin(t * sp * 0.55 + ph * 2);      // full screen: the same at every point
                var waveSin = st.fs ? wp.LayerSin(j, fr, ph) : null;
                var gr = st.fs
                    ? Paint.Linear(pc.start - len, 0, pc.start + len, 0, (0, Rgba(col, 0)), (0.5, Rgba(col, 1)), (1, Rgba(col, 0)))
                    : Paint.Linear(pc.start, 0, pc.start + pc.side * len, 0, (0, Rgba(col, 1)), (1, Rgba(col, 0)));
                var pts = ptsBuf; pts.Clear();
                // each point at distance k from where the piece starts (full screen: both ways from the middle)
                for (int i = 0; i < wp.N; i++)
                {
                    double k = wp.K[i]; int side = wp.Sides[i];
                    double d = st.fs ? wp.Along[i] : Along(k);
                    double wv = st.fs ? waveSin![i] * breathe : Math.Sin(d * fr + ph + side - t * sp);
                    CSIDE = side;
                    double y = midY + wv * amp * SideBlendAt(wp, i, side) * (1 + 1.5 * PulseAt(d, Use.Lift, lo, hi, true)) * wp.Env[i] * (st.fs ? FrontGain(k, len) : 1);
                    pts.Add((pc.start + wp.X[i], y));
                }
                foreach (var (w, a) in SiriStrokes)
                {
                    cv.GlobalAlpha = a * GrowFade();
                    cv.StrokePolyline(Pts(pts), w, gr);
                }
            }
            if (st.fs) FrontSparks(pc.start, len);
        }
        cv.Restore();
    }
    static double Smooth(double u) => u * u * (3 - 2 * u);

    /// One side-wave piece's points, and the parts of each point's sums that depend only on its place along the wave,
    /// not on the sound or the time: the envelope, the stereo blend's weight, the ribbon's taper, and (full screen)
    /// where it runs and its sines. They are worked out again only when the piece's length, reach or side changes (a
    /// look coming in or going), so a settled look doesn't redo the same powers and sines every frame. The sums and
    /// their order are the ones the looks had inline, so every value comes out the same.
    sealed class WavePoints
    {
        public bool Fs; public double Len = double.NaN, L; public int Side, N;
        public double[] X = Array.Empty<double>(), K = Array.Empty<double>(), Along = Array.Empty<double>(), Env = Array.Empty<double>(),
                        Sm = Array.Empty<double>(), Taper = Array.Empty<double>(), Tail = Array.Empty<double>(),
                        SinMain = Array.Empty<double>(), SinShimmer = Array.Empty<double>();
        public int[] Sides = Array.Empty<int>();
        readonly double[][] layer = { Array.Empty<double>(), Array.Empty<double>(), Array.Empty<double>() };
        readonly bool[] layerDone = new bool[3];
        public void Resize(int n)
        {
            N = n; Array.Clear(layerDone);
            if (X.Length >= n) return;
            X = new double[n]; K = new double[n]; Along = new double[n]; Env = new double[n]; Sm = new double[n];
            Taper = new double[n]; Tail = new double[n]; SinMain = new double[n]; SinShimmer = new double[n]; Sides = new int[n];
        }
        /// full screen: the layered light's own sine at each point (its frequency and phase never change)
        public double[] LayerSin(int j, double fr, double ph)
        {
            if (layerDone[j]) return layer[j];
            if (layer[j].Length < N) layer[j] = new double[X.Length];
            for (int i = 0; i < N; i++) layer[j][i] = Math.Sin(Sides[i] * K[i] * fr + ph);
            layerDone[j] = true;
            return layer[j];
        }
    }
    readonly WavePoints[] siriPts = { new(), new() }, silkPts = { new(), new() };
    /// `w` laid out for a piece `len` long (full screen: reaching L each way from the middle; at the Dock: running
    /// out on `side`), every 1.5 along it, as the looks step
    WavePoints Place(WavePoints w, double len, double L, int side)
    {
        if (w.Fs == st.fs && w.Len == len && w.L == L && w.Side == side) return w;
        w.Fs = st.fs; w.Len = len; w.L = L; w.Side = side;
        int n = 0;
        if (st.fs) { double x = -L; while (x <= L) { n++; x += 1.5; } }
        else { double k = 0; while (k <= len) { n++; k += 1.5; } }
        w.Resize(n);
        int i = 0;
        if (st.fs) { double x = -L; while (x <= L) { PlacePoint(w, i++, x, Math.Abs(x), x < 0 ? -1 : 1, len); x += 1.5; } }
        else { double k = 0; while (k <= len) { PlacePoint(w, i++, side * k, k, side, len); k += 1.5; } }
        return w;
    }
    void PlacePoint(WavePoints w, int i, double x, double k, int side, double len)
    {
        w.X[i] = x; w.K[i] = k; w.Sides[i] = side;
        w.Along[i] = st.fs ? Along(k) : 0;      // at the Dock it moves with the Dock's middle: worked out each frame
        w.Env[i] = Envelope(k, len);
        double sw = Math.Max(0, Math.Min(1, 0.5 + side * k / (len * 0.35)));      // the stereo blend's weight
        w.Sm[i] = sw * sw * (3 - 2 * sw);
        w.Taper[i] = 1 + 9 * Math.Pow(Math.Max(0, st.fs ? 1 - Math.Pow(k / len, 2) : 1 - k / len), 1.4);
        w.Tail[i] = 0.15 + 0.85 * Smooth(Math.Min(1, k / 18));
        w.SinMain[i] = Math.Sin(side * k * 0.058); w.SinShimmer[i] = Math.Sin(side * k * 0.21);
    }
    /// The stereo blend at a laid-out point. Full screen: one wave across the screen, blending from the left channel
    /// to the right across the middle (the point's weight is w.Sm); at the Dock, each side follows its own channel.
    double SideBlendAt(WavePoints w, int i, int side) => st.fs ? gainL * (1 - w.Sm[i]) + gainR * w.Sm[i] : SideGain(side);
    void SilkSide()
    {
        cv.Save(); cv.Lighter = true;
        double len = GrowLen(), amp = 20 * (0.3 + 1.3 * react) * GrowAmp(), fat = (0.85 + 0.65 * react) * (st.fs ? 1 : 0.4 + 0.6 * REV);
        // full screen: the parts of the swing and the shimmer that are the same at every point, worked out once
        double breathe = 0.55 + 0.45 * Math.Sin(silkPhase * 0.6), flicker = Math.Sin(t * 9);
        int nPieces = Pieces();
        C3 m0 = MAC[0], m1 = Mac(1), m2 = Mac(2);
        for (int pi = 0; pi < nPieces; pi++)
        {
            var pc = pieceBuf[pi];
            var wp = Place(silkPts[pi], len, st.fs ? Math.Max(1.5, FrontLen(len)) : 0, pc.side);
            var pts = silkBuf; pts.Clear();
            // each point of the ribbon at distance k from where it starts: x, centre y, thickness
            for (int i = 0; i < wp.N; i++)
            {
                double k = wp.K[i]; int side = wp.Sides[i];
                double d = st.fs ? wp.Along[i] : Along(k);
                double main = st.fs ? wp.SinMain[i] * breathe : Math.Sin(d * 0.058 + side - silkPhase);
                double shimmer = st.fs ? wp.SinShimmer[i] * flicker : Math.Sin(d * 0.21 - t * 9);
                double fg = st.fs ? FrontGain(k, len) : 1;
                CSIDE = side;
                double y = midY + (main * amp * SideBlendAt(wp, i, side) * (1 + 1.1 * PulseAt(d, Use.Lift, 0, 0.45, true)) + shimmer * 2.4 * PulseAt(d, Use.Glow, 0.45, 1, true)) * wp.Env[i] * fg;
                // the ribbon tapers in where it leaves the Dock, so it has no flat end there
                double th = wp.Taper[i] * fat * (1 + 0.55 * PulseAt(d, Use.Lift, 0, 1, true)) * (st.fs ? 0.25 + 0.75 * fg : wp.Tail[i]);
                pts.Add((pc.start + wp.X[i], y, th));
            }
            Paint gr, gl;
            if (st.fs)
            {
                gr = Paint.Linear(pc.start - len, 0, pc.start + len, 0, (0, Rgba(m2, 0)), (0.275, Rgba(m1, 0x99 / 255.0)), (0.5, Rgba(m0, 0xcc / 255.0)), (0.725, Rgba(m1, 0x99 / 255.0)), (1, Rgba(m2, 0)));
                gl = Paint.Linear(pc.start - len * 0.7, 0, pc.start + len * 0.7, 0, (0, White(0)), (0.5, White(0xcc / 255.0)), (1, White(0)));
            }
            else
            {
                gr = Paint.Linear(pc.start, 0, pc.start + pc.side * len, 0, (0, Rgba(m0, 0xcc / 255.0)), (0.45, Rgba(m1, 0x99 / 255.0)), (1, Rgba(m2, 0)));
                gl = Paint.Linear(pc.start, 0, pc.start + pc.side * len * 0.7, 0, (0, White(0xcc / 255.0)), (1, White(0)));
            }
            var centre = centreBuf; centre.Clear(); topBuf.Clear(); bottomBuf.Clear();
            foreach (var (x, y, th) in CollectionsMarshal.AsSpan(pts)) { centre.Add((x, y)); topBuf.Add((x, y - th / 2)); bottomBuf.Add((x, y + th / 2)); }
            // the glow: a faint wide stroke along the ribbon's centre line (not around its outline)
            double fade = GrowFade();
            cv.GlobalAlpha = 0.16 * fade; cv.StrokePolyline(Pts(centre), 16, gr);
            // the ribbon itself
            cv.GlobalAlpha = fade;
            cv.FillRibbon(Pts(topBuf), Pts(bottomBuf), gr);
            // a lighter core line
            cv.StrokePolyline(Pts(centre), 1.2, gl);
            cv.GlobalAlpha = 1;
            if (st.fs) FrontSparks(pc.start, len);
        }
        cv.Restore();
    }
    void RimFlow()
    {
        cv.Save(); cv.Lighter = true;
        // the line runs 3 inside the Dock's edge. On the Mac (update item 3) it turns the bottom corners on its own soft
        // curve, min(height × 0.34, 20) − 3; on Windows it follows the box's own 8 px corners, 3 in (Zoke, 2026-12-16:
        // so it wraps round the box drawn under it). The full-screen look keeps the Mac's curve.
        double ins = 3.0, r = st.fs ? Math.Max(2, Math.Min(st.thick * 0.34, 20) / st.scale - ins) : Math.Max(2, D.r - ins),
               yb = D.y1 - ins, xa = D.x0 + ins, xb = D.x1 - ins;
        var pts = rimPts; pts.Clear();
        var swing = rimSwing; swing.Clear();      // how much each point may swing (Mac update, item 2)
        if (st.fs) { double x = D.x0; while (x <= D.x1) { pts.Add((x, yb)); swing.Add(1); x += 2; } }
        else
        {
            // Mac update, item 2: the line starts up each side, at the height where the side waves leave the Dock (its
            // middle), and runs straight down without swinging; the swing eases in round the corner
            int nv = 0; while (midY + nv * 2 < yb - r - 1e-6) nv++;
            for (int i = 0; i < nv; i++) { pts.Add((xa, midY + i * 2)); swing.Add(0); }
            double a = Math.PI; while (a >= Math.PI / 2 - 1e-6) { pts.Add((xa + r + Math.Cos(a) * r, yb - r + Math.Sin(a) * r)); swing.Add(Smooth(Clamp01((Math.PI - a) / (Math.PI / 2)))); a -= 0.06; }
            double x = xa + r; while (x <= xb - r) { pts.Add((x, yb)); swing.Add(1); x += 2; }
            a = Math.PI / 2; while (a >= -1e-6) { pts.Add((xb - r + Math.Cos(a) * r, yb - r + Math.Sin(a) * r)); swing.Add(Smooth(Clamp01(a / (Math.PI / 2)))); a -= 0.06; }
            for (int i = nv - 1; i >= 0; i--) { pts.Add((xb, midY + i * 2)); swing.Add(0); }
        }
        if (!(pts.Count > 1)) { cv.Restore(); return; }
        double L = 0; var s = rimS; s.Clear(); s.Add(0);
        for (int i = 1; i < pts.Count; i++) { L += Hypot(pts[i].X - pts[i - 1].X, pts[i].Y - pts[i - 1].Y); s.Add(L); }
        // the swells start in the middle and travel out to both ends, carrying on into the side waves
        static double DcOf(double u) => Math.Abs(u - 0.5) * 2;
        double Lit(double u)
        {
            double dc = DcOf(u);
            return Math.Min(1, 0.18 + 0.82 * Math.Pow(0.5 + 0.5 * Math.Sin(dc * Math.PI * 2.2 - t * 1.6), 3) * (0.7 + 0.3 * Math.Cos(dc * Math.PI * 0.5)) * (0.7 + 0.45 * Band(u)));
        }
        double ripple = 1.2 * (0.7 + 0.35 * react);     // the rim answers the music gently; the side waves carry the rest
        double mid = (D.x0 + D.x1) / 2, half = (D.x1 - D.x0) / 2;
        double Dist(double x) => st.centre ? Math.Abs(x - mid) : half - Math.Abs(x - mid);
        // only the stronger low and middle beats run along the rim (as with the edge light's sparks), not every note
        double RimPulse(double x, Use use = Use.Lift)
        {
            CSIDE = x < mid ? -1 : 1; double v = PulseAt(Dist(x), use, 0, 0.5, minK: 0.65) * (st.centre ? 1 : 0.7); CSIDE = 0; return v;
        }
        var path = rimPath; path.Clear();
        for (int i = 0; i < pts.Count; i += 2)
        {
            double u = s[i] / L, pp = RimPulse(pts[i].X);
            double dc = DcOf(u);
            double wob = i > 0 ? (Math.Sin(dc * Math.PI * 4.5 - t * 2.2) * ripple * (1 + 1.2 * pp) - pp * 2.2) * swing[i] : 0;
            path.Add(i > 0 ? (pts[i].X, pts[i].Y + wob) : (pts[i].X, pts[i].Y));
        }
        foreach (var (w, k) in RimStrokes)
        {
            var stops = rimStops;
            for (int j = 0; j <= 24; j++)
            {
                double u = j / 24.0; var c = MacColour(u);
                double a = Math.Min(1, Lit(u) + 0.45 * RimPulse(D.x0 + u * (D.x1 - D.x0), Use.Glow)) * k * INF;
                stops[j] = (u, Rgba(c, Math.Max(0, Math.Min(1, a))));
            }
            cv.StrokePolyline(Pts(path), w, Paint.Linear(D.x0, 0, D.x1, 0, stops));
        }
        cv.Restore();
    }
    void EdgeLight()
    {
        cv.Save(); cv.Lighter = true;
        double y = D.y1 - 4, x0 = D.x0 + D.r * 0.8, x1 = D.x1 - D.r * 0.8;
        var stops = edgeStops;
        double mx = (D.x0 + D.x1) / 2, hf = (D.x1 - D.x0) / 2;
        for (int i = 0; i <= 80; i++)
        {
            double u = i / 80.0, x = D.x0 + u * (D.x1 - D.x0);
            CSIDE = x < mx ? -1 : 1;
            double pp = (st.centre ? PulseAt(Math.Abs(x - mx), Use.Glow, 0, 0.5) : PulseAt(hf - Math.Abs(x - mx), Use.Glow, 0, 0.5) * 0.6) * 0.4;
            CSIDE = 0;
            double a = Math.Min(0.6, 0.08 + 0.35 * react * (0.85 + 0.15 * Math.Sin(Math.Abs(u - 0.5) * 6 - t * 1.5)) + 0.35 * pp);
            stops[i] = (u, Rgba(MacColour(u), Math.Max(0, a)));
        }
        var gr = Paint.Linear(x0, 0, x1, 0, stops);
        foreach (var (w, a) in EdgeStrokes) { cv.GlobalAlpha = a * INF; cv.StrokePolyline(Line(x0, y, x1, y), w, gr); }
        // each beat pulse as a bright spark running along the edge (out from the centre, or in from the ends)
        foreach (var p in CollectionsMarshal.AsSpan(pulses))
        {
            if (p.local || p.at > 0.5 || p.k < 0.65) continue;      // sparks only for the stronger low and middle notes
            double age = t - p.born, travelled = age * p.sp, fade = Math.Exp(-age * p.life) * p.k * p.glow * 0.45;
            if (fade < 0.03) continue;
            double xa = st.centre ? mx - travelled : D.x0 + travelled * 0.6, xb = st.centre ? mx + travelled : D.x1 - travelled * 0.6;
            for (int q = 0; q < 2; q++)
            {
                double x = q == 0 ? xa : xb;
                if (p.side != 0 && (x < mx ? -1 : 1) != p.side) continue;      // a one-side note's spark runs on its side only
                if (x < x0 - 4 || x > x1 + 4 || (!st.centre && Math.Abs(x - mx) < 4)) continue;
                var c = p.col; double half = p.w * 1.15;
                var sp = Paint.Linear(x - half, 0, x + half, 0, (0, Rgba(c, 0)), (0.5, Rgba(c, Math.Min(1, fade))), (1, Rgba(c, 0)));
                cv.GlobalAlpha = 0.45 * INF; cv.StrokePolyline(Line(x - half, y, x + half, y), MixN(12, 6, p.at), sp);
                cv.GlobalAlpha = 1.0 * INF; cv.StrokePolyline(Line(x - half, y, x + half, y), MixN(3.5, 2, p.at), sp);
                double hr = MixN(9, 5, p.at);
                cv.GlobalAlpha = INF;
                cv.FillRect(x - hr, y - hr, hr * 2, hr * 2, Paint.Radial(x, y, hr, (0, White(Math.Min(1, fade * 0.5))), (1, White(0))));
            }
        }
        cv.Restore();
    }
}
