// Dock Wave · updates from GitHub: checks, offers, downloads, verifies, and swaps in the new version.
// Needs: UpdateRules, Settings (the two update switches, the last check), hdiutil and ditto.
// Gives: Updater (start, checkByHand, versionText).
import AppKit
import CryptoKit
import Security

/// The app works fully offline: an automatic check that fails says nothing and waits for the next one.
final class Updater: NSObject {
    private enum State { case idle, checking, installing(Release) }
    private var state = State.idle
    private var answerWanted = false         // someone asked by hand: always say the result
    private let settings = Settings.shared
    private let running: Version
    /// Test only: `--update-feed <address>` stands in for GitHub for this one launch, and is checked at once as if by hand.
    private let testFeed: URL?

    var versionText: String { "Dock Wave \(running)" }

    override init() {
        running = Version(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "") ?? Version("0.0.0")!
        testFeed = Self.argument("--update-feed").flatMap(URL.init(string:))
        super.init()
    }
    private static func argument(_ name: String) -> String? {
        let a = CommandLine.arguments
        guard let i = a.firstIndex(of: name), i + 1 < a.count else { return nil }
        return a[i + 1]
    }

    /// 10 s after launch, then looked at every hour so that a Mac that slept still checks once a day.
    func start() {
        // the helper reopens the old version with the reason when it couldn't swap in the new one
        if let why = Self.argument("--update-failed") { check(byHand: true, problem: why) } else if testFeed != nil { checkByHand() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 10) { [weak self] in self?.checkIfDue() }
        let hourly = Timer(timeInterval: 3600, repeats: true) { [weak self] _ in self?.checkIfDue() }
        hourly.tolerance = 60
        RunLoop.main.add(hourly, forMode: .common)
    }
    func checkByHand() { check(byHand: true) }

    private func checkIfDue() {
        if settings.checkForUpdates, UpdateRules.isDue(last: settings.lastUpdateCheck, now: Date()) { check(byHand: false) }
    }

    // MARK: checking

    /// `problem`: why the last try to install failed; the offer then shows it and never installs by itself.
    private func check(byHand: Bool, problem: String? = nil) {
        switch state {
        case .checking: if byHand { answerWanted = true }; return
        case .installing(let r): if byHand { showInstalling(r) }; return
        case .idle: break
        }
        state = .checking; answerWanted = byHand
        settings.lastUpdateCheck = Date()
        let from = testFeed ?? UpdateRules.feed, running = running, anyHost = testFeed != nil
        Task { @MainActor in
            let result: Result<Release?, Error>
            do { result = .success(try UpdateRules.newer(in: try await Self.fetch(from, running), than: running, anyHost: anyHost)) }
            catch { result = .failure(error) }
            state = .idle
            switch result {
            case .success(let r?):
                if problem == nil && settings.installUpdates { install(r, show: answerWanted) } else { offer(r, problem) }
            case .success(nil):
                if let problem { say("The update didn't install", problem) }
                else if answerWanted { say("\(versionText) is up to date", "") }
            case .failure(let e):
                if let problem { say("The update didn't install", problem) }
                else if answerWanted { say(Self.offline(e) ? "Couldn't reach GitHub" : "Couldn't check for updates", Self.words(e)) }
            }
        }
    }

    private static func session(_ running: Version) -> URLSession {
        let c = URLSessionConfiguration.ephemeral
        c.timeoutIntervalForRequest = 15
        c.httpAdditionalHeaders = ["User-Agent": "DockWave/\(running)", "Accept": "application/vnd.github+json"]
        return URLSession(configuration: c)
    }
    private static func fetch(_ url: URL, _ running: Version) async throws -> Data {
        let s = session(running); defer { s.finishTasksAndInvalidate() }
        let (data, reply) = try await s.data(from: url)
        try accept(reply)
        return data
    }
    private static func accept(_ reply: URLResponse) throws {
        guard let http = reply as? HTTPURLResponse else {
            if reply.url?.isFileURL == true { return }           // a test feed on this Mac
            throw UpdateProblem("GitHub's answer wasn't what Dock Wave expected. Try again later.")
        }
        switch http.statusCode {
        case 200: return
        case 403, 429: throw UpdateProblem("GitHub is limiting checks from this network. Try again in an hour.")
        default: throw UpdateProblem("GitHub answered with an error (\(http.statusCode)). Try again later.")
        }
    }
    private static func words(_ e: Error) -> String {
        if let p = e as? UpdateProblem { return p.message }
        return offline(e) ? "Dock Wave works as usual without it. Check the internet connection and try again." : e.localizedDescription
    }
    /// The network's own errors, not a full disk while saving the download.
    private static func offline(_ e: Error) -> Bool {
        if let u = e as? URLError { return u.code != .cannotWriteToFile && u.code != .cannotCreateFile }
        return (e as NSError).domain == NSPOSIXErrorDomain && (e as NSError).code != Int(ENOSPC)
    }

    // MARK: installing

    private func install(_ r: Release, show: Bool) {
        state = .installing(r)
        if show { showInstalling(r) } else { close() }
        let app = Bundle.main.bundleURL.resolvingSymlinksInPath(), running = running
        Task { @MainActor in
            do {
                let ready = try await Self.prepare(r, app, running)
                try Self.startSwap(ready, app)
                NSApp.terminate(nil)
            } catch {
                state = .idle
                offer(r, Self.words(error))
            }
        }
    }

    /// Downloads the new app and checks it, in a folder of its own: the running app isn't touched here.
    private static func prepare(_ r: Release, _ app: URL, _ running: Version) async throws -> (new: URL, work: URL) {
        let fm = FileManager.default
        if app.path.contains("/AppTranslocation/") || app.path.hasPrefix("/Volumes/") {
            throw UpdateProblem("Dock Wave is running from the setup file. Drag it to Applications, open it from there and try again.")
        }
        guard fm.isWritableFile(atPath: app.deletingLastPathComponent().path) else {
            throw UpdateProblem("Dock Wave may not change the folder it is in. Install the new version by hand from the release page.")
        }
        guard let wanted = r.sha256 else { throw UpdateProblem("The release has no checksum, so the file was refused.") }

        // on the app's own disk, so that swapping is a rename
        let work = try fm.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: app, create: true)
        do {
            let s = session(running); defer { s.finishTasksAndInvalidate() }
            let (got, reply) = try await s.download(from: r.file)
            let dmg = work.appendingPathComponent("update.dmg")
            try fm.moveItem(at: got, to: dmg)
            try accept(reply)
            let sum = SHA256.hash(data: try Data(contentsOf: dmg, options: .mappedIfSafe)).map { String(format: "%02x", $0) }.joined()
            guard sum == wanted else { throw UpdateProblem("The downloaded file doesn't match its checksum, so it was refused.") }

            let disk = work.appendingPathComponent("disk"), new = work.appendingPathComponent("Dock Wave.app")
            try fm.createDirectory(at: disk, withIntermediateDirectories: true)
            guard run("/usr/bin/hdiutil", ["attach", dmg.path, "-nobrowse", "-readonly", "-noautoopen", "-mountpoint", disk.path]) else {
                throw UpdateProblem("The setup file couldn't be opened.")
            }
            let copied = run("/usr/bin/ditto", [disk.appendingPathComponent("Dock Wave.app").path, new.path])
            if !run("/usr/bin/hdiutil", ["detach", disk.path]) { _ = run("/usr/bin/hdiutil", ["detach", "-force", disk.path]) }
            guard copied else { throw UpdateProblem("The new version couldn't be copied out of the setup file.") }

            try sameSigner(new)
            let info = NSDictionary(contentsOf: new.appendingPathComponent("Contents/Info.plist"))
            guard let v = Version(info?["CFBundleShortVersionString"] as? String ?? ""), v == r.version, v > running else {
                throw UpdateProblem("The setup file holds a different version than the release says, so it was refused.")
            }
            return (new, work)
        } catch {
            try? fm.removeItem(at: work)
            throw error
        }
    }

    /// The new app must be whole and meet the running app's own signing requirement (same identifier, same certificate).
    private static func sameSigner(_ new: URL) throws {
        var me: SecCode?, mine: SecStaticCode?, rule: SecRequirement?, theirs: SecStaticCode?
        guard SecCodeCopySelf([], &me) == errSecSuccess, let me,
              SecCodeCopyStaticCode(me, [], &mine) == errSecSuccess, let mine,
              SecCodeCopyDesignatedRequirement(mine, [], &rule) == errSecSuccess, let rule,
              SecStaticCodeCreateWithPath(new as CFURL, [], &theirs) == errSecSuccess, let theirs else {
            throw UpdateProblem("The new version's signature couldn't be read, so it was refused.")
        }
        let how = SecCSFlags(rawValue: kSecCSCheckAllArchitectures | kSecCSStrictValidate | kSecCSCheckNestedCode)
        guard SecStaticCodeCheckValidity(theirs, how, rule) == errSecSuccess else {
            throw UpdateProblem("The new version isn't signed the same way as this one, so it was refused.")
        }
    }

    private static func run(_ tool: String, _ args: [String]) -> Bool {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: tool); p.arguments = args
        p.standardOutput = FileHandle.nullDevice; p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return false }
        p.waitUntilExit()
        return p.terminationStatus == 0
    }

    /// Waits for this app to quit, swaps the new one in and opens it. If the new one can't be put in place or doesn't
    /// stay open, the old one goes back and is reopened with the reason.
    private static let swap = """
    pid=$1; new=$2; app=$3; work=$4; exe="$app/Contents/MacOS/$5"
    up() { ps -axwwo comm= | grep -Fxq "$exe"; }
    back() { open "$app" --args --update-failed "$1"; rm -rf "$work"; exit 1; }
    n=0; while kill -0 "$pid" 2>/dev/null; do n=$((n+1)); [ $n -gt 150 ] && { rm -rf "$work"; exit 1; }; sleep 0.2; done
    mv "$app" "$work/old.app" || back "macOS didn't let Dock Wave replace itself. The version you had is still in place."
    if mv "$new" "$app"; then
      open "$app"
      n=0; until up; do n=$((n+1)); [ $n -gt 75 ] && break; sleep 0.2; done
      sleep 3
      if up; then rm -rf "$work"; exit 0; fi
      mv "$app" "$work/failed.app"
    fi
    if mv "$work/old.app" "$app"; then back "The new version didn't open, so the version you had was put back."; fi
    exit 1
    """
    private static func startSwap(_ ready: (new: URL, work: URL), _ app: URL) throws {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = ["-c", swap, "dockwave-update", "\(getpid())", ready.new.path, app.path, ready.work.path,
                       Bundle.main.executableURL!.lastPathComponent]
        p.standardOutput = FileHandle.nullDevice; p.standardError = FileHandle.nullDevice
        do { try p.run() } catch {
            try? FileManager.default.removeItem(at: ready.work)
            throw UpdateProblem("The update couldn't be started. The version you had is still in place.")
        }
    }

    // MARK: the window (one at a time; it never holds up the looks, and an automatic offer never takes the keyboard)

    private var alert: NSAlert?
    private var actions: [() -> Void] = []
    private var notes: URL?

    private func offer(_ r: Release, _ problem: String?) {
        let text = problem.map { "It didn't install: \($0)" } ?? "You have \(running). Your looks, colours and switches stay as they are."
        show("Dock Wave \(r.version) is available", text, [("Install now", { [weak self] in self?.install(r, show: true) }), ("Later", {})],
             notes: r.notes, front: answerWanted || problem != nil)
    }
    private func showInstalling(_ r: Release) {
        show("Installing Dock Wave \(r.version)…", "Dock Wave restarts by itself when it's ready.", [("Hide", {})], notes: nil, front: true)
    }
    private func say(_ title: String, _ text: String) { show(title, text, [("OK", {})], notes: nil, front: true) }

    private func show(_ title: String, _ text: String, _ buttons: [(String, () -> Void)], notes: URL?, front: Bool) {
        close()
        let a = NSAlert()
        a.messageText = title; a.informativeText = text
        actions = buttons.map { $0.1 }
        for (i, b) in buttons.enumerated() {
            let k = a.addButton(withTitle: b.0); k.tag = i; k.target = self; k.action = #selector(pressed(_:))
        }
        self.notes = notes
        if notes != nil {
            let link = NSButton(title: "", target: self, action: #selector(openNotes))
            link.isBordered = false
            link.attributedTitle = NSAttributedString(string: "Release notes on GitHub", attributes: [
                .foregroundColor: NSColor.linkColor, .font: NSFont.systemFont(ofSize: NSFont.smallSystemFontSize)])
            link.sizeToFit()
            a.accessoryView = link
        }
        a.layout()
        a.window.level = .floating
        a.window.center()
        alert = a
        if front { NSApp.activate(ignoringOtherApps: true); a.window.makeKeyAndOrderFront(nil) } else { a.window.orderFrontRegardless() }
    }
    private func close() { alert?.window.orderOut(nil); alert = nil }
    @objc private func pressed(_ b: NSButton) { let act = actions[b.tag]; close(); act() }
    @objc private func openNotes() { if let notes { NSWorkspace.shared.open(notes) } }
}
