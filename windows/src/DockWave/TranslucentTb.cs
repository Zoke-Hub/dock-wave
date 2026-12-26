// Dock Wave · TranslucentTB rides along. While Dock Wave is on and its look goes round the apps, TranslucentTB runs with
// the taskbar clear and its own tray icon hidden; along the edge, switched off, or on quitting, it closes TranslucentTB,
// and the taskbar goes back to its normal look. Nothing happens when TranslucentTB isn't installed (the Microsoft Store
// version is the one used).
// Needs: TranslucentTB's own settings file. Gives: TranslucentTb.Start, Stop (called by TrayApp.cs).
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using static DockWave.Native;

namespace DockWave;

internal static class TranslucentTb
{
    private const string Family = "28017CharlesMilette.TranslucentTB_v826wp6bftszj";
    private const uint WM_CLOSE = 0x0010;
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string PackageFolder => Path.Combine(LocalAppData, "Packages", Family);
    private static string SettingsFile => Path.Combine(PackageFolder, "RoamingState", "settings.json");

    public static bool Installed => Directory.Exists(PackageFolder);
    /// its Microsoft Store page, where Get installs it
    public const string StorePage = "ms-windows-store://pdp/?ProductId=9PF4KZ2VN4W9";
    /// its tray window, there while it runs (also when its icon is hidden)
    private static IntPtr Window => FindWindow("TrayWindow", "TranslucentTB");

    /// It takes about 1.8 s to close (it puts the taskbar back first); given 6 s before it's ended.
    private const int CloseWaitMs = 6000;
    /// The copy asked to close and not gone yet (0: none): a start waits for it, else the new copy would find the old
    /// one still there and not start.
    private static volatile int closing;
    /// Whether Dock Wave wants it running now (the last Start or Stop): a start still on its way checks it before
    /// launching, and a stop that came while it was starting closes it once its window is there.
    private static volatile bool wanted;

    /// Makes sure its settings say clear and no tray icon, then starts it if it isn't running (a running copy reloads
    /// the settings file by itself). On a background thread, so a copy still closing can be waited for.
    public static void Start(Action<string> log)
    {
        if (!Installed) return;
        wanted = true;
        Task.Run(() =>
        {
            int old = closing;
            if (old != 0) { try { using var p = Process.GetProcessById(old); p.WaitForExit(CloseWaitMs + 500); } catch { } }
            if (!wanted) return;                                // switched off again meanwhile
            try { PrepareSettings(log); }
            catch (Exception e) { log($"TranslucentTB: settings not written: {e.Message}"); }
            if (Window != IntPtr.Zero) return;
            // through the shell's apps folder: the ttb.exe alias sometimes can't be opened from another process
            try { Process.Start(new ProcessStartInfo("explorer.exe", $@"shell:AppsFolder\{Family}!TranslucentTB") { UseShellExecute = true }); log("TranslucentTB started"); }
            catch (Exception e) { log($"TranslucentTB: not started: {e.Message}"); }
        });
    }

    /// Asks it to close (the same as its own Exit, so it puts the taskbar back). With `wait`, waits up to 6 s and ends
    /// it if it's still there; without, does that on a background thread so the menu isn't held up.
    public static void Stop(bool wait, Action<string> log)
    {
        wanted = false;
        var h = Window;
        if (h == IntPtr.Zero)
        {
            // it may still be starting (its window comes about half a second after the launch): wait for it, then close
            if (!wait && Process.GetProcessesByName("TranslucentTB") is { Length: > 0 } ps)
            {
                foreach (var p in ps) p.Dispose();
                Task.Run(() =>
                {
                    for (int i = 0; i < 50 && !wanted; i++) { Thread.Sleep(100); if (Window != IntPtr.Zero) { if (!wanted) Stop(false, log); return; } }
                });
            }
            return;
        }
        uint pid = WindowPid(h);
        closing = (int)pid;
        PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        log("TranslucentTB asked to close");
        void Finish()
        {
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (!p.WaitForExit(CloseWaitMs)) { p.Kill(); p.WaitForExit(1000); log("TranslucentTB didn't close in 6 s: ended"); }
                else log("TranslucentTB closed");
            }
            catch (ArgumentException) { }       // already gone
            catch (Exception e) { log($"TranslucentTB: couldn't end it: {e.Message}"); }
            finally { if (closing == (int)pid) closing = 0; }
        }
        if (wait) Finish(); else Task.Run(Finish);
    }

    /// The taskbar clear when nothing is in front ("desktop" appearance, fully see-through) and the tray icon hidden.
    /// Written only when something differs, so TranslucentTB isn't made to reload for nothing.
    private static void PrepareSettings(Action<string> log)
    {
        const string header = "// See https://TranslucentTB.github.io/config for more information\n";
        JsonObject root;
        if (File.Exists(SettingsFile))
        {
            var opts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            root = JsonNode.Parse(File.ReadAllText(SettingsFile), documentOptions: opts) as JsonObject ?? new JsonObject();
        }
        else root = new JsonObject { ["$schema"] = "https://TranslucentTB.github.io/settings.schema.json" };

        bool changed = false;
        if (root["desktop_appearance"] is not JsonObject desk) { desk = new JsonObject(); root["desktop_appearance"] = desk; changed = true; }
        changed |= Set(desk, "accent", "clear");
        // black at 1/255, not 0: a fully see-through taskbar no longer takes the mouse, so an auto-hidden one never came
        // back up (Zoke, 2026-12-18); 1/255 can't be seen
        changed |= Set(desk, "color", "#00000001");
        changed |= Set(desk, "show_line", false);          // no line along the taskbar's top (Zoke, 2026-12-18)
        changed |= Set(root, "hide_tray", true);
        if (!changed) return;

        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        File.WriteAllText(SettingsFile, header + root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        log("TranslucentTB settings set: clear, no top line, tray icon hidden");
    }

    private static bool Set(JsonObject o, string key, string value)
    {
        if (o[key] is JsonValue v && v.TryGetValue(out string? s) && s == value) return false;
        o[key] = value; return true;
    }
    private static bool Set(JsonObject o, string key, bool value)
    {
        if (o[key] is JsonValue v && v.TryGetValue(out bool b) && b == value) return false;
        o[key] = value; return true;
    }
}
