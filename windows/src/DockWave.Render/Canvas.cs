// Dock Wave · a small 2D canvas that records shapes for the Direct3D renderer (Canvas.swift on Windows).
// It mirrors the parts of the HTML canvas the looks were written for (transforms, global alpha, additive
// "lighter" light, linear and radial gradients, round-cornered clips, round-capped strokes), so the looks
// could be ported line for line and keep their exact maths. Shapes are tessellated here, on the CPU, into
// device-pixel triangles; the GPU fills them, works out the gradients per pixel and blends the light.
// Needs: nothing. Gives: Canvas, CanvasList, Affine, RGBA, Paint (Looks*.cs draw on it, GpuEngine.cs reads it).
using System.Numerics;
using System.Runtime.InteropServices;

namespace DockWave.Render;

/// A 2D affine transform with the same layout and order as the canvas's DOMMatrix:
/// x' = a·x + c·y + e,  y' = b·x + d·y + f.  Translated/Scaled/Multiplied post-multiply, like DOMMatrix.
public readonly struct Affine
{
    public readonly double a, b, c, d, e, f;
    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);
    public Affine(double a, double b, double c, double d, double e, double f) { this.a = a; this.b = b; this.c = c; this.d = d; this.e = e; this.f = f; }
    /// self · m
    public Affine Multiplied(in Affine m) =>
        new(a * m.a + c * m.b, b * m.a + d * m.b, a * m.c + c * m.d, b * m.c + d * m.d, a * m.e + c * m.f + e, b * m.e + d * m.f + f);
    public Affine Translated(double x, double y) => Multiplied(new Affine(1, 0, 0, 1, x, y));
    public Affine Scaled(double x, double y) => Multiplied(new Affine(x, 0, 0, y, 0, 0));
    public Vector2 Apply(double x, double y) => new((float)(a * x + c * y + e), (float)(b * x + d * y + f));
    public Affine Inverse
    {
        get
        {
            double det = a * d - b * c;
            if (!(Math.Abs(det) > 1e-12)) return new Affine(0, 0, 0, 0, 0, 0);
            double ia = d / det, ib = -b / det, ic = -c / det, id = a / det;
            return new Affine(ia, ib, ic, id, -(ia * e + ic * f), -(ib * e + id * f));
        }
    }
    /// how much a length grows under this transform (for tessellation detail)
    public double ScaleFactor => Math.Sqrt(Math.Abs(a * d - b * c));
}

/// A colour with straight (not premultiplied) alpha, 0...1.
public readonly struct RGBA
{
    public readonly float r, g, b, a;
    public RGBA(double r, double g, double b, double a) { this.r = (float)r; this.g = (float)g; this.b = (float)b; this.a = (float)a; }
    /// from 0...255 channels, as the looks' colour maths uses
    public static RGBA C255(double r, double g, double b, double a = 1) => new(r / 255, g / 255, b / 255, a);
}

public enum PaintKind { Solid, Linear, Radial }

/// What a shape is filled or stroked with. Gradient points are in the user space of the transform in force
/// when the shape is drawn, as on the canvas.
/// Up to five stops are held in the paint itself (every gradient the looks write out stop by stop), longer lists in
/// an array the caller keeps (the rim's and the edge light's): a paint never allocates, and the looks make hundreds a
/// frame. The canvas copies the stops when the shape is drawn, so the caller may refill its array for the next one.
public readonly struct Paint
{
    public readonly PaintKind Kind;
    public readonly RGBA Colour;
    public readonly double X0, Y0, X1, Y1;          // linear: the line; radial: X0, Y0 the centre and X1 the radius
    public readonly int StopCount;
    readonly (double Offset, RGBA Colour) s0, s1, s2, s3, s4;
    readonly (double Offset, RGBA Colour)[]? many;
    Paint(PaintKind k, RGBA c, double x0, double y0, double x1, double y1, int n, (double, RGBA) a = default, (double, RGBA) b = default,
          (double, RGBA) c2 = default, (double, RGBA) d = default, (double, RGBA) e = default, (double, RGBA)[]? many = null)
    { Kind = k; Colour = c; X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; StopCount = n; s0 = a; s1 = b; s2 = c2; s3 = d; s4 = e; this.many = many; }
    public (double Offset, RGBA Colour) Stop(int i) => many != null ? many[i] : i switch { 0 => s0, 1 => s1, 2 => s2, 3 => s3, _ => s4 };

    public static Paint Solid(RGBA c) => new(PaintKind.Solid, c, 0, 0, 0, 0, 0);
    public static Paint Linear(double x0, double y0, double x1, double y1, (double, RGBA) a, (double, RGBA) b) =>
        new(PaintKind.Linear, default, x0, y0, x1, y1, 2, a, b);
    public static Paint Linear(double x0, double y0, double x1, double y1, (double, RGBA) a, (double, RGBA) b, (double, RGBA) c) =>
        new(PaintKind.Linear, default, x0, y0, x1, y1, 3, a, b, c);
    public static Paint Linear(double x0, double y0, double x1, double y1, (double, RGBA) a, (double, RGBA) b, (double, RGBA) c, (double, RGBA) d, (double, RGBA) e) =>
        new(PaintKind.Linear, default, x0, y0, x1, y1, 5, a, b, c, d, e);
    public static Paint Linear(double x0, double y0, double x1, double y1, (double, RGBA)[] stops) =>
        new(PaintKind.Linear, default, x0, y0, x1, y1, stops.Length, many: stops);
    public static Paint Radial(double cx, double cy, double r, (double, RGBA) a, (double, RGBA) b) =>
        new(PaintKind.Radial, default, cx, cy, r, 0, 2, a, b);
    public static Paint Radial(double cx, double cy, double r, (double, RGBA) a, (double, RGBA) b, (double, RGBA) c) =>
        new(PaintKind.Radial, default, cx, cy, r, 0, 3, a, b, c);
}

// GPU-side records (layouts must match the shader structs)
[StructLayout(LayoutKind.Sequential)] public struct GPUVertex { public Vector2 pos; public uint paint, clipA, clipB; public float alpha; }
[StructLayout(LayoutKind.Sequential)] public struct GPUPaint { public Vector4 inv0, inv1, geom, color, extra; }
[StructLayout(LayoutKind.Sequential)] public struct GPUClip { public Vector4 inv0, inv1, rect, radius; }

public enum RunKind { Shapes, StencilClear }

/// One run of triangles drawn the same way: blend mode, whether each shape counts once (stencil), and,
/// for the glass, which picture it samples.
public struct DrawRun
{
    public RunKind Kind;
    public int Start, Count;
    public bool Additive;
    public uint StencilRef;         // 0 = shapes that never overlap themselves; else each shape is painted once
    public int Texture;             // glass picture index, for drawImage; -1: none
}

/// The commands of one picture: the main view, or one of the half-size glass pictures.
public sealed class CanvasList
{
    public readonly List<GPUVertex> Vertices = new();
    public readonly List<DrawRun> Runs = new();
    public int Width = 1, Height = 1;      // device pixels
    public uint NextRef = 1;
    public void Reset(int width, int height) { Vertices.Clear(); Runs.Clear(); Width = width; Height = height; NextRef = 1; }
}

public sealed class Canvas
{
    /// ClipA and ClipB: the last two clips set (0: none). A shape is cut by those two only, as the shader takes two.
    struct State
    {
        public Affine M; public double Alpha; public bool Lighter; public uint ClipA, ClipB;
        public static State Fresh => new() { M = Affine.Identity, Alpha = 1, Lighter = false };
    }
    State state = State.Fresh;
    // the main picture's save/restore stack, and the glass picture's own (each picture has its own drawing state)
    readonly List<State> mainStack = new(), glassStack = new();
    List<State> stack;
    // shared by every list in a frame
    public readonly List<GPUPaint> Paints = new();
    public readonly List<Vector4> Stops = new();          // colour (premultiplied) …
    public readonly List<float> StopOffsets = new();      // … and its offset
    public readonly List<GPUClip> Clips = new();
    /// the list being drawn into (main view or a glass picture)
    public CanvasList Current;
    public readonly CanvasList Main = new();
    public readonly List<CanvasList> Glass = new();
    int glassUsed;

    public Canvas() { Current = Main; stack = mainStack; }

    public void BeginFrame(int width, int height)
    {
        Paints.Clear(); Stops.Clear(); StopOffsets.Clear();
        Clips.Clear();
        Clips.Add(default);                                   // index 0: no clip
        Main.Reset(width, height); Current = Main; glassUsed = 0;
        state = State.Fresh; stack = mainStack; mainStack.Clear(); parked = null; Fade = 1;
    }

    // MARK: state
    public void Save() => stack.Add(state);
    public void Restore() { if (stack.Count > 0) { state = stack[^1]; stack.RemoveAt(stack.Count - 1); } }
    public void SetTransform(Affine m) => state.M = m;
    public void Translate(double x, double y) => state.M = state.M.Translated(x, y);
    public void Scale(double x, double y) => state.M = state.M.Scaled(x, y);
    public double GlobalAlpha { get => state.Alpha; set => state.Alpha = value; }
    public bool Lighter { get => state.Lighter; set => state.Lighter = value; }
    /// fades everything drawn, on top of globalAlpha and outside save/restore (calm's plain fades)
    public double Fade = 1;

    /// The glass: further drawing goes into a fresh half-size picture until `EndGlass`.
    /// The glass picture has its own drawing state (as a second canvas does), so the main one is set aside.
    State? parked;
    public int BeginGlass(int width, int height)
    {
        if (glassUsed == Glass.Count) Glass.Add(new CanvasList());
        var gl = Glass[glassUsed]; gl.Reset(width, height);
        Current = gl; glassUsed += 1;
        parked = state; state = State.Fresh; glassStack.Clear(); stack = glassStack;
        return glassUsed - 1;
    }
    public void EndGlass() { Current = Main; if (parked is { } p) { state = p; stack = mainStack; parked = null; } }
    public int GlassCount => glassUsed;

    // MARK: clipping: a rounded rectangle in the current user space
    public void ClipRoundRect(double x, double y, double w, double h, double r)
    {
        double rr = Math.Max(0, Math.Min(r, Math.Min(w / 2, Math.Max(0, h) / 2)));
        var inv = state.M.Inverse;
        Clips.Add(new GPUClip
        {
            inv0 = new Vector4((float)inv.a, (float)inv.b, (float)inv.c, (float)inv.d),
            inv1 = new Vector4((float)inv.e, (float)inv.f, 0, 0),
            rect = new Vector4((float)x, (float)y, (float)w, (float)Math.Max(0, h)),
            radius = new Vector4((float)rr, 0, 0, 0),
        });
        state.ClipB = state.ClipA; state.ClipA = (uint)(Clips.Count - 1);
    }

    // MARK: paints
    (float, float) AddStops(in Paint p)
    {
        int start = Stops.Count;
        for (int i = 0; i < p.StopCount; i++)
        {
            var (o, c) = p.Stop(i);
            Stops.Add(new Vector4(c.r * c.a, c.g * c.a, c.b * c.a, c.a));
            StopOffsets.Add((float)Math.Max(0, Math.Min(1, o)));
        }
        return (start, p.StopCount);
    }
    uint PaintIndex(in Paint p)
    {
        var inv = state.M.Inverse;
        var i0 = new Vector4((float)inv.a, (float)inv.b, (float)inv.c, (float)inv.d);
        switch (p.Kind)
        {
            case PaintKind.Solid:
                var c = p.Colour;
                Paints.Add(new GPUPaint { inv0 = i0, inv1 = new Vector4((float)inv.e, (float)inv.f, 0, 0), color = new Vector4(c.r * c.a, c.g * c.a, c.b * c.a, c.a) });
                break;
            case PaintKind.Linear:
            {
                var (s0, n) = AddStops(p);
                Paints.Add(new GPUPaint { inv0 = i0, inv1 = new Vector4((float)inv.e, (float)inv.f, 1, n), geom = new Vector4((float)p.X0, (float)p.Y0, (float)p.X1, (float)p.Y1), extra = new Vector4(s0, 0, 0, 0) });
                break;
            }
            default:
            {
                var (s0, n) = AddStops(p);
                Paints.Add(new GPUPaint { inv0 = i0, inv1 = new Vector4((float)inv.e, (float)inv.f, 2, n), geom = new Vector4((float)p.X0, (float)p.Y0, 0, (float)p.X1), extra = new Vector4(s0, 0, 0, 0) });
                break;
            }
        }
        return (uint)(Paints.Count - 1);
    }

    // MARK: emitting triangles
    uint curPaint, curA, curB; float curAlpha = 1;
    void BeginShape(in Paint p, bool selfOverlap, int texture = -1)
    {
        curPaint = PaintIndex(p);
        curA = state.ClipA; curB = state.ClipB;
        curAlpha = (float)Math.Max(0, Math.Min(1, state.Alpha * Fade));
        uint rf = 0;
        var list = Current;
        if (selfOverlap)
        {
            if (list.NextRef > 254)        // stencil values ran out: wipe the stencil and start again
            {
                list.Runs.Add(new DrawRun { Kind = RunKind.StencilClear, Additive = true, Texture = -1 });
                list.NextRef = 1;
            }
            rf = list.NextRef; list.NextRef += 1;
        }
        int start = list.Vertices.Count;
        if (list.Runs.Count > 0)
        {
            var last = list.Runs[^1];
            if (last.Kind == RunKind.Shapes && rf == 0 && last.StencilRef == 0 && last.Additive == state.Lighter
                && last.Texture == texture && last.Start + last.Count == start)
                return;   // keeps adding to the same run
        }
        list.Runs.Add(new DrawRun { Kind = RunKind.Shapes, Start = start, Count = 0, Additive = state.Lighter, StencilRef = rf, Texture = texture });
    }
    void EndShape()
    {
        var runs = Current.Runs;
        if (runs.Count == 0) return;
        var r = runs[^1];
        r.Count = Current.Vertices.Count - r.Start;
        runs[^1] = r;
        if (r.Count == 0 && r.StencilRef != 0) runs.RemoveAt(runs.Count - 1);
    }
    /// `count` new vertices of the shape being drawn at the end of the current list, all but their places set, to
    /// write straight into (tens of thousands a frame: an Add each cost more than the maths that makes them)
    Span<GPUVertex> NewVertices(int count)
    {
        var l = Current.Vertices;
        int n = l.Count;
        if (n + count > l.Capacity) l.Capacity = Math.Max(n + count, l.Capacity * 2);
        CollectionsMarshal.SetCount(l, n + count);
        var t = CollectionsMarshal.AsSpan(l).Slice(n, count);
        t.Fill(new GPUVertex { paint = curPaint, clipA = curA, clipB = curB, alpha = curAlpha });
        return t;
    }
    void Tri(Vector2 p, Vector2 q, Vector2 r)
    {
        var t = NewVertices(3);
        t[0].pos = p; t[1].pos = q; t[2].pos = r;
    }
    /// The band between two edges a and c, point by point: for each step the triangles (a_i, a_i+1, c_i+1) and
    /// (a_i, c_i+1, c_i), as two Tri calls each made them.
    void Strip(ReadOnlySpan<Vector2> a, ReadOnlySpan<Vector2> c)
    {
        var t = NewVertices(6 * (a.Length - 1));
        for (int i = 0, j = 0; i < a.Length - 1; i++)
        {
            t[j++].pos = a[i]; t[j++].pos = a[i + 1]; t[j++].pos = c[i + 1];
            t[j++].pos = a[i]; t[j++].pos = c[i + 1]; t[j++].pos = c[i];
        }
    }

    // MARK: outlines in user space
    /// points of a rounded rectangle, clockwise from the top-left corner's start, same count for any radius
    static void RoundRectPoints(List<(double X, double Y)> outp, double x, double y, double w, double h, double r, int segs)
    {
        outp.Clear();
        Span<(double, double, double)> corners = stackalloc (double, double, double)[4]
        {
            (x + r, y + r, Math.PI), (x + w - r, y + r, 1.5 * Math.PI), (x + w - r, y + h - r, 0), (x + r, y + h - r, 0.5 * Math.PI)
        };
        foreach (var (cx, cy, a0) in corners)
            for (int i = 0; i <= segs; i++)
            {
                double a = a0 + (double)i / segs * Math.PI / 2;
                outp.Add((cx + Math.Cos(a) * r, cy + Math.Sin(a) * r));
            }
    }
    int SegsFor(double r) => Math.Max(2, Math.Min(16, (int)Math.Ceiling(r * state.M.ScaleFactor * 0.6)));

    readonly List<(double X, double Y)> outerBuf = new(), innerBuf = new();
    // a polyline's points, segment normals and two edges (also a ribbon's two edges), grown as needed and kept
    (double X, double Y)[] linePts = new (double, double)[256], lineN = new (double, double)[256];
    Vector2[] lineL = new Vector2[256], lineR = new Vector2[256];

    // MARK: drawing
    /// canvas `roundRect` + `fill` (the radius clamped as rr() does)
    public void FillRoundRect(double x, double y, double w, double h, double r, in Paint p)
    {
        h = Math.Max(0, h); r = Math.Max(0, Math.Min(r, Math.Min(w / 2, h / 2)));
        if (!(w > 0 && h > 0)) return;
        BeginShape(p, false);
        if (r > 0.001) RoundRectPoints(outerBuf, x, y, w, h, r, SegsFor(r));
        else { outerBuf.Clear(); outerBuf.Add((x, y)); outerBuf.Add((x + w, y)); outerBuf.Add((x + w, y + h)); outerBuf.Add((x, y + h)); }
        Fan(CollectionsMarshal.AsSpan(outerBuf), (x + w / 2, y + h / 2));
        EndShape();
    }
    public void FillRect(double x, double y, double w, double h, in Paint p)
    {
        if (!(w > 0 && h > 0)) return;
        BeginShape(p, false);
        outerBuf.Clear(); outerBuf.Add((x, y)); outerBuf.Add((x + w, y)); outerBuf.Add((x + w, y + h)); outerBuf.Add((x, y + h));
        Fan(CollectionsMarshal.AsSpan(outerBuf), (x + w / 2, y + h / 2));
        EndShape();
    }
    public void FillCircle(double cx, double cy, double r, in Paint p)
    {
        if (!(r > 0)) return;
        BeginShape(p, false);
        int n = Math.Max(8, Math.Min(40, (int)Math.Ceiling(r * state.M.ScaleFactor * 2.2)));
        outerBuf.Clear();
        for (int i = 0; i < n; i++) { double a = (double)i / n * 2 * Math.PI; outerBuf.Add((cx + Math.Cos(a) * r, cy + Math.Sin(a) * r)); }
        Fan(CollectionsMarshal.AsSpan(outerBuf), (cx, cy));
        EndShape();
    }
    void Fan(ReadOnlySpan<(double X, double Y)> pts, (double X, double Y) centre)
    {
        var m = state.M; var c = m.Apply(centre.X, centre.Y);
        var prev = m.Apply(pts[^1].X, pts[^1].Y);
        foreach (var p in pts) { var q = m.Apply(p.X, p.Y); Tri(c, prev, q); prev = q; }
    }

    /// canvas `roundRect` + `stroke`: a ring between the outline grown and shrunk by half the line width
    public void StrokeRoundRect(double x, double y, double w, double h, double r, double width, in Paint p)
    {
        double lw = width;
        h = Math.Max(0, h); r = Math.Max(0, Math.Min(r, Math.Min(w / 2, h / 2))); double hw = lw / 2;
        if (!(w > 0 || h > 0)) return;
        int segs = SegsFor(r + hw);
        double ox = x - hw, oy = y - hw, ow = w + lw, oh = h + lw;
        double ix = x + hw, iy = y + hw, iw = w - lw, ih = h - lw;
        BeginShape(p, false);
        RoundRectPoints(outerBuf, ox, oy, ow, oh, r + hw, segs);
        if (iw <= 0.001 || ih <= 0.001)
        {
            Fan(CollectionsMarshal.AsSpan(outerBuf), (x + w / 2, y + h / 2)); EndShape(); return;
        }
        double ir = Math.Max(0, Math.Min(r - hw, Math.Min(iw / 2, ih / 2)));
        RoundRectPoints(innerBuf, ix, iy, iw, ih, ir, segs);
        var m = state.M;
        for (int i = 0; i < outerBuf.Count; i++)
        {
            int j = (i + 1) % outerBuf.Count;
            var o0 = m.Apply(outerBuf[i].X, outerBuf[i].Y); var o1 = m.Apply(outerBuf[j].X, outerBuf[j].Y);
            var i0 = m.Apply(innerBuf[i].X, innerBuf[i].Y); var i1 = m.Apply(innerBuf[j].X, innerBuf[j].Y);
            Tri(o0, o1, i1); Tri(o0, i1, i0);
        }
        EndShape();
    }

    /// canvas `moveTo`/`lineTo`… + `stroke` with round caps and joins. The line is built in user space (so a
    /// squashed transform squashes it, as on the canvas) and each shape is painted once where it overlaps itself.
    public void StrokePolyline(ReadOnlySpan<(double X, double Y)> raw, double width, in Paint p, bool roundCaps = true)
    {
        double lw = width;
        if (!(raw.Length >= 1 && lw > 0)) return;
        if (linePts.Length < raw.Length)
        {
            int c = Math.Max(raw.Length, linePts.Length * 2);
            linePts = new (double, double)[c]; lineN = new (double, double)[c]; lineL = new Vector2[c]; lineR = new Vector2[c];
        }
        // drop points that sit on top of the previous one
        var pts = linePts; int n = 1;
        pts[0] = raw[0];
        for (int q = 1; q < raw.Length; q++)
        {
            var l = pts[n - 1];
            if (Math.Abs(raw[q].X - l.X) + Math.Abs(raw[q].Y - l.Y) > 1e-6) pts[n++] = raw[q];
        }
        double hw = lw / 2; var m = state.M;
        BeginShape(p, true);
        if (n == 1)
        {
            if (roundCaps) CapDisc(pts[0], hw);
            EndShape(); return;
        }
        // a normal per point, joined by averaging (with a limit so tight turns don't spike)
        var segN = lineN;
        for (int i = 0; i < n - 1; i++)
        {
            double dx = pts[i + 1].X - pts[i].X, dy = pts[i + 1].Y - pts[i].Y, len = Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy));
            segN[i] = (-dy / len, dx / len);
        }
        var left = lineL; var right = lineR;
        for (int i = 0; i < n; i++)
        {
            double nx, ny, k = 1;
            if (i == 0) (nx, ny) = segN[0];
            else if (i == n - 1) (nx, ny) = segN[n - 2];
            else
            {
                var a = segN[i - 1]; var b = segN[i];
                double mx = a.X + b.X, my = a.Y + b.Y;
                double ml = Math.Sqrt(mx * mx + my * my);
                if (ml < 1e-6) { mx = b.X; my = b.Y; } else { mx /= ml; my /= ml; }
                double cosH = mx * b.X + my * b.Y;
                k = 1 / Math.Max(0.5, cosH);            // longer at a bend, never more than twice
                nx = mx; ny = my;
            }
            var p0 = pts[i];
            left[i] = m.Apply(p0.X + nx * hw * k, p0.Y + ny * hw * k);
            right[i] = m.Apply(p0.X - nx * hw * k, p0.Y - ny * hw * k);
            // at a sharp bend the round join fills what the averaged normal misses
            if (k > 1.2) CapDisc(p0, hw);
        }
        Strip(left.AsSpan(0, n), right.AsSpan(0, n));
        if (roundCaps) { CapDisc(pts[0], hw); CapDisc(pts[n - 1], hw); }
        EndShape();
    }
    void CapDisc((double X, double Y) c, double r)
    {
        var m = state.M; int n = Math.Max(6, Math.Min(24, (int)Math.Ceiling(r * m.ScaleFactor * 2)));
        var cc = m.Apply(c.X, c.Y);
        var prev = m.Apply(c.X + r, c.Y);
        for (int i = 1; i <= n; i++)
        {
            double a = (double)i / n * 2 * Math.PI;
            var q = m.Apply(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r);
            Tri(cc, prev, q); prev = q;
        }
    }

    /// The silk ribbon: the band between its top and bottom edges (the canvas's closed path), filled once.
    public void FillRibbon(ReadOnlySpan<(double X, double Y)> top, ReadOnlySpan<(double X, double Y)> bottom, in Paint p)
    {
        if (!(top.Length >= 2 && top.Length == bottom.Length)) return;
        var m = state.M;
        BeginShape(p, true);
        int n = top.Length;
        if (lineL.Length < n) { int c = Math.Max(n, lineL.Length * 2); lineL = new Vector2[c]; lineR = new Vector2[c]; }
        for (int i = 0; i < n; i++) { lineL[i] = m.Apply(top[i].X, top[i].Y); lineR[i] = m.Apply(bottom[i].X, bottom[i].Y); }
        Strip(lineL.AsSpan(0, n), lineR.AsSpan(0, n));
        EndShape();
    }

    /// canvas `drawImage` of a glass picture: device rectangle (x, y, w, h) shows the picture at twice its size.
    public void DrawGlass(int index, double x, double y, double w, double h, Vector2 pictureSize)
    {
        // the picture is sampled in the shader; the paint carries its scale (device px -> picture uv)
        var keep = state.M;
        state.M = Affine.Identity;
        Paints.Add(new GPUPaint { inv0 = new Vector4(1, 0, 0, 1), inv1 = new Vector4(0, 0, 3, 0), geom = new Vector4(0.5f / pictureSize.X, 0.5f / pictureSize.Y, 0, 0) });
        uint pi = (uint)(Paints.Count - 1);
        curPaint = pi; curA = state.ClipA; curB = state.ClipB;
        curAlpha = (float)Math.Max(0, Math.Min(1, state.Alpha * Fade));
        Current.Runs.Add(new DrawRun { Kind = RunKind.Shapes, Start = Current.Vertices.Count, Count = 0, Additive = state.Lighter, StencilRef = 0, Texture = index });
        Vector2 a = new((float)x, (float)y), b = new((float)(x + w), (float)y), c = new((float)(x + w), (float)(y + h)), d = new((float)x, (float)(y + h));
        Tri(a, b, c); Tri(a, c, d);
        EndShape();
        state.M = keep;
    }
}
