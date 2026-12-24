// Dock Wave · a small 2D canvas that records shapes for the Metal renderer.
// It mirrors the parts of the HTML canvas the looks were written for (transforms, global alpha, additive
// "lighter" light, linear and radial gradients, round-cornered clips, round-capped strokes), so the looks
// could be ported line for line and keep their exact maths. Shapes are tessellated here, on the CPU, into
// device-pixel triangles; the GPU fills them, works out the gradients per pixel and blends the light.
// Needs: nothing outside itself.
// Gives: Canvas, CanvasList (a frame's recorded shapes) and the GPU structs MetalRenderer reads.
import Foundation
import simd

/// A 2D affine transform with the same layout and order as the canvas's DOMMatrix:
/// x' = a·x + c·y + e,  y' = b·x + d·y + f.  `translated`/`scaled`/`multiplied` post-multiply, like DOMMatrix.
struct Affine: Equatable {
    var a: Double = 1, b: Double = 0, c: Double = 0, d: Double = 1, e: Double = 0, f: Double = 0
    static let identity = Affine()
    init(_ a: Double, _ b: Double, _ c: Double, _ d: Double, _ e: Double, _ f: Double) { self.a = a; self.b = b; self.c = c; self.d = d; self.e = e; self.f = f }
    init() {}
    func multiplied(_ m: Affine) -> Affine {         // self · m
        Affine(a * m.a + c * m.b, b * m.a + d * m.b, a * m.c + c * m.d, b * m.c + d * m.d,
               a * m.e + c * m.f + e, b * m.e + d * m.f + f)
    }
    func translated(_ x: Double, _ y: Double) -> Affine { multiplied(Affine(1, 0, 0, 1, x, y)) }
    func scaled(_ x: Double, _ y: Double) -> Affine { multiplied(Affine(x, 0, 0, y, 0, 0)) }
    func apply(_ x: Double, _ y: Double) -> SIMD2<Float> { SIMD2(Float(a * x + c * y + e), Float(b * x + d * y + f)) }
    var inverse: Affine {
        let det = a * d - b * c
        guard abs(det) > 1e-12 else { return Affine(0, 0, 0, 0, 0, 0) }
        let ia = d / det, ib = -b / det, ic = -c / det, id = a / det
        return Affine(ia, ib, ic, id, -(ia * e + ic * f), -(ib * e + id * f))
    }
    /// how much a length grows under this transform (for tessellation detail)
    var scaleFactor: Double { sqrt(abs(a * d - b * c)) }
}

/// A colour with straight (not premultiplied) alpha, 0...1.
struct RGBA { var r: Float, g: Float, b: Float, a: Float
    init(_ r: Double, _ g: Double, _ b: Double, _ a: Double) { self.r = Float(r); self.g = Float(g); self.b = Float(b); self.a = Float(a) }
    /// from 0...255 channels, as the looks' colour maths uses
    static func c255(_ r: Double, _ g: Double, _ b: Double, _ a: Double = 1) -> RGBA { RGBA(r / 255, g / 255, b / 255, a) }
}

/// What a shape is filled or stroked with. Gradient points are in the user space of the transform in force
/// when the shape is drawn, as on the canvas.
enum Paint {
    case solid(RGBA)
    case linear(x0: Double, y0: Double, x1: Double, y1: Double, stops: [(Double, RGBA)])
    case radial(cx: Double, cy: Double, r: Double, stops: [(Double, RGBA)])
}

// GPU-side records (layouts must match the shader structs)
struct GPUVertex { var pos: SIMD2<Float>; var paint: UInt32; var clipA: UInt32; var clipB: UInt32; var alpha: Float }
struct GPUPaint { var inv0: SIMD4<Float>; var inv1: SIMD4<Float>; var geom: SIMD4<Float>; var color: SIMD4<Float>; var extra: SIMD4<Float> }
struct GPUClip { var inv0: SIMD4<Float>; var inv1: SIMD4<Float>; var rect: SIMD4<Float>; var radius: SIMD4<Float> }

/// One run of triangles drawn the same way: blend mode, whether each shape counts once (stencil), and,
/// for the glass, which picture it samples.
struct DrawRun {
    enum Kind { case shapes, stencilClear }
    var kind: Kind = .shapes
    var start: Int, count: Int
    var additive: Bool
    var stencilRef: UInt32          // 0 = shapes that never overlap themselves; else each shape is painted once
    var texture: Int?               // glass picture index, for drawImage
}

/// The commands of one picture: the main view, or one of the half-size glass pictures.
final class CanvasList {
    var vertices: [GPUVertex] = []
    var runs: [DrawRun] = []
    var width = 1, height = 1      // device pixels
    var nextRef: UInt32 = 1
    func reset(width: Int, height: Int) { vertices.removeAll(keepingCapacity: true); runs.removeAll(keepingCapacity: true); self.width = width; self.height = height; nextRef = 1 }
}

final class Canvas {
    struct State { var m = Affine.identity; var alpha: Double = 1; var lighter = false; var clips: [UInt32] = [] }
    private(set) var state = State()
    private var stack: [State] = []
    // shared by every list in a frame
    var paints: [GPUPaint] = []
    var stops: [SIMD4<Float>] = []        // colour (premultiplied) …
    var stopOffsets: [Float] = []         // … and its offset
    var clips: [GPUClip] = []
    /// the list being drawn into (main view or a glass picture)
    var list = CanvasList()
    var main = CanvasList()
    var glass: [CanvasList] = []
    private var glassUsed = 0

    func beginFrame(width: Int, height: Int) {
        paints.removeAll(keepingCapacity: true); stops.removeAll(keepingCapacity: true); stopOffsets.removeAll(keepingCapacity: true)
        clips.removeAll(keepingCapacity: true)
        clips.append(GPUClip(inv0: .zero, inv1: .zero, rect: .zero, radius: .zero))    // index 0: no clip
        main.reset(width: width, height: height); list = main; glassUsed = 0
        state = State(); stack.removeAll(); fade = 1
    }

    // MARK: state
    func save() { stack.append(state) }
    func restore() { if let s = stack.popLast() { state = s } }
    func setTransform(_ m: Affine) { state.m = m }
    func translate(_ x: Double, _ y: Double) { state.m = state.m.translated(x, y) }
    func scale(_ x: Double, _ y: Double) { state.m = state.m.scaled(x, y) }
    var globalAlpha: Double { get { state.alpha } set { state.alpha = newValue } }
    var lighter: Bool { get { state.lighter } set { state.lighter = newValue } }
    /// fades everything drawn, on top of globalAlpha and outside save/restore (Reduce Motion's plain fades)
    var fade: Double = 1

    /// The glass: further drawing goes into a fresh half-size picture until `endGlass`.
    /// The glass picture has its own drawing state (as a second canvas does), so the main one is set aside.
    private var parked: (State, [State])?
    func beginGlass(width: Int, height: Int) -> Int {
        if glassUsed == glass.count { glass.append(CanvasList()) }
        let gl = glass[glassUsed]; gl.reset(width: width, height: height)
        list = gl; glassUsed += 1
        parked = (state, stack); state = State(); stack = []
        return glassUsed - 1
    }
    func endGlass() { list = main; if let p = parked { state = p.0; stack = p.1; parked = nil } }
    var glassCount: Int { glassUsed }

    // MARK: clipping: a rounded rectangle in the current user space
    func clipRoundRect(_ x: Double, _ y: Double, _ w: Double, _ h: Double, _ r: Double) {
        let rr = max(0, min(r, w / 2, max(0, h) / 2))
        let inv = state.m.inverse
        clips.append(GPUClip(inv0: SIMD4(Float(inv.a), Float(inv.b), Float(inv.c), Float(inv.d)),
                             inv1: SIMD4(Float(inv.e), Float(inv.f), 0, 0),
                             rect: SIMD4(Float(x), Float(y), Float(w), Float(max(0, h))), radius: SIMD4(Float(rr), 0, 0, 0)))
        state.clips.append(UInt32(clips.count - 1))
    }

    // MARK: paints
    private func paintIndex(_ p: Paint) -> UInt32 {
        let inv = state.m.inverse
        let i0 = SIMD4<Float>(Float(inv.a), Float(inv.b), Float(inv.c), Float(inv.d))
        func addStops(_ st: [(Double, RGBA)]) -> (Float, Float) {
            let start = stops.count
            for (o, c) in st { stops.append(SIMD4(c.r * c.a, c.g * c.a, c.b * c.a, c.a)); stopOffsets.append(Float(max(0, min(1, o)))) }
            return (Float(start), Float(st.count))
        }
        switch p {
        case .solid(let c):
            paints.append(GPUPaint(inv0: i0, inv1: SIMD4(Float(inv.e), Float(inv.f), 0, 0), geom: .zero,
                                   color: SIMD4(c.r * c.a, c.g * c.a, c.b * c.a, c.a), extra: .zero))
        case .linear(let x0, let y0, let x1, let y1, let st):
            let (s0, n) = addStops(st)
            paints.append(GPUPaint(inv0: i0, inv1: SIMD4(Float(inv.e), Float(inv.f), 1, n), geom: SIMD4(Float(x0), Float(y0), Float(x1), Float(y1)),
                                   color: .zero, extra: SIMD4(s0, 0, 0, 0)))
        case .radial(let cx, let cy, let r, let st):
            let (s0, n) = addStops(st)
            paints.append(GPUPaint(inv0: i0, inv1: SIMD4(Float(inv.e), Float(inv.f), 2, n), geom: SIMD4(Float(cx), Float(cy), 0, Float(r)),
                                   color: .zero, extra: SIMD4(s0, 0, 0, 0)))
        }
        return UInt32(paints.count - 1)
    }

    // MARK: emitting triangles
    private var curPaint: UInt32 = 0, curA: UInt32 = 0, curB: UInt32 = 0, curAlpha: Float = 1
    private func beginShape(_ p: Paint, selfOverlap: Bool, texture: Int? = nil) {
        curPaint = paintIndex(p)
        let cl = state.clips
        curA = cl.count > 0 ? cl[cl.count - 1] : 0
        curB = cl.count > 1 ? cl[cl.count - 2] : 0
        curAlpha = Float(max(0, min(1, state.alpha * fade)))
        var ref: UInt32 = 0
        if selfOverlap {
            if list.nextRef > 254 {      // stencil values ran out: wipe the stencil and start again
                list.runs.append(DrawRun(kind: .stencilClear, start: 0, count: 0, additive: true, stencilRef: 0, texture: nil))
                list.nextRef = 1
            }
            ref = list.nextRef; list.nextRef += 1
        }
        let start = list.vertices.count
        if let last = list.runs.last, last.kind == .shapes, ref == 0, last.stencilRef == 0, last.additive == state.lighter,
           last.texture == texture, last.start + last.count == start {
            return   // keeps adding to the same run
        }
        list.runs.append(DrawRun(start: start, count: 0, additive: state.lighter, stencilRef: ref, texture: texture))
    }
    private func endShape() {
        guard var r = list.runs.last else { return }
        r.count = list.vertices.count - r.start
        list.runs[list.runs.count - 1] = r
        if r.count == 0 && r.stencilRef != 0 { list.runs.removeLast() }
    }
    @inline(__always) private func tri(_ p: SIMD2<Float>, _ q: SIMD2<Float>, _ r: SIMD2<Float>) {
        list.vertices.append(GPUVertex(pos: p, paint: curPaint, clipA: curA, clipB: curB, alpha: curAlpha))
        list.vertices.append(GPUVertex(pos: q, paint: curPaint, clipA: curA, clipB: curB, alpha: curAlpha))
        list.vertices.append(GPUVertex(pos: r, paint: curPaint, clipA: curA, clipB: curB, alpha: curAlpha))
    }

    // MARK: outlines in user space
    /// points of a rounded rectangle, clockwise from the top-left corner's start, same count for any radius
    private func roundRectPoints(_ x: Double, _ y: Double, _ w: Double, _ h: Double, _ r: Double, segs: Int) -> [(Double, Double)] {
        var out: [(Double, Double)] = []
        out.reserveCapacity(4 * (segs + 1))
        let corners: [(Double, Double, Double)] = [(x + r, y + r, Double.pi), (x + w - r, y + r, 1.5 * Double.pi),
                                                   (x + w - r, y + h - r, 0), (x + r, y + h - r, 0.5 * Double.pi)]
        for (cx, cy, a0) in corners {
            for i in 0...segs {
                let a = a0 + Double(i) / Double(segs) * Double.pi / 2
                out.append((cx + cos(a) * r, cy + sin(a) * r))
            }
        }
        return out
    }
    private func segsFor(_ r: Double) -> Int { max(2, min(16, Int(ceil(r * state.m.scaleFactor * 0.6)))) }

    // MARK: drawing
    /// canvas `roundRect` + `fill` (the radius clamped as rr() does)
    func fillRoundRect(_ x: Double, _ y: Double, _ w: Double, _ h: Double, _ r: Double, _ p: Paint) {
        let h = max(0, h), r = max(0, min(r, w / 2, h / 2))
        guard w > 0, h > 0 else { return }
        beginShape(p, selfOverlap: false)
        let pts = r > 0.001 ? roundRectPoints(x, y, w, h, r, segs: segsFor(r)) : [(x, y), (x + w, y), (x + w, y + h), (x, y + h)]
        fan(pts, centre: (x + w / 2, y + h / 2))
        endShape()
    }
    func fillRect(_ x: Double, _ y: Double, _ w: Double, _ h: Double, _ p: Paint) {
        guard w > 0, h > 0 else { return }
        beginShape(p, selfOverlap: false)
        fan([(x, y), (x + w, y), (x + w, y + h), (x, y + h)], centre: (x + w / 2, y + h / 2))
        endShape()
    }
    func fillCircle(_ cx: Double, _ cy: Double, _ r: Double, _ p: Paint) {
        guard r > 0 else { return }
        beginShape(p, selfOverlap: false)
        let n = max(8, min(40, Int(ceil(r * state.m.scaleFactor * 2.2))))
        fan((0..<n).map { let a = Double($0) / Double(n) * 2 * Double.pi; return (cx + cos(a) * r, cy + sin(a) * r) }, centre: (cx, cy))
        endShape()
    }
    private func fan(_ pts: [(Double, Double)], centre: (Double, Double)) {
        let m = state.m, c = m.apply(centre.0, centre.1)
        var prev = m.apply(pts[pts.count - 1].0, pts[pts.count - 1].1)
        for p in pts { let q = m.apply(p.0, p.1); tri(c, prev, q); prev = q }
    }

    /// canvas `roundRect` + `stroke`: a ring between the outline grown and shrunk by half the line width
    func strokeRoundRect(_ x: Double, _ y: Double, _ w: Double, _ h: Double, _ r: Double, width lw: Double, _ p: Paint) {
        let h = max(0, h), r = max(0, min(r, w / 2, h / 2)), hw = lw / 2
        guard w > 0 || h > 0 else { return }
        let segs = segsFor(r + hw)
        let ox = x - hw, oy = y - hw, ow = w + lw, oh = h + lw
        let ix = x + hw, iy = y + hw, iw = w - lw, ih = h - lw
        beginShape(p, selfOverlap: false)
        let outer = roundRectPoints(ox, oy, ow, oh, r + hw, segs: segs)
        if iw <= 0.001 || ih <= 0.001 {
            fan(outer, centre: (x + w / 2, y + h / 2)); endShape(); return
        }
        let ir = max(0, min(r - hw, iw / 2, ih / 2))
        let inner = roundRectPoints(ix, iy, iw, ih, ir, segs: segs)
        let m = state.m
        for i in 0..<outer.count {
            let j = (i + 1) % outer.count
            let o0 = m.apply(outer[i].0, outer[i].1), o1 = m.apply(outer[j].0, outer[j].1)
            let i0 = m.apply(inner[i].0, inner[i].1), i1 = m.apply(inner[j].0, inner[j].1)
            tri(o0, o1, i1); tri(o0, i1, i0)
        }
        endShape()
    }

    /// canvas `moveTo`/`lineTo`… + `stroke` with round caps and joins. The line is built in user space (so a
    /// squashed transform squashes it, as on the canvas) and each shape is painted once where it overlaps itself.
    func strokePolyline(_ raw: [(Double, Double)], width lw: Double, _ p: Paint, roundCaps: Bool = true) {
        guard raw.count >= 1, lw > 0 else { return }
        // drop points that sit on top of the previous one
        var pts: [(Double, Double)] = [raw[0]]
        pts.reserveCapacity(raw.count)
        for q in raw.dropFirst() { let l = pts[pts.count - 1]; if abs(q.0 - l.0) + abs(q.1 - l.1) > 1e-6 { pts.append(q) } }
        let hw = lw / 2, m = state.m
        beginShape(p, selfOverlap: true)
        if pts.count == 1 {
            if roundCaps { capDisc(pts[0], hw) }
            endShape(); return
        }
        // a normal per point, joined by averaging (with a limit so tight turns don't spike)
        let n = pts.count
        var segN = [(Double, Double)](repeating: (0, 0), count: n - 1)
        for i in 0..<(n - 1) {
            let dx = pts[i + 1].0 - pts[i].0, dy = pts[i + 1].1 - pts[i].1, l = max(1e-9, sqrt(dx * dx + dy * dy))
            segN[i] = (-dy / l, dx / l)
        }
        var left = [SIMD2<Float>](), right = [SIMD2<Float>]()
        left.reserveCapacity(n); right.reserveCapacity(n)
        for i in 0..<n {
            var nx: Double, ny: Double, k: Double = 1
            if i == 0 { (nx, ny) = segN[0] } else if i == n - 1 { (nx, ny) = segN[n - 2] }
            else {
                let a = segN[i - 1], b = segN[i]
                var mx = a.0 + b.0, my = a.1 + b.1
                let ml = sqrt(mx * mx + my * my)
                if ml < 1e-6 { mx = b.0; my = b.1 } else { mx /= ml; my /= ml }
                let cosH = mx * b.0 + my * b.1
                k = 1 / max(0.5, cosH)            // longer at a bend, never more than twice
                nx = mx; ny = my
            }
            let p0 = pts[i]
            left.append(m.apply(p0.0 + nx * hw * k, p0.1 + ny * hw * k))
            right.append(m.apply(p0.0 - nx * hw * k, p0.1 - ny * hw * k))
            // at a sharp bend the round join fills what the averaged normal misses
            if k > 1.2 { capDisc(p0, hw) }
        }
        for i in 0..<(n - 1) { tri(left[i], left[i + 1], right[i + 1]); tri(left[i], right[i + 1], right[i]) }
        if roundCaps { capDisc(pts[0], hw); capDisc(pts[n - 1], hw) }
        endShape()
    }
    private func capDisc(_ c: (Double, Double), _ r: Double) {
        let m = state.m, n = max(6, min(24, Int(ceil(r * m.scaleFactor * 2))))
        let cc = m.apply(c.0, c.1)
        var prev = m.apply(c.0 + r, c.1)
        for i in 1...n {
            let a = Double(i) / Double(n) * 2 * Double.pi
            let q = m.apply(c.0 + cos(a) * r, c.1 + sin(a) * r)
            tri(cc, prev, q); prev = q
        }
    }

    /// The silk ribbon: the band between its top and bottom edges (the canvas's closed path), filled once.
    func fillRibbon(top: [(Double, Double)], bottom: [(Double, Double)], _ p: Paint) {
        guard top.count >= 2, top.count == bottom.count else { return }
        let m = state.m
        beginShape(p, selfOverlap: true)
        var t0 = m.apply(top[0].0, top[0].1), b0 = m.apply(bottom[0].0, bottom[0].1)
        for i in 1..<top.count {
            let t1 = m.apply(top[i].0, top[i].1), b1 = m.apply(bottom[i].0, bottom[i].1)
            tri(t0, t1, b1); tri(t0, b1, b0)
            t0 = t1; b0 = b1
        }
        endShape()
    }

    /// canvas `drawImage` of a glass picture: device rectangle (x, y, w, h) shows the picture at twice its size.
    func drawGlass(_ index: Int, x: Double, y: Double, w: Double, h: Double, pictureSize: SIMD2<Float>) {
        // the picture is sampled in the shader; the paint carries its scale (device px -> picture uv)
        let keep = state.m
        state.m = .identity
        paints.append(GPUPaint(inv0: SIMD4(1, 0, 0, 1), inv1: SIMD4(0, 0, 3, 0),
                               geom: SIMD4(0.5 / pictureSize.x, 0.5 / pictureSize.y, 0, 0), color: .zero, extra: .zero))
        let pi = UInt32(paints.count - 1)
        let cl = state.clips
        curPaint = pi; curA = cl.count > 0 ? cl[cl.count - 1] : 0; curB = cl.count > 1 ? cl[cl.count - 2] : 0
        curAlpha = Float(max(0, min(1, state.alpha * fade)))
        list.runs.append(DrawRun(start: list.vertices.count, count: 0, additive: state.lighter, stencilRef: 0, texture: index))
        let a = SIMD2<Float>(Float(x), Float(y)), b = SIMD2<Float>(Float(x + w), Float(y)),
            c = SIMD2<Float>(Float(x + w), Float(y + h)), d = SIMD2<Float>(Float(x), Float(y + h))
        tri(a, b, c); tri(a, c, d)
        endShape()
        state.m = keep
    }
}
