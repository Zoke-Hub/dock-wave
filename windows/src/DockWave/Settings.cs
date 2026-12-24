// Dock Wave · settings, kept as JSON in %APPDATA%\Dock Wave\settings.json so they survive a restart.
// Every setting and default is the Mac's (Settings.swift); `taskbar` is new on Windows.
// Needs: nothing. Gives: Settings.Shared, the look and colour enums, Titles (the menu's names for them).
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DockWave;

public enum Style { bars, wave }

/// The Bars looks.
public enum BarLook { classic, frosted, pillars, dots }

/// The Mac-style wave looks.
public enum WaveLook
{
    silk,       // one ribbon, thick at the Dock, thinning away; the flowy rim inside
    layered,    // three thin translucent curves added together; the flowy rim inside
}

/// What the wave style draws inside the Dock, chosen apart from the outside look.
public enum InsideWave
{
    rim,    // the flowy rim along the Dock's bottom edge
    edge,   // a thin light along the bottom glass edge
}

public enum ColourMode
{
    preset,          // one of Palette.Presets
    gradient,        // two-colour gradient, bass -> treble
    custom,          // picked with the colour dialog
    wallpaperWhole,  // strongest colour of the whole wallpaper
    wallpaperDock,   // strongest colour of the wallpaper behind the taskbar
    mood,            // keeps changing with the music's beat and mood
    cover,           // strongest colours of the cover of what's playing (album art or video thumbnail)
}

public enum Sensitivity { low, medium, high }

/// Windows only: what Dock Wave does with the taskbar. B ("keep", the default) leaves it as it is and draws the
/// full-screen look along its top edge; A ("dock") hides its background and draws a Mac Dock round its icons (next).
public enum TaskbarMode { keep, dock }

/// Windows only: where the look stands on a kept taskbar. "edge" (the default): the full-screen look along the taskbar's
/// top edge (placement B1). "dock": the Mac's Dock looks round the taskbar's apps group, over the taskbar as it is.
public enum TaskbarLook { edge, dock }

public static class Titles
{
    public static string Of(BarLook l) => l switch { BarLook.classic => "Classic", BarLook.frosted => "Frosted glass", BarLook.pillars => "Light pillars", _ => "Soft dots" };
    public static string Of(WaveLook l) => l == WaveLook.silk ? "Silk ribbon" : "Layered light";
    public static string Of(InsideWave l) => l == InsideWave.rim ? "Flowy rim" : "Thin line";
    public static float Gain(Sensitivity s) => s switch { Sensitivity.low => 0.9f, Sensitivity.medium => 1.3f, _ => 1.8f };
}

public sealed class Settings
{
    public static Settings Shared { get; private set; } = null!;
    /// Called after every change (on the thread that made it: the menu's).
    public Action? OnChange;

    private readonly string path;
    private readonly JsonObject d;     // the file as read; keys this version doesn't know are kept as they are

    private static readonly (string key, JsonNode value)[] Defaults =
    {
        ("enabled", true), ("style", "bars"), ("outside", true), ("inside", true), ("glass", true), ("fullScreenEdge", false),
        ("fsSides", true), ("fsLight", true), ("waveLook", "silk"), ("waveFromCentre", false), ("barLook", "frosted"),
        ("sensitivity", "medium"), ("colourMode", "gradient"), ("preset", 0), ("gradient", 0), ("customColour", "8FE3FF"),
        ("taskbar", "keep"), ("taskbarLook", "edge"), ("trayWaves", true),
        ("autoCheckUpdates", true), ("autoInstallUpdates", false),
    };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dock Wave", "settings.json");

    public static void Load(string? overridePath) => Shared = new Settings(overridePath ?? DefaultPath);

    private Settings(string path)
    {
        this.path = path;
        JsonObject? read = null;
        try { if (File.Exists(path)) read = JsonNode.Parse(File.ReadAllText(path)) as JsonObject; } catch { /* a broken file: start from the defaults */ }
        d = read ?? new JsonObject();
        // the cached copies the frame thread reads
        Refresh();
    }

    public string FilePath => path;

    // ---- raw access ----
    private JsonNode? Raw(string key) => d.TryGetPropertyValue(key, out var v) ? v : null;
    private bool B(string key) { try { return Raw(key)?.GetValue<bool>() ?? Def(key).GetValue<bool>(); } catch { return Def(key).GetValue<bool>(); } }
    private int I(string key) { try { return Raw(key)?.GetValue<int>() ?? Def(key).GetValue<int>(); } catch { return Def(key).GetValue<int>(); } }
    /// a text setting: the saved value, else its default, else `fallback` (for settings with no default)
    private string S(string key, string fallback)
    {
        try { var r = Raw(key); if (r != null) return r.GetValue<string>(); } catch { }
        foreach (var (k, v) in Defaults) if (k == key) return v.GetValue<string>();
        return fallback;
    }
    private static JsonNode Def(string key) { foreach (var (k, v) in Defaults) if (k == key) return v.DeepClone(); return false; }
    private static T E<T>(string raw, T fallback) where T : struct, Enum => Enum.TryParse<T>(raw, false, out var v) && Enum.IsDefined(v) ? v : fallback;

    private void Set(string key, JsonNode? value)
    {
        d[key] = value;
        Save();
        Refresh();
        OnChange?.Invoke();
    }

    /// Saved at once on every change: written beside, then moved over the old file, so a crash never leaves half a file.
    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var full = BuildFull();
            if (!full.ContainsKey("disabledApps")) full["disabledApps"] = new JsonArray();
            if (!full.ContainsKey("extraApps")) full["extraApps"] = new JsonArray();
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, full.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, true);
        }
        catch { /* settings still apply for this run */ }
    }

    // ---- cached values: plain fields, so the frame thread reads them without touching the JSON ----
    private volatile bool enabled, outside, inside, glass, fullScreenEdge, fsSides, fsLight, waveFromCentre, trayWaves;
    private volatile int style, barLook, waveLook, insideWave, sensitivity, colourMode, preset, gradient, taskbar, taskbarLook;
    private volatile string customColour = "8FE3FF";
    private volatile int maxFPSv;
    private double lookScalev = 1;

    private void Refresh()
    {
        enabled = B("enabled"); outside = B("outside"); inside = B("inside"); glass = B("glass");
        fullScreenEdge = B("fullScreenEdge"); fsSides = B("fsSides"); fsLight = B("fsLight"); waveFromCentre = B("waveFromCentre");
        trayWaves = B("trayWaves");
        style = (int)E(S("style", ""), Style.bars);
        barLook = (int)E(S("barLook", ""), BarLook.frosted);
        // an older saved "layeredEdge" meant the layered waves with the thin line inside
        var wl = S("waveLook", "");
        waveLook = (int)(wl == "layeredEdge" ? WaveLook.layered : E(wl, WaveLook.silk));
        insideWave = (int)E(S("insideWave", ""), wl == "layeredEdge" ? InsideWave.edge : InsideWave.rim);
        sensitivity = (int)E(S("sensitivity", ""), Sensitivity.medium);
        colourMode = (int)E(S("colourMode", ""), ColourMode.preset);
        preset = I("preset"); gradient = I("gradient");
        customColour = S("customColour", "8FE3FF");
        taskbar = (int)E(S("taskbar", ""), TaskbarMode.keep);
        taskbarLook = (int)E(S("taskbarLook", ""), TaskbarLook.edge);
        try { maxFPSv = (int)(Raw("maxFPS")?.GetValue<double>() ?? 0); } catch { maxFPSv = 0; }
        try { lookScalev = Raw("lookScale")?.GetValue<double>() ?? 1; } catch { lookScalev = 1; }
    }

    public bool Enabled { get => enabled; set => Set("enabled", value); }
    public Style Style { get => (Style)style; set => Set("style", value.ToString()); }
    public BarLook BarLook { get => (BarLook)barLook; set => Set("barLook", value.ToString()); }
    /// Where the waves start: at the Dock's two ends (the sides react on their own), or from the Dock's centre
    /// (each beat sends a pulse out from the middle, along the Dock's edge and on out into the side waves).
    public bool WaveFromCentre { get => waveFromCentre; set => Set("waveFromCentre", value); }
    public InsideWave InsideWave { get => (InsideWave)insideWave; set => Set("insideWave", value.ToString()); }
    public WaveLook WaveLook { get => (WaveLook)waveLook; set => Set("waveLook", value.ToString()); }
    public bool Outside { get => outside; set => Set("outside", value); }
    public bool Inside { get => inside; set => Set("inside", value); }
    /// a faint, blurred, refracted reflection of the inside looks, as if under the Dock's glass
    public bool Glass { get => glass; set => Set("glass", value); }
    /// Round the apps: the box round the tray on the right moves with the music (on), or stays a still box (off).
    public bool TrayWaves { get => trayWaves; set => Set("trayWaves", value); }
    /// built-in music apps switched off in the menu (exe names, e.g. "spotify.exe")
    public List<string> DisabledApps { get => List("disabledApps"); set => Set("disabledApps", Arr(value)); }
    /// apps added from the menu, besides the built-in music and video apps (exe names)
    public List<string> ExtraApps { get => List("extraApps"); set => Set("extraApps", Arr(value)); }
    /// In full screen: the bars or waves across the bottom, and (waves only) the light along the screen's edge.
    public bool FsSides { get => fsSides; set => Set("fsSides", value); }
    public bool FsLight { get => fsLight; set => Set("fsLight", value); }
    /// whenever the taskbar is hidden (auto-hide, full-screen apps and videos): show the looks along the screen's edge the taskbar is on
    public bool FullScreenEdge { get => fullScreenEdge; set => Set("fullScreenEdge", value); }
    /// Updates from GitHub (Updater.cs): check 10 s after start and then once a day; install what's found by itself.
    public bool AutoCheckUpdates { get => B("autoCheckUpdates"); set => Set("autoCheckUpdates", value); }
    public bool AutoInstallUpdates { get => B("autoInstallUpdates"); set => Set("autoInstallUpdates", value); }
    public Sensitivity Sensitivity { get => (Sensitivity)sensitivity; set => Set("sensitivity", value.ToString()); }
    public ColourMode ColourMode { get => (ColourMode)colourMode; set => Set("colourMode", value.ToString()); }
    public int Preset { get => preset; set => Set("preset", value); }
    public int Gradient { get => gradient; set => Set("gradient", value); }
    public Rgb CustomColour { get => Rgb.FromHex(customColour); set => Set("customColour", value.Hex); }
    public TaskbarMode Taskbar { get => (TaskbarMode)taskbar; set => Set("taskbar", value.ToString()); }
    public TaskbarLook TaskbarLook { get => (TaskbarLook)taskbarLook; set => Set("taskbarLook", value.ToString()); }
    /// The frame-rate cap: 45 unless "maxFPS" is set in the file (the Mac read it from its defaults the same way).
    public double MaxFPS => maxFPSv > 0 ? maxFPSv : 45;
    /// Windows only: how big the Dock looks round the apps are drawn, against the Mac's size for a Dock this tall
    /// (Zoke, 2026-12-16: the bars read small on this taskbar; tuned for it). 1 unless "lookScale" is set in the file.
    public double LookScale => lookScalev is > 0.3 and < 4 ? lookScalev : 1;

    private List<string> List(string key)
    {
        try { return (Raw(key) as JsonArray)?.Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new(); }
        catch { return new(); }
    }
    private static JsonArray Arr(IEnumerable<string> v) => new(v.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());

    /// Every value as saved, for the test dump.
    public string Dump() => BuildFull().ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// Every default (or its saved value), then any other key the file holds, so keys this version doesn't know survive.
    private JsonObject BuildFull()
    {
        var full = new JsonObject();
        foreach (var (k, v) in Defaults) full[k] = (Raw(k) ?? v).DeepClone();
        foreach (var kv in d) if (!full.ContainsKey(kv.Key)) full[kv.Key] = kv.Value?.DeepClone();
        return full;
    }
}
