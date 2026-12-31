// Dock Wave · finds the Dock's outline and its icons (Accessibility API) and whether it is showing.
// Needs: Accessibility permission.
// Gives: DockTracker, DockGeometry (place, icons, showing, front app full screen, Dock moving), DockEdge.
import AppKit
import QuartzCore
import ApplicationServices

enum DockEdge { case bottom, left, right }

struct DockGeometry: Equatable {
    var edge: DockEdge
    var pill: CGRect          // the Dock's rounded background, Cocoa global coordinates
    var icons: [CGRect]       // each item, Cocoa global coordinates
    var screen: CGRect        // frame of the screen the Dock is on
    var visible: Bool         // false while auto-hidden, in a full-screen app, or hovered
    var fullScreen = false    // the bottom-edge look is on (the Dock is hidden and the option is on)
    var edgePill: CGRect = .zero  // where the bottom-edge look starts: the middle of the screen's bottom edge
    var fullApp = false       // a full-screen app or video is in front (the Dock is hidden by it, not by auto-hide)
    var dockOnScreen = true   // the Dock's own window is on the screen showing now
    /// the front app is full screen, either way: a window covering the screen (fullApp) or macOS full screen (a
    /// Space of its own, which fullApp misses: Chrome, Safari, any app's green button). The one answer to "is that
    /// app still full screen?"
    var appFullScreen = false
    var moving = false        // the Dock is growing, shrinking back or was just moved or resized: draw at full rate
}

final class DockTracker {
    private(set) var geometry: DockGeometry?
    private(set) var rawList: CGRect = .zero
    var onChange: ((DockGeometry?) -> Void)?
    private var timer: Timer?
    private var edgeMode = false, pendingSince: CFTimeInterval?, lastDockPill: CGRect?
    private var dockApp: AXUIElement?
    private var lastPID: pid_t = 0
    private var tickNo = 0
    /// Magnification: resting; growing while the pointer is over the Dock; settling for 0.6 s after it leaves,
    /// while the Dock shrinks back. Growing and settling are followed 60 times a second.
    private enum Magnify { case resting, growing, settling(until: CFTimeInterval) }
    private var magnify = Magnify.resting
    private var growing: Bool { if case .growing = magnify { return true }; return false }
    private var fast: Bool { if case .resting = magnify { return false }; return true }
    private var hoverReach: CGRect = .zero              // where the pointer makes a magnifying Dock grow (checked every tick)
    private var pillChangedAt: CFTimeInterval = 0
    private var axFullScreen = false, axCheckedAt: CFTimeInterval = 0
    private var rest: (y: CGFloat, thick: CGFloat)?      // the Dock's height and floor when not magnified
    private(set) var magnifiedList: CGRect = .zero       // the last list frame seen while magnified (for checking)

    static func hasAccess(prompt: Bool) -> Bool {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        return AXIsProcessTrustedWithOptions([key: prompt] as CFDictionary)
    }

    /// Stops watching the Dock (Dock Wave switched off); `start` picks up again at once.
    func stop() { timer?.invalidate(); timer = nil }

    func start() {
        guard timer == nil else { return }
        // 60 checks a second while the pointer is over a magnifying Dock and for half a second after it leaves (so
        // the looks follow it growing and shrinking back), 10 otherwise. The pointer itself is checked every tick, so
        // the fast checks start the moment it reaches the Dock, not up to a tenth of a second later.
        timer = Timer.scheduledTimer(withTimeInterval: 1.0 / 60, repeats: true) { [weak self] _ in
            guard let self else { return }
            self.tickNo += 1
            let near = self.hoverReach.contains(NSEvent.mouseLocation)
            if near || self.fast || self.tickNo % 6 == 0 { self.poll() }
        }
        RunLoop.main.add(timer!, forMode: .common)
        poll()
    }

    private func edge() -> DockEdge {
        let v = CFPreferencesCopyAppValue("orientation" as CFString, "com.apple.dock" as CFString) as? String
        return v == "left" ? .left : v == "right" ? .right : .bottom
    }

    private func frame(of el: AXUIElement) -> CGRect? {
        var p: CFTypeRef?, s: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, kAXPositionAttribute as CFString, &p) == .success,
              AXUIElementCopyAttributeValue(el, kAXSizeAttribute as CFString, &s) == .success else { return nil }
        var pt = CGPoint.zero, sz = CGSize.zero
        AXValueGetValue(p as! AXValue, .cgPoint, &pt)
        AXValueGetValue(s as! AXValue, .cgSize, &sz)
        // AX uses a top-left origin on the primary screen; Cocoa uses bottom-left.
        let primaryH = NSScreen.screens.first?.frame.height ?? 0
        return CGRect(x: pt.x, y: primaryH - pt.y - sz.height, width: sz.width, height: sz.height)
    }

    private func children(of el: AXUIElement) -> [AXUIElement] {
        var v: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &v) == .success else { return [] }
        return v as? [AXUIElement] ?? []
    }

    private func role(of el: AXUIElement) -> String {
        var v: CFTypeRef?
        AXUIElementCopyAttributeValue(el, kAXRoleAttribute as CFString, &v)
        return v as? String ?? ""
    }

    /// The Dock's window is on screen (not auto-hidden away, not in a full-screen Space).
    private func dockWindowOnScreen(near rect: CGRect) -> Bool {
        guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] else { return true }
        let primaryH = NSScreen.screens.first?.frame.height ?? 0
        for w in list where (w[kCGWindowOwnerName as String] as? String) == "Dock" {
            guard let layer = w[kCGWindowLayer as String] as? Int, layer == Int(CGWindowLevelForKey(.dockWindow)),
                  let b = w[kCGWindowBounds as String] as? [String: CGFloat] else { continue }
            let r = CGRect(x: b["X"] ?? 0, y: primaryH - (b["Y"] ?? 0) - (b["Height"] ?? 0),
                           width: b["Width"] ?? 0, height: b["Height"] ?? 0)
            if r.intersects(rect) { return true }
        }
        return false
    }

    private func poll() {
        guard let app = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.dock").first else {
            lost(); return
        }
        if app.processIdentifier != lastPID {
            lastPID = app.processIdentifier
            dockApp = AXUIElementCreateApplication(lastPID)
        }
        guard let dockApp, let list = children(of: dockApp).first(where: { role(of: $0) == kAXListRole as String }),
              let listFrame = frame(of: list) else { lost(); return }
        lostSince = nil

        rawList = listFrame
        let icons = children(of: list).filter { role(of: $0) == "AXDockItem" }.compactMap { frame(of: $0) }
        let screen = NSScreen.screens.first(where: { $0.frame.intersects(listFrame) }) ?? NSScreen.main
        let sFrame = screen?.frame ?? .zero
        let e = edge()
        // The Dock's drawn background sits 5 pt nearer the screen edge than the list macOS reports, at the same
        // length and height (measured at Dock sizes 42 to 128: a fixed 5 pt, not a share of the height).
        var pill = listFrame
        switch e {
        case .bottom:
            let th = listFrame.height
            // a fixed 5 pt: a share of the height put a big Dock below the screen's bottom, which read as the Dock
            // being hidden (the full-screen look then started under a Dock that was showing)
            pill = CGRect(x: listFrame.minX, y: listFrame.minY - 5, width: listFrame.width, height: th)
        case .left:
            let th = listFrame.width
            pill = CGRect(x: listFrame.minX - th * 0.10, y: listFrame.minY, width: th * 1.02, height: listFrame.height)
        case .right:
            let th = listFrame.width
            pill = CGRect(x: listFrame.minX + th * 0.08, y: listFrame.minY, width: th * 1.02, height: listFrame.height)
        }
        let onScreen = sFrame.insetBy(dx: -1, dy: -1).contains(pill) && dockWindowOnScreen(near: pill)
        // Magnification: the Dock's background widens while its icons grow above it. Keep the resting floor
        // and height, and take only the new width, so the looks slide out with the Dock's ends.
        let mouse = NSEvent.mouseLocation
        let reach = e == .bottom ? CGRect(x: pill.minX - 40, y: pill.minY - 4, width: pill.width + 80, height: pill.height * 2.4)
                                 : pill.insetBy(dx: -pill.width * 0.7, dy: -40)
        let magnifying = isMagnifying()
        hoverReach = magnifying && onScreen ? reach : .zero
        let t0 = CACurrentMediaTime()
        switch magnify {
        case _ where magnifying && reach.contains(mouse): magnify = .growing
        case .growing: magnify = .settling(until: t0 + 0.6)
        case .settling(let until) where t0 >= until: magnify = .resting
        default: break
        }
        if growing, let r = rest {
            magnifiedList = listFrame
            switch e {
            case .bottom: pill = CGRect(x: listFrame.minX, y: r.y, width: listFrame.width, height: r.thick)
            case .left: pill = CGRect(x: r.y, y: listFrame.minY, width: r.thick, height: listFrame.height)
            case .right: pill = CGRect(x: r.y, y: listFrame.minY, width: r.thick, height: listFrame.height)
            }
        } else if !growing {
            rest = e == .bottom ? (pill.minY, pill.height) : (pill.minX, pill.width)
        }
        let full = fullScreenAppInFront(screen: sFrame)
        let wantEdge = (full || !onScreen) && Settings.shared.fullScreenEdge
        let now = CACurrentMediaTime()
        if wantEdge != edgeMode {
            if pendingSince == nil { pendingSince = now }
            if now - pendingSince! >= (wantEdge ? (full ? 0 : 0.4) : 0.2) { edgeMode = wantEdge; pendingSince = nil }
        } else { pendingSince = nil }
        // the Dock's place is always published (its last place while it's hidden), with the bottom-edge look's
        // place beside it; the overlay keeps one window for each
        if onScreen && !full { lastDockPill = pill.integral }
        let scr = sFrame.width > 0 ? sFrame : (NSScreen.main?.frame ?? .zero)
        let th = max(44, rest?.thick ?? 50), gap: CGFloat = 24
        let edgePill = CGRect(x: scr.midX - gap / 2, y: scr.minY - th / 2 + 12, width: gap, height: th).integral   // just above the bottom edge
        // macOS full screen is asked of the front app at most 10 times a second, not on every fast check
        if now - axCheckedAt >= 0.1 { axFullScreen = frontWindowIsFullScreen(); axCheckedAt = now }
        let placed = onScreen && !full ? pill.integral : (lastDockPill ?? pill.integral)
        if placed != geometry?.pill { pillChangedAt = now }
        publish(DockGeometry(edge: e, pill: placed, icons: icons, screen: scr,
                             visible: onScreen && !full, fullScreen: edgeMode, edgePill: edgePill, fullApp: full, dockOnScreen: onScreen,
                             appFullScreen: full || axFullScreen, moving: fast || now - pillChangedAt < 0.4))
    }

    /// The app in front has a normal window covering the whole screen (full-screen video, a full-screen app).
    private func fullScreenAppInFront(screen: CGRect) -> Bool {
        guard let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier, pid != getpid(),
              let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]]
        else { return false }
        for w in list where (w[kCGWindowOwnerPID as String] as? pid_t) == pid && (w[kCGWindowLayer as String] as? Int) == 0 {
            guard let b = w[kCGWindowBounds as String] as? [String: CGFloat] else { continue }
            if (b["Width"] ?? 0) >= screen.width - 1 && (b["Height"] ?? 0) >= screen.height - 1 { return true }
        }
        return false
    }

    /// macOS full screen (a full-screen Space), asked of the front window itself. The window-size check above
    /// misses these, so the look held under a popped-up Dock needs this to know the app is still full screen.
    private func frontWindowIsFullScreen() -> Bool {
        guard let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier, pid != getpid() else { return false }
        let app = AXUIElementCreateApplication(pid)
        var w: CFTypeRef?, f: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &w) == .success, let w else { return false }
        guard AXUIElementCopyAttributeValue(w as! AXUIElement, "AXFullScreen" as CFString, &f) == .success else { return false }
        return (f as? Bool) ?? false
    }

    private func isMagnifying() -> Bool {
        (CFPreferencesCopyAppValue("magnification" as CFString, "com.apple.dock" as CFString) as? Bool) ?? false
    }

    /// The Dock didn't answer. One missed answer is common (the Dock is busy, or restarting), so its last place holds
    /// for a second and a half before the looks are taken down.
    private func lost() {
        let now = CACurrentMediaTime()
        if lostSince == nil { lostSince = now; missed += 1 }
        if now - lostSince! > 1.5 { publish(nil) }
    }
    private var lostSince: CFTimeInterval?
    private(set) var missed = 0                          // times the Dock stopped answering (for the status file)

    private func publish(_ g: DockGeometry?) {
        guard g != geometry else { return }
        geometry = g
        onChange?(g)
    }
}
