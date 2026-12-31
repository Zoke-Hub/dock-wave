// Dock Wave · the see-through windows over the Dock and along the screen's bottom edge, and what each draws.
// The Dock's place is kept in "Dock-local" space: x runs along the Dock, y points away from the screen edge
// (a side Dock just rotates that space); Looks.swift draws in it.
// Needs: AudioEngine, DockGeometry from DockTracker, Looks, LooksView, Settings.
// Gives: OverlayController (windows, full-screen switching, colours, frame rate).
import AppKit
import QuartzCore

final class OverlayController {
    private let window: NSPanel
    // The looks are drawn with Metal (Looks.swift).
    private let dockView: LooksView
    // the bottom-edge look has its own window: it shows over full-screen apps too and stays put while Spaces
    // slide, where the Dock's window lives on the desktop only and slides away with it
    private let edgeWindow: NSPanel
    private let edgeView: LooksView
    private var sleeping = false
    private var baseColours: [NSColor] = [NSColor(hex: "8FE3FF")]
    private var frameNo = 0
    private var reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
    /// the views are showing (Dock Wave on and a Dock found); they play their own ways in and out
    private var drawing = true

    private var geo: DockGeometry?
    private var T: CGFloat = 0                            // the window's depth away from the screen edge, in Dock-local space
    private var x0: CGFloat = 0, y0: CGFloat = 0, len: CGFloat = 0, thick: CGFloat = 0, radius: CGFloat = 0
    private var s: CGFloat = 1                            // scale vs the 47 pt Dock the looks were drawn on
    private var t: CGFloat = 0
    private var colours: [CGColor] = [NSColor(hex: "8FE3FF").cgColor, NSColor(hex: "8FE3FF").cgColor]
    private var displayLink: CADisplayLink?
    private var maxFPS: Double { let v = UserDefaults.standard.double(forKey: "maxFPS"); return v > 0 ? v : 45 }
    private var lastTime: CFTimeInterval = 0
    let audio: AudioEngine
    private let settings = Settings.shared

    init(audio: AudioEngine) {
        self.audio = audio
        window = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.hasShadow = false
        window.ignoresMouseEvents = true
        window.level = NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.dockWindow)) + 1)
        window.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenNone]
        window.animationBehavior = .none          // no fade when it is put up or taken down
        let view = NSView()
        view.wantsLayer = true
        window.contentView = view
        dockView = LooksView(frame: .zero)
        dockView.autoresizingMask = [.width, .height]       // sized with the window; each frame then fits it to the Dock's area
        view.addSubview(dockView)
        edgeWindow = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        edgeWindow.isOpaque = false; edgeWindow.backgroundColor = .clear; edgeWindow.hasShadow = false
        edgeWindow.ignoresMouseEvents = true; edgeWindow.level = window.level; edgeWindow.animationBehavior = .none
        edgeWindow.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary, .ignoresCycle]   // joins the Space showing now, then slides with it
        edgeView = LooksView(frame: .zero)
        edgeView.autoresizingMask = [.width, .height]
        edgeWindow.contentView = edgeView

        displayLink = view.displayLink(target: self, selector: #selector(frame(_:)))
        displayLink?.add(to: .main, forMode: .common)
        // a display changing size, or one being plugged in or out: once it settles, lay both views out afresh on
        // the new screen, so the looks never end up drawn for the old size
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            guard let self else { return }
            self.screenResetWork?.cancel()
            let work = DispatchWorkItem { [weak self] in self?.resetForNewScreen() }
            self.screenResetWork = work
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.8, execute: work)
        }
        // macOS Reduce Motion, followed live
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.accessibilityDisplayOptionsDidChangeNotification, object: nil, queue: .main) { [weak self] _ in
            self?.reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        }
        // the full-screen look is put on a Space only once a switch has finished, and only onto a full-screen
        // app's Space (never the desktop)
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.activeSpaceDidChangeNotification, object: nil, queue: .main) { [weak self] _ in
            guard let self else { return }
            self.spaceChangedAt = CACurrentMediaTime()
            DispatchQueue.main.async { [weak self] in
                guard let self, let g = self.geo, g.fullApp, !g.dockOnScreen, self.settings.fullScreenEdge else { return }
                self.attachEdgeWindow()
            }
        }
    }

    var debugState: String {
        "\(edgeState)  app full screen \(geo?.appFullScreen ?? false)  dock moving \(geo?.moving ?? false)  renderer metal \(dockView.frame.size.width)x\(dockView.frame.size.height) frames \(dockView.framesDrawn)+\(edgeView.framesDrawn)\(MetalEngine.shared.failure.map { " FAILED " + $0 } ?? "")  alpha \(String(format: "%.2f", window.alphaValue)) presence \(String(format: "%.2f", presence))  window \(window.frame) onScreen \(window.isVisible) level \(window.level.rawValue)  drawing \(drawing)  local x0 \(Int(x0)) y0 \(Int(y0)) len \(Int(len)) thick \(Int(thick))"
    }

    /// The chosen colours (a preset, gradient, custom pick or the wallpaper's). They are never shown flat:
    /// `livingColours` turns them into a gradient whose hues and shades drift gently with time and the music.
    /// `fade`: cross-fade from what is on screen now (a new cover) instead of switching at once (a menu pick).
    func setColours(_ cs: [NSColor], fade: Bool = false) {
        let new = cs.isEmpty ? [NSColor(hex: "8FE3FF")] : cs
        guard new != baseColours else { return }         // the same colours again: a running fade carries on
        colourFade = fade && colours.count == 3 ? (colours, t) : nil
        baseColours = new
        livingColours()
    }
    private var colourFade: (from: [CGColor], start: CGFloat)?
    private let colourFadeTime: CGFloat = 1.5

    private func livingColours() {
        func hsb(_ c: NSColor) -> (CGFloat, CGFloat, CGFloat) {
            var h: CGFloat = 0, sa: CGFloat = 0, br: CGFloat = 0, a: CGFloat = 0
            (c.usingColorSpace(.sRGB) ?? c).getHue(&h, saturation: &sa, brightness: &br, alpha: &a); return (h, sa, br)
        }
        var a = baseColours[0], b = baseColours.count > 1 ? baseColours[1] : baseColours[0]
        if baseColours.count == 1 {                       // one colour: its own lighter and deeper neighbour
            let (h, sa, br) = hsb(a)
            b = NSColor(hue: (h + 0.06).truncatingRemainder(dividingBy: 1), saturation: min(1, sa * 1.1), brightness: br * 0.88, alpha: 1)
        }
        let lift = CGFloat(audio.loudness)
        func drift(_ c: NSColor, _ phase: CGFloat) -> NSColor {
            let (h, sa, br) = hsb(c)
            let dh = 0.022 * sin(t * 0.27 + phase) + 0.012 * bass
            let nh = (h + dh + 1).truncatingRemainder(dividingBy: 1)
            return NSColor(hue: nh, saturation: min(1, max(0, sa * (0.92 + 0.1 * sin(t * 0.19 + phase * 2)))),
                           brightness: min(1, br * (0.9 + 0.08 * sin(t * 0.41 + phase) + 0.08 * lift)), alpha: 1)
        }
        if baseColours.count >= 3 { b = baseColours[2] }
        let c1 = drift(a, 0), c3 = drift(b, 2.1)
        let c2 = baseColours.count >= 3 ? drift(baseColours[1], 1.05)
                                        : (c1.blended(withFraction: 0.5, of: c3) ?? c1)   // the mix between them
        var now = [c1, c2, c3]
        if let f = colourFade {
            let p = (t - f.start) / colourFadeTime
            if p >= 1 { colourFade = nil } else {
                let k = p * p * (3 - 2 * p)                     // eases in and out
                now = zip(f.from, now).map { old, new in NSColor(cgColor: old)?.blended(withFraction: k, of: new) ?? new }
            }
        }
        colours = now.map { $0.cgColor }
    }

    /// Re-lay the window whenever the Dock moves, resizes, hides or shows.
    func update(geometry g: DockGeometry?) {
        geo = g
        guard let g, settings.enabled else { window.orderOut(nil); edgeWindow.orderOut(nil); return }
        let room: CGFloat = 90 // space beyond the Dock's outer side for halos
        var wf: CGRect
        switch g.edge {
        case .bottom:
            if !g.fullScreen { dockTop = g.pill.maxY }
            wf = CGRect(x: g.screen.minX, y: g.screen.minY, width: g.screen.width, height: max(g.pill.maxY, dockTop) - g.screen.minY + room)
        case .left: wf = CGRect(x: g.screen.minX, y: g.screen.minY, width: g.pill.maxX - g.screen.minX + room, height: g.screen.height)
        case .right: let w = g.screen.maxX - g.pill.minX + room
            wf = CGRect(x: g.screen.maxX - w, y: g.screen.minY, width: w, height: g.screen.height)
        }
        window.setFrame(wf, display: false)
        let W = wf.width, H = wf.height
        let p = g.pill.offsetBy(dx: -wf.minX, dy: -wf.minY) // pill in window coordinates
        switch g.edge {
        case .bottom:
            T = H; x0 = p.minX; y0 = p.minY; len = p.width; thick = p.height
        case .left:   // local (x, y) -> window (y, H - x)
            T = W; x0 = H - p.maxY; y0 = p.minX; len = p.height; thick = p.width
        case .right:  // local (x, y) -> window (W - y, x)
            T = W; x0 = p.minY; y0 = W - p.maxX; len = p.height; thick = p.width
        }
        s = max(0.6, thick / 47)
        // the Dock's corner radius, measured on screen at sizes 42, 79 and 128 (Dock 56, 99 and 150 pt thick:
        // radius 9, 26 and 45); it grows faster than the Dock does, so it is not a fixed share of the thickness
        radius = min(max(4, thick * 0.38 - 12), thick / 2)
        applyVisibility()
        if !window.isVisible { window.orderFrontRegardless() }
    }

    /// After 30 s of silence it rests: the faint look stays on screen, drawn at 15 frames a second instead of 45,
    /// and comes back to full life the moment anything plays.
    /// Dock Wave switched off: no frames at all (the sound and the Dock are not watched either); on: back at once.
    private var off = false
    func setOff(_ isOff: Bool) {
        off = isOff
        if isOff { sleeping = false; displayLink?.isPaused = true; dockView.clear(); edgeView.clear() }
        else { displayLink?.isPaused = false; quietFor = 0 }
        applyVisibility()
    }
    var isSleeping: Bool { sleeping }

    func applyVisibility() {
        drawing = settings.enabled && geo != nil
        NSAnimationContext.runAnimationGroup { $0.duration = 0.25; dockView.animator().alphaValue = drawing ? 1 : 0; edgeView.animator().alphaValue = drawing ? 1 : 0 }
        if !settings.enabled { window.orderOut(nil); edgeWindow.orderOut(nil) } else if geo != nil && !window.isVisible { window.orderFrontRegardless() }
    }

    // MARK: per-frame drawing

    @objc private func frame(_ link: CADisplayLink) {
        let now = link.timestamp
        // at most maxFPS (45) frames a second, 15 when resting, even on a 144 Hz display; 60 while the Dock is
        // growing or shrinking (magnification), so the looks keep up with it
        let fps = geo?.moving == true ? max(60, maxFPS) : sleeping ? 15 : maxFPS
        if lastTime != 0, now - lastTime < 1.0 / (fps + 2) { return }
        let dt = lastTime == 0 ? 1.0 / 60 : min(0.1, now - lastTime)
        lastTime = now
        t += CGFloat(dt)
        audio.tick(gain: settings.sensitivity.gain)
        guard geo != nil, settings.enabled, drawing else { return }
        // full strength while anything is playing; fades out slowly only after about a second of silence
        let playing = audio.loudness > 0.02
        if playing { quietFor = 0 } else { quietFor += CGFloat(dt) }
        sleeping = quietFor > 30
        let target: CGFloat = quietFor > 1 ? 0.1 : 1
        presence += (target - presence) * (target > presence ? 0.25 : 0.03)
        frameNo += 1
        if settings.colourMode == .mood { applyMoodColour() }
        // gentle drift: every other frame is plenty, except during a fade
        if frameNo % 2 == 0 || colourFade != nil { livingColours() }
        pushToRenderer()
    }

    /// Draws this frame: the Dock's place and size, the live bands, the colours and the options.
    private func pushToRenderer() {
        guard dockView.frame.width > 0, let g = geo else { return }
        // the Dock view covers only the Dock and the reach of its looks on each side, not the whole screen width
        let now = CACurrentMediaTime()
        if g.visible || g.fullApp { dockSeenAt = now }
        // the Dock's look only ever switches off when the Dock itself hides on the desktop (auto-hide); otherwise
        // it keeps drawing, out of sight while in full screen, and slides back in already showing
        let autoHide = (CFPreferencesCopyAppValue("autohide" as CFString, "com.apple.dock" as CFString) as? Bool) ?? false
        if g.fullApp { if fullAppSince == 0 { fullAppSince = now } } else { fullAppSince = 0 }
        let inFullScreen = fullAppSince > 0 && now - fullAppSince > 0.6
        let dockPlaced = g.edge != .bottom || g.pill.minY >= g.screen.minY - 1
        let dockOn = dockPlaced && !inFullScreen && (!autoHide || now - dockSeenAt < 0.5) && (g.dockOnScreen || !g.fullApp)
        // the bottom-edge look: on while the Dock is hidden; the Dock popping up over the same full-screen app
        // doesn't end it: the look is held and goes quiet
        let front = NSWorkspace.shared.frontmostApplication?.bundleIdentifier
        // held only while that same app is still full screen and the look is on the screen showing: leaving full
        // screen with the Dock up (macOS then moves the look's window onto the desktop) ends it. Any change to this
        // check is tested three ways: the Dock popping up over a full-screen app (held, faint), hiding again (back),
        // and leaving full screen with the Dock up (cleared, not stuck on the desktop)
        let stillThere = g.appFullScreen && edgeWindow.isVisible && edgeWindow.isOnActiveSpace
        switch edgeLook {
        case _ where !settings.fullScreenEdge:
            setEdge(.off, g, now)
        case .off:
            // Dock always shown on the desktop means hidden = full screen
            if g.fullScreen { setEdge(.full(app: front, forFullApp: g.fullApp || !autoHide), g, now) }
        case .full(let app, let forFullApp):
            if !g.fullScreen { setEdge(forFullApp && front == app && stillThere ? .dockOver(app: app) : .off, g, now) }
        case .dockOver(let app):
            if g.fullScreen { setEdge(.full(app: app, forFullApp: true), g, now) }       // the Dock hid again
            else if !(front == app && stillThere) { setEdge(.off, g, now) }
        }
        putBackIfGone(g, now)
        let edgeOn = edgeLook != .off, held = edgeLook.isHeld
        // held: the waves settle and fade out quickly (about 0.35 s), drawn behind the Dock; back at the old pace
        edgeQuiet += ((held ? 1 : 0) - edgeQuiet) * (held ? 0.18 : 0.07)
        // the Dock window drives the frame clock, so it is never taken down for full screen: it goes see-through
        let wantAlpha: CGFloat = inFullScreen && now - fullAppSince > 0.9 ? 0 : 1
        if window.alphaValue != wantAlpha { window.alphaValue = wantAlpha }
        if settings.enabled && !window.isVisible { window.orderFrontRegardless() }
        switch dockLook {
        case .on where !dockOn: dockLook = .leaving(since: now)
        case .leaving where dockOn, .off where dockOn: dockLook = .on
        case .leaving(let since) where now - since >= 1: dockLook = .off
        default: break
        }
        let full = window.contentView!.bounds, reach = 340 * s
        var area: CGRect
        switch g.edge {
        case .bottom: area = CGRect(x: x0 - reach, y: 0, width: len + 2 * reach, height: full.height)
        case .left:   area = CGRect(x: 0, y: full.height - (x0 + len + reach), width: full.width, height: len + 2 * reach)
        case .right:  area = CGRect(x: 0, y: x0 - reach, width: full.width, height: len + 2 * reach)
        }
        area = area.intersection(full).integral
        if dockView.frame != area { dockView.frame = area }
        let ox = area.minX, oy = full.height - area.maxY       // the view's top-left, in top-left window points
        // this frame's state, shared by both places
        var shared = FrameState()
        shared.alpha = Double(presence); shared.t = Double(t); shared.scale = Double(s)
        shared.loud = Double(audio.loudness)
        shared.bands = audio.bands.map(Double.init); shared.bandsL = audio.bandsL.map(Double.init); shared.bandsR = audio.bandsR.map(Double.init)
        shared.colours = (colours.isEmpty ? [NSColor(hex: "7FD4FF").cgColor] : colours).map { c in
            let n = NSColor(cgColor: c)?.usingColorSpace(.sRGB) ?? .white
            return [Double(Int(n.redComponent * 255)), Double(Int(n.greenComponent * 255)), Double(Int(n.blueComponent * 255))]
        }
        shared.style = settings.style == .bars ? "bars" : "wave"
        shared.barLook = settings.barLook.rawValue; shared.waveLook = settings.waveLook.rawValue; shared.inner = settings.insideWave.rawValue
        shared.beat = audio.onsetCount; shared.beatK = Double(audio.onsetStrength); shared.beatAt = Double(audio.onsetPlace)
        shared.beatSide = audio.onsetSide; shared.centre = settings.waveFromCentre
        shared.fsSides = settings.fsSides; shared.fsLight = settings.fsLight
        // the looks beside the Dock need room: a Dock that nearly fills the screen's width gets none, not cut-off ones
        let room = g.edge == .bottom ? min(g.pill.minX - g.screen.minX, g.screen.maxX - g.pill.maxX)
                                     : min(g.pill.minY - g.screen.minY, g.screen.maxY - g.pill.maxY)
        shared.outside = settings.outside && room >= 100; shared.inside = settings.inside; shared.glass = settings.glass
        shared.calm = reduceMotion
        // the bottom edge: its own window along the screen's bottom, drawn while on
        if edgeOn {
            let sf = g.screen, eh: CGFloat = 170
            let ef = CGRect(x: sf.minX, y: sf.minY, width: sf.width, height: eh)
            if edgeWindow.frame != ef { edgeWindow.setFrame(ef, display: false) }
            let ep = g.edgePill.offsetBy(dx: -sf.minX, dy: -sf.minY)
            let gain = Double(1 - edgeQuiet)
            if edgeQuiet < 0.5 { edgeBeat = audio.onsetCount }
            var e = shared
            e.loud = shared.loud * gain; e.bands = shared.bands.map { $0 * gain }; e.beat = edgeBeat
            e.bandsL = shared.bandsL.map { $0 * gain }; e.bandsR = shared.bandsR.map { $0 * gain }
            e.alpha = shared.alpha * (1 - 0.9 * Double(edgeQuiet))     // down to the faint look of no music (0.1)
            e.on = true; e.edge = "bottom"; e.ox = 0; e.oy = 0; e.W = Double(sf.width); e.H = Double(eh); e.fs = true
            e.reachW = Double(Int(sf.width / 2 / s)); e.x0 = Double(ep.minX); e.y0 = Double(ep.minY); e.len = Double(ep.width)
            e.thick = Double(ep.height); e.radius = 17; e.T = Double(eh)
            edgeView.render(e)
        }
        // the Dock: drawn while on and while it leaves
        if dockLook == .off { return }
        var d = shared
        d.on = dockOn; d.edge = g.edge == .left ? "left" : g.edge == .right ? "right" : "bottom"
        d.ox = Double(ox); d.oy = Double(oy); d.W = Double(full.width); d.H = Double(full.height)
        d.x0 = Double(x0); d.y0 = Double(y0); d.len = Double(len); d.thick = Double(thick); d.radius = Double(radius); d.T = Double(T)
        d.fs = false; d.reachW = 300
        dockView.render(d)
    }
    private var screenResetWork: DispatchWorkItem?
    private func resetForNewScreen() {
        dockView.frame = window.contentView!.bounds          // re-sized on the next frame from the new Dock place
        edgeWindow.orderOut(nil); edgeLook = .off        // the bottom-edge window is placed again if needed
        dockView.clear(); edgeView.clear()
    }
    /// Where the bottom-edge look is. Every change goes through `setEdge`.
    private enum EdgeLook: Equatable {
        case off
        case full(app: String?, forFullApp: Bool)   // showing (or about to land on the full-screen app's Space)
        case dockOver(app: String?)                 // the Dock popped up over that same full-screen app: held, quiet
        var isHeld: Bool { if case .dockOver = self { return true }; return false }
    }
    private var edgeLook = EdgeLook.off
    /// The Dock's own look: drawn while on, and for a second after it goes off, while it clears.
    private enum DockLook: Equatable { case on, leaving(since: CFTimeInterval), off }
    private var dockLook = DockLook.off
    private func setEdge(_ new: EdgeLook, _ g: DockGeometry, _ now: CFTimeInterval) {
        let wasOn = edgeLook != .off
        edgeLook = new
        // held under a popped-up Dock: the look sits just below the Dock's own window, so the Dock covers it
        let level = new.isHeld ? NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.dockWindow)) - 1) : window.level
        if edgeWindow.level != level { edgeWindow.level = level }
        if wasOn == (new != .off) { return }           // showing <-> held: the same look carries on, no new entrance
        if wasOn { edgeView.clear(); edgeWindow.orderOut(nil); return }
        // turning on: for auto-hide it goes on this (desktop) Space now; for a full-screen app only if the switch to
        // its Space has already finished, otherwise the Space-change notice puts it there
        if !g.fullApp || now - spaceChangedAt < 0.8 { attachEdgeWindow() }
    }
    private var edgeQuiet: CGFloat = 0, edgeBeat = 0
    private var spaceChangedAt: CFTimeInterval = -10, fullAppSince: CFTimeInterval = 0
    private func attachEdgeWindow() {
        if edgeWindow.isVisible && edgeWindow.isOnActiveSpace { return }   // already on the screen showing
        // the rise-in starts now, when the look actually lands on the full-screen app's screen
        edgeView.clear()
        edgeWindow.orderOut(nil); edgeWindow.orderFrontRegardless()
    }
    /// The full-screen look is on but its window isn't on the screen showing (taken down with the Dock's place, by a
    /// display change, or never placed): it is put back. Only after 1.5 s settled, so never in the middle of a switch.
    private func putBackIfGone(_ g: DockGeometry, _ now: CFTimeInterval) {
        guard case .full = edgeLook, g.fullScreen, !g.dockOnScreen, now - spaceChangedAt > 0.8,
              !(edgeWindow.isVisible && edgeWindow.isOnActiveSpace) else { goneSince = nil; return }
        guard let since = goneSince else { goneSince = now; return }
        if now - since > 1.5 { attachEdgeWindow(); goneSince = nil; putBack += 1 }
    }
    private var goneSince: CFTimeInterval?, putBack = 0
    var edgeState: String { "edge \(edgeLook) window visible \(edgeWindow.isVisible) onActiveSpace \(edgeWindow.isOnActiveSpace)  dock look \(dockLook)  put back \(putBack)" }
    private var dockSeenAt: CFTimeInterval = 0
    private var dockTop: CGFloat = 0

    private var presence: CGFloat = 0.1, quietFor: CGFloat = 0
    // Mood: how energetic the music is (loudness and how often it beats) picks a place on a calm-to-wild
    // path of colour pairs: teal and indigo, violet and pink, rose and amber, magenta and orange. Bright,
    // treble-heavy music leans the pair warmer. Each beat gives a small hue nudge that settles back,
    // so the colour breathes with the rhythm instead of spinning round the wheel.
    private var energy: CGFloat = 0.2, beatRate: CGFloat = 0, kick: CGFloat = 0, lastBeat = 0
    private let moodPath: [(CGFloat, CGFloat)] = [(0.50, 0.68), (0.74, 0.90), (0.95, 1.10), (0.86, 1.07)]
    private func applyMoodColour() {
        if audio.beatCount != lastBeat { lastBeat = audio.beatCount; kick = min(0.1, kick + 0.035); beatRate += 1 }
        beatRate *= 0.995                                           // ~beats in the last few seconds
        kick *= 0.95
        let target = min(1, CGFloat(audio.loudness) * 1.2 + min(1, beatRate / 12) * 0.5)
        energy += (target - energy) * 0.008
        let pos = energy * CGFloat(moodPath.count - 1), i = min(moodPath.count - 2, Int(pos)), f = pos - CGFloat(i)
        let warm = (CGFloat(audio.brightness) - 0.4) * 0.06
        let h1 = moodPath[i].0 * (1 - f) + moodPath[i + 1].0 * f + kick - warm
        let h2 = moodPath[i].1 * (1 - f) + moodPath[i + 1].1 * f + kick * 0.5 - warm
        let sat = 0.5 + 0.38 * energy
        func wrap(_ h: CGFloat) -> CGFloat { (h.truncatingRemainder(dividingBy: 1) + 1).truncatingRemainder(dividingBy: 1) }
        baseColours = [NSColor(hue: wrap(h1), saturation: sat, brightness: 1, alpha: 1),
                       NSColor(hue: wrap(h2), saturation: min(1, sat + 0.08), brightness: 0.95, alpha: 1)]
    }
    private var bass: CGFloat { (0..<6).map { CGFloat(audio.bands[$0]) }.reduce(0, +) / 6 }

}
