// Dock Wave · colours: the presets and gradients, and the colours read from the wallpaper or the playing cover.
// Needs: Accents (a cover's colours), Settings (which colour is chosen), Screen Recording for a shuffling wallpaper, Automation for Cover.
// Gives: Palette (presets, gradients, strongest), WallpaperColour, CoverColour.
import AppKit
import ScreenCaptureKit

enum Palette {
    static let presets: [(String, NSColor)] = [
        ("Ice", NSColor(hex: "8FE3FF")), ("Rose", NSColor(hex: "FF7AB6")), ("Amber", NSColor(hex: "FFC15E")),
        ("Violet", NSColor(hex: "B69CFF")), ("Mint", NSColor(hex: "7CF2C2")), ("White", NSColor(hex: "F4F7FA")),
    ]
    static let gradients: [(String, [NSColor])] = [
        ("Mac light", [NSColor(hex: "7FD4FF"), NSColor(hex: "B892FF"), NSColor(hex: "FF8FCB")]),   // the look stills' colours
        ("Ice to Violet", [NSColor(hex: "8FE3FF"), NSColor(hex: "B69CFF")]),
        ("Amber to Rose", [NSColor(hex: "FFC15E"), NSColor(hex: "FF5E8A")]),
        ("Mint to Ice", [NSColor(hex: "7CF2C2"), NSColor(hex: "6FB8FF")]),
    ]
}

/// Keeps the wallpaper colour current: re-reads it when the picture changes (checked every few seconds).
final class WallpaperColour {
    private(set) var whole: [NSColor]?
    private(set) var behindDock: [NSColor]?
    var onChange: (() -> Void)?
    /// a shuffling or dynamic wallpaper can only be read with Screen Recording access; true while that is missing
    private(set) var needsScreenAccess = false
    private var timer: Timer?
    private var lastKey = ""
    private var lastSample = Date.distantPast
    var dockRegion: (screen: CGRect, pill: CGRect)?   // set by the app so "behind the Dock" knows where to look

    func start() {
        timer = Timer.scheduledTimer(withTimeInterval: 4, repeats: true) { [weak self] _ in self?.refresh(force: false) }
        RunLoop.main.add(timer!, forMode: .common)
        refresh(force: true)
    }

    func refresh(force: Bool) {
        guard let screen = NSScreen.screens.first(where: { $0.frame == dockRegion?.screen }) ?? NSScreen.main else { return }
        let url = NSWorkspace.shared.desktopImageURL(for: screen)
        let mod = (url.flatMap { try? FileManager.default.attributesOfItem(atPath: $0.path)[.modificationDate] as? Date })
        let key = "\(url?.path ?? "")|\(mod?.timeIntervalSince1970 ?? 0)|\(dockRegion?.pill ?? .zero)"
        var isDir: ObjCBool = false
        let isFile = url.map { FileManager.default.fileExists(atPath: $0.path, isDirectory: &isDir) && !isDir.boolValue } ?? false

        if isFile, let url, let img = Self.loadImage(url) {
            guard force || key != lastKey else { return }
            lastKey = key; needsScreenAccess = false
            apply(img, screen: screen.frame)
        } else if [.wallpaperWhole, .wallpaperDock].contains(Settings.shared.colourMode),
                  force || Date().timeIntervalSince(lastSample) > 30 {
            // (only while a wallpaper colour is chosen: this is the one thing that uses screen capture)
            // Shuffling or dynamic wallpaper with no single file: sample the desktop picture itself.
            lastSample = Date()
            let blocked = !CGPreflightScreenCaptureAccess()
            if blocked != needsScreenAccess { needsScreenAccess = blocked; onChange?() }
            if blocked { return }                  // the menu says so, instead of silently keeping the first preset
            let frame = screen.frame
            Task { @MainActor in if let img = await Self.captureWallpaper(frame: frame) { self.apply(img, screen: frame) } }
        }
    }

    private func apply(_ img: CGImage, screen: CGRect) {
        whole = Palette.strongest(in: img, crop: nil)
        if let r = dockRegion {
            // the band of the picture behind the Dock and a little around it, as a fraction of the screen
            let band = r.pill.insetBy(dx: -40, dy: -30)
            let fx = (band.minX - screen.minX) / screen.width, fw = band.width / screen.width
            let fy = 1 - (band.maxY - screen.minY) / screen.height, fh = band.height / screen.height
            behindDock = Palette.strongest(in: img, crop: CGRect(x: fx, y: fy, width: fw, height: fh))
        } else { behindDock = whole }
        onChange?()
    }

    private static func loadImage(_ url: URL) -> CGImage? {
        guard let src = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
        let opts: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: 256]
        return CGImageSourceCreateThumbnailAtIndex(src, 0, opts as CFDictionary)
    }

    private static func captureWallpaper(frame: CGRect) async -> CGImage? {
        guard let content = try? await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false),
              let display = content.displays.first(where: { CGFloat($0.width) == frame.width }) ?? content.displays.first
        else { return nil }
        let walls = content.windows.filter {
            $0.owningApplication?.bundleIdentifier == "com.apple.dock" && ($0.title ?? "").hasPrefix("Wallpaper")
        }
        guard !walls.isEmpty else { return nil }
        let cfg = SCStreamConfiguration()
        cfg.width = 256; cfg.height = Int(256 * frame.height / frame.width)
        return try? await SCScreenshotManager.captureImage(contentFilter: SCContentFilter(display: display, including: walls), configuration: cfg)
    }

}

// for the wallpaper colours (a cover's come from Palette.accents)
extension Palette {
    /// The picture's two most vibrant main colours (not a muddy average), made bright enough to glow, for a gradient.
    static func strongest(in img: CGImage, crop: CGRect?) -> [NSColor] {
        let w = 64, h = 36
        var px = [UInt8](repeating: 0, count: w * h * 4)
        let cs = CGColorSpace(name: CGColorSpace.sRGB)!
        guard let ctx = CGContext(data: &px, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4, space: cs,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return [.white] }
        var source = img
        if let c = crop {
            let r = CGRect(x: c.minX * CGFloat(img.width), y: c.minY * CGFloat(img.height),
                           width: c.width * CGFloat(img.width), height: c.height * CGFloat(img.height)).integral
            source = img.cropping(to: r) ?? img
        }
        ctx.interpolationQuality = .medium
        ctx.draw(source, in: CGRect(x: 0, y: 0, width: w, height: h))
        // 24 hue buckets, each pixel weighted by how vivid it is
        var weight = [CGFloat](repeating: 0, count: 24), sums = [(CGFloat, CGFloat, CGFloat)](repeating: (0, 0, 0), count: 24)
        for i in stride(from: 0, to: px.count, by: 4) {
            let c = NSColor(srgbRed: CGFloat(px[i]) / 255, green: CGFloat(px[i + 1]) / 255, blue: CGFloat(px[i + 2]) / 255, alpha: 1)
            var hue: CGFloat = 0, sat: CGFloat = 0, bri: CGFloat = 0, a: CGFloat = 0
            c.getHue(&hue, saturation: &sat, brightness: &bri, alpha: &a)
            let wgt = sat * sat * bri
            guard wgt > 0.02 else { continue }
            let b = min(23, Int(hue * 24))
            weight[b] += wgt
            sums[b].0 += hue * wgt; sums[b].1 += sat * wgt; sums[b].2 += bri * wgt
        }
        let ranked = weight.indices.sorted { weight[$0] > weight[$1] }
        guard let best = ranked.first, weight[best] > 1 else {
            return [NSColor(hex: "F4F7FA"), NSColor(hex: "C9D3DE")] // grey or black-and-white picture: soft whites
        }
        func colour(_ b: Int) -> NSColor {
            let wt = weight[b]
            return NSColor(hue: sums[b].0 / wt, saturation: min(0.85, max(0.45, sums[b].1 / wt)),
                           brightness: max(0.85, sums[b].2 / wt), alpha: 1)
        }
        // the second colour: the strongest hue at least 3 buckets (45 degrees) away, if it carries real weight
        let far = ranked.dropFirst().first { b in
            let d = abs(b - best); return min(d, 24 - d) >= 3 && weight[b] > weight[best] * 0.15
        }
        let a = colour(best)
        if let far { return [a, colour(far)] }
        // one-colour picture: a lighter and a deeper shade of it
        var hu: CGFloat = 0, sa: CGFloat = 0, br: CGFloat = 0, al: CGFloat = 0
        a.getHue(&hu, saturation: &sa, brightness: &br, alpha: &al)
        return [NSColor(hue: hu, saturation: sa * 0.55, brightness: 1, alpha: 1), NSColor(hue: hu, saturation: min(1, sa * 1.15), brightness: br * 0.9, alpha: 1)]
    }
}

/// Colours from the cover of whatever is playing: Spotify's or Music's album art, or the thumbnail of the YouTube
/// video open in a browser. Asked directly every 3 s (macOS no longer gives other apps the Now Playing picture),
/// only while "Cover" is the chosen colour. macOS asks once per app for permission to read it.
final class CoverColour {
    private(set) var colours: [NSColor]?
    private(set) var source = ""        // what the colours came from, for the status file
    private(set) var refused: [String] = []   // apps macOS wouldn't let Dock Wave read at the last look (menu hint)
    var onChange: (() -> Void)?
    private var timer: Timer?
    private var lastKey = ""
    private var busy = false
    private let q = DispatchQueue(label: "cover")

    func start() {
        guard timer == nil else { return }
        timer = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { [weak self] _ in self?.check() }
        // also while the menu is open: a click on the menu icon can leave the app waiting for the button's release
        RunLoop.main.add(timer!, forMode: .common)
        check()
    }
    func stop() { timer?.invalidate(); timer = nil }

    private static func running(_ id: String) -> Bool { !NSRunningApplication.runningApplications(withBundleIdentifier: id).isEmpty }
    /// Runs a script that talks to the app `id`; if macOS refuses (Automation not allowed for Dock Wave), the
    /// app's name goes on `refused`, so the menu can say which one to allow.
    private static func run(_ src: String, _ id: String, _ refused: inout [String]) -> NSAppleEventDescriptor? {
        var err: NSDictionary?
        let r = NSAppleScript(source: src)?.executeAndReturnError(&err)
        note(err?[NSAppleScript.errorNumber] as? Int, id, &refused)
        return r
    }
    /// -1743: not allowed; -1744: would need asking, but can't ask now
    private static func note(_ error: Int?, _ id: String, _ refused: inout [String]) {
        if error == -1743 || error == -1744,
           let name = NSRunningApplication.runningApplications(withBundleIdentifier: id).first?.localizedName {
            refused.append(name)
        }
    }

    /// The addresses of a browser's tabs, the front window's tab first. A script can only name an app, and other tools
    /// run hidden copies of the same browser that may answer instead, so with several copies running the visible one is
    /// asked by its process. Nil when only hidden copies run, or it doesn't answer.
    private static func tabAddresses(_ id: String, _ refused: inout [String]) -> [String]? {
        let copies = NSRunningApplication.runningApplications(withBundleIdentifier: id)
        guard let visible = copies.first(where: { $0.activationPolicy == .regular }) else { return nil }
        let safari = id == "com.apple.Safari"
        if copies.count > 1 {
            let windows = BrowserEvent.every("cwin", of: .null())
            let front = BrowserEvent.property(safari ? "cTab" : "acTa", of: BrowserEvent.first("cwin", of: .null()))
            let all = BrowserEvent.every(safari ? "bTab" : "CrTb", of: windows)
            var out: [String] = []
            for tabs in [front, all] {
                do { out += try BrowserEvent.get(BrowserEvent.property(safari ? "pURL" : "URL ", of: tabs), from: visible.processIdentifier) }
                catch { note((error as NSError).code, id, &refused); if !refused.isEmpty { return nil } }
            }
            return out
        }
        let script = """
        tell application id "\(id)"
          set out to {}
          try
            set end of out to URL of \(safari ? "current tab" : "active tab") of front window
          end try
          repeat with w in windows
            repeat with t in tabs of w
              set end of out to URL of t
            end repeat
          end repeat
          return out
        end tell
        """
        return run(script, id, &refused).map(BrowserEvent.strings)
    }

    /// One look, all on the background queue: what's playing, and if it's new, its picture and colours.
    /// `busy` stops looks piling up while one waits (a permission prompt holds an Apple Event until it's answered).
    /// `lastKey` is only touched on that queue; it is kept only once the picture loaded, so a failed load is retried.
    private func check() {
        guard !busy else { return }
        busy = true
        q.async { [weak self] in
            guard let self else { return }
            var result: (String, [NSColor])?
            var refused: [String] = []
            // nothing playing or nothing found: keep the last cover's colours rather than jumping back
            if let (key, load) = Self.find(&refused), key != self.lastKey,
               let data = load(), let src = CGImageSourceCreateWithData(data as CFData, nil),
               let img = CGImageSourceCreateThumbnailAtIndex(src, 0, [kCGImageSourceCreateThumbnailFromImageAlways: true,
                                                                    kCGImageSourceThumbnailMaxPixelSize: 256] as CFDictionary) {
                self.lastKey = key
                result = (key, Palette.accents(in: img))
            }
            DispatchQueue.main.async {
                self.busy = false
                if let (key, cs) = result { self.colours = cs; self.source = key; self.onChange?() }
                if refused != self.refused { self.refused = refused; self.onChange?() }
            }
        }
    }

    /// a picture from the web, giving up after 10 s so a slow network never holds the next look
    private static func fetch(_ url: URL) -> Data? {
        var req = URLRequest(url: url); req.timeoutInterval = 10
        var out: Data?
        let done = DispatchSemaphore(value: 0)
        URLSession.shared.dataTask(with: req) { d, r, _ in
            if (r as? HTTPURLResponse)?.statusCode == 200 { out = d }
            done.signal()
        }.resume()
        done.wait()
        return out
    }

    /// what is playing now, as a key and a way to load its picture
    private static func find(_ refused: inout [String]) -> (String, () -> Data?)? {
        if running("com.spotify.client"),
           let r = run("tell application id \"com.spotify.client\" to if player state is playing then return artwork url of current track",
                       "com.spotify.client", &refused),
           let s = r.stringValue, let url = URL(string: s) {
            return ("spotify " + s, { fetch(url) })
        }
        if running("com.apple.Music"),
           let r = run("tell application id \"com.apple.Music\" to if player state is playing then return data of artwork 1 of current track",
                       "com.apple.Music", &refused),
           r.data.count > 100 {
            let d = r.data
            return ("music \(d.count) \(d.hashValue)", { d })
        }
        // browsers: the front window's tab if it's a YouTube video, else the first YouTube video tab found
        let browsers = ["com.google.Chrome", "com.brave.Browser", "com.microsoft.edgemac", "company.thebrowser.Browser", "com.apple.Safari"]
        for id in browsers where running(id) {
            for u in tabAddresses(id, &refused) ?? [] {
                if let vid = youTubeID(u) {
                    return ("youtube " + vid, {
                        for size in ["maxresdefault", "hqdefault"] {
                            if let url = URL(string: "https://i.ytimg.com/vi/\(vid)/\(size).jpg"),
                               let d = fetch(url), d.count > 2000 { return d }
                        }
                        return nil
                    })
                }
            }
        }
        return nil
    }

    static func youTubeID(_ s: String) -> String? {
        guard let c = URLComponents(string: s), let host = c.host?.lowercased() else { return nil }
        if host.hasSuffix("youtube.com") {
            if c.path == "/watch" { return c.queryItems?.first { $0.name == "v" }?.value }
            if c.path.hasPrefix("/shorts/") || c.path.hasPrefix("/live/") { return c.path.split(separator: "/").dropFirst().first.map(String.init) }
        }
        if host == "youtu.be" { return c.path.split(separator: "/").first.map(String.init) }
        return nil
    }
}

/// Apple Events built by hand, because a script can't be sent to one process.
enum BrowserEvent {
    private static func code(_ s: String) -> OSType { s.utf8.reduce(0) { $0 << 8 | OSType($1) } }
    private static func object(_ want: String, _ form: String, _ which: NSAppleEventDescriptor, of parent: NSAppleEventDescriptor) -> NSAppleEventDescriptor {
        let r = NSAppleEventDescriptor.record()
        r.setDescriptor(NSAppleEventDescriptor(typeCode: code(want)), forKeyword: code("want"))
        r.setDescriptor(NSAppleEventDescriptor(enumCode: code(form)), forKeyword: code("form"))
        r.setDescriptor(which, forKeyword: code("seld"))
        r.setDescriptor(parent, forKeyword: code("from"))
        return r.coerce(toDescriptorType: code("obj ")) ?? r
    }
    static func every(_ kind: String, of parent: NSAppleEventDescriptor) -> NSAppleEventDescriptor {
        var all = code("all ")
        return object(kind, "indx", NSAppleEventDescriptor(descriptorType: code("abso"), bytes: &all, length: 4)!, of: parent)
    }
    static func first(_ kind: String, of parent: NSAppleEventDescriptor) -> NSAppleEventDescriptor {
        object(kind, "indx", NSAppleEventDescriptor(int32: 1), of: parent)
    }
    static func property(_ name: String, of parent: NSAppleEventDescriptor) -> NSAppleEventDescriptor {
        object("prop", "prop", NSAppleEventDescriptor(typeCode: code(name)), of: parent)
    }
    /// The strings an app answers with; throws with the Apple Event error number as the code.
    static func get(_ what: NSAppleEventDescriptor, from pid: pid_t) throws -> [String] {
        let e = NSAppleEventDescriptor(eventClass: code("core"), eventID: code("getd"),
                                       targetDescriptor: NSAppleEventDescriptor(processIdentifier: pid),
                                       returnID: AEReturnID(kAutoGenerateReturnID), transactionID: AETransactionID(kAnyTransactionID))
        e.setParam(what, forKeyword: code("----"))
        let reply = try e.sendEvent(options: .waitForReply, timeout: 10)
        if let n = reply.paramDescriptor(forKeyword: code("errn"))?.int32Value, n != 0 { throw NSError(domain: NSOSStatusErrorDomain, code: Int(n)) }
        return reply.paramDescriptor(forKeyword: code("----")).map(strings) ?? []
    }
    /// every string in an answer, lists inside lists included
    static func strings(_ d: NSAppleEventDescriptor) -> [String] {
        guard d.descriptorType == code("list") else { return d.stringValue.map { [$0] } ?? [] }
        return d.numberOfItems > 0 ? (1...d.numberOfItems).flatMap { d.atIndex($0).map(strings) ?? [] } : []
    }
}
