// Dock Wave · updates from GitHub. Holds: the version, the check against the repo's latest release, the download with
// its SHA-256 check, and the hand-over to the setup file. Needs: nothing from the rest of the app (TrayApp.Updates.cs
// calls it and shows its results). The Mac app follows the same rules (mac/Sources, UpdateRules.swift).
//
// The app works fully offline: a check that can't reach GitHub only says so when it was asked for by hand.
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace DockWave;

internal sealed class Updater
{
    public const string Repo = "Zoke-Hub/dock-wave";
    public static readonly Version Current = ReadVersion();
    public static string CurrentText => $"{Current.Major}.{Current.Minor}.{Math.Max(0, Current.Build)}";

    /// What a check found.
    public sealed record Release(Version Version, string Text, string AssetUrl, string Sha256, string NotesUrl);
    public enum Outcome { UpToDate, Available, Unreachable }

    /// The newest release found that is newer than this copy (null when none, or not checked yet).
    public Release? Found { get; private set; }
    /// "Downloading 45 %", "Couldn't install: …": shown in the menu while it matters, else null.
    public string? Progress { get; private set; }
    public bool Busy { get; private set; }

    /// The test-only feed (`--update-feed <url or file>`): a JSON file shaped like GitHub's reply. Null = GitHub.
    private readonly string? feed;
    private static readonly HttpClient http = MakeClient();

    public Updater(string? feed) { this.feed = feed; }

    public static string AssetName(string version) => $"Dock-Wave-{version}-windows-setup.exe";

    // ---- when to check ----

    private static string StatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dock Wave", "update.json");

    /// True when the last automatic check was over 24 h ago (or never), so a restart doesn't check again too soon.
    public static bool DueForCheck()
    {
        try
        {
            if (!File.Exists(StatePath)) return true;
            var last = JsonNode.Parse(File.ReadAllText(StatePath))?["lastCheck"]?.GetValue<DateTime>();
            return last == null || DateTime.UtcNow - last.Value > TimeSpan.FromHours(24) || last.Value > DateTime.UtcNow;
        }
        catch { return true; }
    }
    private static void NoteChecked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, new JsonObject { ["lastCheck"] = DateTime.UtcNow }.ToJsonString());
        }
        catch { }
    }

    // ---- the check ----

    /// Asks the repo's latest release. Never throws: no network, a rate limit or an odd reply is Unreachable.
    public async Task<Outcome> Check()
    {
        if (!Busy) Progress = null;   // an old "Couldn't update" goes with a new check
        try
        {
            // "latest" is never a draft or a pre-release, so those need no check here
            string json = await ReadText(feed ?? $"https://api.github.com/repos/{Repo}/releases/latest");
            NoteChecked();
            var r = JsonNode.Parse(json) as JsonObject;
            if (r == null) return Outcome.Unreachable;
            string tag = r["tag_name"]?.GetValue<string>() ?? "";
            if (!TryParse(tag, out var v)) return Outcome.Unreachable;
            if (v <= Current) { Found = null; return Outcome.UpToDate; }
            string text = $"{v.Major}.{v.Minor}.{v.Build}";
            // a release without the Windows file is a Mac-only fix: nothing to do here
            var asset = (r["assets"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(a => a["name"]?.GetValue<string>() == AssetName(text));
            if (asset == null) { Found = null; return Outcome.UpToDate; }
            string url = asset["browser_download_url"]?.GetValue<string>() ?? "";
            string digest = asset["digest"]?.GetValue<string>() ?? "";
            string notes = r["html_url"]?.GetValue<string>() ?? $"https://github.com/{Repo}/releases";
            // only this repo's own release files (as on the Mac); the test feed may point at a local file
            bool fromRepo = url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.Ordinal);
            if (!fromRepo && !(feed != null && LocalPath(url) != null)) return Outcome.Unreachable;
            Found = new Release(v, text, url, digest.StartsWith("sha256:") ? digest[7..].ToLowerInvariant() : "", notes);
            return Outcome.Available;
        }
        catch { return Outcome.Unreachable; }
    }

    // ---- the install ----

    /// Downloads the found setup file, checks its SHA-256 against GitHub's, and starts it to update this copy in
    /// place, then starts the new version. Returns true when the setup is running (the app should quit now); false
    /// with Progress saying why when anything failed, and this copy is left exactly as it was.
    public async Task<bool> Install()
    {
        var rel = Found;
        if (rel == null || Busy) return false;
        Busy = true;
        try
        {
            if (rel.Sha256.Length != 64) return Fail("GitHub gave no fingerprint for the file");
            string dir = Path.Combine(Path.GetTempPath(), "Dock Wave update");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, AssetName(rel.Text));
            await Download(rel.AssetUrl, file, p => Progress = $"Downloading Dock Wave {rel.Text}: {p} %");
            string sha;
            using (var s = File.OpenRead(file)) sha = Convert.ToHexString(await SHA256.HashDataAsync(s)).ToLowerInvariant();
            if (sha != rel.Sha256) { TryDelete(file); return Fail("the download didn't match GitHub's fingerprint"); }
            Progress = $"Installing Dock Wave {rel.Text}…";
            // the setup waits for this copy to quit, replaces it, and starts the new one (/relaunch)
            Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /relaunch=1") { UseShellExecute = false });
            return true;
        }
        catch (Exception e) { return Fail(Short(e)); }
        finally { Busy = false; }
    }

    /// Why the last install failed, as a sentence ("The download didn't match…"); null when it didn't fail.
    public string? FailReason { get; private set; }
    private bool Fail(string why)
    {
        Progress = $"Couldn't update: {why}";
        FailReason = char.ToUpperInvariant(why[0]) + why[1..] + ".";
        return false;
    }
    private static string Short(Exception e) => e is HttpRequestException or TaskCanceledException ? "couldn't reach GitHub" : e.Message;
    private static void TryDelete(string f) { try { File.Delete(f); } catch { } }

    // ---- plumbing ----

    private static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"DockWave/{CurrentText}");
        return c;
    }

    /// GitHub's API reply, or (for the tests) a local file or file:// URL.
    private static async Task<string> ReadText(string src)
    {
        if (LocalPath(src) is string p) return await File.ReadAllTextAsync(p);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var req = new HttpRequestMessage(HttpMethod.Get, src);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");   // the API only: the file download takes any type
        using var resp = await http.SendAsync(req, cts.Token);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cts.Token);
    }

    private static async Task Download(string src, string dest, Action<int> progress)
    {
        string tmp = dest + ".part";
        if (LocalPath(src) is string p) { File.Copy(p, tmp, true); }
        else
        {
            using var resp = await http.GetAsync(src, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0, got = 0; int shown = -1;
            await using var from = await resp.Content.ReadAsStreamAsync();
            await using var to = File.Create(tmp);
            var buf = new byte[81920];
            for (int n; (n = await from.ReadAsync(buf)) > 0;)
            {
                await to.WriteAsync(buf.AsMemory(0, n)); got += n;
                int pct = total > 0 ? (int)(got * 100 / total) : 0;
                if (pct != shown && pct % 5 == 0) { shown = pct; progress(pct); }
            }
        }
        File.Move(tmp, dest, true);
    }

    private static string? LocalPath(string src)
    {
        if (src.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return new Uri(src).LocalPath;
        return src.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? null : src;
    }

    /// "v0.9.6" or "0.9.6" → 0.9.6 (three parts; a missing part is 0).
    public static bool TryParse(string tag, out Version v)
    {
        v = new Version(0, 0, 0);
        var parts = tag.TrimStart('v', 'V').Split('.');
        if (parts.Length is < 1 or > 3) return false;
        var n = new int[3];
        for (int i = 0; i < parts.Length; i++) if (!int.TryParse(parts[i], out n[i]) || n[i] < 0) return false;
        v = new Version(n[0], n[1], n[2]);
        return true;
    }

    private static Version ReadVersion()
    {
        var a = Assembly.GetEntryAssembly()?.GetName().Version;
        return a == null ? new Version(0, 0, 0) : new Version(a.Major, a.Minor, Math.Max(0, a.Build));
    }
}
