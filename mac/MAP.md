# Dock Wave · code map

Built by `make_map.py` from each file's opening lines; don't edit by hand.
Swift builds all files together, so there is no load order. `./test.sh` tests the update rules, the picture colours and the YouTube links; the rest is checked by `./build.sh`, `./run.sh` and the status file `~/Library/Logs/DockPulse-status.txt` (written only after `defaults write com.zoke.dockpulse statusFile -bool true`).

| File | Lines | Holds | Needs | Gives |
|---|---|---|---|---|
| Accents.swift | 101 | the accent colours of a cover: vivid ones with a real place in the picture, not skin tones or small logos. | Palette (hex colours). | Palette.accents, OKColour (colours by lightness, vividness and hue). |
| AudioEngine.swift | 318 | listens to music and video apps through Core Audio process taps (sound only, never the screen) and turns it into frequency bands. | Settings (sensitivity, which apps it reacts to), System Audio Recording permission. | AudioEngine (bands, loudness, notes, status). |
| Canvas.swift | 350 | a small 2D canvas that records shapes for the Metal renderer. It mirrors the parts of the HTML canvas the looks were written for (transforms, global alpha, additive "lighter" light, linear and radial gradients, round-cornered clips, round-capped strokes), so the looks could be ported line for line and keep their exact maths. Shapes are tessellated here, on the CPU, into device-pixel triangles; the GPU fills them, works out the gradients per pixel and blends the light. | nothing outside itself. | Canvas, CanvasList (a frame's recorded shapes) and the GPU structs MetalRenderer reads. |
| DockTracker.swift | 225 | finds the Dock's outline and its icons (Accessibility API) and whether it is showing. | Accessibility permission. | DockTracker, DockGeometry (place, icons, showing, front app full screen, Dock moving), DockEdge. |
| Looks.swift | 560 | the looks, ported line for line from the drawing code of the design stills, so they keep their exact maths. Everything is drawn in "still space": the stills' units (a 47 pt Dock), top-left origin, the Dock lying along the bottom of the screen. Only three things come from outside: the live sound, the time, and the real Dock's size and place. | Canvas (draws into it), FrameState filled by Overlay. | Looks (one frame of every look), FrameState, Switches. |
| MetalRenderer.swift | 267 | draws the looks with Metal, straight on the graphics chip (no web page, no helper processes). Canvas.swift records each frame's shapes; this file turns them into GPU passes: one half-size pass per glass picture, then the main pass into the window, 4× multisampled for smooth edges. | Canvas (the recorded shapes), Looks (draws each frame). | MetalEngine, LooksView (the view each overlay window shows). |
| Overlay.swift | 380 | the see-through windows over the Dock and along the screen's bottom edge, and what each draws. The Dock's place is kept in "Dock-local" space: x runs along the Dock, y points away from the screen edge (a side Dock just rotates that space); Looks.swift draws in it. | AudioEngine, DockGeometry from DockTracker, Looks, LooksView, Settings. | OverlayController (windows, full-screen switching, colours, frame rate). |
| Palette.swift | 340 | colours: the presets and gradients, and the colours read from the wallpaper or the playing cover. | Accents (a cover's colours), Settings (which colour is chosen), Screen Recording for a shuffling wallpaper, Automation for Cover. | Palette (presets, gradients, strongest), WallpaperColour, CoverColour. |
| Settings.swift | 128 | settings, saved in UserDefaults so they survive a restart. | nothing outside itself. | Settings.shared, the look and colour choices (Style, BarLook, WaveLook, ColourMode...), NSColor hex. |
| UpdateRules.swift | 69 | the rules for updates: comparing versions, reading GitHub's reply, and when a check is due. | nothing outside itself (no network, no windows), so Tests/ can run it on its own. | Version, Release, UpdateRules, UpdateProblem. |
| Updater.swift | 266 | updates from GitHub: checks, offers, downloads, verifies, and swaps in the new version. | UpdateRules, Settings (the two update switches, the last check), hdiutil and ditto. | Updater (start, checkByHand, versionText). |
| main.swift | 356 | menu-bar app that makes the Dock move with whatever the Mac is playing. | every other file (it starts and joins them). | the app itself: the menu, the status file, start-up and switching on and off. |

## To change X, open Y

- a look's drawing (waves, bars, rim line, glass): Looks.swift
- when the full-screen or Dock look switches, frame rate, windows: Overlay.swift
- the Dock's measured box, magnification, full-screen detection: DockTracker.swift
- how sound is heard and split into bands, which apps: AudioEngine.swift
- colours: presets, wallpaper, Cover: Palette.swift, a cover's accents in Accents.swift (+ ColourMode in Settings.swift)
- a menu item: main.swift (+ its setting in Settings.swift)
- updates: what counts as one, when to check: UpdateRules.swift
- updates: download, checks, swapping the app, the window: Updater.swift
- the setup file, signing, version number: make-dmg.sh, build.sh, Resources/Info.plist
- GPU drawing, smoothing, glass blur: MetalRenderer.swift, Canvas.swift
