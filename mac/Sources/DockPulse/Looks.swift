// Dock Wave · the looks, ported line for line from the drawing code of the design stills, so they keep their exact
// maths. Everything is drawn in "still space": the stills' units (a 47 pt Dock), top-left origin, the Dock lying along
// the bottom of the screen. Only three things come from outside: the live sound, the time, and the real Dock's size
// and place.
// Needs: Canvas (draws into it), FrameState filled by Overlay.
// Gives: Looks (one frame of every look), FrameState, Switches.
import Foundation

/// One frame's state, as the app hands it over.
struct FrameState {
    var show = true, on = true
    var alpha = 1.0
    var edge = "bottom"
    var ox = 0.0, oy = 0.0, W = 0.0, H = 0.0
    var fs = false
    var reachW = 300.0
    var x0 = 0.0, y0 = 0.0, len = 0.0, thick = 0.0, radius = 0.0, T = 0.0
    var t = 0.0, scale = 1.0, loud = 0.0
    var bands: [Double] = [], bandsL: [Double] = [], bandsR: [Double] = []    // 0...1, bass first
    var colours: [[Double]] = [[127, 212, 255]]                               // 0...255
    var style = "wave", barLook = "frosted", waveLook = "silk", inner = "rim"
    var beat = 0, beatK = 0.0, beatAt = 0.0, beatSide = 0
    var centre = false, fsSides = true, fsLight = true
    var outside = true, inside = true, glass = true
    var calm = false        // macOS Reduce Motion: comings and goings are plain fades (the music's own movement stays)
}

final class Looks {
    private var cv = Canvas()
    private var D = (x0: 0.0, x1: 0.0, y0: 0.0, y1: 0.0, r: 14.0), midY = 0.0, t = 0.0
    private var MAC: [[Double]] = [[127, 212, 255], [184, 146, 255], [255, 143, 203]]
    private var BANDS: [Double] = [], BL: [Double] = [], BR: [Double] = [], SIDE = 0
    private var st = FrameState()
    private var base = Affine.identity, dpr = 1.0, canvasW = 1, canvasH = 1
    private var now = 0.0

    /// After a look is put away: forget what was showing, so it comes back as whatever is chosen then.
    func reset() { sw = Switches(); sw.on = false }

    // MARK: sound
    private func band(_ u: Double) -> Double {
        let b = SIDE < 0 && !BL.isEmpty ? BL : SIDE > 0 && !BR.isEmpty ? BR : BANDS
        if b.isEmpty { return 0 }
        let f = max(0, min(1, u)) * Double(b.count - 1), i = Int(floor(f)), j = min(b.count - 1, i + 1), k = f - Double(i)
        return b[i] * (1 - k) + b[j] * k
    }
    private func level(_ u: Double) -> Double { max(0.03, band(u)) }
    private func meanOf(_ a: [Double]) -> Double { a.isEmpty ? 0 : a.reduce(0, +) / Double(a.count) }
    /// stereo: how loud one side is against the mix (1 = the same); the left side follows the left channel
    private func sideGain(_ side: Int) -> Double {
        if side == 0 || BL.isEmpty { return 1 }
        let m = meanOf(BANDS); if m < 0.02 { return 1 }
        return max(0.35, min(1.65, meanOf(side < 0 ? BL : BR) / m))
    }
    /// full screen: one wave across the screen, blending from the left channel to the right across the middle
    private func sideBlend(_ k: Double, _ side: Int, _ len: Double) -> Double {
        if !st.fs { return sideGain(side) }
        let w = max(0, min(1, 0.5 + Double(side) * k / (len * 0.35))), sm = w * w * (3 - 2 * w)
        return sideGain(-1) * (1 - sm) + sideGain(1) * sm
    }
    private func bass() -> Double { (band(0) + band(0.05) + band(0.1)) / 3 }

    // MARK: colour
    private func macColour(_ u: Double) -> [Double] {     // cool at the left, warm at the right
        let (a, b, f) = u < 0.5 ? (MAC[0], MAC[min(1, MAC.count - 1)], u * 2) : (MAC[min(1, MAC.count - 1)], MAC[min(2, MAC.count - 1)], (u - 0.5) * 2)
        return (0..<3).map { i in (a[i] + (b[i] - a[i]) * f).rounded(.toNearestOrAwayFromZero) }
    }
    private func rgba(_ c: [Double], _ a: Double) -> RGBA { .c255(c[0], c[1], c[2], a) }
    private let white = { (a: Double) in RGBA(1, 1, 1, a) }

    // MARK: beat pulses
    // Each beat sends a bump of energy travelling outwards. From the Dock's ends it starts at each end; from the
    // centre it starts in the middle, runs along the Dock's edge both ways and carries on out into the side
    // waves. `react` is a quick-moving level so the waves answer the music, not just flow.
    private struct Pulse { var born, k, at: Double; var side: Int; var w, sp, lift, glow, life: Double; var col: [Double]; var local = false }
    private var pulses: [Pulse] = [], lastBeat = -1, react = 0.0, silkPhase = 0.0, lastT: Double? = nil
    private func mixN(_ a: Double, _ b: Double, _ u: Double) -> Double { a + (b - a) * u }
    // bass: a wide, slow, deep swell; middle: a medium pulse; treble: a narrow, quick, bright flicker
    private func newPulse(_ k: Double, _ at: Double) -> Pulse {
        Pulse(born: t, k: k, at: at, side: st.beatSide, w: mixN(64, 16, at), sp: mixN(560, 1050, at), lift: mixN(1.35, 0.35, at),
              glow: mixN(0.7, 1.25, at), life: mixN(0.9, 2.2, at), col: macColour(min(1, at * 1.25)))
    }
    private func updatePulses() {
        if st.beat != lastBeat {
            if lastBeat >= 0 {
                let k = 0.3 + 0.75 * st.beatK
                pulses.append(newPulse(k, st.beatAt))
                if st.centre && !st.fs { var q = newPulse(k * 0.6, st.beatAt); q.local = true; pulses.append(q) }
            }
            lastBeat = st.beat
        }
        pulses = pulses.filter { exp(-(t - $0.born) * $0.life) * $0.k > 0.03 }
        if pulses.count > 16 { pulses = Array(pulses.suffix(16)) }
        let target = max(bass(), band(0.25) * 0.95, band(0.45) * 0.95, band(0.65) * 0.85, band(0.8) * 0.7)
        react += (target - react) * (target > react ? 0.55 : 0.12)        // fast attack, gentle release
        let dt = lastT == nil ? 0 : max(0, min(0.1, t - lastT!)); lastT = t
        silkPhase += dt * (2.4 + 0.6 * react)
    }
    private enum Use { case lift, glow }
    private func pulseEach(_ d: Double, _ p: Pulse) -> Double {
        let age = t - p.born, x = d - (p.local ? halfDock() : 0) - age * p.sp
        return p.k * exp(-(x * x) / (2 * p.w * p.w)) * exp(-age * p.life)
    }
    private var CSIDE = 0      // which side is being drawn (-1 left, 1 right, 0 both): a pulse shows only on its own side
    private func onSide(_ p: Pulse) -> Bool { p.side == 0 || CSIDE == 0 || p.side == CSIDE }
    private func pulseAt(_ d: Double, _ use: Use = .lift, _ lo: Double = 0, _ hi: Double = 1, _ sides: Bool = false, minK: Double = 0) -> Double {
        var e = 0.0
        for p in pulses where p.at >= lo && p.at <= hi && p.k >= minK && (sides || !p.local) && onSide(p) { e += pulseEach(d, p) * (use == .lift ? p.lift : p.glow) }
        return min(1.8, e)
    }
    /// distance along a side wave from where pulses start; in full screen a rounded distance (flat at the
    /// centre) makes the two halves meet smoothly
    private func along(_ k: Double) -> Double { st.fs ? hypot(k, 42) - 42 : k + halfDock() }
    private func halfDock() -> Double { st.centre ? (D.x1 - D.x0) / 2 : 0 }

    // MARK: shapes shared by the looks
    private func rrFill(_ x: Double, _ y: Double, _ w: Double, _ h: Double, _ r: Double, _ p: Paint) { cv.fillRoundRect(x, y, w, max(0, h), max(0, min(r, w / 2, h / 2)), p) }
    private func clipDock() { cv.save(); cv.clipRoundRect(D.x0 + 2, D.y0 + 2, D.x1 - D.x0 - 4, D.y1 - D.y0 - 4, D.r - 2) }

    // MARK: bars (stills 18, 19, 20; Classic is 18 without the fade and cap)
    private func macBar(_ kind: String, _ x: Double, _ yc: Double, _ w: Double, _ h: Double, _ c: [Double], _ fromFloor: Bool) {
        if h < 0.4 { return }
        let y = fromFloor ? yc - h : yc - h / 2
        if kind == "frosted" {
            // milky body: the colour washed toward white, more opaque at the top, clearer toward the foot
            let m = { (v: Double) in (v + (255 - v) * 0.55).rounded(.toNearestOrAwayFromZero) }
            rrFill(x, y, w, h, w / 2, .linear(x0: 0, y0: y, x1: 0, y1: y + h, stops: [(0, .c255(m(c[0]), m(c[1]), m(c[2]), 0.62)), (0.55, rgba(c, 0.34)), (1, rgba(c, 0.18))]))
            // a soft sheen down the left side, like light through frosted glass
            if w > 3 { rrFill(x, y, w, h, w / 2, .linear(x0: x, y0: 0, x1: x + w, y1: 0, stops: [(0, white(0.32)), (0.45, white(0.06)), (1, white(0))])) }
            // the bright edge light: strong along the top, fading down the sides
            let ew = w - 0.8, eh = h - 0.8
            cv.strokeRoundRect(x + 0.4, y + 0.4, ew, max(0, eh), max(0, min(ew / 2, ew / 2, max(0, eh) / 2)), width: 0.8,
                               .linear(x0: 0, y0: y, x1: 0, y1: y + h, stops: [(0, white(0.9)), (0.35, white(0.35)), (1, white(0.08))]))
        } else if kind == "pillars" {
            let stops: [(Double, RGBA)] = fromFloor ? [(0, rgba(c, 0)), (1, rgba(c, 0.95))] : [(0, rgba(c, 0)), (0.5, rgba(c, 1)), (1, rgba(c, 0))]
            rrFill(x, y, w, h, w / 2, .linear(x0: 0, y0: y, x1: 0, y1: y + h, stops: stops))
        } else if kind == "dots" {
            let d = max(2.2, w * 0.8), step = d + 2, n = max(1, Int(floor(h / step)))
            for i in 0..<n {
                let fi = Double(i), fn = Double(n)
                let yy = fromFloor ? yc - d / 2 - fi * step : yc - (fn - 1) * step / 2 + fi * step
                let a = fromFloor ? 1 - fi / (fn + 2) : 1 - abs(fi - (fn - 1) / 2) / fn
                cv.fillCircle(x + w / 2, yy, d / 2, .solid(rgba(c, a)))
            }
        } else {
            rrFill(x, y, w, h, w / 2, .solid(rgba(c, 0.95)))
        }
    }
    private func barsOutside(_ kind: String) {
        cv.save(); cv.lighter = true
        let halo = kind == "pillars" ? 5.0 : 2.2, haloA = kind == "pillars" ? 0.16 : 0.2
        if st.fs { barsFullScreen(kind, halo, haloA); cv.restore(); return }
        let n = 16
        for side in [-1, 1] {
            SIDE = side
            var x = side < 0 ? D.x0 + 0.5 : D.x1 - 0.5
            for i in 0..<n {
                let f = Double(i) / Double(n - 1), taper = pow(1 - f, 1.8), bw = 7 - 5 * f
                let h = min(56, (2 + 22 * taper) + level(f * 0.8) * 50 * (0.04 + 0.96 * taper)) * barGrow(0.25 + 0.75 * f)
                let bx = side < 0 ? x - bw : x
                let col = macColour(side < 0 ? 0.3 - f * 0.3 : 0.7 + f * 0.3)
                if kind == "frosted" { cv.globalAlpha = haloA; rrFill(bx - halo, midY - h / 2 - halo, bw + 2 * halo, h + 2 * halo, (bw + 2 * halo) / 2, .solid(rgba(col, 1))); cv.globalAlpha = 1 }
                else if kind == "pillars" { cv.globalAlpha = haloA; macBar("pillars", bx - halo / 2, midY, bw + halo, h * 1.12, col, false); cv.globalAlpha = 1 }
                macBar(kind, bx, midY, bw, h, col, false)
                x += Double(side) * (bw + 3)
            }
        }
        SIDE = 0
        cv.restore()
    }
    /// full screen: one visualizer from the screen's centre, every bar rising from the very bottom edge; bass in
    /// the middle, treble toward both ends, the same colours on both sides
    private func barsFullScreen(_ kind: String, _ halo: Double, _ haloA: Double) {
        let cx = (D.x0 + D.x1) / 2, floorY = st.T / st.scale, bw = 5.0, gap = 3.0, n = Int(floor(st.reachW / (bw + gap)))
        guard n > 1 else { return }
        for i in 0..<n {
            let f = Double(i) / Double(n - 1), ends = 1 - pow(max(0, (f - 0.85) / 0.15), 2)     // only the last bars ease off
            let col = macColour(0.5 - 0.5 * cos(f * .pi))
            for side in [-1, 1] {
                SIDE = side; let h = max(2, (2 + level(f) * 30) * ends) * barGrow(f); SIDE = 0
                let bx = side < 0 ? cx - Double(i + 1) * (bw + gap) + gap / 2 : cx + Double(i) * (bw + gap) + gap / 2
                if kind == "frosted" { cv.globalAlpha = haloA; rrFill(bx - halo, floorY - h - halo, bw + 2 * halo, h + 2 * halo, (bw + 2 * halo) / 2, .solid(rgba(col, 1))); cv.globalAlpha = 1 }
                else if kind == "pillars" { cv.globalAlpha = haloA; macBar("pillars", bx - halo / 2, floorY, bw + halo, h * 1.12, col, true); cv.globalAlpha = 1 }
                macBar(kind, bx, floorY, bw, h, col, true)
            }
        }
    }
    private func barsInside(_ kind: String) {
        cv.save(); cv.lighter = true
        clipDock()
        // thin bars like the ones beside the Dock (5 wide, 3 apart, as in full screen), as many as fit, centred
        let bw = 5.0, gap = 3.0, inner = D.x1 - D.x0 - 20, m = max(2, Int(floor((inner + gap) / (bw + gap))))
        let x0 = (D.x0 + D.x1) / 2 - (Double(m) * (bw + gap) - gap) / 2
        for i in 0..<m {
            let f = Double(i) / Double(m - 1)
            let h = (2 + level(f) * 38) * barGrow(abs(f - 0.5) * 0.5)
            cv.globalAlpha = 0.3 * INF
            macBar(kind, x0 + Double(i) * (bw + gap), D.y1 - 2, bw, h, macColour(0.3 + 0.4 * f), true)
        }
        cv.restore(); cv.restore()
    }

    // MARK: waves (stills 15, 16, 17; the flowy rim of still 14 in the new light)
    private func envelope(_ k: Double, _ len: Double) -> Double {
        let u = k / len
        if st.fs { return pow(max(0, 1 - u * u), 1.6) }
        let e = min(1, k / 26); return pow(max(0, 1 - u), 1.6) * (e * e * (3 - 2 * e))
    }
    private var REV = 1.0        // how far a look has grown in or out at the Dock (0...1)
    // while a look comes in or goes at the Dock, its side waves are shorter and lower: they grow out of the
    // Dock's ends and shrink back into them
    private func growLen() -> Double { st.fs ? st.reachW : 300 * (0.06 + 0.94 * easeOut(REV)) }
    private func growAmp() -> Double { st.fs ? 0.6 : pow(REV, 0.8) }
    private func growFade() -> Double { st.fs ? 1 : clamp01(REV * 2.2) }
    private var INF = 1.0        // how far the light inside the Dock has faded in (0...1)
    private var FRONT = 1.0      // full screen arriving: how far the wave has been drawn out from the centre (0...1)
    private var SPARK_IN = 1.0   // the spark's own ease-in (size and brightness)
    private func frontLen(_ len: Double) -> Double { len * FRONT }
    private func frontGain(_ k: Double, _ len: Double) -> Double { FRONT >= 1 ? 1 : pow(clamp01((frontLen(len) - k) / 110), 1.5) }
    private func frontSparks(_ start: Double, _ len: Double) {
        if FRONT >= 1 { return }
        let L = frontLen(len), fade = (1 - FRONT * FRONT) * SPARK_IN, rad = 16 * (0.15 + 0.85 * SPARK_IN)
        cv.save(); cv.lighter = true
        for x in [start - L, start + L] {
            let a35 = (200 * fade).rounded(.toNearestOrAwayFromZero) / 255
            cv.fillRect(x - rad, midY - rad, rad * 2, rad * 2, .radial(cx: x, cy: midY, r: rad, stops: [(0, white(0.95 * fade)), (0.35, rgba(MAC[0], a35)), (1, rgba(MAC[1], 0))]))
            // a short bright streak trailing back toward the centre
            cv.strokePolyline([(x, midY), (start, midY)], width: 1.6,
                              .linear(x0: x, y0: 0, x1: start, y1: 0, stops: [(0, white(0.6 * fade)), (min(1, 60 / max(1, L)), white(0))]))
        }
        cv.restore()
    }
    private func siriSide() {
        cv.save(); cv.lighter = true
        let len = growLen()
        let layers: [([Double], Double, Double, Double, Double, Double, Double, Double)] = [
            (MAC[0], 22, 0.050, 0.0, band(0.08), 2.6, 0, 0.3), (MAC[min(1, MAC.count - 1)], 17, 0.067, 1.7, band(0.4), 3.3, 0.25, 0.65),
            (MAC[min(2, MAC.count - 1)], 13, 0.083, 3.1, band(0.75), 4.0, 0.55, 1)]
        // full screen: each curve is one unbroken path from one end of the screen to the other; at the Dock: one
        // path out of each end
        let pieces: [(side: Int, start: Double)] = st.fs ? [(0, D.x0)] : [(-1, D.x0 + 1), (1, D.x1 - 1)]
        for pc in pieces {
            for (col, amp0, fr, ph, lv, sp, lo, hi) in layers {
                let amp = amp0 * (0.3 + 1.15 * max(lv, react * 0.75)) * growAmp()
                func yAt(_ k: Double, _ side: Int) -> Double {
                    let d = along(k)
                    let wv = st.fs ? sin(Double(side) * k * fr + ph) * (0.55 + 0.45 * sin(t * sp * 0.55 + ph * 2)) : sin(d * fr + ph + Double(side) - t * sp)
                    CSIDE = side
                    return midY + wv * amp * sideBlend(k, side, len) * (1 + 1.5 * pulseAt(d, .lift, lo, hi, true)) * envelope(k, len) * (st.fs ? frontGain(k, len) : 1)
                }
                let gr: Paint = st.fs
                    ? .linear(x0: pc.start - len, y0: 0, x1: pc.start + len, y1: 0, stops: [(0, rgba(col, 0)), (0.5, rgba(col, 1)), (1, rgba(col, 0))])
                    : .linear(x0: pc.start, y0: 0, x1: pc.start + Double(pc.side) * len, y1: 0, stops: [(0, rgba(col, 1)), (1, rgba(col, 0))])
                var pts: [(Double, Double)] = []
                if st.fs { let L = frontLen(len); var x = -L; while x <= L { pts.append((pc.start + x, yAt(abs(x), x < 0 ? -1 : 1))); x += 1.5 } }
                else { var k = 0.0; while k <= len { pts.append((pc.start + Double(pc.side) * k, yAt(k, pc.side))); k += 1.5 } }
                for (w, a) in [(7.0, 0.16), (2.2, 0.85)] {
                    cv.globalAlpha = a * growFade()
                    cv.strokePolyline(pts, width: w, gr)
                }
            }
            if st.fs { frontSparks(pc.start, len) }
        }
        cv.restore()
    }
    private func silkSide() {
        cv.save(); cv.lighter = true
        let len = growLen(), amp = 20 * (0.3 + 1.3 * react) * growAmp(), fat = (0.85 + 0.65 * react) * (st.fs ? 1 : 0.4 + 0.6 * REV)
        func smooth(_ u: Double) -> Double { u * u * (3 - 2 * u) }
        // one point of the ribbon at distance k from where it starts: x, centre y, thickness
        func at(_ k: Double, _ side: Int, _ x: Double) -> (Double, Double, Double) {
            let d = along(k)
            let main = st.fs ? sin(Double(side) * k * 0.058) * (0.55 + 0.45 * sin(silkPhase * 0.6)) : sin(d * 0.058 + Double(side) - silkPhase)
            let shimmer = st.fs ? sin(Double(side) * k * 0.21) * sin(t * 9) : sin(d * 0.21 - t * 9)
            let fg = st.fs ? frontGain(k, len) : 1
            CSIDE = side
            let y = midY + (main * amp * sideBlend(k, side, len) * (1 + 1.1 * pulseAt(d, .lift, 0, 0.45, true)) + shimmer * 2.4 * pulseAt(d, .glow, 0.45, 1, true)) * envelope(k, len) * fg
            // the ribbon tapers in where it leaves the Dock, so it has no flat end there
            let th = (1 + 9 * pow(max(0, st.fs ? 1 - pow(k / len, 2) : 1 - k / len), 1.4)) * fat * (1 + 0.55 * pulseAt(d, .lift, 0, 1, true))
                     * (st.fs ? 0.25 + 0.75 * fg : 0.15 + 0.85 * smooth(min(1, k / 18)))
            return (x, y, th)
        }
        let pieces: [(side: Int, start: Double)] = st.fs ? [(0, D.x0)] : [(-1, D.x0 + 1), (1, D.x1 - 1)]
        let m0 = MAC[0], m1 = MAC[min(1, MAC.count - 1)], m2 = MAC[min(2, MAC.count - 1)]
        for pc in pieces {
            var pts: [(Double, Double, Double)] = []
            if st.fs { let L = max(1.5, frontLen(len)); var x = -L; while x <= L { pts.append(at(abs(x), x < 0 ? -1 : 1, pc.start + x)); x += 1.5 } }
            else { var k = 0.0; while k <= len { pts.append(at(k, pc.side, pc.start + Double(pc.side) * k)); k += 1.5 } }
            let gr: Paint, gl: Paint
            if st.fs {
                gr = .linear(x0: pc.start - len, y0: 0, x1: pc.start + len, y1: 0, stops: [(0, rgba(m2, 0)), (0.275, rgba(m1, 0x99 / 255.0)), (0.5, rgba(m0, 0xcc / 255.0)), (0.725, rgba(m1, 0x99 / 255.0)), (1, rgba(m2, 0))])
                gl = .linear(x0: pc.start - len * 0.7, y0: 0, x1: pc.start + len * 0.7, y1: 0, stops: [(0, white(0)), (0.5, white(0xcc / 255.0)), (1, white(0))])
            } else {
                gr = .linear(x0: pc.start, y0: 0, x1: pc.start + Double(pc.side) * len, y1: 0, stops: [(0, rgba(m0, 0xcc / 255.0)), (0.45, rgba(m1, 0x99 / 255.0)), (1, rgba(m2, 0))])
                gl = .linear(x0: pc.start, y0: 0, x1: pc.start + Double(pc.side) * len * 0.7, y1: 0, stops: [(0, white(0xcc / 255.0)), (1, white(0))])
            }
            let centre = pts.map { ($0.0, $0.1) }
            // the glow: a faint wide stroke along the ribbon's centre line (not around its outline)
            let fade = growFade()
            cv.globalAlpha = 0.16 * fade; cv.strokePolyline(centre, width: 16, gr)
            // the ribbon itself
            cv.globalAlpha = fade
            cv.fillRibbon(top: pts.map { ($0.0, $0.1 - $0.2 / 2) }, bottom: pts.map { ($0.0, $0.1 + $0.2 / 2) }, gr)
            // a lighter core line
            cv.strokePolyline(centre, width: 1.2, gl)
            cv.globalAlpha = 1
            if st.fs { frontSparks(pc.start, len) }
        }
        cv.restore()
    }
    private func rimFlow() {
        cv.save(); cv.lighter = true
        // the line turns the bottom corners on its own soft curve (a third of the Dock's height, at most 20 pt),
        // rounder than the Dock's real corners, which the box and the glass follow
        let ins = 3.0, r = max(2, min((D.y1 - D.y0) * 0.34, 20 / st.scale) - ins), yb = D.y1 - ins, xa = D.x0 + ins, xb = D.x1 - ins
        var pts: [(Double, Double)] = []
        if st.fs { var x = D.x0; while x <= D.x1 { pts.append((x, yb)); x += 2 } }
        else {
            // the line starts up each side at the height where the side waves leave the Dock, so they join with no gap
            var y = midY; while y < yb - r { pts.append((xa, y)); y += 2 }
            var a = Double.pi; while a >= Double.pi / 2 - 1e-6 { pts.append((xa + r + cos(a) * r, yb - r + sin(a) * r)); a -= 0.06 }
            var x = xa + r; while x <= xb - r { pts.append((x, yb)); x += 2 }
            a = Double.pi / 2; while a >= -1e-6 { pts.append((xb - r + cos(a) * r, yb - r + sin(a) * r)); a -= 0.06 }
            y = yb - r - 2; while y >= midY - 1e-6 { pts.append((xb, y)); y -= 2 }
        }
        guard pts.count > 1 else { cv.restore(); return }
        var L = 0.0; var s = [0.0]
        for i in 1..<pts.count { L += hypot(pts[i].0 - pts[i - 1].0, pts[i].1 - pts[i - 1].1); s.append(L) }
        // the swells start in the middle and travel out to both ends, carrying on into the side waves
        func dcOf(_ u: Double) -> Double { abs(u - 0.5) * 2 }
        func lit(_ u: Double) -> Double {
            let dc = dcOf(u)
            return min(1, 0.18 + 0.82 * pow(0.5 + 0.5 * sin(dc * .pi * 2.2 - t * 1.6), 3) * (0.7 + 0.3 * cos(dc * .pi * 0.5)) * (0.7 + 0.45 * band(u)))
        }
        let ripple = 1.2 * (0.7 + 0.35 * react)     // the rim answers the music gently; the side waves carry the rest
        let mid = (D.x0 + D.x1) / 2, half = (D.x1 - D.x0) / 2
        func dist(_ x: Double) -> Double { st.centre ? abs(x - mid) : half - abs(x - mid) }
        // only the stronger low and middle beats run along the rim (as with the edge light's sparks), not every note
        func rimPulse(_ x: Double, _ use: Use = .lift) -> Double {
            CSIDE = x < mid ? -1 : 1; let v = pulseAt(dist(x), use, 0, 0.5, minK: 0.65) * (st.centre ? 1 : 0.7); CSIDE = 0; return v
        }
        var path: [(Double, Double)] = []
        var i = 0
        while i < pts.count {
            let u = s[i] / L, pp = rimPulse(pts[i].0)
            let dc = dcOf(u)
            // the straight stretches up the sides stay still where they meet the waves; the swing eases in along the corner
            let onBottom = st.fs ? 1 : clamp01((pts[i].1 - (yb - r)) / r)
            let wob = (sin(dc * .pi * 4.5 - t * 2.2) * ripple * (1 + 1.2 * pp) - pp * 2.2) * onBottom
            path.append((pts[i].0, pts[i].1 + wob))
            i += 2
        }
        for (w, k) in [(14.0, 0.12), (7.0, 0.28), (2.4, 1.0)] {
            var stops: [(Double, RGBA)] = []
            for j in 0...24 {
                let u = Double(j) / 24, c = macColour(u)
                let a = min(1, lit(u) + 0.45 * rimPulse(D.x0 + u * (D.x1 - D.x0), .glow)) * k * INF
                stops.append((u, rgba(c, max(0, min(1, a)))))
            }
            cv.strokePolyline(path, width: w, .linear(x0: D.x0, y0: 0, x1: D.x1, y1: 0, stops: stops))
        }
        cv.restore()
    }
    private func edgeLight() {
        cv.save(); cv.lighter = true
        let y = D.y1 - 4, x0 = D.x0 + D.r * 0.8, x1 = D.x1 - D.r * 0.8
        var stops: [(Double, RGBA)] = []
        let mx = (D.x0 + D.x1) / 2, hf = (D.x1 - D.x0) / 2
        for i in 0...80 {
            let u = Double(i) / 80, x = D.x0 + u * (D.x1 - D.x0)
            CSIDE = x < mx ? -1 : 1
            let pp = (st.centre ? pulseAt(abs(x - mx), .glow, 0, 0.5) : pulseAt(hf - abs(x - mx), .glow, 0, 0.5) * 0.6) * 0.4
            CSIDE = 0
            let a = min(0.6, 0.08 + 0.35 * react * (0.85 + 0.15 * sin(abs(u - 0.5) * 6 - t * 1.5)) + 0.35 * pp)
            stops.append((u, rgba(macColour(u), max(0, a))))
        }
        let gr: Paint = .linear(x0: x0, y0: 0, x1: x1, y1: 0, stops: stops)
        for (w, a) in [(8.0, 0.14), (2.0, 0.7)] { cv.globalAlpha = a * INF; cv.strokePolyline([(x0, y), (x1, y)], width: w, gr) }
        // each beat pulse as a bright spark running along the edge (out from the centre, or in from the ends)
        for p in pulses {
            if p.local || p.at > 0.5 || p.k < 0.65 { continue }      // sparks only for the stronger low and middle notes
            let age = t - p.born, travelled = age * p.sp, fade = exp(-age * p.life) * p.k * p.glow * 0.45
            if fade < 0.03 { continue }
            var xs = st.centre ? [mx - travelled, mx + travelled] : [D.x0 + travelled * 0.6, D.x1 - travelled * 0.6]
            if p.side != 0 { xs = xs.filter { ($0 < mx ? -1 : 1) == p.side } }   // a one-side note's spark runs on its side only
            for x in xs {
                if x < x0 - 4 || x > x1 + 4 || (!st.centre && abs(x - mx) < 4) { continue }
                let c = p.col, half = p.w * 1.15
                let sp: Paint = .linear(x0: x - half, y0: 0, x1: x + half, y1: 0, stops: [(0, rgba(c, 0)), (0.5, rgba(c, min(1, fade))), (1, rgba(c, 0))])
                for (w, a) in [(mixN(12, 6, p.at), 0.45), (mixN(3.5, 2, p.at), 1.0)] {
                    cv.globalAlpha = a * INF; cv.strokePolyline([(x - half, y), (x + half, y)], width: w, sp)
                }
                let hr = mixN(9, 5, p.at)
                cv.globalAlpha = INF
                cv.fillRect(x - hr, y - hr, hr * 2, hr * 2, .radial(cx: x, cy: y, r: hr, stops: [(0, white(min(1, fade * 0.5))), (1, white(0))]))
            }
        }
        cv.restore()
    }

    // MARK: glass inside the Dock: a blurred, upside-down reflection hanging from the top edge, and a fainter
    // refraction, bent further sideways and with its colours swapped
    private func withGlass(_ fn: () -> Void) {
        fn()
        if !st.glass { return }
        let box = dockBox()
        let hb = (x: floor(box.x / 2), y: floor(box.y / 2), w: ceil(box.w / 2) + 1, h: ceil(box.h / 2) + 1)
        let gw = Int(ceil(Double(canvasW) / 2)), gh = Int(ceil(Double(canvasH) / 2))
        let half = Affine(base.a / 2, base.b / 2, base.c / 2, base.d / 2, base.e / 2, base.f / 2)
        let idx = cv.beginGlass(width: gw, height: gh)
        let keepFade = cv.fade; cv.fade = 1        // the picture is faded once, when it is drawn in
        let passes: [(Double, Double, [[Double]], Double)] = [(0.34, sin(t * 0.6) * 1.5, MAC, 0.32), (0.26, 2.5 + 1.5 * sin(t * 0.9), MAC.reversed(), 0.18)]
        for (k, dx, cols, alpha) in passes {
            cv.setTransform(half); cv.translate(dx, D.y0 + k * D.y1); cv.scale(1, -k); cv.globalAlpha = alpha / 0.32
            let keepMAC = MAC; MAC = cols; fn(); MAC = keepMAC
        }
        cv.globalAlpha = 1
        cv.endGlass(); cv.fade = keepFade
        cv.save(); cv.setTransform(.identity)
        cv.globalAlpha = 0.32 * INF; cv.lighter = true
        cv.drawGlass(idx, x: hb.x * 2, y: hb.y * 2, w: hb.w * 2, h: hb.h * 2, pictureSize: SIMD2(Float(gw), Float(gh)))
        cv.restore()
        // a soft sheen along the glass's top inner edge, brighter with the music
        clipDock()
        let sh: Paint = .linear(x0: 0, y0: D.y0, x1: 0, y1: D.y0 + (D.y1 - D.y0) * 0.45,
                                stops: [(0, white((0.05 + 0.06 * min(1, st.loud * 1.5)) * INF)), (1, white(0))])
        cv.fillRect(D.x0, D.y0, D.x1 - D.x0, (D.y1 - D.y0) * 0.45, sh)
        cv.restore()
    }
    private func dockBox() -> (x: Double, y: Double, w: Double, h: Double) {
        let ps = [(D.x0, D.y0), (D.x1, D.y0), (D.x0, D.y1), (D.x1, D.y1)].map { base.apply($0.0, $0.1) }
        let xs = ps.map { Double($0.x) }, ys = ps.map { Double($0.y) }, pad = 6 * dpr
        let x = max(0, floor(xs.min()! - pad)), y = max(0, floor(ys.min()! - pad))
        return (x, y, min(Double(canvasW) - x, ceil(xs.max()! - x + pad)), min(Double(canvasH) - y, ceil(ys.max()! - y + pad)))
    }

    // MARK: one frame
    /// What this view's look is in the middle of: coming in or going (on/off), changing style, or crossfading the
    /// bottom light. Each change keeps what it changed from and when; it is cleared once its time is up.
    private struct Switches {
        var on: Bool? = nil, onAt = -10.0                   // showing last frame (nil: first frame), and since when
        var look: FrameState? = nil                         // the look drawn last frame
        var swap: (from: FrameState, at: Double)? = nil     // a style change in progress (1.1 s)
        var inner: String? = nil                            // the bottom light drawn last frame
        var innerFade: (from: String, at: Double)? = nil    // a bottom-light crossfade in progress (0.5 s)
    }
    private var sw = Switches()
    private func lookKey(_ s: FrameState) -> String { s.style == "bars" ? "bars|" + s.barLook : "wave|" + s.waveLook }

    func frame(_ s: FrameState, canvas: Canvas, dpr: Double, viewW: Double, viewH: Double, now: Double) {
        cv = canvas
        st = s; BANDS = s.bands; BL = s.bandsL; BR = s.bandsR; t = s.t; MAC = s.colours.isEmpty ? MAC : s.colours
        self.dpr = dpr; self.now = now
        canvasW = Int((viewW * dpr).rounded()); canvasH = Int((viewH * dpr).rounded())
        if !s.show { return }
        updatePulses()
        // each view draws one place (the Dock, or the screen's bottom edge); `on` says whether its look shows
        if let w = sw.on, s.on != w { sw.onAt = now }
        sw.on = s.on
        let p = now - sw.onAt
        var tr: Transition? = nil
        if !s.on { sw.look = nil; return }
        if s.fs && p < 0.75 { tr = Transition(dir: .into, u: clamp01(p / 0.75), kind: .arrive) }
        else if !s.fs && p < 0.4 { tr = Transition(dir: .into, u: clamp01(p / 0.38), kind: .arrive) }
        // changing look: the old one goes its own way, then the new one comes in its own way
        if let n = sw.inner, s.inner != n { sw.innerFade = (n, now) }
        sw.inner = s.inner
        if let f = sw.innerFade, f.from == s.inner || now - f.at >= 0.5 { sw.innerFade = nil }
        if let last = sw.look, lookKey(s) != lookKey(last) { sw.swap = (last, now) }
        sw.look = s
        if let sp = sw.swap {
            let q = now - sp.at
            if q >= 1.1 { sw.swap = nil }
            else {
                if q < 0.4 {
                    var old = s; old.style = sp.from.style; old.barLook = sp.from.barLook; old.waveLook = sp.from.waveLook; old.inner = sp.from.inner
                    drawLooks(old, Transition(dir: .out, u: q / 0.4, kind: .swap))
                }
                if tr == nil { tr = Transition(dir: .into, u: clamp01((q - 0.25) / 0.75), kind: .swap) }
            }
        }
        drawLooks(s, tr)
        st = s
    }

    // Each kind of look has its own way in and out (tr: nil when settled):
    //   waves at the Dock grow out of its ends; bars grow up from the floor, the middle first;
    //   full screen arriving: a bright point at the centre shoots out to both ends, drawing the wave behind it
    private struct Transition { enum Dir { case into, out }; enum Kind { case arrive, swap }; var dir: Dir; var u: Double; var kind: Kind }
    private var TR: Transition? = nil
    private func clamp01(_ v: Double) -> Double { max(0, min(1, v)) }
    private func easeOut(_ u: Double) -> Double { 1 - pow(1 - u, 3) }
    private func easeIn(_ u: Double) -> Double { u * u * u }
    private func easeInOut(_ u: Double) -> Double { u < 0.5 ? 4 * u * u * u : 1 - pow(-2 * u + 2, 3) / 2 }
    /// how tall a bar is during a switch; f = its distance from the middle (0) to the far end (1)
    private func barGrow(_ f: Double) -> Double {
        guard let tr = TR else { return 1 }
        if tr.dir == .into { return easeOut(clamp01(tr.u * 1.7 - f * 0.7)) }
        if st.fs { return 1 }
        return 1 - easeInOut(clamp01(tr.u * 1.4 - (1 - f) * 0.4))
    }
    /// the light along the bottom edge, crossfading for half a second when it is changed
    private func innerParts(_ s: FrameState) -> [(() -> Void, Double)] {
        let fnOf = { (v: String) -> () -> Void in v == "edge" ? self.edgeLight : self.rimFlow }
        if let f = sw.innerFade { let u = easeInOut((now - f.at) / 0.5); return [(fnOf(f.from), 1 - u), (fnOf(s.inner), u)] }
        return [(fnOf(s.inner), 1)]
    }
    private func drawLooks(_ s: FrameState, _ tr: Transition?) {
        CSIDE = 0
        st = s; TR = tr; REV = 1; INF = 1; FRONT = 1; SPARK_IN = 1; cv.fade = 1
        // window points -> device pixels, then the Dock's edge (still space lies along the bottom), then still units
        let k = s.scale, ww = s.W, hh = s.H
        let edge = s.edge == "left" ? Affine(0, 1, -1, 0, ww, 0) : s.edge == "right" ? Affine(0, -1, 1, 0, 0, hh) : Affine.identity
        D = (x0: s.x0 / k, x1: (s.x0 + s.len) / k, y0: (s.T - s.y0 - s.thick) / k, y1: (s.T - s.y0) / k, r: s.radius / k)
        if s.fs { let c = (D.x0 + D.x1) / 2; D.x0 = c; D.x1 = c }
        midY = (D.y0 + D.y1) / 2
        var m = Affine(dpr, 0, 0, dpr, 0, 0).translated(-s.ox, -s.oy).multiplied(edge).scaled(k, k)
        if let tr, s.calm {
            // Reduce Motion: no growing, sparks or sinking; the look just fades in or out where it is
            TR = nil
            cv.fade = tr.dir == .into ? easeInOut(clamp01(tr.u)) : 1 - easeInOut(clamp01(tr.u))
        } else if let tr {
            // in still units: dy moves the look down
            let wave = s.style != "bars"
            var dy = 0.0
            if !s.fs {
                // at the Dock: waves grow out of the Dock's ends (and draw back into them when swapped away); bars
                // rise from the middle (and sink when swapped away)
                REV = tr.dir == .into ? easeOut(tr.u) : 1 - easeInOut(tr.u)
            } else if tr.dir == .out {
                // full screen, swapped away: the old look sinks off the bottom
                dy = 120 / k * easeIn(clamp01(tr.u))
            } else {
                // full screen arriving: the spark grows in, then shoots out to both ends drawing the wave
                if wave { SPARK_IN = easeOut(clamp01(tr.u / 0.22)); FRONT = easeInOut(clamp01((tr.u - 0.26) / 0.74)); INF = clamp01((tr.u - 0.2) * 1.6) }
            }
            m = m.translated(0, dy)
        }
        base = m
        cv.setTransform(base)
        let out = s.fs ? (s.style == "bars" || s.fsSides) : s.outside, inn = s.inside && !s.fs
        func inDock(_ fn: () -> Void) {
            cv.save(); cv.clipRoundRect(D.x0 + 1, D.y0 + 1, D.x1 - D.x0 - 2, D.y1 - D.y0 - 2, D.r - 1)
            INF = REV < 1 ? easeInOut(REV) : 1
            withGlass(fn); cv.restore()
        }
        if s.style == "bars" {
            if out { barsOutside(s.barLook) }
            if inn { inDock { barsInside(s.barLook) } }
        } else {
            if out { s.waveLook == "silk" ? silkSide() : siriSide() }
            if inn { for (fn, kk) in innerParts(s) { inDock { let keep = INF; INF *= kk; fn(); INF = keep } } }
            if s.fs && s.fsLight {
                // the screen's whole bottom edge stands in for the Dock's bottom edge
                D = (x0: 0, x1: s.W / k, y0: s.T / k - 47, y1: s.T / k + 1.5, r: 3)
                for (fn, kk) in innerParts(s) { let keep = INF; INF *= kk; fn(); INF = keep }
            }
        }
    }
}
