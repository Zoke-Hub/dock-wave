// Dock Wave · tests for the parts that need no Dock, sound or network. Run with ./test.sh
import AppKit

var failed = 0, passed = 0
func check(_ what: String, _ ok: Bool) { if ok { passed += 1 } else { failed += 1; print("FAILED: \(what)") } }

// versions
let v = Version("0.9.5")!
check("v prefix", Version("v0.9.6")! > v)
check("numbers, not text", Version("0.10.0")! > Version("0.9.6")!)
check("major wins", Version("v1.0.0")! > Version("0.99.99")!)
check("equal", !(Version("v0.9.5")! > v) && Version("v0.9.5")! == v)
for bad in ["", "v1", "1.2", "1.2.3.4", "1.2.x", "1..3", "0.9.6-beta", "vv1.2.3"] { check("not a version: \(bad)", Version(bad) == nil) }

// GitHub's reply
let sum = String(repeating: "ab", count: 32)
func reply(_ tag: String, name: String? = nil, digest: String? = "sha256:" + sum, host: String = "https://github.com/Zoke-Hub/dock-wave/releases/download/", extra: [String: Any] = [:]) -> Data {
    let n = name ?? "Dock-Wave-\(tag.dropFirst())-mac.dmg"
    var a: [String: Any] = ["name": n, "browser_download_url": host + "\(tag)/\(n)"]
    if let digest { a["digest"] = digest }
    let o: [String: Any] = ["tag_name": tag, "draft": false, "prerelease": false, "html_url": "https://github.com/Zoke-Hub/dock-wave/releases/tag/\(tag)", "assets": [a]]
    return try! JSONSerialization.data(withJSONObject: o.merging(extra) { $1 })
}
func found(_ d: Data) -> Release? { (try? UpdateRules.newer(in: d, than: v)) ?? nil }
func refuses(_ d: Data) -> Bool { do { _ = try UpdateRules.newer(in: d, than: v); return false } catch { return true } }
check("newer release", found(reply("v0.9.6"))?.version == Version("0.9.6") && found(reply("v0.9.6"))?.sha256 == sum)
check("same version", found(reply("v0.9.5")) == nil && !refuses(reply("v0.9.5")))
check("older version", found(reply("v0.9.4")) == nil)
check("draft", found(reply("v0.9.6", extra: ["draft": true])) == nil)
check("pre-release", found(reply("v0.9.6", extra: ["prerelease": true])) == nil)
check("Windows-only release", found(reply("v0.9.6", name: "Dock-Wave-0.9.6-windows-setup.exe")) == nil && !refuses(reply("v0.9.6", name: "x.exe")))
check("no checksum is noticed", found(reply("v0.9.6", digest: nil)) != nil && found(reply("v0.9.6", digest: nil))?.sha256 == nil)
check("other checksum kind", UpdateRules.checksum("sha512:" + sum) == nil && UpdateRules.checksum("sha256:abc") == nil)
check("file from elsewhere", refuses(reply("v0.9.6", host: "https://example.com/")))
check("not JSON", refuses(Data("<html>".utf8)))
check("rate-limit reply", refuses(Data(#"{"message":"API rate limit exceeded"}"#.utf8)))

// when a check is due
let now = Date()
check("never checked", UpdateRules.isDue(last: nil, now: now))
check("an hour ago", !UpdateRules.isDue(last: now.addingTimeInterval(-3600), now: now))
check("a day ago", UpdateRules.isDue(last: now.addingTimeInterval(-86400), now: now))
check("clock moved back", UpdateRules.isDue(last: now.addingTimeInterval(600), now: now))

// YouTube links
for u in ["https://www.youtube.com/watch?v=abc123&t=5s", "https://youtu.be/abc123?si=x", "https://m.youtube.com/shorts/abc123", "https://www.youtube.com/live/abc123"] {
    check("YouTube \(u)", CoverColour.youTubeID(u) == "abc123")
}
check("not a video", CoverColour.youTubeID("https://www.youtube.com/feed/subscriptions") == nil && CoverColour.youTubeID("https://example.com/watch?v=abc") == nil)

// colours picked from a picture
func pic(_ parts: [(String, Int)]) -> CGImage {
    let ctx = CGContext(data: nil, width: 64, height: 36, bitsPerComponent: 8, bytesPerRow: 256, space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    var x = 0
    for (h, w) in parts { ctx.setFillColor(NSColor(hex: h).cgColor); ctx.fill(CGRect(x: x, y: 0, width: w, height: 36)); x += w }
    return ctx.makeImage()!
}
func picked(_ p: [(String, Int)]) -> [String] { Palette.strongest(in: pic(p), crop: nil).map { $0.hexString } }
check("two colours", picked([("C83232", 40), ("2850B4", 24)]) == ["D93636", "3060D9"])
check("one colour", picked([("C83232", 64)]) == ["FF9696", "C31B1B"])
check("grey", picked([("808080", 64)]) == ["F4F7FA", "C9D3DE"])

// a cover's accents
func hues(_ p: [(String, Int)]) -> [Double] {
    Palette.accents(in: pic(p)).map { c in OKColour(r: c.redComponent, g: c.greenComponent, b: c.blueComponent).hue }
}
func near(_ a: Double, _ b: Double) -> Bool { abs(remainder(a - b, 360)) < 20 }
let red = 27.0, blue = 262.0                       // where red and blue sit on the OKLCH wheel
let skin = hues([("C89878", 58), ("E02020", 6)])   // a small red title beside a lot of skin
check("a small accent leads over skin", skin.count == 3 && near(skin[1], red))
let mixed = hues([("2050D0", 40), ("E02020", 8), ("C89878", 16)])
check("both accents found", mixed.count == 3 && mixed.contains { near($0, red) } && mixed.contains { near($0, blue) })
let yellow = 105.0
let title = hues([("101418", 48), ("E8E020", 11), ("E02020", 5)])   // a big yellow title and a small red badge
check("the bigger accent leads", title.count == 3 && near(title[1], yellow) && near(title[2], red))
check("skin is never a second colour", !mixed.contains { near($0, 60) })
check("one accent: its own shades", hues([("E02020", 64)]).allSatisfy { near($0, red) })
check("grey cover: soft whites", Palette.accents(in: pic([("808080", 64)])).map { $0.hexString } == ["C9D3DE", "F4F7FA", "C9D3DE"])
check("black cover: soft whites", Palette.accents(in: pic([("000000", 64)])).count == 3)

print("\(passed) passed, \(failed) failed")
exit(failed == 0 ? 0 : 1)
