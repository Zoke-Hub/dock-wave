# Dock Wave for Windows: the code map

Built by `make_map.py` from each file's opening lines; run it again after changing them. To change something,
open this map, then only the file it names and the files its "Needs" lists.

## To change

- a bar look: `src/DockWave.Render/LooksBars.cs`
- a wave look or the rim: `src/DockWave.Render/LooksWaves.cs`
- the glass, beat pulses or a look's fade in and out: `src/DockWave.Render/Looks.cs`
- where the boxes go round the apps or the tray: `src/DockWave/OverlayDock.cs`
- the colours, their fade or the mood colours: `src/DockWave/OverlayColours.cs (choices: Palette.cs, Cover.cs)`
- which colours a cover gives: `src/DockWave/Accents.cs (tests: tools/ColourCheck)`
- when the looks show, hide or fade with the music: `src/DockWave/Overlay.cs`
- a menu item: `src/DockWave/TrayApp.cs (its setting: Settings.cs)`
- updates: `src/DockWave/Updater.cs, TrayApp.Updates.cs; the setup file: setup/DockWave.iss`
- which apps it listens to: `src/DockWave.Audio/MusicApps.cs`
- finding the taskbar or full screen: `src/DockWave/TaskbarTracker.cs (the icons: IconGroupTracker.cs)`

## Core: the contracts the three parts are built against

| File | Lines | Holds | Needs | Gives |
|---|---|---|---|---|
| Contracts.cs | 93 | Dock Wave for Windows: the contracts the three parts are built against. | nothing | FrameState, ILookSurface, IAudioSource, MusicApp |

## Audio: hearing what plays

| File | Lines | Holds | Needs | Gives |
|---|---|---|---|---|
| Analysis.cs | 160 | the sound analysis of AudioEngine.swift (bandsOf, analyse), and the mixer that turns one capture per app into the one stereo stream the Mac's tap gave (its stereo mixdown of all the tapped processes). | nothing outside this file | Spectrum (the bands and beats), Mixer (used by Listener.cs) |
| AudioEngine.cs | 201 | listens to music and video apps through WASAPI process loopback (sound only, never the screen) | Listener.cs (the audio thread), MusicApps.cs, Analysis.cs, IAudioSource (Core) | AudioEngine |
| Listener.cs | 447 | the audio thread: one WASAPI process-loopback capture per listed app that's running, mixed and fed to the analysis (rebuildTap, take and analyse in AudioEngine.swift). | Native.cs (WASAPI), MusicApps.cs (which apps), Analysis.cs (Mixer, Spectrum) | Listener, Capture |
| MusicApps.cs | 332 | the apps it listens to: the built-in Windows list (AudioEngine.musicApps on the Mac), the menu's choices on top of it, which of them are installed, and which are running right now. | Native.cs (the process list) | MusicApps, AppFilter, ProcessScan |
| Native.cs | 246 | the Windows calls the audio engine needs: WASAPI process loopback (to hear one app's sound and its children's), the device and session lists (to hear when an app starts making sound), the shell hook (to hear when an app opens) | nothing | Native (the audio part's Windows calls and COM interfaces) |

## Render: drawing the looks

| File | Lines | Holds | Needs | Gives |
|---|---|---|---|---|
| Canvas.cs | 478 | a small 2D canvas that records shapes for the Direct3D renderer (Canvas.swift on Windows). | nothing | Canvas, CanvasList, Affine, RGBA, Paint (Looks*.cs draw on it, GpuEngine.cs reads it) |
| GpuEngine.cs | 397 | draws the looks with Direct3D 11, straight on the graphics chip (MetalRenderer.swift's engine on Windows). | Canvas.cs (the recorded shapes), Direct3D 11 | GpuEngine, Targets (used by LooksSurface.cs) |
| Looks.cs | 421 | the looks (Looks.swift on Windows), ported line for line from the Mac app, which took them from the look stills' own drawing code (renderer.html), so they keep their exact maths. | Canvas.cs, FrameState (Core) | Looks.Frame, Looks.Reset, C3 |
| LooksBars.cs | 113 | the bar looks (Looks.swift's bars, stills 18, 19, 20): beside the Dock, inside it, and the full- screen visualizer. | Looks.cs (sound, colour, pulses, shared shapes), Canvas | MacBar, BarsOutside, BarsFullScreen, BarsInside |
| LooksSurface.cs | 224 | a see-through surface that shows one place's looks (the Dock, or the screen's bottom edge), drawn with Direct3D 11 and shown through DirectComposition with per-pixel alpha (LooksView in MetalRenderer.swift). | Looks*.cs, Canvas.cs, GpuEngine.cs, ILookSurface (Core) | LooksSurface, OffscreenLooks (RenderCheck) |
| LooksWaves.cs | 304 | the wave looks (Looks.swift's waves, stills 15, 16, 17, and the flowy rim of still 14). | Looks.cs (sound, colour, pulses, shared shapes, point buffers), Canvas. Gives the wave drawing that Looks.Frame calls | the wave drawing that Looks.Frame calls |

## App: the tray app, the taskbar and the windows

| File | Lines | Holds | Needs | Gives |
|---|---|---|---|---|
| Accents.cs | 142 | the accent colours of a cover: vivid ones with a real place in the picture, not skin tones or small logos. | Rgb | Accents.Of (used by Cover.cs), OKColour (colours by lightness, vividness and hue) |
| Cover.cs | 170 | the "Cover" colour: the accent colours of the cover of whatever is playing (a song's album art, a video's thumbnail), read through Windows' media controls (point 9 of the Mac update of 2026-12-16). | Windows.Media.Control (Windows 10 1809 or later), Accents | Colours, Blocked, OnChange |
| IconGroupTracker.cs | 298 | where the taskbar's apps group is: from the Start button's left to the last app button's right, read with UI Automation from Explorer's taskbar and followed live, so the Dock looks round it keep up when apps open and close and the centred group shifts (Mac update item 7: the looks keep up when the Dock changes size). | UI Automation, Native.cs | IconGroupTracker (the apps group's and tray's spans, for OverlayDock.cs) |
| Icons.cs | 128 | the tray glyph (the logo's bars and floor, from dockpulse-menubar.svg), the colour swatches and the status icons in the menu, all drawn as vectors at the screen's own size so they stay sharp. | Palette.cs (Rgb), Native.cs | Icons (for TrayApp.cs) |
| LookWindow.cs | 96 | one see-through window the looks are drawn into (through DirectComposition, by the renderer). | Native.cs | LookWindow (Place, Show, SetZ, Hide), for Overlay.cs |
| Native.cs | 257 | the Win32 calls the app shell uses (windows, the taskbar, the tray icon, menus, the compositor clock). | nothing | Native (calls, RECT and the other structs, the constants) |
| Overlay.cs | 722 | the see-through windows along the taskbar's inner edge and along the screen's edge it sits on, the frame loop, and what each window draws. | TaskbarTracker.cs, LookWindow.cs, Settings.cs, Wiring.cs (renderer and sound) | OverlayController (Post, Ask, SettingsChanged, Describe), DockBox |
| OverlayColours.cs | 88 | the looks' colours: the chosen ones, their 1.5 s fade, the slow drift that keeps them living, and the mood colours. | Rgb and Palette, the audio bands | SetColours, LivingColours, ApplyMoodColour |
| OverlayDock.cs | 140 | where the boxes round the taskbar's apps group and its tray go, on whichever side the taskbar is. | IconGroupTracker (the icons' span), TaskbarGeometry, Settings (bar size). Gives the frame loop in Overlay.cs: Spot, Side, WatchIcons, LayDock, LayTray | the frame loop in Overlay.cs: Spot, Side, WatchIcons, LayDock, LayTray |
| Palette.cs | 323 | colours: presets, gradients, a custom colour, or the wallpaper's strongest colour. | Settings.cs (the colour mode) | Rgb, Palette, WallpaperColour |
| Program.cs | 76 | a tray app that makes the taskbar's edge move with whatever Windows is playing. | TrayApp.cs, Settings.cs, Wiring.cs | the entry point and AppOptions' values |
| Settings.cs | 211 | settings, kept as JSON in %APPDATA%\Dock Wave\settings.json so they survive a restart. | nothing | Settings.Shared, the look and colour enums, Titles (the menu's names for them) |
| TaskbarTracker.cs | 318 | finds the taskbar (the Windows stand-in for the Dock): where it is, whether it auto-hides, whether it's showing now, and whether a full-screen app is in front. | Native.cs | TaskbarTracker, TaskbarGeometry, TaskbarEdge, Foreground, Simulation (the tests' states) |
| TranslucentTb.cs | 132 | TranslucentTB rides along. | TranslucentTB's own settings file | TranslucentTb.Start, Stop (called by TrayApp.cs) |
| TrayApp.Updates.cs | 83 | the tray app's side of updates: the daily check, "Check for Updates…", the offer and the notification. | Updater.cs (the check, the download and the setup), the tray icon (TrayApp.cs) |  |
| TrayApp.cs | 732 | the tray app: the icon, its menu, the settings it changes, the colours, the status lines and the small status file. | Overlay.cs, Settings.cs, Palette.cs, Cover.cs, Icons.cs, TranslucentTb.cs; updates in TrayApp.Updates.cs | TrayApp, MenuBuilder, MenuTheme, AppOptions |
| Updater.cs | 202 | updates from GitHub. | nothing from the rest of the app (TrayApp.Updates.cs calls it and shows its results). The Mac app follows the same rules (mac/Sources, UpdateRules.swift). The app works fully offline: a check that can't reach GitHub only says so when it was asked for by hand |  |
| Wiring.cs | 105 | where the app gets its renderer and its sound from: the real DockWave.Render and DockWave.Audio parts. | DockWave.Render, DockWave.Audio | Wiring (the surfaces and sound Overlay.cs uses), StubSurface, StubAudio |

## Tools: checks run by hand

| File | Lines | Holds | Needs | Gives |
|---|---|---|---|---|
| AudioProbe/Program.cs | 171 | runs Dock Wave's audio engine for N seconds (default 15) | DockWave.Audio | a console tool only |
| ColourCheck/Program.cs | 55 | tests for the colours picked from a picture, the same ones as the end of the Mac's Tests/main.swift. | DockWave (WallpaperColour.Strongest, Accents, OKColour) | a console tool only |
| RenderCheck/Program.cs | 261 | draws Dock Wave's looks through the Windows renderer (DockWave.Render), for the port check and a live cost check. | DockWave.Render (OffscreenLooks, LooksSurface) | a console tool only |
