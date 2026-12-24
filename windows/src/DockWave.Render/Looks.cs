// Dock Wave · the looks (Looks.swift on Windows), ported line for line from the Mac app, which took them from the
// look stills' own drawing code (renderer.html), so they keep their exact maths. Everything is drawn in "still
// space": the stills' units (a 47 pt Dock), top-left origin, the Dock lying along the bottom of the screen. Only
// three things come from outside: the live sound, the time, and the real Dock's size and place.
// On top of the Swift from the 2026-12-16 zip, the Mac changes listed in "Mac update 2026-12-16 (after the zip).md"
// are in: thin bars inside the Dock (item 1), the Flowy rim starting at the Dock's middle with its own corner
// radius (items 2 and 3), and no looks beside the Dock without 100 pt of room (item 6). They were ported from that
// description, before the fresh Swift arrived; each is marked "Mac update" below.
using System.Runtime.InteropServices;
using DockWave.Core;

namespace DockWave.Render;

/// A colour as the looks' colour maths uses it: 0...255 channels.
public readonly record struct C3(double R, double G, double B);

public sealed class Looks
{
    Canvas cv = new();
    struct Box { public double x0, x1, y0, y1, r; }
    Box D = new() { r = 14 }; double midY, t;
    C3[] MAC = { new(127, 212, 255), new(184, 146, 255), new(255, 143, 203) };
    double[] BANDS = Array.Empty<double>(), BL = Array.Empty<double>(), BR = Array.Empty<double>(); int SIDE;
    FrameState st = new();
    Affine @base = Affine.Identity; double dpr = 1; int canvasW = 1, canvasH = 1;
    double now;

    /// After a look is put away: forget what was showing, so it comes back as whatever is chosen then.
    public void Reset() { sw = new Switches { On = false }; }

    // MARK: sound
    double Band(double u)
    {
        var b = SIDE < 0 && BL.Length > 0 ? BL : SIDE > 0 && BR.Length > 0 ? BR : BANDS;
        if (b.Length == 0) return 0;
        double f = Math.Max(0, Math.Min(1, u)) * (b.Length - 1); int i = (int)Math.Floor(f), j = Math.Min(b.Length - 1, i + 1); double k = f - i;
        return b[i] * (1 - k) + b[j] * k;
    }
    double Level(double u) => Math.Max(0.03, Band(u));
    static double MeanOf(double[] a) { if (a.Length == 0) return 0; double s = 0; foreach (var v in a) s += v; return s / a.Length; }
    /// stereo: how loud one side is against the mix (1 = the same); the left side follows the left channel
    double SideGainOf(int side)
    {
        if (side == 0 || BL.Length == 0) return 1;
        double m = MeanOf(BANDS); if (m < 0.02) return 1;
        return Math.Max(0.35, Math.Min(1.65, MeanOf(side < 0 ? BL : BR) / m));
    }
    // the two sides' gains, worked out once a frame (the bands don't change within one; the waves ask at every point)
    double gainL = 1, gainR = 1;
    double SideGain(int side) => side == 0 ? 1 : side < 0 ? gainL : gainR;
    double Bass() => (Band(0) + Band(0.05) + Band(0.1)) / 3;

    // MARK: colour
    static double Rnd(double v) => Math.Round(v, MidpointRounding.AwayFromZero);
    C3 MacColour(double u)      // cool at the left, warm at the right
    {
        int n = MAC.Length; C3 a, b; double f;
        if (u < 0.5) { a = MAC[0]; b = MAC[Math.Min(1, n - 1)]; f = u * 2; }
        else { a = MAC[Math.Min(1, n - 1)]; b = MAC[Math.Min(2, n - 1)]; f = (u - 0.5) * 2; }
        return new C3(Rnd(a.R + (b.R - a.R) * f), Rnd(a.G + (b.G - a.G) * f), Rnd(a.B + (b.B - a.B) * f));
    }
    static RGBA Rgba(C3 c, double a) => RGBA.C255(c.R, c.G, c.B, a);
    static RGBA White(double a) => new(1, 1, 1, a);
    C3 Mac(int i) => MAC[Math.Min(i, MAC.Length - 1)];

    // MARK: beat pulses
    // Each beat sends a bump of energy travelling outwards. From the Dock's ends it starts at each end; from the
    // centre it starts in the middle, runs along the Dock's edge both ways and carries on out into the side
    // waves. `react` is a quick-moving level so the waves answer the music, not just flow.
    struct Pulse
    {
        public double born, k, at; public int side; public double w, sp, lift, glow, life; public C3 col; public bool local;
        // worked out once a frame from the time (UpdatePulses), as PulseEach used them: how far it has run, its
        // width term and its fade
        public double run, w2, fade;
    }
    readonly List<Pulse> pulses = new(); int lastBeat = -1; double react, silkPhase; double? lastT;
    static double MixN(double a, double b, double u) => a + (b - a) * u;
    // bass: a wide, slow, deep swell; middle: a medium pulse; treble: a narrow, quick, bright flicker
    Pulse NewPulse(double k, double at) =>
        new() { born = t, k = k, at = at, side = st.beatSide, w = MixN(64, 16, at), sp = MixN(560, 1050, at), lift = MixN(1.35, 0.35, at),
                glow = MixN(0.7, 1.25, at), life = MixN(0.9, 2.2, at), col = MacColour(Math.Min(1, at * 1.25)) };
    void UpdatePulses()
    {
        if (st.beat != lastBeat)
        {
            if (lastBeat >= 0)
            {
                double k = 0.3 + 0.75 * st.beatK;
                pulses.Add(NewPulse(k, st.beatAt));
                if (st.centre && !st.fs) { var q = NewPulse(k * 0.6, st.beatAt); q.local = true; pulses.Add(q); }
            }
            lastBeat = st.beat;
        }
        for (int i = pulses.Count - 1; i >= 0; i--)
            if (!(Math.Exp(-(t - pulses[i].born) * pulses[i].life) * pulses[i].k > 0.03)) pulses.RemoveAt(i);
        if (pulses.Count > 16) pulses.RemoveRange(0, pulses.Count - 16);
        foreach (ref var p in CollectionsMarshal.AsSpan(pulses))
        {
            double age = t - p.born;
            p.run = age * p.sp; p.w2 = 2 * p.w * p.w; p.fade = Math.Exp(-age * p.life);
        }
        double target = Math.Max(Math.Max(Bass(), Band(0.25) * 0.95), Math.Max(Math.Max(Band(0.45) * 0.95, Band(0.65) * 0.85), Band(0.8) * 0.7));
        react += (target - react) * (target > react ? 0.55 : 0.12);        // fast attack, gentle release
        double dt = lastT is double lt ? Math.Max(0, Math.Min(0.1, t - lt)) : 0; lastT = t;
        silkPhase += dt * (2.4 + 0.6 * react);
    }
    enum Use { Lift, Glow }
    double PulseEach(double d, in Pulse p)
    {
        double x = d - (p.local ? HalfDock() : 0) - p.run, a = -(x * x) / p.w2;
        // far from the pulse the bump is exactly 0 in doubles (Exp underflows below about −745): not worked out
        return a < -746 ? 0 : p.k * Math.Exp(a) * p.fade;
    }
    int CSIDE;      // which side is being drawn (-1 left, 1 right, 0 both): a pulse shows only on its own side
    bool OnSide(in Pulse p) => p.side == 0 || CSIDE == 0 || p.side == CSIDE;
    double PulseAt(double d, Use use = Use.Lift, double lo = 0, double hi = 1, bool sides = false, double minK = 0)
    {
        double e = 0;
        foreach (var p in CollectionsMarshal.AsSpan(pulses))
            if (p.at >= lo && p.at <= hi && p.k >= minK && (sides || !p.local) && OnSide(p)) e += PulseEach(d, p) * (use == Use.Lift ? p.lift : p.glow);
        return Math.Min(1.8, e);
    }
    /// distance along a side wave from where pulses start; in full screen a rounded distance (flat at the
    /// centre) makes the two halves meet smoothly
    double Along(double k) => st.fs ? Hypot(k, 42) - 42 : k + HalfDock();
    double HalfDock() => st.centre ? (D.x1 - D.x0) / 2 : 0;
    static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

    // MARK: shapes shared by the looks
    void RrFill(double x, double y, double w, double h, double r, in Paint p) =>
        cv.FillRoundRect(x, y, w, Math.Max(0, h), Math.Max(0, Math.Min(r, Math.Min(w / 2, h / 2))), p);
    void ClipDock() { cv.Save(); cv.ClipRoundRect(D.x0 + 2, D.y0 + 2, D.x1 - D.x0 - 4, D.y1 - D.y0 - 4, D.r - 2); }

    // reusable point buffers (the Swift builds fresh arrays; these only save the allocations)
    readonly List<(double X, double Y)> ptsBuf = new(), centreBuf = new(), topBuf = new(), bottomBuf = new(), rimPts = new(), rimPath = new();
    readonly List<(double X, double Y, double Th)> silkBuf = new();
    readonly List<double> rimS = new(), rimSwing = new();
    readonly (double X, double Y)[] line2 = new (double, double)[2];
    ReadOnlySpan<(double X, double Y)> Line(double x0, double y0, double x1, double y1) { line2[0] = (x0, y0); line2[1] = (x1, y1); return line2; }
    static ReadOnlySpan<(double X, double Y)> Pts(List<(double X, double Y)> l) => CollectionsMarshal.AsSpan(l);
    static readonly int[] Sides = { -1, 1 };
    static readonly (double w, double a)[] SiriStrokes = { (7.0, 0.16), (2.2, 0.85) }, EdgeStrokes = { (8.0, 0.14), (2.0, 0.7) };
    static readonly (double w, double k)[] RimStrokes = { (14.0, 0.12), (7.0, 0.28), (2.4, 1.0) };
    // filled afresh where they are used; kept only so a frame allocates nothing (the canvas copies a paint's stops)
    readonly (double, RGBA)[] rimStops = new (double, RGBA)[25], edgeStops = new (double, RGBA)[81];
    readonly (C3 col, double amp0, double fr, double ph, double lv, double sp, double lo, double hi)[] siriLayers = new (C3, double, double, double, double, double, double, double)[3];
    readonly (int side, double start)[] pieceBuf = new (int, double)[2];
    /// the side waves' pieces: full screen, one unbroken path from one end of the screen to the other; at the Dock,
    /// one path out of each end
    int Pieces()
    {
        if (st.fs) { pieceBuf[0] = (0, D.x0); return 1; }
        pieceBuf[0] = (-1, D.x0 + 1); pieceBuf[1] = (1, D.x1 - 1); return 2;
    }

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

    // MARK: glass inside the Dock: a blurred, upside-down reflection hanging from the top edge, and a fainter
    // refraction, bent further sideways and with its colours swapped
    C3[] reversedBuf = Array.Empty<C3>();
    void WithGlass(Action fn)
    {
        fn();
        if (!st.glass) return;
        // the glass picture is drawn in at 0.32 × INF, faded with everything else: at nothing it would add nothing,
        // so its passes are skipped (the first frame of a look's way in, and a calm fade's first frame)
        if (0.32 * INF * cv.Fade > 0)
        {
            var box = DockBoxRect();
            double hbx = Math.Floor(box.x / 2), hby = Math.Floor(box.y / 2), hbw = Math.Ceiling(box.w / 2) + 1, hbh = Math.Ceiling(box.h / 2) + 1;
            int gw = (int)Math.Ceiling(canvasW / 2.0), gh = (int)Math.Ceiling(canvasH / 2.0);
            var half = new Affine(@base.a / 2, @base.b / 2, @base.c / 2, @base.d / 2, @base.e / 2, @base.f / 2);
            int idx = cv.BeginGlass(gw, gh);
            double keepFade = cv.Fade; cv.Fade = 1;        // the picture is faded once, when it is drawn in
            if (reversedBuf.Length != MAC.Length) reversedBuf = new C3[MAC.Length];
            MAC.CopyTo(reversedBuf, 0); Array.Reverse(reversedBuf);
            for (int pass = 0; pass < 2; pass++)
            {
                var (k, dx, cols, alpha) = pass == 0 ? (0.34, Math.Sin(t * 0.6) * 1.5, MAC, 0.32) : (0.26, 2.5 + 1.5 * Math.Sin(t * 0.9), reversedBuf, 0.18);
                cv.SetTransform(half); cv.Translate(dx, D.y0 + k * D.y1); cv.Scale(1, -k); cv.GlobalAlpha = alpha / 0.32;
                var keepMAC = MAC; MAC = cols; fn(); MAC = keepMAC;
            }
            cv.GlobalAlpha = 1;
            cv.EndGlass(); cv.Fade = keepFade;
            cv.Save(); cv.SetTransform(Affine.Identity);
            cv.GlobalAlpha = 0.32 * INF; cv.Lighter = true;
            cv.DrawGlass(idx, hbx * 2, hby * 2, hbw * 2, hbh * 2, new System.Numerics.Vector2(gw, gh));
            cv.Restore();
        }
        // a soft sheen along the glass's top inner edge, brighter with the music
        ClipDock();
        var sh = Paint.Linear(0, D.y0, 0, D.y0 + (D.y1 - D.y0) * 0.45, (0, White((0.05 + 0.06 * Math.Min(1, st.loud * 1.5)) * INF)), (1, White(0)));
        cv.FillRect(D.x0, D.y0, D.x1 - D.x0, (D.y1 - D.y0) * 0.45, sh);
        cv.Restore();
    }
    (double x, double y, double w, double h) DockBoxRect()
    {
        Span<System.Numerics.Vector2> ps = stackalloc System.Numerics.Vector2[]
            { @base.Apply(D.x0, D.y0), @base.Apply(D.x1, D.y0), @base.Apply(D.x0, D.y1), @base.Apply(D.x1, D.y1) };
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in ps) { minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y); }
        double pad = 6 * dpr;
        double x = Math.Max(0, Math.Floor(minX - pad)), y = Math.Max(0, Math.Floor(minY - pad));
        return (x, y, Math.Min(canvasW - x, Math.Ceiling(maxX - x + pad)), Math.Min(canvasH - y, Math.Ceiling(maxY - y + pad)));
    }

    // MARK: one frame
    /// What a look's place is in the middle of: coming in or going (on/off), changing style, or crossfading the
    /// bottom light. Each change keeps what it changed from and when; it is cleared once its time is up.
    readonly record struct LookKeys(string Style, string BarLook, string WaveLook, string Inner);
    sealed class Switches
    {
        public bool? On; public double OnAt = -10;                 // showing last frame (null: first frame), and since when
        public LookKeys? Look;                                     // the look drawn last frame
        public (LookKeys From, double At)? Swap;                   // a style change in progress (1.1 s)
        public string? Inner;                                      // the bottom light drawn last frame
        public (string From, double At)? InnerFade;                // a bottom-light crossfade in progress (0.5 s)
    }
    Switches sw = new();
    static bool SameLook(LookKeys a, LookKeys b) =>
        a.Style == "bars" ? b.Style == "bars" && a.BarLook == b.BarLook : b.Style != "bars" && a.WaveLook == b.WaveLook;
    static LookKeys KeysOf(FrameState s) => new(s.style, s.barLook, s.waveLook, s.inner);

    /// Draws one frame of `s` into `canvas`. `dpr` is device pixels per DIP; viewW/viewH the view's size in DIPs.
    public void Frame(FrameState s, Canvas canvas, double dpr, double viewW, double viewH, double now)
    {
        cv = canvas;
        st = s; BANDS = s.bands; BL = s.bandsL; BR = s.bandsR; t = s.t; if (s.colours.Length > 0) MAC = ColoursOf(s.colours);
        gainL = SideGainOf(-1); gainR = SideGainOf(1);
        this.dpr = dpr; this.now = now;
        canvasW = (int)Math.Round(viewW * dpr); canvasH = (int)Math.Round(viewH * dpr);
        if (!s.show) return;
        UpdatePulses();
        // each view draws one place (the Dock, or the screen's bottom edge); `on` says whether its look shows
        if (sw.On is bool w && s.on != w) sw.OnAt = now;
        sw.On = s.on;
        double p = now - sw.OnAt;
        Transition? tr = null;
        // the box stays while the looks fade or leave: it's the taskbar's own background here (Zoke, 2026-12-18)
        if (s.backdrop && !s.fs) Backdrop(s);
        if (!s.on) { sw.Look = null; return; }
        if (s.fs && p < 0.75) tr = new Transition(Dir.Into, Clamp01(p / 0.75), TKind.Arrive);
        else if (!s.fs && p < 0.4) tr = new Transition(Dir.Into, Clamp01(p / 0.38), TKind.Arrive);
        // changing look: the old one goes its own way, then the new one comes in its own way
        if (sw.Inner is string n && s.inner != n) sw.InnerFade = (n, now);
        sw.Inner = s.inner;
        if (sw.InnerFade is { } f && (f.From == s.inner || now - f.At >= 0.5)) sw.InnerFade = null;
        var keys = KeysOf(s);
        if (sw.Look is LookKeys last && !SameLook(keys, last)) sw.Swap = (last, now);
        sw.Look = keys;
        if (sw.Swap is { } sp)
        {
            double q = now - sp.At;
            if (q >= 1.1) sw.Swap = null;
            else
            {
                if (q < 0.4)
                {
                    var old = s.Clone(); old.style = sp.From.Style; old.barLook = sp.From.BarLook; old.waveLook = sp.From.WaveLook; old.inner = sp.From.Inner;
                    DrawLooks(old, new Transition(Dir.Out, q / 0.4, TKind.Swap));
                }
                tr ??= new Transition(Dir.Into, Clamp01((q - 0.25) / 0.75), TKind.Swap);
            }
        }
        DrawLooks(s, tr);
        st = s;
    }
    C3[] colBuf = Array.Empty<C3>();
    C3[] ColoursOf(double[][] cs)
    {
        if (colBuf.Length != cs.Length) colBuf = new C3[cs.Length];
        for (int i = 0; i < cs.Length; i++) { var c = cs[i]; colBuf[i] = new C3(c.Length > 0 ? c[0] : 0, c.Length > 1 ? c[1] : 0, c.Length > 2 ? c[2] : 0); }
        return colBuf;
    }

    // Each kind of look has its own way in and out (tr: null when settled):
    //   waves at the Dock grow out of its ends; bars grow up from the floor, the middle first;
    //   full screen arriving: a bright point at the centre shoots out to both ends, drawing the wave behind it
    enum Dir { Into, Out }
    enum TKind { Arrive, Swap }
    readonly record struct Transition(Dir Dir, double U, TKind Kind);
    Transition? TR;
    static double Clamp01(double v) => Math.Max(0, Math.Min(1, v));
    static double EaseOut(double u) => 1 - Math.Pow(1 - u, 3);
    static double EaseIn(double u) => u * u * u;
    static double EaseInOut(double u) => u < 0.5 ? 4 * u * u * u : 1 - Math.Pow(-2 * u + 2, 3) / 2;
    /// how tall a bar is during a switch; f = its distance from the middle (0) to the far end (1)
    double BarGrow(double f)
    {
        if (TR is not Transition tr) return 1;
        if (tr.Dir == Dir.Into) return EaseOut(Clamp01(tr.U * 1.7 - f * 0.7));
        if (st.fs) return 1;
        return 1 - EaseInOut(Clamp01(tr.U * 1.4 - (1 - f) * 0.4));
    }
    /// the light along the bottom edge, crossfading for half a second when it is changed: one or two parts in
    /// `innerParts`, each a look ("edge": the thin line, else the flowy rim) and its share
    readonly (string look, double k)[] innerParts = new (string, double)[2];
    int InnerParts(FrameState s)
    {
        if (sw.InnerFade is { } f) { double u = EaseInOut((now - f.At) / 0.5); innerParts[0] = (f.From, 1 - u); innerParts[1] = (s.inner, u); return 2; }
        innerParts[0] = (s.inner, 1.0); return 1;
    }
    // one part of the bottom light at its share, and the bars inside the Dock: made once, as the glass draws each of
    // them three times a frame (partLook, partK and barKind say which)
    string partLook = "rim", barKind = "frosted"; double partK = 1;
    readonly Action innerPart, barsInside;
    public Looks()
    {
        innerPart = () => { double keep = INF; INF *= partK; if (partLook == "edge") EdgeLight(); else RimFlow(); INF = keep; };
        barsInside = () => BarsInside(barKind);
    }
    /// Windows: the Dock box itself (A3, Windows look W1: the taskbar's fill with a 1 px outline in its top-line
    /// colour, on the box's 8 px corners), under every look, for a taskbar that TranslucentTB has cleared. Always
    /// solid: it doesn't fade with the music (alpha) or when the looks come, go or swap.
    void Backdrop(FrameState s)
    {
        double k = s.scale;
        var m = new Affine(dpr, 0, 0, dpr, 0, 0).Translated(-s.ox, -s.oy).Multiplied(EdgeTurn(s)).Scaled(k, k);
        cv.SetTransform(m); cv.Fade = 1;
        // it starts at the taskbar's top, not above it, so it never lies over the windows (the looks still may)
        double cut = Math.Max(0, Math.Min(s.backdropCut, s.thick / 2));
        double x0 = s.x0 / k, w = s.len / k, y0 = (s.T - s.y0 - s.thick + cut) / k, h = (s.thick - cut) / k, r = s.radius / k;
        double px = 1 / (dpr * k);
        var f = s.backdropFill; var l = s.backdropLine;
        cv.FillRoundRect(x0, y0, w, h, r, Paint.Solid(RGBA.C255(f[0], f[1], f[2], 1)));
        cv.StrokeRoundRect(x0 + px / 2, y0 + px / 2, w - px, h - px, Math.Max(0, r - px / 2), px, Paint.Solid(RGBA.C255(l[0], l[1], l[2], 1)));
    }

    /// Still space lies along the bottom: x along the edge, y down to T at the screen's edge. This turns it onto the
    /// window for the Dock's (the taskbar's) edge. Windows: "top" is the bottom flipped, and "right" mirrors "left"
    /// (the Mac turned it the other way round), so on both sides x runs down the screen, as it runs right on the
    /// bottom and top (Zoke, 2026-12-18: the same look on every side).
    static Affine EdgeTurn(FrameState s) => s.edge switch
    {
        "left" => new Affine(0, 1, -1, 0, s.W, 0),       // window (W - y, x)
        "right" => new Affine(0, 1, 1, 0, 0, 0),         // window (y, x)
        "top" => new Affine(1, 0, 0, -1, 0, s.H),        // window (x, H - y)
        _ => Affine.Identity,
    };

    void DrawLooks(FrameState s, Transition? tr)
    {
        CSIDE = 0;
        // with a box under the looks the window stays fully opaque (the box is solid), so the music's fade (alpha) is
        // put on the looks themselves instead
        double layer = s.backdrop ? Clamp01(s.alpha) : 1;
        st = s; TR = tr; REV = 1; INF = 1; FRONT = 1; SPARK_IN = 1; cv.Fade = layer;
        // window points -> device pixels, then the Dock's edge (still space lies along the bottom), then still units
        double k = s.scale;
        var edge = EdgeTurn(s);
        D = new Box { x0 = s.x0 / k, x1 = (s.x0 + s.len) / k, y0 = (s.T - s.y0 - s.thick) / k, y1 = (s.T - s.y0) / k, r = s.radius / k };
        if (s.fs) { double c = (D.x0 + D.x1) / 2; D.x0 = c; D.x1 = c; }
        midY = (D.y0 + D.y1) / 2;
        var m = new Affine(dpr, 0, 0, dpr, 0, 0).Translated(-s.ox, -s.oy).Multiplied(edge).Scaled(k, k);
        if (tr is Transition t1 && s.calm)
        {
            // calm (Windows "Animation effects" off, the Mac's Reduce Motion): no growing, sparks or sinking; the
            // look just fades in or out where it is
            TR = null;
            cv.Fade = layer * (t1.Dir == Dir.Into ? EaseInOut(Clamp01(t1.U)) : 1 - EaseInOut(Clamp01(t1.U)));
        }
        else if (tr is Transition t2)
        {
            // in still units: dy moves the look down
            bool wave = s.style != "bars";
            double dy = 0;
            if (!s.fs)
            {
                // at the Dock: waves grow out of the Dock's ends (and draw back into them when swapped away); bars
                // rise from the middle (and sink when swapped away)
                REV = t2.Dir == Dir.Into ? EaseOut(t2.U) : 1 - EaseInOut(t2.U);
            }
            else if (t2.Dir == Dir.Out)
            {
                // full screen, swapped away: the old look sinks off the bottom
                dy = 120 / k * EaseIn(Clamp01(t2.U));
            }
            else
            {
                // full screen arriving: the spark grows in, then shoots out to both ends drawing the wave
                if (wave) { SPARK_IN = EaseOut(Clamp01(t2.U / 0.22)); FRONT = EaseInOut(Clamp01((t2.U - 0.26) / 0.74)); INF = Clamp01((t2.U - 0.2) * 1.6); }
            }
            m = m.Translated(0, dy);
        }
        @base = m;
        cv.SetTransform(@base);
        bool outside = s.fs ? (s.style == "bars" || s.fsSides) : s.outside, inn = s.inside && !s.fs;
        if (!s.fs)
        {
            // Mac update, item 6: the looks beside the Dock need room; none when less than 100 pt lies between the
            // Dock and the screen's edge on either side (x0 and len run along the window, which spans the screen)
            double along = s.edge is "bottom" or "top" ? s.W : s.H;
            // (Windows, keepSides: the apps box always keeps its side waves, and the tray box with the icons aligned
            // left; cut off by the screen's edge; Zoke, 2026-12-18)
            if (!s.keepSides && Math.Min(s.x0, along - (s.x0 + s.len)) < 100) outside = false;
        }
        void InDock(Action fn)
        {
            cv.Save(); cv.ClipRoundRect(D.x0 + 1, D.y0 + 1, D.x1 - D.x0 - 2, D.y1 - D.y0 - 2, D.r - 1);
            INF = REV < 1 ? EaseInOut(REV) : 1;
            WithGlass(fn); cv.Restore();
        }
        if (s.style == "bars")
        {
            if (outside) BarsOutside(s.barLook);
            if (inn) { barKind = s.barLook; InDock(barsInside); }
        }
        else
        {
            if (outside) { if (s.waveLook == "silk") SilkSide(); else SiriSide(); }
            if (inn) { int n = InnerParts(s); for (int i = 0; i < n; i++) { (partLook, partK) = innerParts[i]; InDock(innerPart); } }
            if (s.fs && s.fsLight)
            {
                // the screen's whole edge on the taskbar's side stands in for the Dock's bottom edge
                D = new Box { x0 = 0, x1 = (s.edge is "bottom" or "top" ? s.W : s.H) / k, y0 = s.T / k - 47, y1 = s.T / k + 1.5, r = 3 };
                int n = InnerParts(s); for (int i = 0; i < n; i++) { (partLook, partK) = innerParts[i]; innerPart(); }
            }
        }
    }
}
