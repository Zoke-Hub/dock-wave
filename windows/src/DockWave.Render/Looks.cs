// Dock Wave · the looks (Looks.swift on Windows), ported line for line from the Mac app, which took them from the
// look stills' own drawing code (renderer.html), so they keep their exact maths. Everything is drawn in "still
// space": the stills' units (a 47 pt Dock), top-left origin, the Dock lying along the bottom of the screen. Only
// three things come from outside: the live sound, the time, and the real Dock's size and place.
// On top of the Swift from the 2026-12-16 zip, the Mac changes listed in "Mac update 2026-12-16 (after the zip).md"
// are in: thin bars inside the Dock (item 1), the Flowy rim starting at the Dock's middle with its own corner
// radius (items 2 and 3), and no looks beside the Dock without 100 pt of room (item 6). They were ported from that
// description, before the fresh Swift arrived; each is marked "Mac update" below.
// This file holds the shared parts (sound, colour, beat pulses, shapes), the glass and Frame; the bars are in
// LooksBars.cs, the waves in LooksWaves.cs. Needs: Canvas.cs, FrameState (Core). Gives: Looks.Frame, Looks.Reset, C3.
using System.Runtime.InteropServices;
using DockWave.Core;

namespace DockWave.Render;

/// A colour as the looks' colour maths uses it: 0...255 channels.
public readonly record struct C3(double R, double G, double B);

public sealed partial class Looks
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
