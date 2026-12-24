// Dock Wave · the apps it listens to: the built-in Windows list (AudioEngine.musicApps on the Mac), the menu's
// choices on top of it, which of them are installed, and which are running right now.
// Needs: Native.cs (the process list). Gives: MusicApps, AppFilter, ProcessScan.
using System.Runtime.InteropServices;
using DockWave.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DockWave.Audio;

/// One app on the built-in list. `Key` is what the menu stores when it is switched off (MusicApp.Exe): its main exe,
/// or a pattern where the exe carries a version or edition ("Ableton Live*.exe", "Cubase*.exe").
internal sealed record AppDef(string Key, string Name, string Kind, string[] Exes, string[] DisplayNames,
                              string[] Packages, string[] Paths);

internal static class MusicApps
{
    /// Apps people play music or video in. Dock Wave reacts only to these, plus any apps added from the menu;
    /// everything else (system sounds, editing apps, games, chat and call apps…) is never listened to.
    /// Exes: every exe name the app runs as (Store builds included). DisplayNames: how its uninstall entry names it
    /// ("=X" exactly X, "~X" X as a whole word anywhere, else X at the start). Packages: its Store package name.
    public static readonly AppDef[] All =
    {
        // browsers (YouTube, SoundCloud, Bandcamp, streaming sites)
        new("chrome.exe", "Chrome", "browser", new[] { "chrome.exe" }, new[] { "Google Chrome" }, new string[0],
            new[] { @"%ProgramFiles%\Google\Chrome\Application\chrome.exe", @"%LOCALAPPDATA%\Google\Chrome\Application\chrome.exe" }),
        // Edge's uninstall name is shared with its WebView2 runtime and updater, so it is found by its exe only
        new("msedge.exe", "Edge", "browser", new[] { "msedge.exe" }, new string[0], new string[0],
            new[] { @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe" }),
        new("firefox.exe", "Firefox", "browser", new[] { "firefox.exe" }, new[] { "Mozilla Firefox" }, new[] { "Mozilla.Firefox" },
            new[] { @"%ProgramFiles%\Mozilla Firefox\firefox.exe" }),
        new("brave.exe", "Brave", "browser", new[] { "brave.exe" }, new[] { "Brave" }, new string[0],
            new[] { @"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\Application\brave.exe" }),
        new("opera.exe", "Opera", "browser", new[] { "opera.exe" }, new[] { "Opera" }, new string[0],
            new[] { @"%LOCALAPPDATA%\Programs\Opera\opera.exe", @"%LOCALAPPDATA%\Programs\Opera GX\opera.exe" }),
        new("vivaldi.exe", "Vivaldi", "browser", new[] { "vivaldi.exe" }, new[] { "Vivaldi" }, new string[0],
            new[] { @"%LOCALAPPDATA%\Vivaldi\Application\vivaldi.exe", @"%ProgramFiles%\Vivaldi\Application\vivaldi.exe" }),
        new("arc.exe", "Arc", "browser", new[] { "Arc.exe" }, new[] { "=Arc" }, new[] { "TheBrowserCompany.Arc" }, new string[0]),
        new("zen.exe", "Zen", "browser", new[] { "zen.exe" }, new[] { "Zen Browser", "=Zen" }, new string[0],
            new[] { @"%ProgramFiles%\Zen Browser\zen.exe" }),
        // music
        new("spotify.exe", "Spotify", "music", new[] { "Spotify.exe" }, new[] { "Spotify" }, new[] { "SpotifyAB.SpotifyMusic" },
            new[] { @"%APPDATA%\Spotify\Spotify.exe" }),
        new("applemusic.exe", "Apple Music", "music", new[] { "AppleMusic.exe" }, new[] { "Apple Music" }, new[] { "AppleInc.AppleMusicWin" }, new string[0]),
        new("itunes.exe", "iTunes", "music", new[] { "iTunes.exe" }, new[] { "iTunes" }, new[] { "AppleInc.iTunes" },
            new[] { @"%ProgramFiles%\iTunes\iTunes.exe" }),
        new("tidal.exe", "TIDAL", "music", new[] { "TIDAL.exe" }, new[] { "TIDAL" }, new[] { "WiMPMusic.27241E05630EA" },
            new[] { @"%LOCALAPPDATA%\TIDAL\TIDAL.exe" }),
        new("deezer.exe", "Deezer", "music", new[] { "Deezer.exe" }, new[] { "Deezer" }, new[] { "Deezer.62021768415AF" },
            new[] { @"%LOCALAPPDATA%\Programs\deezer-desktop\Deezer.exe" }),
        new("amazon music.exe", "Amazon Music", "music", new[] { "Amazon Music.exe" }, new[] { "Amazon Music" }, new[] { "AmazonMobileLLC.AmazonMusic" },
            new[] { @"%LOCALAPPDATA%\Amazon Music\Amazon Music.exe" }),
        new("youtube music.exe", "YouTube Music", "music", new[] { "YouTube Music.exe" }, new[] { "=YouTube Music" }, new string[0],
            new[] { @"%LOCALAPPDATA%\Programs\youtube-music\YouTube Music.exe" }),
        new("youtube music desktop app.exe", "YouTube Music Desktop App", "music", new[] { "YouTube Music Desktop App.exe" },
            new[] { "YouTube Music Desktop" }, new string[0],
            new[] { @"%LOCALAPPDATA%\youtube_music_desktop_app\YouTube Music Desktop App.exe" }),
        new("qobuz.exe", "Qobuz", "music", new[] { "Qobuz.exe" }, new[] { "Qobuz" }, new string[0],
            new[] { @"%LOCALAPPDATA%\Qobuz\Qobuz.exe" }),
        new("plexamp.exe", "Plexamp", "music", new[] { "Plexamp.exe" }, new[] { "Plexamp" }, new string[0],
            new[] { @"%LOCALAPPDATA%\Programs\Plexamp\Plexamp.exe" }),
        new("foobar2000.exe", "foobar2000", "music", new[] { "foobar2000.exe" }, new[] { "foobar2000" }, new string[0],
            new[] { @"%ProgramFiles%\foobar2000\foobar2000.exe", @"%ProgramFiles(x86)%\foobar2000\foobar2000.exe" }),
        new("musicbee.exe", "MusicBee", "music", new[] { "MusicBee.exe" }, new[] { "MusicBee" }, new string[0],
            new[] { @"%ProgramFiles(x86)%\MusicBee\MusicBee.exe", @"%ProgramFiles%\MusicBee\MusicBee.exe" }),
        new("aimp.exe", "AIMP", "music", new[] { "AIMP.exe", "AIMP3.exe" }, new[] { "AIMP" }, new string[0],
            new[] { @"%ProgramFiles%\AIMP\AIMP.exe", @"%ProgramFiles(x86)%\AIMP\AIMP.exe" }),
        new("soundcloud.exe", "SoundCloud", "music", new[] { "SoundCloud.exe" }, new[] { "SoundCloud" }, new[] { "~SoundCloud" }, new string[0]),
        new("pocket casts.exe", "Pocket Casts", "music", new[] { "Pocket Casts.exe" }, new[] { "Pocket Casts" }, new[] { "~PocketCasts" }, new string[0]),
        // video
        new("vlc.exe", "VLC", "video", new[] { "vlc.exe" }, new[] { "VLC media player" }, new[] { "VideoLAN.VLC" },
            new[] { @"%ProgramFiles%\VideoLAN\VLC\vlc.exe", @"%ProgramFiles(x86)%\VideoLAN\VLC\vlc.exe" }),
        new("mpv.exe", "mpv", "video", new[] { "mpv.exe", "mpvnet.exe" }, new[] { "=mpv", "mpv.net" }, new string[0],
            new[] { @"%ProgramFiles%\mpv\mpv.exe", @"%USERPROFILE%\scoop\apps\mpv\current\mpv.exe", @"%ProgramFiles%\mpv.net\mpvnet.exe" }),
        new("mpc-hc64.exe", "MPC-HC", "video", new[] { "mpc-hc64.exe", "mpc-hc.exe" }, new[] { "MPC-HC" }, new string[0],
            new[] { @"%ProgramFiles%\MPC-HC\mpc-hc64.exe", @"%ProgramFiles(x86)%\MPC-HC\mpc-hc.exe" }),
        new("mpc-be64.exe", "MPC-BE", "video", new[] { "mpc-be64.exe", "mpc-be.exe" }, new[] { "MPC-BE" }, new string[0],
            new[] { @"%ProgramFiles%\MPC-BE x64\mpc-be64.exe", @"%ProgramFiles(x86)%\MPC-BE\mpc-be.exe" }),
        new("potplayermini64.exe", "PotPlayer", "video", new[] { "PotPlayerMini64.exe", "PotPlayerMini.exe", "PotPlayer64.exe", "PotPlayer.exe" },
            new[] { "PotPlayer" }, new string[0],
            new[] { @"%ProgramFiles%\DAUM\PotPlayer\PotPlayerMini64.exe", @"%ProgramFiles%\PotPlayer\PotPlayerMini64.exe" }),
        new("plex.exe", "Plex", "video", new[] { "Plex.exe", "Plex HTPC.exe" }, new[] { "=Plex", "Plex HTPC" }, new[] { "=CAF9E577.Plex" },
            new[] { @"%ProgramFiles%\Plex\Plex\Plex.exe", @"%LOCALAPPDATA%\Programs\Plex\Plex.exe" }),
        new("microsoft.media.player.exe", "Media Player", "video", new[] { "Microsoft.Media.Player.exe" }, new string[0],
            new[] { "Microsoft.ZuneMusic" }, new string[0]),
        new("wmplayer.exe", "Windows Media Player Legacy", "video", new[] { "wmplayer.exe" }, new string[0], new string[0],
            new[] { @"%ProgramFiles%\Windows Media Player\wmplayer.exe" }),
        // making music
        new("ableton live*.exe", "Ableton Live", "studio", new[] { "Ableton Live*.exe" }, new[] { "Ableton Live" }, new string[0], new string[0]),
        new("fl64.exe", "FL Studio", "studio", new[] { "FL64.exe", "FL.exe" }, new[] { "FL Studio" }, new string[0], new string[0]),
        // the launcher starts the audio engine and plug-in hosts as its children, so the launcher is the root
        new("bitwig studio.exe", "Bitwig Studio", "studio", new[] { "Bitwig Studio.exe", "BitwigStudio.exe", "BitwigAudioEngine*.exe" },
            new[] { "Bitwig Studio" }, new string[0], new[] { @"%ProgramFiles%\Bitwig Studio\Bitwig Studio.exe" }),
        new("reaper.exe", "REAPER", "studio", new[] { "reaper.exe" }, new[] { "REAPER" }, new string[0],
            new[] { @"%ProgramFiles%\REAPER (x64)\reaper.exe", @"%ProgramFiles%\REAPER\reaper.exe" }),
        new("cubase*.exe", "Cubase", "studio", new[] { "Cubase*.exe" }, new[] { "~Cubase" }, new string[0], new string[0]),
        new("studio one.exe", "Studio One", "studio", new[] { "Studio One.exe" }, new[] { "~Studio One" }, new string[0], new string[0]),
    };

    /// "chrome.exe", "Ableton Live*.exe": a name, or one '*' standing for any run of characters. Case is ignored.
    public static bool ExeMatches(string pattern, string exe)
    {
        int star = pattern.IndexOf('*');
        if (star < 0) return string.Equals(pattern, exe, StringComparison.OrdinalIgnoreCase);
        string head = pattern[..star], tail = pattern[(star + 1)..];
        return exe.Length >= head.Length + tail.Length
            && exe.StartsWith(head, StringComparison.OrdinalIgnoreCase) && exe.EndsWith(tail, StringComparison.OrdinalIgnoreCase);
    }

    public static AppDef? DefForExe(string exe)
    {
        foreach (var d in All) foreach (var p in d.Exes) if (ExeMatches(p, exe)) return d;
        return null;
    }

    /// "spotify", "Spotify.exe", "C:\…\Spotify.exe" → "spotify.exe": how the menu's added apps are compared.
    public static string NormaliseExe(string s)
    {
        s = Path.GetFileName(s.Trim().Trim('"'));
        if (!s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s += ".exe";
        return s.ToLowerInvariant();
    }

    static bool NameMatches(string matcher, string name)
    {
        if (matcher.StartsWith('=')) return string.Equals(name.Trim(), matcher[1..], StringComparison.OrdinalIgnoreCase);
        bool anywhere = matcher.StartsWith('~');
        string m = anywhere ? matcher[1..] : matcher;
        for (int at = name.IndexOf(m, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = name.IndexOf(m, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            bool startOk = at == 0 || !char.IsLetterOrDigit(name[at - 1]);
            int end = at + m.Length;
            bool endOk = end == name.Length || !char.IsLetter(name[end]);   // "FL Studio 2024", "PotPlayer-64 bit"
            if (startOk && endOk && (anywhere || at == 0)) return true;
            if (!anywhere) return false;
        }
        return false;
    }

    // MARK: installed

    static readonly object scanLock = new();
    static HashSet<string>? installed;                          // keys found installed by the last scan
    static readonly HashSet<string> seenRunning = new();       // keys seen running (portable apps count as installed)
    static double scannedAt = double.NegativeInfinity;
    static int scanning;

    /// The built-in list with whether each is on this PC. The scan (registry, Store packages, a few usual folders)
    /// takes a few milliseconds; it is cached and redone in the background when a minute old, so the menu,
    /// rebuilt each time it opens, never waits for it after the first time.
    public static IReadOnlyList<MusicApp> BuiltIn()
    {
        HashSet<string> found;
        lock (scanLock) found = installed ?? (installed = Scan());
        if (AudioEngine.Now() - scannedAt > 60) Rescan();
        lock (scanLock)
            return All.Select(d => new MusicApp(d.Key, d.Name, d.Kind, found.Contains(d.Key) || seenRunning.Contains(d.Key))).ToList();
    }

    /// Scans again off the caller's thread (once at a time).
    public static void Rescan()
    {
        if (Interlocked.Exchange(ref scanning, 1) == 1) return;
        Task.Run(() => { try { var s = Scan(); lock (scanLock) installed = s; } finally { Volatile.Write(ref scanning, 0); } });
    }

    public static void NoteRunning(IEnumerable<string> keys) { lock (scanLock) foreach (var k in keys) seenRunning.Add(k); }

    static HashSet<string> Scan()
    {
        var found = new HashSet<string>();
        void Exe(string? exe) { if (string.IsNullOrEmpty(exe)) return; var d = DefForExe(exe); if (d != null) found.Add(d.Key); }

        // registry: App Paths (keyed by exe name) and the uninstall entries (their name, and the exe their icon is in)
        var hives = new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
                            (RegistryHive.CurrentUser, RegistryView.Registry64) };
        foreach (var (hive, view) in hives)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using (var ap = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
                    if (ap != null)
                        foreach (var n in ap.GetSubKeyNames())
                        {
                            if (DefForExe(n) == null) continue;
                            // an entry left behind by an uninstaller points at a file that is gone
                            using var k = ap.OpenSubKey(n);
                            var target = (k?.GetValue(null) as string)?.Trim().Trim('"');
                            if (string.IsNullOrEmpty(target) || File.Exists(Environment.ExpandEnvironmentVariables(target))) Exe(n);
                        }
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un == null) continue;
                foreach (var n in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(n);
                    if (k == null) continue;
                    if (k.GetValue("DisplayName") is string name)
                        foreach (var d in All) if (d.DisplayNames.Any(m => NameMatches(m, name))) found.Add(d.Key);
                    if (k.GetValue("DisplayIcon") is string icon)
                    {
                        icon = icon.Trim().Trim('"');
                        int comma = icon.LastIndexOf(',');
                        if (comma > 0 && !icon[comma..].Contains('\\')) icon = icon[..comma].Trim('"');
                        try { Exe(Path.GetFileName(icon)); } catch (ArgumentException) { }
                    }
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }

        // Store apps: every package installed for this user has a folder named after it
        try
        {
            var pk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            foreach (var dir in Directory.EnumerateDirectories(pk))
            {
                var fam = Path.GetFileName(dir);
                int us = fam.IndexOf('_');
                var name = us > 0 ? fam[..us] : fam;
                foreach (var d in All) if (d.Packages.Any(m => NameMatches(m, name))) found.Add(d.Key);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        // the usual folders, for apps installed without either
        foreach (var d in All)
            if (!found.Contains(d.Key) && d.Paths.Any(p => File.Exists(Environment.ExpandEnvironmentVariables(p)))) found.Add(d.Key);

        scannedAt = AudioEngine.Now();
        return found;
    }
}

/// The menu's choices, applied as refreshFilter() applies them: built-in apps switched off, plus apps added.
internal sealed class AppFilter
{
    readonly HashSet<string> disabled, extras;
    readonly Dictionary<string, AppDef> exact = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string pattern, AppDef def)> patterns = new();

    public AppFilter(IEnumerable<string> disabledBuiltIns, IEnumerable<string> extraExes)
    {
        disabled = new HashSet<string>(disabledBuiltIns.Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
        extras = new HashSet<string>(extraExes.Where(s => !string.IsNullOrWhiteSpace(s)).Select(MusicApps.NormaliseExe));
        foreach (var d in MusicApps.All)
        {
            if (disabled.Contains(d.Key)) continue;
            foreach (var p in d.Exes)
                if (p.Contains('*')) patterns.Add((p, d)); else exact.TryAdd(p, d);
        }
    }

    public static readonly AppFilter Default = new(Array.Empty<string>(), Array.Empty<string>());

    /// The app an exe belongs to (its key and name), or null when Dock Wave doesn't listen to it.
    public (string key, string name)? Match(string exe)
    {
        if (exact.TryGetValue(exe, out var d)) return (d.Key, d.Name);
        foreach (var (p, def) in patterns) if (MusicApps.ExeMatches(p, exe)) return (def.Key, def.Name);
        if (extras.Contains(exe.ToLowerInvariant()))
        {
            var bi = MusicApps.DefForExe(exe);   // a built-in switched off and added back by hand keeps its name
            return (exe.ToLowerInvariant(), bi?.Name ?? Path.GetFileNameWithoutExtension(exe));
        }
        return null;
    }
}

/// A running app's root process: the one to capture. Its children (a browser's tabs and audio service) are
/// heard through it, since the capture takes in the whole process tree.
internal readonly record struct AppRoot(int Pid, long Created, string Exe, string Key, string Name);

internal static class ProcessScan
{
    /// Every running listed app's root process, and how many processes each listed exe has running. One process
    /// snapshot (a millisecond or so), plus a creation-time read for the few listed processes.
    public static List<AppRoot> FindRoots(AppFilter filter, int ownPid, out string summary)
    {
        var parent = new Dictionary<int, int>();
        var matched = new List<(int pid, int ppid, string exe, string key, string name)>();
        IntPtr snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == Native.INVALID_HANDLE_VALUE) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "CreateToolhelp32Snapshot failed");
        try
        {
            var e = new Native.PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<Native.PROCESSENTRY32W>() };
            for (bool ok = Native.Process32FirstW(snap, ref e); ok; ok = Native.Process32NextW(snap, ref e))
            {
                int pid = (int)e.th32ProcessID;
                parent[pid] = (int)e.th32ParentProcessID;
                if (pid == ownPid || pid == 0) continue;   // never Dock Wave itself
                if (filter.Match(e.szExeFile) is { } m) matched.Add((pid, (int)e.th32ParentProcessID, e.szExeFile, m.key, m.name));
            }
        }
        finally { Native.CloseHandle(snap); }

        var created = new Dictionary<int, long>();
        foreach (var m in matched) created[m.pid] = CreationTime(m.pid);

        // a listed process whose parent (or any ancestor) is a listed process started before it is a child:
        // the ancestor's capture already hears it. The start-time check keeps a reused parent ID from counting.
        var roots = new List<AppRoot>();
        foreach (var m in matched)
        {
            bool child = false;
            var seen = new HashSet<int> { m.pid };
            for (int p = m.ppid, depth = 0; p != 0 && depth < 64 && seen.Add(p); depth++)
            {
                if (created.TryGetValue(p, out long pc))
                {
                    long mc = created[m.pid];
                    if (pc == 0 || mc == 0 || pc <= mc) { child = true; break; }
                }
                if (!parent.TryGetValue(p, out p)) break;
            }
            if (!child) roots.Add(new AppRoot(m.pid, created[m.pid], m.exe, m.key, m.name));
        }
        MusicApps.NoteRunning(matched.Select(m => m.key).Where(k => MusicApps.All.Any(d => d.Key == k)));

        summary = string.Join("; ", matched.GroupBy(m => m.exe, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"{g.Key} x{g.Count()} (root {string.Join(",", roots.Where(r => string.Equals(r.Exe, g.Key, StringComparison.OrdinalIgnoreCase)).Select(r => r.Pid))})"));
        return roots;
    }

    static long CreationTime(int pid)
    {
        using var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h.IsInvalid) return 0;
        return Native.GetProcessTimes(h, out long c, out _, out _, out _) ? c : 0;
    }
}
