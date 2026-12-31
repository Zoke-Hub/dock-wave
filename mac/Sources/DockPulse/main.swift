// Dock Wave · menu-bar app that makes the Dock move with whatever the Mac is playing.
// Needs: every other file (it starts and joins them).
// Gives: the app itself: the menu, the status file, start-up and switching on and off.
import AppKit
import ServiceManagement

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private let settings = Settings.shared
    private let audio = AudioEngine()
    private let tracker = DockTracker()
    private let wallpaper = WallpaperColour()
    private let cover = CoverColour()
    private let updater = Updater()
    private var overlay: OverlayController!
    private var item: NSStatusItem!
    private var audioStatus = "Starting…"

    private let menuRoot = NSMenu()
    private var lastFrontApp: NSRunningApplication?
    /// Opens the menu under the icon. If even one submenu would not fit to the right there, the whole menu is
    /// moved left just far enough that every submenu opens on the right, so they always open the same way.
    @objc private func showMenu() {
        lastFrontApp = NSWorkspace.shared.frontmostApplication
        guard let button = item.button, let win = button.window, let screen = win.screen ?? NSScreen.main else { return }
        menuNeedsUpdate(menuRoot)
        let menuW = menuRoot.size.width
        var subW: CGFloat = 0
        for it in menuRoot.items { if let sm = it.submenu { if let d = sm.delegate { d.menuNeedsUpdate?(sm) }; subW = max(subW, sm.size.width) } }
        let iconRect = win.convertToScreen(button.convert(button.bounds, to: nil))
        let right = screen.visibleFrame.maxX - 6
        var x = iconRect.minX
        if x + menuW + subW > right { x = right - subW - menuW }
        let at = NSPoint(x: x, y: iconRect.minY - 4)
        // popUp would rebuild the items again through the delegate; it shows them at this screen point
        menuRoot.popUp(positioning: nil, at: at, in: nil)
    }

    func applicationDidFinishLaunching(_ n: Notification) {
        overlay = OverlayController(audio: audio)
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        // the logo's bars and floor, as a template image so macOS tints it for light and dark menu bars
        let glyph = Bundle.main.image(forResource: "MenuIcon") ?? NSImage(systemSymbolName: "waveform", accessibilityDescription: nil)!
        glyph.isTemplate = true
        glyph.size = NSSize(width: 20, height: 16)
        glyph.accessibilityDescription = "Dock Wave"
        item.button?.image = glyph
        menuRoot.delegate = self
        item.button?.target = self; item.button?.action = #selector(showMenu)
        item.button?.sendAction(on: [.leftMouseDown, .rightMouseDown])

        settings.onChange = { [weak self] in self?.settingsChanged() }
        audio.onStatus = { [weak self] s in self?.audioStatus = s }
        wallpaper.onChange = { [weak self] in self?.applyColours() }
        cover.onChange = { [weak self] in self?.applyColours(fade: true) }
        tracker.onChange = { [weak self] g in
            guard let self else { return }
            if let g, self.wallpaper.dockRegion?.pill != g.pill { self.wallpaper.dockRegion = (g.screen, g.pill) }
            self.overlay.update(geometry: g)
        }

        _ = DockTracker.hasAccess(prompt: true)   // asks once for Accessibility (to find the Dock's outline)
        // switched off: nothing is watched or listened to until it is switched back on
        if settings.enabled { tracker.start(); audio.start() }   // audio asks once for System Audio Recording
        overlay.setOff(!settings.enabled)
        // only listed apps are listened to, so any app opening or quitting updates the list
        for n in [NSWorkspace.didLaunchApplicationNotification, NSWorkspace.didTerminateApplicationNotification] {
            NSWorkspace.shared.notificationCenter.addObserver(forName: n, object: nil, queue: .main) { [weak self] _ in
                self?.audio.refreshFilter()
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { self?.audio.refreshFilter() }   // once it is fully up
            }
        }
        wallpaper.start()
        applyColours()
        updater.start()
        // a small status file, rewritten every second, for checking the app without opening its menu. It names what is
        // playing, so it is only written where it was asked for: defaults write com.zoke.dockpulse statusFile -bool true
        if settings.statusFile { RunLoop.main.add(Timer(timeInterval: 1, repeats: true) { [weak self] _ in self?.writeStatus() }, forMode: .common) }
    }

    private func writeStatus() {
        let g = tracker.geometry
        let btn = item.button?.window?.frame ?? .zero
        let lines = [
            "time: \(Date())  version: \(updater.versionText)",
            "enabled: \(settings.enabled)  style: \(settings.style.rawValue)  outside: \(settings.outside)  inside: \(settings.inside)",
            "accessibility: \(DockTracker.hasAccess(prompt: false))  raw list \(tracker.rawList)  last magnified list \(tracker.magnifiedList)  missed \(tracker.missed)",
            "dock: \(g.map { "pill \($0.pill)  visible \($0.visible)  icons \($0.icons.count)  screen \($0.screen)" } ?? "not found")",
            "cover: \(settings.colourMode == .cover ? "on" : "off")  from \(cover.source)  colours \(cover.colours?.map { $0.hexString } ?? [])  refused \(cover.refused)",
            "sound: \(audioStatus)  loudness \(String(format: "%.3f", audio.loudness))  notes \(audio.onsetCount)  bass \(String(format: "%.3f", audio.bands.prefix(6).reduce(0, +) / 6))",
            "overlay: \(overlay.debugState)  sleeping \(overlay.isSleeping)",
            "menu icon: frame \(btn)  visible \(item.isVisible)",
        ]
        let url = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/DockPulse-status.txt")
        try? lines.joined(separator: "\n").write(to: url, atomically: true, encoding: .utf8)
    }

    private func settingsChanged() {
        overlay.update(geometry: tracker.geometry)
        applyColours()
        if settings.enabled { tracker.start(); audio.start() } else { tracker.stop(); audio.stop() }
        overlay.setOff(!settings.enabled)
    }

    private func applyColours(fade: Bool = false) {
        // the cover reader runs only while Cover is chosen and Dock Wave is on
        if settings.colourMode == .cover && settings.enabled { cover.start() } else { cover.stop() }
        switch settings.colourMode {
        case .preset: overlay.setColours([Palette.presets[min(settings.preset, Palette.presets.count - 1)].1])
        case .gradient: let g = Palette.gradients[min(settings.gradient, Palette.gradients.count - 1)]; overlay.setColours(g.1)
        case .custom: overlay.setColours([settings.customColour])
        case .wallpaperWhole: overlay.setColours(wallpaper.whole ?? [Palette.presets[0].1])
        case .wallpaperDock: overlay.setColours(wallpaper.behindDock ?? wallpaper.whole ?? [Palette.presets[0].1])
        case .mood: break // the overlay recolours itself every frame
        case .cover: overlay.setColours(cover.colours ?? Palette.gradients[0].1, fade: fade)
        }
    }

    // MARK: menu (rebuilt each time it opens, so ticks and status are current)

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        menu.autoenablesItems = false   // so the full-screen sub-options can be greyed out
        add(menu, "Dock Wave on", #selector(toggleEnabled), on: settings.enabled, key: "")
        menu.addItem(.separator())

        menu.addItem(header("Look"))
        // Bars ▸ and Wave ▸ side menus; the parent is ticked when its style is the one in use
        let barsItem = NSMenuItem(title: "Bars", action: nil, keyEquivalent: ""); let bm = NSMenu()
        for (i, look) in BarLook.allCases.enumerated() {
            add(bm, look.title, #selector(pickBars(_:)), on: settings.style == .bars && settings.barLook == look, tag: i)
        }
        barsItem.submenu = bm; barsItem.state = settings.style == .bars ? .on : .off; menu.addItem(barsItem)
        let waveItem = NSMenuItem(title: "Waves", action: nil, keyEquivalent: ""); let wm = NSMenu()
        for (i, look) in WaveLook.allCases.enumerated() {
            add(wm, look.title, #selector(pickWave(_:)), on: settings.style == .wave && settings.waveLook == look, tag: i)
        }
        wm.addItem(.separator())
        wm.addItem(header("Bottom edge light"))
        for (i, look) in InsideWave.allCases.enumerated() {
            add(wm, look.title, #selector(pickInside(_:)), on: settings.insideWave == look, tag: i)
        }
        wm.addItem(.separator())
        wm.addItem(header("Beats travel"))
        add(wm, "From the Dock's ends", #selector(pickFlow(_:)), on: !settings.waveFromCentre, tag: 0)
        add(wm, "From the Dock's centre", #selector(pickFlow(_:)), on: settings.waveFromCentre, tag: 1)
        waveItem.submenu = wm; waveItem.state = settings.style == .wave ? .on : .off; menu.addItem(waveItem)
        menu.addItem(.separator())
        menu.addItem(header("Show"))
        add(menu, "Glass reflection", #selector(toggleGlass), on: settings.glass)
        add(menu, "Beside the Dock", #selector(toggleOutside), on: settings.outside)
        add(menu, "Inside the Dock", #selector(toggleInside), on: settings.inside)
        menu.addItem(.separator())

        // full screen, and anywhere the Dock is hidden: its own switches
        menu.addItem(header("Full screen"))
        add(menu, "Show in full screen", #selector(toggleFullScreenEdge), on: settings.fullScreenEdge)
        // with waves, full screen has its own two parts; with bars it is simply on or off
        if settings.style == .wave {
            let fsS = add(menu, "Waves", #selector(toggleFsSides), on: settings.fsSides)
            let fsL = add(menu, "Bottom edge light", #selector(toggleFsLight), on: settings.fsLight)
            for it in [fsS, fsL] { it.indentationLevel = 1; it.isEnabled = settings.fullScreenEdge }
        }
        menu.addItem(.separator())

        let colour = NSMenuItem(title: "Colour", action: nil, keyEquivalent: ""); let cm = NSMenu()
        for (i, p) in Palette.presets.enumerated() {
            let it = add(cm, p.0, #selector(pickPreset(_:)), on: settings.colourMode == .preset && settings.preset == i, tag: i)
            it.image = swatch([p.1])
        }
        cm.addItem(.separator())
        for (i, g) in Palette.gradients.enumerated() {
            let it = add(cm, g.0, #selector(pickGradient(_:)), on: settings.colourMode == .gradient && settings.gradient == i, tag: i)
            it.image = swatch(g.1)
        }
        cm.addItem(.separator())
        let w1 = add(cm, "Match wallpaper", #selector(pickWallpaper(_:)), on: settings.colourMode == .wallpaperWhole, tag: 0)
        w1.image = swatch(wallpaper.whole ?? [.gray])
        let w2 = add(cm, "Match wallpaper behind the Dock", #selector(pickWallpaper(_:)), on: settings.colourMode == .wallpaperDock, tag: 1)
        w2.image = swatch(wallpaper.behindDock ?? [.gray])
        if wallpaper.needsScreenAccess && [.wallpaperWhole, .wallpaperDock].contains(settings.colourMode) {
            let hint = add(cm, "This wallpaper needs Screen Recording access…", #selector(askScreenAccess))
            hint.indentationLevel = 1
        }
        let cov = add(cm, "Cover", #selector(pickCover), on: settings.colourMode == .cover)
        cov.image = swatch(cover.colours ?? [.gray])
        cov.toolTip = "Colours from the album cover or video thumbnail of what's playing"
        if settings.colourMode == .cover, let app = cover.refused.first {
            // macOS refused to let Dock Wave read this app, so the cover can't change until it's allowed
            let hint = add(cm, "Needs permission for \(app)…", #selector(askAutomation))
            hint.indentationLevel = 1
            hint.toolTip = "Opens Privacy & Security → Automation: tick \(app) under Dock Wave"
        }
        cm.addItem(.separator())
        let mood = add(cm, "Changes with the music", #selector(pickMood), on: settings.colourMode == .mood)
        mood.image = swatch([NSColor(hex: "8FE3FF"), NSColor(hex: "B69CFF"), NSColor(hex: "FF7AB6"), NSColor(hex: "FFC15E")])
        cm.addItem(.separator())
        let cust = add(cm, "Custom…", #selector(pickCustom), on: settings.colourMode == .custom)
        cust.image = swatch([settings.customColour])
        colour.submenu = cm; menu.addItem(colour)

        let sens = NSMenuItem(title: "Sensitivity", action: nil, keyEquivalent: ""); let sm = NSMenu()
        for (i, sv) in Sensitivity.allCases.enumerated() {
            add(sm, sv.rawValue.capitalized, #selector(pickSensitivity(_:)), on: settings.sensitivity == sv, tag: i)
        }
        sens.submenu = sm; menu.addItem(sens)
        menu.addItem(.separator())

        // which apps it reacts to: the built-in music and video apps, plus any added here
        let la = NSMenuItem(title: "Reacts to", action: nil, keyEquivalent: ""); let lm = NSMenu(); lm.autoenablesItems = false
        func appItem(_ id: String, _ url: URL, _ sel: Selector, on: Bool) {
            let name = FileManager.default.displayName(atPath: url.path).replacingOccurrences(of: ".app", with: "")
            let it = add(lm, name, sel, on: on); it.representedObject = id
            let icon = NSWorkspace.shared.icon(forFile: url.path); icon.size = NSSize(width: 16, height: 16); it.image = icon
        }
        // the built-in music and video apps that are on this Mac, each switchable
        lm.addItem(header("Music and video apps"))
        var shown = 0
        for id in AudioEngine.musicApps {
            guard let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: id) else { continue }
            appItem(id, url, #selector(toggleBuiltIn(_:)), on: !settings.disabledApps.contains(id)); shown += 1
        }
        if shown == 0 { let n = NSMenuItem(title: "None installed", action: nil, keyEquivalent: ""); n.isEnabled = false; lm.addItem(n) }
        let extras = settings.extraApps
        if !extras.isEmpty {
            lm.addItem(.separator()); lm.addItem(header("Added by you (click to remove)"))
            for id in extras {
                if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: id) { appItem(id, url, #selector(removeApp(_:)), on: true) }
                else { let it = add(lm, id, #selector(removeApp(_:)), on: true); it.representedObject = id }
            }
        }
        lm.addItem(.separator())
        if let front = lastFrontApp, let id = front.bundleIdentifier, !AudioEngine.isMusicApp(id), id != Bundle.main.bundleIdentifier {
            let it = add(lm, "Add \(front.localizedName ?? id)", #selector(addFrontApp(_:)), on: false); it.representedObject = id
        }
        add(lm, "Add an app…", #selector(addAppFromPanel), on: false)
        la.submenu = lm; menu.addItem(la)
        add(menu, "Open at login", #selector(toggleLogin), on: SMAppService.mainApp.status == .enabled)
        menu.addItem(.separator())
        let ax = DockTracker.hasAccess(prompt: false)
        menu.addItem(status("Sound: \(audioStatus)", ok: audioStatus == "Listening"))
        menu.addItem(status(ax ? "Dock: found" : "Dock: needs Accessibility permission", ok: ax && tracker.geometry != nil))
        if !ax || audioStatus != "Listening" {
            add(menu, "Open Privacy settings…", #selector(openPrivacy))
        }
        menu.addItem(.separator())
        let ver = NSMenuItem(title: updater.versionText, action: nil, keyEquivalent: ""); ver.isEnabled = false; menu.addItem(ver)
        let up = NSMenuItem(title: "Updates", action: nil, keyEquivalent: ""); let um = NSMenu()
        add(um, "Check for Updates…", #selector(checkForUpdates))
        um.addItem(.separator())
        add(um, "Check for updates automatically", #selector(toggleCheckUpdates), on: settings.checkForUpdates)
        add(um, "Install automatically", #selector(toggleInstallUpdates), on: settings.installUpdates)
        up.submenu = um; menu.addItem(up)
        add(menu, "Quit Dock Wave", #selector(quit), key: "q")
    }

    @discardableResult
    private func add(_ m: NSMenu, _ title: String, _ sel: Selector, on: Bool = false, tag: Int = 0, key: String = "") -> NSMenuItem {
        let it = NSMenuItem(title: title, action: sel, keyEquivalent: key)
        it.target = self; it.state = on ? .on : .off; it.tag = tag
        m.addItem(it); return it
    }
    private func header(_ t: String) -> NSMenuItem {
        if #available(macOS 14.0, *) { return .sectionHeader(title: t) }
        let it = NSMenuItem(title: t, action: nil, keyEquivalent: ""); it.isEnabled = false; return it
    }
    private func status(_ t: String, ok: Bool) -> NSMenuItem {
        let it = NSMenuItem(title: t, action: nil, keyEquivalent: "")
        it.image = NSImage(systemSymbolName: ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill", accessibilityDescription: nil)
        it.isEnabled = false; return it
    }
    private func swatch(_ cs: [NSColor]) -> NSImage {
        NSImage(size: NSSize(width: 14, height: 14), flipped: false) { r in
            let path = NSBezierPath(roundedRect: r.insetBy(dx: 1, dy: 1), xRadius: 3.5, yRadius: 3.5)
            if cs.count > 1 { NSGradient(colors: cs)?.draw(in: path, angle: 0) } else { cs[0].setFill(); path.fill() }
            NSColor.black.withAlphaComponent(0.25).setStroke(); path.lineWidth = 0.5; path.stroke()
            return true
        }
    }

    @objc private func toggleEnabled() { settings.enabled.toggle() }
    @objc private func pickBars(_ s: NSMenuItem) { settings.barLook = BarLook.allCases[s.tag]; settings.style = .bars }
    @objc private func pickFlow(_ s: NSMenuItem) { settings.waveFromCentre = s.tag == 1 }
    @objc private func pickInside(_ s: NSMenuItem) { settings.insideWave = InsideWave.allCases[s.tag]; settings.style = .wave }
    @objc private func pickWave(_ s: NSMenuItem) { settings.waveLook = WaveLook.allCases[s.tag]; settings.style = .wave }
    @objc private func toggleOutside() {
        settings.outside.toggle(); if !settings.outside && !settings.inside { settings.inside = true }
    }
    @objc private func toggleFullScreenEdge() { settings.fullScreenEdge.toggle() }
    @objc private func toggleFsSides() { settings.fsSides.toggle() }
    @objc private func toggleFsLight() { settings.fsLight.toggle() }
    @objc private func toggleGlass() { settings.glass.toggle() }
    @objc private func toggleBuiltIn(_ s: NSMenuItem) {
        guard let id = s.representedObject as? String else { return }
        if settings.disabledApps.contains(id) { settings.disabledApps.removeAll { $0 == id } } else { settings.disabledApps.append(id) }
        audio.refreshFilter()
    }
    @objc private func removeApp(_ s: NSMenuItem) { if let id = s.representedObject as? String { settings.extraApps.removeAll { $0 == id }; audio.refreshFilter() } }
    @objc private func addFrontApp(_ s: NSMenuItem) { if let id = s.representedObject as? String { addApp(id) } }
    private func addApp(_ id: String) { if !settings.extraApps.contains(id) { settings.extraApps.append(id) }; audio.refreshFilter() }
    @objc private func addAppFromPanel() {
        let p = NSOpenPanel(); p.allowedContentTypes = [.applicationBundle]; p.directoryURL = URL(fileURLWithPath: "/Applications")
        p.allowsMultipleSelection = true; p.prompt = "Add"; p.message = "Choose apps for Dock Wave to react to"
        NSApp.activate(ignoringOtherApps: true)
        if p.runModal() == .OK { for u in p.urls { if let id = Bundle(url: u)?.bundleIdentifier { addApp(id) } } }
    }
    @objc private func toggleInside() {
        settings.inside.toggle(); if !settings.outside && !settings.inside { settings.outside = true }
    }
    @objc private func pickPreset(_ s: NSMenuItem) { settings.preset = s.tag; settings.colourMode = .preset }
    @objc private func pickGradient(_ s: NSMenuItem) { settings.gradient = s.tag; settings.colourMode = .gradient }
    @objc private func pickWallpaper(_ s: NSMenuItem) {
        settings.colourMode = s.tag == 0 ? .wallpaperWhole : .wallpaperDock
        wallpaper.refresh(force: true)
    }
    @objc private func pickMood() { settings.colourMode = .mood }
    @objc private func pickCover() { settings.colourMode = .cover }
    @objc private func pickSensitivity(_ s: NSMenuItem) { settings.sensitivity = Sensitivity.allCases[s.tag] }
    @objc private func pickCustom() {
        let panel = NSColorPanel.shared
        panel.color = settings.customColour
        panel.setTarget(self); panel.setAction(#selector(customChanged(_:)))
        panel.isContinuous = true
        NSApp.activate(ignoringOtherApps: true)
        panel.orderFront(nil)
        settings.colourMode = .custom
    }
    @objc private func customChanged(_ p: NSColorPanel) { settings.customColour = p.color }
    @objc private func toggleLogin() {
        do {
            if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() }
            else { try SMAppService.mainApp.register() }
        } catch { NSSound.beep() }
    }
    @objc private func askAutomation() {
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Automation")!)
    }
    @objc private func askScreenAccess() {
        if !CGRequestScreenCaptureAccess() {
            NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture")!)
        }
    }
    @objc private func openPrivacy() {
        let pane = DockTracker.hasAccess(prompt: false) ? "Privacy_AudioCapture" : "Privacy_Accessibility"
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?\(pane)")!)
    }
    @objc private func checkForUpdates() { updater.checkByHand() }
    @objc private func toggleCheckUpdates() { settings.checkForUpdates.toggle() }
    @objc private func toggleInstallUpdates() { settings.installUpdates.toggle() }
    @objc private func quit() { NSApp.terminate(nil) }
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
