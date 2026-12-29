// Dock Wave · the accent colours of a cover: vivid ones with a real place in the picture, not skin tones or small logos.
// Needs: Palette (hex colours).
// Gives: Palette.accents, OKColour (colours by lightness, vividness and hue).
import AppKit

extension Palette {
    /// The cover's accent colours, up to three, the leading one in the middle: vivid colours with a real place in the
    /// picture (a title, a neon sign, a jacket), not skin and other warm tones, and not a small logo. Worked out in OKLCH, where equal
    /// steps look equal, so red, yellow and green compete fairly. Always three colours; a picture with fewer accents
    /// is filled up with shades of its own.
    static func accents(in img: CGImage) -> [NSColor] {
        let w = 160, h = 90
        var px = [UInt8](repeating: 0, count: w * h * 4)
        guard let ctx = CGContext(data: &px, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return [.white] }
        ctx.interpolationQuality = .medium
        ctx.draw(img, in: CGRect(x: 0, y: 0, width: w, height: h))

        let bins = 72                                              // 5 degrees of hue each
        var inBin = [[OKColour]](repeating: [], count: bins)
        var seen = 0.0
        for i in stride(from: 0, to: px.count, by: 4) {
            let c = OKColour(r: Double(px[i]) / 255, g: Double(px[i + 1]) / 255, b: Double(px[i + 2]) / 255)
            guard c.l > 0.12 else { continue }                     // black bars and shadows say nothing
            seen += 1
            if c.chroma > 0.02, c.l > 0.25 { inBin[min(bins - 1, Int(c.hue / 360 * Double(bins)))].append(c) }
        }
        let plain = [NSColor(hex: "C9D3DE"), NSColor(hex: "F4F7FA"), NSColor(hex: "C9D3DE")]   // no colour: soft whites
        guard seen > 0 else { return plain }

        // each hue with its neighbours (25 degrees in all): how much of the picture is vividly that colour, and how vivid
        struct Accent { let hue: Double, score: Double, area: Double, colour: OKColour, skin: Bool }
        let found: [Accent] = (0..<bins).compactMap { b in
            let near = (-2...2).flatMap { inBin[(b + $0 + bins) % bins] }.sorted { $0.chroma > $1.chroma }
            guard near.count > 12 else { return nil }
            let top = near[near.count / 20].chroma                 // its vivid end, a few stray pixels aside
            let vivid = near.prefix { $0.chroma > top * 0.6 }      // that colour itself, without its dull surroundings
            let area = Double(vivid.count) / seen, n = Double(vivid.count)
                        let c = OKColour(l: vivid.reduce(0) { $0 + $1.l } / n, a: vivid.reduce(0) { $0 + $1.a } / n, b: vivid.reduce(0) { $0 + $1.b } / n)
            // a logo or a badge is no accent of the picture; a title may be small, if it is really vivid
            guard area > (c.chroma > 0.125 ? 0.004 : 0.012) else { return nil }
            // skin, hair, wood and warm light are in nearly every thumbnail: anything else comes first unless it is slight
            let skin = c.chroma < 0.15 && (33...95).contains(c.hue) || c.chroma < 0.11 && (5...33).contains(c.hue)
            return Accent(hue: c.hue, score: pow(area, 0.75) * pow(c.chroma, 1.6) * (skin ? 0.3 : 1), area: area, colour: c, skin: skin)
        }.sorted { $0.score > $1.score }

        var picks: [Accent] = []
        for f in found where picks.count < 3 {
            guard f.score > (picks.first?.score ?? 0) * 0.13 else { break }
            if !picks.isEmpty, f.skin || f.colour.chroma < 0.045 { continue }   // skin or a muddy tone is never a second colour
            if picks.allSatisfy({ abs(remainder(f.hue - $0.hue, 360)) > 35 }) { picks.append(f) }
        }
        guard let main = picks.first?.colour, main.chroma > 0.03 else { return plain }
        let shade = main.glowing.moved(l: -0.14, chroma: 0.95), tint = main.glowing.moved(l: 0.12, chroma: 0.7)
        switch picks.count {
        case 1: return [shade, main.glowing, tint].map(\.colour)
        case 2: return [shade, main.glowing, picks[1].colour.glowing].map(\.colour)
        default: return [picks[1].colour.glowing, main.glowing, picks[2].colour.glowing].map(\.colour)
        }
    }
}

/// A colour as lightness, and a and b (OKLab): its chroma is how vivid it is, its hue where on the wheel.
struct OKColour {
    var l, a, b: Double
    var chroma: Double { hypot(a, b) }
    var hue: Double { let d = atan2(b, a) * 180 / .pi; return d < 0 ? d + 360 : d }

    init(l: Double, a: Double, b: Double) { self.l = l; self.a = a; self.b = b }
    init(r: Double, g: Double, b: Double) {
        func lin(_ v: Double) -> Double { v <= 0.04045 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4) }
        let R = lin(r), G = lin(g), B = lin(b)
        let x = cbrt(0.4122214708 * R + 0.5363325363 * G + 0.0514459929 * B)
        let y = cbrt(0.2119034982 * R + 0.6806995451 * G + 0.1073969566 * B)
        let z = cbrt(0.0883024619 * R + 0.2817188376 * G + 0.6299787005 * B)
        self.init(l: 0.2104542553 * x + 0.7936177850 * y - 0.0040720468 * z,
                  a: 1.9779984951 * x - 2.4285922050 * y + 0.4505937099 * z,
                  b: 0.0259040371 * x + 0.7827717662 * y - 0.8086757660 * z)
    }
    /// bright and vivid enough to read as light on a dark Dock, its hue kept
    var glowing: OKColour {
        let k = max(chroma * 1.15, min(0.13, chroma * 2.2)) / max(chroma, 0.001)
        return OKColour(l: min(0.9, max(0.66, l)), a: a * k, b: b * k)
    }
    func moved(l dl: Double, chroma k: Double) -> OKColour { OKColour(l: min(0.95, max(0.5, l + dl)), a: a * k, b: b * k) }

    private var linear: [Double] {
        let x = pow(l + 0.3963377774 * a + 0.2158037573 * b, 3), y = pow(l - 0.1055613458 * a - 0.0638541728 * b, 3)
        let z = pow(l - 0.0894841775 * a - 1.2914855480 * b, 3)
        return [4.0767416621 * x - 3.3077115913 * y + 0.2309699292 * z, -1.2684380046 * x + 2.6097574011 * y - 0.3413193965 * z,
                -0.0041960863 * x - 0.7034186147 * y + 1.7076147010 * z]
    }
    /// as a screen colour; one too vivid for the screen loses vividness, never its hue
    var colour: NSColor {
        var c = self
        while c.linear.contains(where: { $0 < -0.001 || $0 > 1.001 }), c.chroma > 0.01 { c.a *= 0.96; c.b *= 0.96 }
        let v = c.linear.map { x -> CGFloat in let x = min(1, max(0, x)); return CGFloat(x <= 0.0031308 ? x * 12.92 : 1.055 * pow(x, 1 / 2.4) - 0.055) }
        return NSColor(srgbRed: v[0], green: v[1], blue: v[2], alpha: 1)
    }
}
