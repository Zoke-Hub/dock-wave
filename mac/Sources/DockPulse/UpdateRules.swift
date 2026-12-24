// Dock Wave · the rules for updates: comparing versions, reading GitHub's reply, and when a check is due.
// Needs: nothing outside itself (no network, no windows), so Tests/ can run it on its own.
// Gives: Version, Release, UpdateRules, UpdateProblem.
import Foundation

/// major.minor.patch, compared as numbers ("v0.10.0" is newer than "0.9.6").
struct Version: Comparable, CustomStringConvertible {
    let parts: [Int]
    init?(_ s: String) {
        let t = s.hasPrefix("v") ? String(s.dropFirst()) : s
        let p = t.split(separator: ".", omittingEmptySubsequences: false)
        guard p.count == 3, p.allSatisfy({ !$0.isEmpty && $0.allSatisfy { $0.isASCII && $0.isNumber } }) else { return nil }
        let n = p.compactMap { Int($0) }
        guard n.count == 3 else { return nil }
        parts = n
    }
    static func < (a: Version, b: Version) -> Bool { a.parts.lexicographicallyPrecedes(b.parts) }
    var description: String { parts.map(String.init).joined(separator: ".") }
}

/// Something that went wrong, in words the person can read.
struct UpdateProblem: Error { let message: String; init(_ m: String) { message = m } }

/// A newer version with a Mac file, as GitHub offers it.
struct Release {
    let version: Version
    let file: URL
    let sha256: String?      // from the asset's "digest"; the file is refused without one
    let notes: URL
}

enum UpdateRules {
    static let repo = "Zoke-Hub/dock-wave"
    static let feed = URL(string: "https://api.github.com/repos/\(repo)/releases/latest")!
    static let releasesPage = URL(string: "https://github.com/\(repo)/releases")!
    static let interval: TimeInterval = 24 * 3600

    /// The release in GitHub's reply if it is newer and has a Mac file; nil means no update for the Mac.
    /// `anyHost` is for tests only: normally the file must come from this repo on GitHub.
    static func newer(in data: Data, than running: Version, anyHost: Bool = false) throws -> Release? {
        guard let o = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let tag = o["tag_name"] as? String, let v = Version(tag) else {
            throw UpdateProblem("GitHub's answer wasn't what Dock Wave expected. Try again later.")
        }
        if o["draft"] as? Bool == true || o["prerelease"] as? Bool == true || v <= running { return nil }
        let name = "Dock-Wave-\(v)-mac.dmg"
        guard let asset = (o["assets"] as? [[String: Any]])?.first(where: { $0["name"] as? String == name }) else { return nil }
        guard let s = asset["browser_download_url"] as? String, let file = URL(string: s),
              anyHost || s.hasPrefix("https://github.com/\(repo)/") else {
            throw UpdateProblem("The update isn't where Dock Wave expected it, so it wasn't downloaded.")
        }
        let page = (o["html_url"] as? String).flatMap { $0.hasPrefix("https://github.com/\(repo)/") ? URL(string: $0) : nil }
        return Release(version: v, file: file, sha256: checksum(asset["digest"] as? String), notes: page ?? releasesPage)
    }

    /// "sha256:<64 hex digits>" -> the digits in lower case; anything else -> nil.
    static func checksum(_ digest: String?) -> String? {
        guard let d = digest?.lowercased(), d.hasPrefix("sha256:") else { return nil }
        let hex = String(d.dropFirst(7))
        return hex.count == 64 && hex.allSatisfy({ "0123456789abcdef".contains($0) }) ? hex : nil
    }

    /// Due when never checked, a day has passed, or the clock was moved back.
    static func isDue(last: Date?, now: Date) -> Bool {
        guard let last else { return true }
        let gone = now.timeIntervalSince(last)
        return gone >= interval || gone < 0
    }
}
