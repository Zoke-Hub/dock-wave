// Dock Wave · settings, saved in UserDefaults so they survive a restart.
// Needs: nothing outside itself.
// Gives: Settings.shared, the look and colour choices (Style, BarLook, WaveLook, ColourMode...), NSColor hex.
import AppKit

enum Style: String, CaseIterable { case bars, wave }

/// The Bars looks.
enum BarLook: String, CaseIterable {
    case classic, frosted, pillars, dots
    var title: String { switch self { case .classic: "Classic"; case .frosted: "Frosted glass"; case .pillars: "Light pillars"; case .dots: "Soft dots" } }
}

/// The three Mac-style wave looks.
enum WaveLook: String, CaseIterable {
    case silk          // one ribbon, thick at the Dock, thinning away; the flowy rim inside
    case layered       // three thin translucent curves added together; the flowy rim inside
    var title: String { switch self { case .silk: "Silk ribbon"; case .layered: "Layered light" } }
}

/// What the wave style draws inside the Dock, chosen apart from the outside look.
enum InsideWave: String, CaseIterable {
    case rim    // the flowy rim along the Dock's bottom edge
    case edge   // a thin light along the bottom glass edge
    var title: String { switch self { case .rim: "Flowy rim"; case .edge: "Thin line" } }
}

enum ColourMode: String, CaseIterable {
    case preset          // one of Palette.presets
    case gradient        // two-colour gradient, bass -> treble
    case custom          // picked with the system colour panel
    case wallpaperWhole  // strongest colour of the whole wallpaper
    case wallpaperDock   // strongest colour of the wallpaper behind the Dock
    case mood            // keeps changing with the music's beat and mood
    case cover           // the cover art of what's playing (album art or video thumbnail)
}

enum Sensitivity: String, CaseIterable {
    case low, medium, high
    var gain: Float { switch self { case .low: 0.9; case .medium: 1.3; case .high: 1.8 } }
}

final class Settings {
    static let shared = Settings()
    private let d = UserDefaults.standard
    var onChange: (() -> Void)?

    private init() {
        d.register(defaults: [
            "enabled": true, "style": Style.bars.rawValue, "outside": true, "inside": true, "glass": true, "fullScreenEdge": false, "fsSides": true, "fsLight": true, "waveLook": WaveLook.silk.rawValue, "waveFromCentre": false, "barLook": BarLook.frosted.rawValue,
            "sensitivity": Sensitivity.medium.rawValue, "colourMode": ColourMode.gradient.rawValue,
            "preset": 0, "gradient": 0, "customColour": "8FE3FF",
            "checkForUpdates": true, "installUpdates": false,
        ])
    }
    private func changed() { onChange?() }

    var enabled: Bool { get { d.bool(forKey: "enabled") } set { d.set(newValue, forKey: "enabled"); changed() } }
    var style: Style {
        get { Style(rawValue: d.string(forKey: "style") ?? "") ?? .bars }
        set { d.set(newValue.rawValue, forKey: "style"); changed() }
    }
    var barLook: BarLook {
        get { BarLook(rawValue: d.string(forKey: "barLook") ?? "") ?? .frosted }
        set { d.set(newValue.rawValue, forKey: "barLook"); changed() }
    }
    /// Where the waves start: at the Dock's two ends (the sides react on their own), or from the Dock's centre
    /// (each beat sends a pulse out from the middle, along the Dock's edge and on out into the side waves).
    var waveFromCentre: Bool {
        get { d.bool(forKey: "waveFromCentre") }
        set { d.set(newValue, forKey: "waveFromCentre"); changed() }
    }
    var insideWave: InsideWave {
        get { InsideWave(rawValue: d.string(forKey: "insideWave") ?? "") ?? (d.string(forKey: "waveLook") == "layeredEdge" ? .edge : .rim) }
        set { d.set(newValue.rawValue, forKey: "insideWave"); changed() }
    }
    var waveLook: WaveLook {
        get { let raw = d.string(forKey: "waveLook") ?? ""; return raw == "layeredEdge" ? .layered : (WaveLook(rawValue: raw) ?? .silk) }
        set { d.set(newValue.rawValue, forKey: "waveLook"); changed() }
    }
    var outside: Bool { get { d.bool(forKey: "outside") } set { d.set(newValue, forKey: "outside"); changed() } }
    var inside: Bool { get { d.bool(forKey: "inside") } set { d.set(newValue, forKey: "inside"); changed() } }
    /// a faint, blurred, refracted reflection of the inside looks, as if under the Dock's glass
    var glass: Bool { get { d.bool(forKey: "glass") } set { d.set(newValue, forKey: "glass"); changed() } }
    /// apps added from the menu, besides the built-in music and video apps (bundle IDs)
    /// built-in music apps switched off in the menu
    var disabledApps: [String] { get { d.stringArray(forKey: "disabledApps") ?? [] } set { d.set(newValue, forKey: "disabledApps"); changed() } }
    var extraApps: [String] { get { d.stringArray(forKey: "extraApps") ?? [] } set { d.set(newValue, forKey: "extraApps"); changed() } }
    /// In full screen: the bars or waves across the bottom, and (waves only) the light along the screen's edge.
    var fsSides: Bool { get { d.bool(forKey: "fsSides") } set { d.set(newValue, forKey: "fsSides"); changed() } }
    var fsLight: Bool { get { d.bool(forKey: "fsLight") } set { d.set(newValue, forKey: "fsLight"); changed() } }
    /// whenever the Dock is hidden (auto-hide, full-screen apps and videos): show the looks along the screen's bottom edge
    var fullScreenEdge: Bool { get { d.bool(forKey: "fullScreenEdge") } set { d.set(newValue, forKey: "fullScreenEdge"); changed() } }
    /// updates (Updater.swift): look once a day; install what is found without asking; when it last looked
    var checkForUpdates: Bool { get { d.bool(forKey: "checkForUpdates") } set { d.set(newValue, forKey: "checkForUpdates") } }
    var installUpdates: Bool { get { d.bool(forKey: "installUpdates") } set { d.set(newValue, forKey: "installUpdates") } }
    var lastUpdateCheck: Date? { get { d.object(forKey: "lastUpdateCheck") as? Date } set { d.set(newValue, forKey: "lastUpdateCheck") } }
    /// for checking the app from outside; set by hand, never in the menu (main.swift writes the file)
    var statusFile: Bool { d.bool(forKey: "statusFile") }
    var sensitivity: Sensitivity {
        get { Sensitivity(rawValue: d.string(forKey: "sensitivity") ?? "") ?? .medium }
        set { d.set(newValue.rawValue, forKey: "sensitivity"); changed() }
    }
    var colourMode: ColourMode {
        get { ColourMode(rawValue: d.string(forKey: "colourMode") ?? "") ?? .preset }
        set { d.set(newValue.rawValue, forKey: "colourMode"); changed() }
    }
    var preset: Int { get { d.integer(forKey: "preset") } set { d.set(newValue, forKey: "preset"); changed() } }
    var gradient: Int { get { d.integer(forKey: "gradient") } set { d.set(newValue, forKey: "gradient"); changed() } }
    var customColour: NSColor {
        get { NSColor(hex: d.string(forKey: "customColour") ?? "8FE3FF") }
        set { d.set(newValue.hexString, forKey: "customColour"); changed() }
    }
}

extension NSColor {
    convenience init(hex: String) {
        var v: UInt64 = 0
        Scanner(string: hex.replacingOccurrences(of: "#", with: "")).scanHexInt64(&v)
        self.init(srgbRed: CGFloat((v >> 16) & 0xff) / 255, green: CGFloat((v >> 8) & 0xff) / 255,
                  blue: CGFloat(v & 0xff) / 255, alpha: 1)
    }
    var hexString: String {
        let c = usingColorSpace(.sRGB) ?? self
        return String(format: "%02X%02X%02X", Int(round(c.redComponent * 255)),
                      Int(round(c.greenComponent * 255)), Int(round(c.blueComponent * 255)))
    }
}
