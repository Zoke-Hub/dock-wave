// Dock Wave · listens to music and video apps through Core Audio process taps (sound only, never the screen)
// and turns it into frequency bands.
// Needs: Settings (sensitivity, which apps it reacts to), System Audio Recording permission.
// Gives: AudioEngine (bands, loudness, notes, status).
import Accelerate
import QuartzCore
import AppKit
import CoreAudio

final class AudioEngine: NSObject {
    static let bandCount = 48
    /// Smoothed band levels 0...1 (bass first) and overall loudness 0...1. Read on the main thread.
    private(set) var bands = [Float](repeating: 0, count: AudioEngine.bandCount)
    /// The same, for the left and right channels on their own (the left side of the Dock follows the left channel).
    private(set) var bandsL = [Float](repeating: 0, count: AudioEngine.bandCount), bandsR = [Float](repeating: 0, count: AudioEngine.bandCount)
    private(set) var loudness: Float = 0
    /// Goes up by one on each beat (a bass hit well above the recent bass level).
    private(set) var beatCount = 0
    /// 0 = deep, bass-heavy sound ... 1 = bright, treble-heavy sound (slowly smoothed).
    private(set) var brightness: Float = 0.4
    private var bassAvg: Float = 0, lastBeatTime = CACurrentMediaTime()
    /// Goes up by one on each new note anywhere in the sound (a drum, a guitar note, a vocal line), found by
    /// spectral flux: how much every band rose since the last frame, against its own recent average.
    private(set) var onsetCount = 0
    /// How strong the last note was (0...1), and where it sat (0 = bass ... 1 = treble).
    private(set) var onsetStrength: Float = 0, onsetPlace: Float = 0
    /// Which channel the last note was in: -1 left, 1 right, 0 both (centre).
    private(set) var onsetSide = 0
    private var prevV = [Float](repeating: 0, count: AudioEngine.bandCount)
    private var fluxAvg: Float = 0.05, lastOnset = CACurrentMediaTime()
    private(set) var status = "Starting…"
    var onStatus: ((String) -> Void)?

    // the tap: a private Core Audio tap on the music apps' processes, read through a private aggregate device
    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    private var tappedPIDs: [pid_t] = []
    private var listening = false, listenersAdded = false
    private let queue = DispatchQueue(label: "dockpulse.audio")
    private let fftSize = 2048
    private lazy var fft = vDSP.FFT(log2n: vDSP_Length(log2(Double(fftSize))), radix: .radix2, ofType: DSPSplitComplex.self)!
    private lazy var window = vDSP.window(ofType: Float.self, usingSequence: .hanningDenormalized, count: fftSize, isHalfWindow: false)
    private var ring = [Float]()
    private var sampleRate: Float = 48000
    private var raw = [Float](repeating: 0, count: AudioEngine.bandCount)
    private var rawL = [Float](repeating: 0, count: AudioEngine.bandCount), rawR = [Float](repeating: 0, count: AudioEngine.bandCount)
    private var ringL = [Float](), ringR = [Float]()
    private var rawLoud: Float = 0
    private var peak: Float = 1e-3 // running maximum for auto-gain
    private let lock = NSLock()

    func start() {
        guard !listening else { return }
        listening = true
        guard !listenersAdded else { rebuildTap(force: true); return }
        listenersAdded = true
        // rebuild the tap whenever a process starts or stops making sound, or the output device changes
        var procs = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyProcessObjectList,
                                               mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &procs, .main) { [weak self] _, _ in self?.refreshFilter() }
        var out = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                             mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &out, .main) { [weak self] _, _ in self?.rebuildTap(force: true) }
        rebuildTap(force: true)
    }
    /// Apps people play music or video in. Dock Wave reacts only to these, plus any apps added from the menu;
    /// everything else (system sounds, editing apps, games, chat and call apps…) is never listened to.
    /// Each entry matches its app and its variants (com.google.Chrome also covers Chrome Beta and Canary).
    static let musicApps: [String] = [
        // browsers (YouTube, SoundCloud, Bandcamp, streaming sites)
        "com.google.Chrome", "com.apple.Safari", "org.mozilla.firefox", "company.thebrowser.Browser",
        "company.thebrowser.dia", "com.brave.Browser", "com.microsoft.edgemac", "com.operasoftware.Opera",
        "com.vivaldi.Vivaldi", "com.kagi.kagimacOS", "app.zen-browser.zen", "org.chromium.Chromium",
        // music
        "com.apple.Music", "com.spotify.client", "com.tidal.desktop", "com.deezer.deezer-desktop", "com.amazon.music",
        "com.github.th-ch.youtube-music", "com.qobuz.QobuzDesktop", "tv.plex.plexamp", "com.pandora.desktop",
        "com.coppertino.Vox", "co.brushedtype.doppler-macos", "com.swinsian.Swinsian", "com.audirvana",
        "sh.cider", "com.soundcloud.desktop", "com.apple.podcasts", "au.com.shiftyjelly.PocketCasts",
        // video
        "com.apple.TV", "com.apple.QuickTimePlayerX", "org.videolan.vlc", "com.colliderli.iina", "io.mpv",
        "com.firecore.infuse", "tv.plex.desktop", "com.Eltima.ElmediaPlayer", "com.movist",
        // making music
        "com.apple.logic10", "com.apple.garageband10", "com.apple.MainStage3", "com.ableton.live",
        "com.image-line.flstudio", "com.bitwig.BitwigStudio", "com.cockos.reaper"]

    static func isMusicApp(_ id: String) -> Bool {
        let off = Settings.shared.disabledApps
        return musicApps.contains { !off.contains($0) && (id == $0 || id.hasPrefix($0 + ".")) }
            || Settings.shared.extraApps.contains(id)
    }

    /// Re-pick the apps listened to: an app opened, quit or started playing, or the menu's list changed.
    /// Debounced, so a burst of changes rebuilds the tap once.
    private var refreshWork: DispatchWorkItem?
    func refreshFilter() {
        guard listening else { return }
        refreshWork?.cancel()
        let w = DispatchWorkItem { [weak self] in self?.rebuildTap(force: false) }
        refreshWork = w
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3, execute: w)
    }

    func stop() { listening = false; refreshWork?.cancel(); teardownTap(); setStatus("Off") }

    private func setStatus(_ s: String) {
        DispatchQueue.main.async { self.status = s; self.onStatus?(s) }
    }

    // MARK: Core Audio tap

    /// The Core Audio process objects of every running music or video app (and their helper processes, such as
    /// a browser's renderer that actually plays the sound).
    private func musicProcesses() -> [(id: AudioObjectID, pid: pid_t)] {
        let own = getpid()
        // Safari plays its sound through WebKit's shared processes, which don't carry Safari's name
        let safari = Self.isMusicApp("com.apple.Safari") && !NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.Safari").isEmpty
        return Self.audioObjects(AudioObjectID(kAudioObjectSystemObject), kAudioHardwarePropertyProcessObjectList).compactMap { obj in
            guard let bid = Self.string(obj, kAudioProcessPropertyBundleID), !bid.isEmpty,
                  Self.isMusicApp(bid) || (safari && bid.hasPrefix("com.apple.WebKit.")) else { return nil }
            var pid: pid_t = 0
            guard Self.get(obj, kAudioProcessPropertyPID, &pid), pid != own else { return nil }
            return (obj, pid)
        }
    }

    private func rebuildTap(force: Bool) {
        guard listening else { return }
        let procs = musicProcesses()
        let pids = procs.map(\.pid).sorted()
        if !force && pids == tappedPIDs && tapID != kAudioObjectUnknown { return }
        teardownTap()
        tappedPIDs = pids
        guard !procs.isEmpty else { setStatus("Listening (no music app playing)"); return }

        let desc = CATapDescription(stereoMixdownOfProcesses: procs.map(\.id))
        desc.uuid = UUID()
        desc.isPrivate = true
        desc.muteBehavior = .unmuted
        desc.name = "Dock Wave"
        var tap = AudioObjectID(kAudioObjectUnknown)
        var err = AudioHardwareCreateProcessTap(desc, &tap)
        guard err == noErr else { setStatus("Couldn't listen (tap \(err)). Needs System Audio Recording permission"); return }
        tapID = tap

        // the tap's sound format
        var fmt = AudioStreamBasicDescription()
        _ = Self.get(tap, kAudioTapPropertyFormat, &fmt)
        let rate = fmt.mSampleRate > 0 ? fmt.mSampleRate : 48000
        queue.sync { sampleRate = Float(rate); ring.removeAll(); ringL.removeAll(); ringR.removeAll() }

        // a private aggregate device that carries the tap, clocked by the output device
        guard let outUID = Self.defaultOutputUID() else { setStatus("No sound output device"); teardownTap(); return }
        let agg: [String: Any] = [
            kAudioAggregateDeviceNameKey: "Dock Wave listener",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceMainSubDeviceKey: outUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: outUID]],
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapDriftCompensationKey: true, kAudioSubTapUIDKey: desc.uuid.uuidString]],
        ]
        var aggDev = AudioObjectID(kAudioObjectUnknown)
        err = AudioHardwareCreateAggregateDevice(agg as CFDictionary, &aggDev)
        guard err == noErr else { setStatus("Couldn't listen (device \(err))"); teardownTap(); return }
        aggID = aggDev

        var proc: AudioDeviceIOProcID?
        err = AudioDeviceCreateIOProcIDWithBlock(&proc, aggDev, queue) { [weak self] _, input, _, _, _ in
            self?.take(input)
        }
        guard err == noErr, let proc else { setStatus("Couldn't listen (reader \(err))"); teardownTap(); return }
        procID = proc
        err = AudioDeviceStart(aggDev, proc)
        guard err == noErr else { setStatus("Couldn't listen (start \(err)). Needs System Audio Recording permission"); teardownTap(); return }
        setStatus("Listening")
    }

    private func teardownTap() {
        if aggID != kAudioObjectUnknown {
            if let procID { AudioDeviceStop(aggID, procID); AudioDeviceDestroyIOProcID(aggID, procID) }
            AudioHardwareDestroyAggregateDevice(aggID)
        }
        if tapID != kAudioObjectUnknown { AudioHardwareDestroyProcessTap(tapID) }
        procID = nil; aggID = AudioObjectID(kAudioObjectUnknown); tapID = AudioObjectID(kAudioObjectUnknown)
    }

    /// Runs on the audio queue: mixes the tapped sound to mono and feeds the analysis.
    private func take(_ input: UnsafePointer<AudioBufferList>) {
        let abl = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
        guard let first = abl.first, let data = first.mData else { return }
        if abl.count > 1 {                                   // non-interleaved: one buffer per channel
            let n = Int(first.mDataByteSize) / MemoryLayout<Float>.size
            let chans = abl.compactMap { b in b.mData.map { Array(UnsafeBufferPointer(start: $0.assumingMemoryBound(to: Float.self), count: n)) } }
            guard let l = chans.first else { return }
            let r = chans.count > 1 ? chans[1] : l
            ring.append(contentsOf: vDSP.multiply(0.5, vDSP.add(l, r))); ringL.append(contentsOf: l); ringR.append(contentsOf: r)
        } else {                                             // interleaved
            let ch = max(1, Int(first.mNumberChannels))
            let total = Int(first.mDataByteSize) / MemoryLayout<Float>.size
            let p = data.assumingMemoryBound(to: Float.self)
            let frames = total / ch
            for f in 0..<frames {
                let l = p[f * ch], r = ch > 1 ? p[f * ch + 1] : l
                ring.append((l + r) / 2); ringL.append(l); ringR.append(r)
            }
        }
        while ring.count >= fftSize && ringL.count >= fftSize && ringR.count >= fftSize {
            analyse(Array(ring.prefix(fftSize)), left: Array(ringL.prefix(fftSize)), right: Array(ringR.prefix(fftSize)))
            ring.removeFirst(fftSize / 2); ringL.removeFirst(fftSize / 2); ringR.removeFirst(fftSize / 2) // 50 % overlap
        }
    }

    // small Core Audio helpers
    private static func addr(_ sel: AudioObjectPropertySelector) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: sel, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
    }
    @discardableResult
    private static func get<T>(_ obj: AudioObjectID, _ sel: AudioObjectPropertySelector, _ value: inout T) -> Bool {
        var a = addr(sel); var size = UInt32(MemoryLayout<T>.size)
        return withUnsafeMutablePointer(to: &value) { AudioObjectGetPropertyData(obj, &a, 0, nil, &size, $0) } == noErr
    }
    private static func audioObjects(_ obj: AudioObjectID, _ sel: AudioObjectPropertySelector) -> [AudioObjectID] {
        var a = addr(sel); var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(obj, &a, 0, nil, &size) == noErr, size > 0 else { return [] }
        var list = [AudioObjectID](repeating: 0, count: Int(size) / MemoryLayout<AudioObjectID>.size)
        guard AudioObjectGetPropertyData(obj, &a, 0, nil, &size, &list) == noErr else { return [] }
        return list
    }
    private static func string(_ obj: AudioObjectID, _ sel: AudioObjectPropertySelector) -> String? {
        var a = addr(sel); var size = UInt32(MemoryLayout<CFString?>.size); var v: Unmanaged<CFString>?
        guard AudioObjectGetPropertyData(obj, &a, 0, nil, &size, &v) == noErr, let v else { return nil }
        return v.takeRetainedValue() as String
    }
    private static func defaultOutputUID() -> String? {
        var dev = AudioObjectID(kAudioObjectUnknown)
        guard get(AudioObjectID(kAudioObjectSystemObject), kAudioHardwarePropertyDefaultOutputDevice, &dev), dev != kAudioObjectUnknown else { return nil }
        return string(dev, kAudioDevicePropertyDeviceUID)
    }

    private func analyse(_ frame: [Float], left: [Float], right: [Float]) {
        let out = bandsOf(frame), l = bandsOf(left), r = bandsOf(right)
        let rms = vDSP.rootMeanSquare(frame)
        lock.lock(); raw = out; rawL = l; rawR = r; rawLoud = rms; lock.unlock()
    }

    private func bandsOf(_ frame: [Float]) -> [Float] {
        let windowed = vDSP.multiply(frame, window)
        var re = [Float](repeating: 0, count: fftSize / 2), im = re
        var mags = [Float](repeating: 0, count: fftSize / 2)
        re.withUnsafeMutableBufferPointer { rp in im.withUnsafeMutableBufferPointer { ip in
            var split = DSPSplitComplex(realp: rp.baseAddress!, imagp: ip.baseAddress!)
            windowed.withUnsafeBufferPointer { wp in
                wp.baseAddress!.withMemoryRebound(to: DSPComplex.self, capacity: fftSize / 2) {
                    vDSP_ctoz($0, 2, &split, 1, vDSP_Length(fftSize / 2))
                }
            }
            fft.forward(input: split, output: &split)
            vDSP.absolute(split, result: &mags)
        } }
        // log-spaced bands from 40 Hz to 16 kHz
        let binHz = sampleRate / Float(fftSize)
        var out = [Float](repeating: 0, count: Self.bandCount)
        for b in 0..<Self.bandCount {
            let f0 = 40 * pow(400, Float(b) / Float(Self.bandCount))
            let f1 = 40 * pow(400, Float(b + 1) / Float(Self.bandCount))
            let i0 = max(1, Int(f0 / binHz)), i1 = max(i0 + 1, min(mags.count, Int(f1 / binHz)))
            var m: Float = 0
            vDSP_maxv(Array(mags[i0..<i1]), 1, &m, vDSP_Length(i1 - i0))
            out[b] = m * (1 + Float(b) / Float(Self.bandCount) * 3) // tilt so treble isn't always flat
        }
        return out
    }

    /// Called every display frame: rises fast, falls slowly, gain follows the music's own level.
    func tick(gain: Float) {
        lock.lock(); let r = raw, l = rawLoud, rl = rawL, rr = rawR; lock.unlock()
        let maxNow = r.max() ?? 0
        peak = max(maxNow, peak * 0.99, 1e-3)
        var flux: Float = 0, fluxPlace: Float = 0
        // left and right: the same peak as the mix (louder side reads louder), each channel on its own
        let sidePeak = max(peak, (rl.max() ?? 0), (rr.max() ?? 0))
        for i in 0..<bandsL.count {
            let vl = min(1, pow(rl[i] / sidePeak, 0.6) * gain), vr = min(1, pow(rr[i] / sidePeak, 0.6) * gain)
            bandsL[i] += (vl - bandsL[i]) * (vl > bandsL[i] ? 0.55 : 0.12)
            bandsR[i] += (vr - bandsR[i]) * (vr > bandsR[i] ? 0.55 : 0.12)
        }
        for i in 0..<bands.count {
            let v = min(1, pow(r[i] / peak, 0.6) * gain)
            bands[i] += (v - bands[i]) * (v > bands[i] ? 0.55 : 0.12)
            let rise = max(0, v - prevV[i]); prevV[i] = v
            flux += rise; fluxPlace += rise * Float(i)
        }
        flux /= Float(bands.count)
        let t0 = CACurrentMediaTime()
        // a note: the rise clearly above its recent average, and not within 0.11 s of the last one (fast solos fit)
        if flux > max(0.022, fluxAvg * 1.9), t0 - lastOnset > 0.16 {
            onsetCount += 1; lastOnset = t0
            onsetStrength = min(1, flux / max(0.03, fluxAvg * 3.2))
            onsetPlace = flux > 0 ? fluxPlace / (flux * Float(bands.count)) / Float(bands.count) : 0
            let ml = bandsL.reduce(0, +), mr = bandsR.reduce(0, +), bal = (ml - mr) / max(0.001, ml + mr)
            onsetSide = bal > 0.18 ? -1 : bal < -0.18 ? 1 : 0
        }
        fluxAvg += (flux - fluxAvg) * 0.04
        let bassNow = bands.prefix(6).reduce(0, +) / 6
        let now = CACurrentMediaTime()
        if bassNow > max(0.25, bassAvg * 1.45), now - lastBeatTime > 0.28 { beatCount += 1; lastBeatTime = now }
        bassAvg += (bassNow - bassAvg) * 0.05
        let total = bands.reduce(0, +)
        if total > 0.5 {
            let centroid = bands.enumerated().reduce(Float(0)) { $0 + Float($1.offset) * $1.element } / total / Float(bands.count)
            brightness += (min(1, max(0, (centroid - 0.25) * 2.2)) - brightness) * 0.01
        }
        let lv = min(1, l * 6 * gain)
        loudness += (lv - loudness) * (lv > loudness ? 0.5 : 0.08)
    }
}
