// Dock Wave · the tray app: the icon, its menu (in the Mac menu's order), the settings it changes, the colours,
// the status lines and the small status file. The port of main.swift.
// Needs: Overlay.cs, Settings.cs, Palette.cs, Cover.cs, Icons.cs, TranslucentTb.cs; updates in TrayApp.Updates.cs.
// Gives: TrayApp, MenuBuilder, MenuTheme, AppOptions.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using DockWave.Core;
using Microsoft.Win32;
using static DockWave.Native;

namespace DockWave;

internal sealed class AppOptions
{
    public string? SettingsPath, SimulateSpec, LogPath, UpdateFeed;
}

internal sealed partial class TrayApp : NativeWindow, IDisposable
{
    public const string WindowTitle = "DockWave.Hidden";
    public const int CopyDataTag = 0x44574156;     // "DWAV": commands from a second copy (the tests use them)
    private const uint WM_TRAY = WM_APP + 1;
    private const uint TrayId = 1;

    private readonly Settings settings = Settings.Shared;
    private readonly OverlayController overlay;
    private readonly WallpaperColour wallpaper = new();
    private readonly CoverColour cover = new();
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private IntPtr trayIcon;
    private bool iconAdded;
    private readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 1000 };
    /// About two thirds of the memory a fresh start touches is used only while starting (the runtime and WinForms
    /// setting up, the shader compiler, the first frames) and the rest of the time sits in the working set unused.
    /// Once things settle, that is handed back to Windows: the working set falls to what the app keeps using (about
    /// 40 MB of 110). Pages needed again come back on their own. Done after starting, after the menu closes, and after
    /// switching off.
    private readonly System.Windows.Forms.Timer trimTimer = new();
    private IntPtr foregroundHook;
    private readonly WinEventProc foregroundProc;
    /// the app in front when the menu was opened (for "Add <app>")
    private IntPtr lastFrontApp;
    /// TranslucentTB runs while Dock Wave is on (TranslucentTb.cs), once it's installed; not for the tests, which use
    /// their own settings file
    private readonly bool withTranslucentTb;
    private bool? translucentTbOn;
    private System.Threading.Timer? installWatch;
    /// Updates from GitHub: checked 10 s after start, then the timer looks hourly whether a day has passed. The tests
    /// (their own settings file) check only a feed of their own.
    private readonly Updater updater;
    private readonly bool updatesAllowed;
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 10_000 };
    private string? notifiedVersion;

    public TrayApp(AppOptions opt)
    {
        withTranslucentTb = opt.SettingsPath == null;
        updater = new Updater(opt.UpdateFeed);
        updatesAllowed = opt.SettingsPath == null || opt.UpdateFeed != null;
        CreateHandle(new CreateParams { Caption = WindowTitle, Style = unchecked((int)WS_POPUP), ExStyle = (int)WS_EX_TOOLWINDOW });
        MenuTheme.Init();

        overlay = new OverlayController(opt.LogPath);
        if (opt.SimulateSpec != null) overlay.Tracker.Sim = new Simulation(opt.SimulateSpec);
        overlay.ReduceMotion = !ClientAreaAnimation();
        overlay.GeometryChanged = g =>
        {
            // "behind the taskbar" looks at the taskbar's place on the wallpaper
            if (g == null) return;
            BeginInvoke(() =>
            {
                var region = (g.Screen, g.Shown);
                if (wallpaper.DockRegion?.taskbar != g.Shown) { wallpaper.DockRegion = region; if (WallpaperChosen) wallpaper.Refresh(false); }
            });
        };

        // the app in front, followed as it changes (Windows tells us), skipping the shell's own windows
        foregroundProc = (_, _, hwnd, _, _, _, _) => Foreground.Note(hwnd);
        foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        Foreground.Note(GetForegroundWindow());

        settings.OnChange = SettingsChanged;
        wallpaper.OnChange = () => ApplyColours();
        cover.OnChange = () => ApplyColours(fade: true);       // a new cover fades in; menu picks change at once
        statusTimer.Tick += (_, _) => WriteStatus();
        trimTimer.Tick += (_, _) => { trimTimer.Stop(); SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1); };
        TrimSoon(10_000);
        updateTimer.Tick += (_, _) => { updateTimer.Interval = 3_600_000; AutoCheck(); };
        if (updatesAllowed) updateTimer.Start();

        AddTrayIcon();
        overlay.SetApps(settings.DisabledApps, settings.ExtraApps);
        SettingsChanged();
    }

    private void TrimSoon(int ms) { trimTimer.Stop(); trimTimer.Interval = ms; trimTimer.Start(); }

    /// Runs `a` on the menu's (UI) thread, from any thread.
    private void BeginInvoke(Action a) => ui.Post(_ => a(), null);
    private readonly SynchronizationContext ui = SynchronizationContext.Current!;

    private bool WallpaperChosen => settings.ColourMode is ColourMode.wallpaperWhole or ColourMode.wallpaperDock;

    private void SettingsChanged()
    {
        ApplyColours();
        // switched off: nothing is watched or listened to until it is switched back on
        if (settings.Enabled) { wallpaper.Start(); statusTimer.Start(); }
        else { wallpaper.Stop(); statusTimer.Stop(); }
        // covers are listened for only while Cover is the chosen colour and Dock Wave is on
        if (settings.Enabled && settings.ColourMode == ColourMode.cover) cover.Start(); else cover.Stop();
        overlay.SettingsChanged();
        if (!settings.Enabled) { WriteStatus(); TrimSoon(3000); }
        if (withTranslucentTb && TranslucentTb.Installed && translucentTbOn != settings.Enabled)
        {
            translucentTbOn = settings.Enabled;
            if (settings.Enabled) TranslucentTb.Start(TtbLog); else TranslucentTb.Stop(false, TtbLog);
        }
    }

    /// The menu's "Install TranslucentTB": its Microsoft Store page opens (Get installs it); Dock Wave watches for it
    /// for 10 minutes and starts it, set to clear, the moment it's there.
    private void InstallTranslucentTb()
    {
        try { Process.Start(new ProcessStartInfo(TranslucentTb.StorePage) { UseShellExecute = true }); TtbLog("TranslucentTB: Store page opened"); }
        catch (Exception e) { TtbLog($"TranslucentTB: Store page didn't open: {e.Message}"); return; }
        installWatch?.Dispose();
        var until = DateTime.Now.AddMinutes(10);
        installWatch = new System.Threading.Timer(_ =>
        {
            if (!TranslucentTb.Installed && DateTime.Now < until) return;
            installWatch?.Dispose(); installWatch = null;
            if (TranslucentTb.Installed) BeginInvoke(() => { TtbLog("TranslucentTB: installed"); translucentTbOn = null; SettingsChanged(); });
        }, null, 3000, 3000);
    }

    private void TtbLog(string s)
    {
        overlay.LogLine(s);
        try
        {
            string file = Path.Combine(Path.GetDirectoryName(StatusPath)!, "translucenttb.log");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (File.Exists(file) && new FileInfo(file).Length > 64_000) File.Delete(file);   // kept small
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {s}\n");
        }
        catch (Exception e) { Debug.WriteLine($"translucenttb.log: {e.Message}"); }
    }

    /// `fade`: a new cover cross-fades from what is on screen; everything else changes at once.
    private void ApplyColours(bool fade = false)
    {
        Rgb[] first = { Palette.Presets[0].colour };
        switch (settings.ColourMode)
        {
            case ColourMode.preset: overlay.SetColours(new[] { Palette.Presets[Math.Clamp(settings.Preset, 0, Palette.Presets.Length - 1)].colour }); break;
            case ColourMode.gradient: overlay.SetColours(Palette.Gradients[Math.Clamp(settings.Gradient, 0, Palette.Gradients.Length - 1)].colours); break;
            case ColourMode.custom: overlay.SetColours(new[] { settings.CustomColour }); break;
            case ColourMode.wallpaperWhole: overlay.SetColours(wallpaper.Whole ?? first); break;
            case ColourMode.wallpaperDock: overlay.SetColours(wallpaper.BehindDock ?? wallpaper.Whole ?? first); break;
            // before any cover has been seen: "Mac light"
            case ColourMode.cover: overlay.SetColours(cover.Colours ?? Palette.Gradients[0].colours, fade); break;
            case ColourMode.mood: break;     // the overlay recolours itself every frame
        }
    }

    private static bool ClientAreaAnimation() => !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out int v, 0) || v != 0;

    // ---------------------------------------------------------------- the tray icon

    private void AddTrayIcon()
    {
        var old = trayIcon;
        int size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForWindow(Handle) is var d and > 0 ? d : 96);
        trayIcon = Icons.TrayIcon(size, Icons.TaskbarIsLight());
        var nid = NotifyData();
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        if (iconAdded && Shell_NotifyIcon(NIM_MODIFY, ref nid)) { }
        else
        {
            iconAdded = Shell_NotifyIcon(NIM_ADD, ref nid);
            nid.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, ref nid);
        }
        if (old != IntPtr.Zero) DestroyIcon(old);
    }
    private NOTIFYICONDATA NotifyData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = Handle, uID = TrayId, uCallbackMessage = WM_TRAY, hIcon = trayIcon,
        szTip = "Dock Wave", szInfo = "", szInfoTitle = "",
    };
    private void RemoveTrayIcon()
    {
        if (!iconAdded) return;
        var nid = NotifyData(); Shell_NotifyIcon(NIM_DELETE, ref nid); iconAdded = false;
    }
    /// Where the tray icon is on the screen (empty when it's in the overflow flyout, or not there at all).
    public RECT TrayIconRect()
    {
        var id = new NOTIFYICONIDENTIFIER { cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(), hWnd = Handle, uID = TrayId };
        return Shell_NotifyIconGetRect(ref id, out var r) == 0 ? r : default;
    }

    protected override void WndProc(ref Message m)
    {
        uint msg = (uint)m.Msg;
        if (msg == WM_TRAY)
        {
            uint ev = (uint)((long)m.LParam & 0xFFFF);
            if (ev is NIN_SELECT or NIN_KEYSELECT or WM_CONTEXTMENU)
            {
                long wp = (long)m.WParam;
                ShowMenu((short)(wp & 0xFFFF), (short)((wp >> 16) & 0xFFFF));
            }
            else if (ev == NIN_BALLOONUSERCLICK && updater.Found != null) OfferUpdate();
            return;
        }
        if (msg == taskbarCreated && taskbarCreated != 0)
        {
            // Explorer restarted: the tray icon goes back, and the taskbar is found again
            iconAdded = false; AddTrayIcon();
            overlay.TaskbarRecreated();
            return;
        }
        switch (msg)
        {
            case WM_SETTINGCHANGE:
                string? area = m.LParam != IntPtr.Zero ? Marshal.PtrToStringUni(m.LParam) : null;
                uint action = (uint)(long)m.WParam;
                if (action == SPI_SETCLIENTAREAANIMATION) overlay.ReduceMotion = !ClientAreaAnimation();   // followed live
                if (area == "ImmersiveColorSet") { AddTrayIcon(); MenuTheme.Flush(); }
                if (action == SPI_SETDESKWALLPAPER && settings.Enabled) wallpaper.Refresh(false);
                if (area == "TraySettings") overlay.TaskbarSettingChanged();                // alignment, button size
                break;
            case WM_DISPLAYCHANGE:
                overlay.ScheduleScreenReset();
                AddTrayIcon();
                break;
            case WM_COPYDATA:
                var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(m.LParam);
                if ((long)cds.dwData == CopyDataTag)
                {
                    string cmd = Marshal.PtrToStringUni(cds.lpData, cds.cbData / 2);
                    m.Result = new IntPtr(Command(cmd));
                    return;
                }
                break;
        }
        base.WndProc(ref m);
    }

    // ---------------------------------------------------------------- the menu (rebuilt each time it opens, so ticks and status are current)

    private void ShowMenu(int x, int y)
    {
        lastFrontApp = Foreground.LastApp;
        using var b = new MenuBuilder(GetDpiForWindow(Handle) / 96.0);
        Build(b);
        SetForegroundWindow(Handle);             // so the menu closes when the user clicks elsewhere
        uint align = GetSystemMetrics(SM_MENUDROPALIGNMENT) != 0 ? TPM_RIGHTALIGN : TPM_LEFTALIGN;
        int id = TrackPopupMenuEx(b.Root, align | TPM_BOTTOMALIGN | TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, x, y, Handle, IntPtr.Zero);
        PostMessage(Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        b.Run((uint)id);
        TrimSoon(3000);
    }

    private void Build(MenuBuilder b)
    {
        var menu = b.Root;
        b.Item(menu, "Dock Wave on", () => settings.Enabled = !settings.Enabled, on: settings.Enabled);
        b.Separator(menu);

        b.Header(menu, "Look");
        // Bars ▸ and Waves ▸ side menus; the parent is ticked when its style is the one in use
        var bm = b.Sub(menu, "Bars", on: settings.Style == Style.bars);
        foreach (var look in Enum.GetValues<BarLook>())
            b.Item(bm, Titles.Of(look), () => { settings.BarLook = look; settings.Style = Style.bars; }, on: settings.Style == Style.bars && settings.BarLook == look);
        var wm = b.Sub(menu, "Waves", on: settings.Style == Style.wave);
        foreach (var look in Enum.GetValues<WaveLook>())
            b.Item(wm, Titles.Of(look), () => { settings.WaveLook = look; settings.Style = Style.wave; }, on: settings.Style == Style.wave && settings.WaveLook == look);
        b.Separator(wm);
        b.Header(wm, "Bottom edge light");
        foreach (var look in Enum.GetValues<InsideWave>())
            b.Item(wm, Titles.Of(look), () => { settings.InsideWave = look; settings.Style = Style.wave; }, on: settings.InsideWave == look);
        b.Separator(wm);
        b.Header(wm, "Beats travel");
        b.Item(wm, "From the Dock's ends", () => settings.WaveFromCentre = false, on: !settings.WaveFromCentre);
        b.Item(wm, "From the Dock's centre", () => settings.WaveFromCentre = true, on: settings.WaveFromCentre);
        b.Separator(menu);

        b.Header(menu, "Show");
        b.Item(menu, "Glass reflection", () => settings.Glass = !settings.Glass, on: settings.Glass);
        b.Item(menu, "Beside the Dock", () => { settings.Outside = !settings.Outside; if (!settings.Outside && !settings.Inside) settings.Inside = true; }, on: settings.Outside);
        b.Item(menu, "Inside the Dock", () => { settings.Inside = !settings.Inside; if (!settings.Outside && !settings.Inside) settings.Outside = true; }, on: settings.Inside);
        b.Separator(menu);

        // Where the look lives decides what these switches are (Zoke, 16 Dec 2026). With the taskbar kept and always
        // showing, the waves and the edge light are the look ON THE TASKBAR, so they sit under that name, and "Show in
        // full screen" only adds the screen's edge for full-screen apps. With the taskbar hiding itself, the screen's
        // edge the taskbar is on is where the look lives, so the Mac's "Full screen" section stands as it is.
        var g = overlay.Tracker.Geometry;
        // (any side: the looks follow the taskbar to the top, left or right; Zoke, 2026-12-18)
        bool onTaskbar = settings.Taskbar == TaskbarMode.keep && g is { AutoHide: false };
        if (onTaskbar)
        {
            // where the look stands on the taskbar: B1 along its inner edge, or the Dock looks round the apps (the
            // switches under "Show" are those Dock looks' parts); Waves and Bottom edge light belong to the inner edge
            bool alongEdge = settings.TaskbarLook == TaskbarLook.edge;
            b.Header(menu, "On the taskbar");
            b.Item(menu, g!.Edge == TaskbarEdge.bottom ? "Along the top edge" : "Along the inner edge", () => settings.TaskbarLook = TaskbarLook.edge, on: alongEdge);
            b.Item(menu, "Round the apps", () => settings.TaskbarLook = TaskbarLook.dock, on: !alongEdge);
            b.Item(menu, "      Waves round the tray", () => settings.TrayWaves = !settings.TrayWaves, on: settings.TrayWaves, enabled: !alongEdge);
            // TranslucentTB clears the taskbar so the looks sit under its icons, on their own dark boxes
            if (withTranslucentTb && !TranslucentTb.Installed)
                b.Item(menu, "      Install TranslucentTB (clear taskbar)…", InstallTranslucentTb, enabled: !alongEdge);
            if (settings.Style == Style.wave)          // bars have no parts: the look on the taskbar is simply on
            {
                b.Item(menu, "      Waves", () => settings.FsSides = !settings.FsSides, on: settings.FsSides, enabled: alongEdge);
                b.Item(menu, "      Bottom edge light", () => settings.FsLight = !settings.FsLight, on: settings.FsLight, enabled: alongEdge);
            }
            b.Separator(menu);
            b.Header(menu, "Full screen");
            b.Item(menu, "Show in full screen", () => settings.FullScreenEdge = !settings.FullScreenEdge, on: settings.FullScreenEdge);
        }
        else
        {
            b.Header(menu, "Full screen");
            b.Item(menu, "Show in full screen", () => settings.FullScreenEdge = !settings.FullScreenEdge, on: settings.FullScreenEdge);
            // with waves, full screen has its own two parts; with bars it is simply on or off
            if (settings.Style == Style.wave)
            {
                b.Item(menu, "      Waves", () => settings.FsSides = !settings.FsSides, on: settings.FsSides, enabled: settings.FullScreenEdge);
                b.Item(menu, "      Bottom edge light", () => settings.FsLight = !settings.FsLight, on: settings.FsLight, enabled: settings.FullScreenEdge);
            }
        }
        b.Separator(menu);

        var tm = b.Sub(menu, "Taskbar");
        b.Item(tm, "Keep the taskbar", () => settings.Taskbar = TaskbarMode.keep, on: settings.Taskbar == TaskbarMode.keep);
        b.Item(tm, "Hide the taskbar, keep the icons (coming next)", null, on: settings.Taskbar == TaskbarMode.dock, enabled: false);

        var cm = b.Sub(menu, "Colour");
        for (int i = 0; i < Palette.Presets.Length; i++)
        {
            int k = i;
            b.Item(cm, Palette.Presets[i].name, () => { settings.Preset = k; settings.ColourMode = ColourMode.preset; },
                   on: settings.ColourMode == ColourMode.preset && settings.Preset == i, swatch: new[] { Palette.Presets[i].colour });
        }
        b.Separator(cm);
        for (int i = 0; i < Palette.Gradients.Length; i++)
        {
            int k = i;
            b.Item(cm, Palette.Gradients[i].name, () => { settings.Gradient = k; settings.ColourMode = ColourMode.gradient; },
                   on: settings.ColourMode == ColourMode.gradient && settings.Gradient == i, swatch: Palette.Gradients[i].colours);
        }
        b.Separator(cm);
        var grey = new[] { new Rgb(0.5, 0.5, 0.5) };
        b.Item(cm, "Match wallpaper", () => { settings.ColourMode = ColourMode.wallpaperWhole; wallpaper.Refresh(true); },
               on: settings.ColourMode == ColourMode.wallpaperWhole, swatch: wallpaper.Whole ?? grey);
        b.Item(cm, "Match wallpaper behind the taskbar", () => { settings.ColourMode = ColourMode.wallpaperDock; wallpaper.Refresh(true); },
               on: settings.ColourMode == ColourMode.wallpaperDock, swatch: wallpaper.BehindDock ?? grey);
        b.Item(cm, "Cover", () => settings.ColourMode = ColourMode.cover, on: settings.ColourMode == ColourMode.cover, swatch: cover.Colours ?? grey);
        if (settings.ColourMode == ColourMode.cover && cover.Blocked)
            b.Item(cm, "      Windows is blocking what's playing", null, enabled: false);
        b.Separator(cm);
        b.Item(cm, "Changes with the music", () => settings.ColourMode = ColourMode.mood, on: settings.ColourMode == ColourMode.mood, swatch: Palette.MoodSwatch);
        b.Separator(cm);
        b.Item(cm, "Custom…", PickCustom, on: settings.ColourMode == ColourMode.custom, swatch: new[] { settings.CustomColour });

        var sm = b.Sub(menu, "Sensitivity");
        foreach (var sv in Enum.GetValues<Sensitivity>())
            b.Item(sm, char.ToUpperInvariant(sv.ToString()[0]) + sv.ToString()[1..], () => settings.Sensitivity = sv, on: settings.Sensitivity == sv);
        b.Separator(menu);

        // which apps it reacts to: the built-in music and video apps, plus any added here
        var lm = b.Sub(menu, "Reacts to");
        b.Header(lm, "Music and video apps");
        var builtIn = overlay.Audio.BuiltInApps;
        var disabled = settings.DisabledApps;
        int shown = 0;
        foreach (var app in builtIn.Where(a => a.Installed))
        {
            string exe = app.Exe;
            b.Item(lm, app.Name, () => ToggleBuiltIn(exe), on: !disabled.Contains(exe, StringComparer.OrdinalIgnoreCase));
            shown++;
        }
        if (shown == 0) b.Item(lm, "None installed", null, enabled: false);
        var extras = settings.ExtraApps;
        if (extras.Count > 0)
        {
            b.Separator(lm); b.Header(lm, "Added by you (click to remove)");
            foreach (var exe in extras) { string e = exe; b.Item(lm, AppName(e), () => RemoveApp(e), on: true); }
        }
        b.Separator(lm);
        var front = FrontAppExe();
        if (front != null && !builtIn.Any(a => a.Exe.Equals(front.Value.exe, StringComparison.OrdinalIgnoreCase)))
        {
            var (exe, name) = front.Value;
            b.Item(lm, $"Add {name}", () => AddApp(exe));
        }
        b.Item(lm, "Add an app…", AddAppFromDialog);
        b.Item(menu, "Open at login", ToggleLogin, on: OpensAtLogin());
        b.Separator(menu);

        // updates from GitHub
        if (updater.Progress != null && (updater.Busy || updater.Progress.StartsWith("Couldn't")))
            b.Item(menu, updater.Progress, null, enabled: false);
        if (updater.Found is { } rel && !updater.Busy) b.Item(menu, $"Install Dock Wave {rel.Text}…", OfferUpdate);
        b.Item(menu, "Check for Updates…", CheckByHand, enabled: !updater.Busy);
        b.Item(menu, "Check for updates automatically", () => settings.AutoCheckUpdates = !settings.AutoCheckUpdates, on: settings.AutoCheckUpdates);
        b.Item(menu, "Install updates automatically", () => settings.AutoInstallUpdates = !settings.AutoInstallUpdates, on: settings.AutoInstallUpdates);
        b.Separator(menu);

        // status lines, and a link to the right settings page when something's missing
        if (settings.Enabled)
        {
            string sound = overlay.AudioStatus;
            bool soundOk = sound == "Listening";
            b.Status(menu, $"Sound: {sound}", soundOk);
            string tb = overlay.Tracker.Status; bool tbOk = overlay.Tracker.StatusOk;
            b.Status(menu, tb, tbOk);
            if (!tbOk) b.Item(menu, "Open Taskbar settings…", () => OpenUri("ms-settings:taskbar"));
            if (!soundOk) b.Item(menu, "Open Sound settings…", () => OpenUri("ms-settings:sound"));
        }
        else
        {
            b.Item(menu, "Sound: not listening (Dock Wave is off)", null, enabled: false);
            var (line, _) = TaskbarTracker.DescribeNow();
            b.Item(menu, line, null, enabled: false);
        }
        b.Separator(menu);
        b.Item(menu, $"Dock Wave {Updater.CurrentText}", null, enabled: false);
        b.Item(menu, "Quit Dock Wave", Quit);
    }

    // ---- the menu's actions ----

    private void ToggleBuiltIn(string exe)
    {
        var d = settings.DisabledApps;
        if (d.RemoveAll(x => x.Equals(exe, StringComparison.OrdinalIgnoreCase)) == 0) d.Add(exe);
        settings.DisabledApps = d;
        overlay.SetApps(settings.DisabledApps, settings.ExtraApps);
    }
    private void RemoveApp(string exe)
    {
        var e = settings.ExtraApps; e.RemoveAll(x => x.Equals(exe, StringComparison.OrdinalIgnoreCase)); settings.ExtraApps = e;
        overlay.SetApps(settings.DisabledApps, settings.ExtraApps);
    }
    private void AddApp(string exe)
    {
        exe = exe.ToLowerInvariant();
        var e = settings.ExtraApps;
        if (!e.Contains(exe, StringComparer.OrdinalIgnoreCase)) { e.Add(exe); settings.ExtraApps = e; }
        overlay.SetApps(settings.DisabledApps, settings.ExtraApps);
    }
    private void AddAppFromDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose apps for Dock Wave to react to", Filter = "Apps (*.exe)|*.exe", Multiselect = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        SetForegroundWindow(Handle);
        if (dlg.ShowDialog(this) == DialogResult.OK) foreach (var f in dlg.FileNames) AddApp(Path.GetFileName(f));
    }
    /// The app that was in front when the menu opened: its .exe and the name it gives itself.
    private (string exe, string name)? FrontAppExe()
    {
        if (lastFrontApp == IntPtr.Zero || !IsWindow(lastFrontApp)) return null;
        string path = ProcessPath(WindowPid(lastFrontApp));
        if (path.Length == 0) return null;
        string exe = Path.GetFileName(path).ToLowerInvariant();
        if (exe == "explorer.exe" && Foreground.IsDesktop(lastFrontApp)) return null;
        return (exe, AppName(path));
    }
    /// An app's own name (its file description), else its .exe without the extension. "&" is doubled for the menu.
    private static string AppName(string exeOrPath)
    {
        string name = Path.GetFileNameWithoutExtension(exeOrPath);
        try
        {
            if (Path.IsPathRooted(exeOrPath))
            {
                var vi = FileVersionInfo.GetVersionInfo(exeOrPath);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription)) name = vi.FileDescription.Trim();
            }
        }
        catch { }
        return name.Replace("&", "&&");
    }

    private void PickCustom()
    {
        using var dlg = new ColorDialog { Color = settings.CustomColour.ToColor(), FullOpen = true, AnyColor = true };
        SetForegroundWindow(Handle);
        if (dlg.ShowDialog(this) == DialogResult.OK) { settings.CustomColour = Rgb.From(dlg.Color); settings.ColourMode = ColourMode.custom; }
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;
    private static bool OpensAtLogin()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("Dock Wave") is string v && v.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
    }
    private static void ToggleLogin()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (OpensAtLogin()) k.DeleteValue("Dock Wave", false); else k.SetValue("Dock Wave", $"\"{ExePath}\"");
        }
        catch { System.Media.SystemSounds.Beep.Play(); }
    }
    private static void OpenUri(string uri) { try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { } }

    private void Quit() => Application.ExitThread();

    // ---------------------------------------------------------------- the status file and the test commands

    public static string StatusPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dock Wave", "status.txt");

    /// A small status file, rewritten every second while on, for checking the app without opening its menu.
    private ulong uiCycles;
    private void WriteStatus()
    {
        OverlayController.QueryThreadCycleTime(OverlayController.GetCurrentThread(), out ulong cyc);
        overlay.LogLine($"ui thread {(cyc - uiCycles) / 1e6:0.0} Mcycles since the last status");
        uiCycles = cyc;
        try
        {
            var lines = new[]
            {
                $"time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                $"enabled: {settings.Enabled}  style: {settings.Style}  taskbar: {settings.Taskbar}  full screen: {settings.FullScreenEdge}",
                $"{overlay.Tracker.Status}",
                $"sound: {overlay.AudioStatus}  loudness {overlay.Audio.Loudness:0.000}  notes {overlay.Audio.OnsetCount}",
                $"overlay: {overlay.DebugState}  sleeping {overlay.IsSleeping}",
                $"tray icon: {TrayIconRect()}  added {iconAdded}",
                $"cover: {cover.Status}",
            };
            Directory.CreateDirectory(Path.GetDirectoryName(StatusPath)!);
            File.WriteAllText(StatusPath, string.Join("\n", lines));
        }
        catch { }
    }

    /// Commands from a second copy of the app (`Dock Wave.exe --send ...`). Returns 1 when done, 0 when unknown.
    private int Command(string cmd)
    {
        string verb = cmd.Split(' ', 2)[0], arg = cmd.Length > verb.Length ? cmd[(verb.Length + 1)..] : "";
        switch (verb)
        {
            case "on": settings.Enabled = true; return 1;
            case "off": settings.Enabled = false; return 1;
            case "quit": BeginInvoke(Quit); return 1;
            case "menu":            // the menu as it would open now, item by item
            {
                lastFrontApp = Foreground.LastApp;
                using var b = new MenuBuilder(GetDpiForWindow(Handle) / 96.0);
                Build(b);
                File.WriteAllText(arg, b.Dump());
                return 1;
            }
            case "click":           // the same as clicking that item: "Colour/Mint"
            {
                lastFrontApp = Foreground.LastApp;
                using var b = new MenuBuilder(GetDpiForWindow(Handle) / 96.0);
                Build(b);
                uint id = b.Find(arg);
                if (id == 0) return 0;
                BeginInvoke(() => b.RunDetached(id));
                return 1;
            }
            case "update-check":    // a check by hand without the dialog; the result goes to the file when it's done
                BeginInvoke(async () =>
                {
                    var o = await updater.Check();
                    File.WriteAllText(arg, $"{o}  current {Updater.CurrentText}  found {updater.Found?.Text ?? "-"}  sha {updater.Found?.Sha256 ?? "-"}");
                });
                return 1;
            case "update-install":  // "Install now" without the dialog
                if (updater.Found == null) return 0;
                BeginInvoke(() => InstallUpdate());
                return 1;
            case "state":
                File.WriteAllText(arg, $"tray icon rect {TrayIconRect()}  added {iconAdded}\n" + overlay.Describe() + "\nsettings file " + settings.FilePath + "\n" + settings.Dump());
                return 1;
        }
        return 0;
    }

    public void Dispose()
    {
        statusTimer.Stop(); trimTimer.Stop(); updateTimer.Stop();
        wallpaper.Stop(); cover.Stop();
        installWatch?.Dispose();
        if (withTranslucentTb) TranslucentTb.Stop(true, TtbLog);    // quitting Dock Wave closes it too
        if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
        overlay.Dispose();
        RemoveTrayIcon();
        if (trayIcon != IntPtr.Zero) DestroyIcon(trayIcon);
        DestroyHandle();
    }
}

/// Builds one native popup menu with its submenus, remembers each item's action, and frees it all afterwards.
internal sealed class MenuBuilder : IDisposable
{
    public readonly IntPtr Root = CreatePopupMenu();
    private readonly Dictionary<uint, Action> actions = new();
    private readonly List<IntPtr> bitmaps = new();
    private readonly double scale;
    private uint nextId = 1;
    public MenuBuilder(double scale) { this.scale = scale <= 0 ? 1 : scale; }

    private void Insert(IntPtr menu, string? title, uint type, uint state, uint id, IntPtr sub, IntPtr bmp)
    {
        var mi = new MENUITEMINFO { cbSize = Marshal.SizeOf<MENUITEMINFO>(), fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID, fType = type, fState = state, wID = id };
        IntPtr text = IntPtr.Zero;
        if (title != null) { text = Marshal.StringToHGlobalUni(title); mi.fMask |= MIIM_STRING; mi.dwTypeData = text; mi.cch = (uint)title.Length; }
        if (sub != IntPtr.Zero) { mi.fMask |= MIIM_SUBMENU; mi.hSubMenu = sub; }
        if (bmp != IntPtr.Zero) { mi.fMask |= MIIM_BITMAP; mi.hbmpItem = bmp; }
        InsertMenuItem(menu, (uint)GetMenuItemCount(menu), true, ref mi);
        if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
    }

    public void Item(IntPtr menu, string title, Action? act, bool on = false, bool enabled = true, Rgb[]? swatch = null)
    {
        uint id = nextId++;
        if (act != null) actions[id] = act;
        IntPtr bmp = IntPtr.Zero;
        if (swatch != null) { bmp = Icons.Swatch(swatch, scale); bitmaps.Add(bmp); }
        Insert(menu, title, 0, (on ? MFS_CHECKED : 0) | (enabled && act != null ? 0 : MFS_DISABLED), id, IntPtr.Zero, bmp);
    }
    public void Header(IntPtr menu, string title) => Insert(menu, title, 0, MFS_DISABLED, nextId++, IntPtr.Zero, IntPtr.Zero);
    public void Status(IntPtr menu, string title, bool ok)
    {
        var bmp = Icons.StatusIcon(ok, scale); bitmaps.Add(bmp);
        Insert(menu, title, 0, MFS_DISABLED, nextId++, IntPtr.Zero, bmp);
    }
    public void Separator(IntPtr menu) => Insert(menu, null, MFT_SEPARATOR, 0, 0, IntPtr.Zero, IntPtr.Zero);
    public IntPtr Sub(IntPtr menu, string title, bool on = false)
    {
        var sub = CreatePopupMenu();
        Insert(menu, title, 0, on ? MFS_CHECKED : 0, nextId++, sub, IntPtr.Zero);
        return sub;
    }

    public void Run(uint id) { if (id != 0 && actions.TryGetValue(id, out var a)) a(); }
    /// Runs an item's action after the builder is gone (the action holds what it needs).
    public void RunDetached(uint id) => Run(id);

    // ---- reading the built menu back (the tests) ----
    private static (string text, uint type, uint state, uint id, IntPtr sub, IntPtr bmp) Read(IntPtr menu, int pos)
    {
        var mi = new MENUITEMINFO { cbSize = Marshal.SizeOf<MENUITEMINFO>(), fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_SUBMENU | MIIM_STRING | MIIM_BITMAP };
        GetMenuItemInfo(menu, (uint)pos, true, ref mi);
        string text = "";
        if (mi.cch > 0)
        {
            var buf = Marshal.AllocHGlobal(((int)mi.cch + 1) * 2);
            mi.dwTypeData = buf; mi.cch++;
            mi.fMask = MIIM_STRING;
            GetMenuItemInfo(menu, (uint)pos, true, ref mi);
            text = Marshal.PtrToStringUni(buf) ?? "";
            Marshal.FreeHGlobal(buf);
            mi.fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_SUBMENU | MIIM_BITMAP; mi.dwTypeData = IntPtr.Zero; mi.cch = 0;
            GetMenuItemInfo(menu, (uint)pos, true, ref mi);
        }
        return (text, mi.fType, mi.fState, mi.wID, mi.hSubMenu, mi.hbmpItem);
    }

    public string Dump()
    {
        var sb = new StringBuilder();
        void Walk(IntPtr menu, int depth)
        {
            int n = GetMenuItemCount(menu);
            for (int i = 0; i < n; i++)
            {
                var it = Read(menu, i);
                string pad = new(' ', depth * 4);
                if ((it.type & MFT_SEPARATOR) != 0) { sb.AppendLine(pad + "----"); continue; }
                string mark = (it.state & MFS_CHECKED) != 0 ? "[x] " : "[ ] ";
                string tags = ((it.state & MFS_DISABLED) != 0 ? "  (greyed)" : "") + (it.bmp != IntPtr.Zero ? "  (icon)" : "") + (it.sub != IntPtr.Zero ? "  >" : "");
                sb.AppendLine(pad + mark + it.text + tags);
                if (it.sub != IntPtr.Zero) Walk(it.sub, depth + 1);
            }
        }
        Walk(Root, 0);
        return sb.ToString();
    }

    /// An item's id from its titles, e.g. "Colour/Mint" (0: not found).
    public uint Find(string path)
    {
        var parts = path.Split('/');
        IntPtr menu = Root;
        for (int p = 0; p < parts.Length; p++)
        {
            int n = GetMenuItemCount(menu); bool found = false;
            for (int i = 0; i < n; i++)
            {
                var it = Read(menu, i);
                if (it.text.Trim() != parts[p]) continue;
                if (p == parts.Length - 1) return it.id;
                menu = it.sub; found = true; break;
            }
            if (!found) return 0;
        }
        return 0;
    }

    public void Dispose()
    {
        DestroyMenu(Root);         // its submenus go with it
        foreach (var b in bitmaps) DeleteObject(b);
    }
}

/// Dark menus when Windows is dark: uxtheme's SetPreferredAppMode (ordinal 135) and FlushMenuThemes (136), which
/// File Explorer and Notepad use. Without them a native menu is always light.
internal static class MenuTheme
{
    private static IntPtr setMode, flush;
    public static void Init()
    {
        try
        {
            var ux = LoadLibrary("uxtheme.dll");
            if (ux == IntPtr.Zero) return;
            setMode = GetProcAddress(ux, new IntPtr(135));
            flush = GetProcAddress(ux, new IntPtr(136));
            unsafe { if (setMode != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<int, int>)setMode)(1); }   // 1 = follow the system's app mode
            Flush();
        }
        catch { }
    }
    public static void Flush() { try { unsafe { if (flush != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<void>)flush)(); } } catch { } }
}
