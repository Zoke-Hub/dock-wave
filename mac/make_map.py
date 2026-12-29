#!/usr/bin/env python3
"""Builds MAP.md from the opening comment of each Swift file (what it holds, Needs:, Gives:).
Run after changing a file's header: python3 make_map.py"""
import pathlib

here = pathlib.Path(__file__).parent
src = here / "Sources" / "DockPulse"
# "to change X, open Y": kept here by hand, the rest comes from the headers
CHANGE = [
    ("a look's drawing (waves, bars, rim line, glass)", "Looks.swift"),
    ("when the full-screen or Dock look switches, frame rate, windows", "Overlay.swift"),
    ("the Dock's measured box, magnification, full-screen detection", "DockTracker.swift"),
    ("how sound is heard and split into bands, which apps", "AudioEngine.swift"),
    ("colours: presets, wallpaper, Cover", "Palette.swift, a cover's accents in Accents.swift (+ ColourMode in Settings.swift)"),
    ("a menu item", "main.swift (+ its setting in Settings.swift)"),
    ("updates: what counts as one, when to check", "UpdateRules.swift"),
    ("updates: download, checks, swapping the app, the window", "Updater.swift"),
    ("the setup file, signing, version number", "make-dmg.sh, build.sh, Resources/Info.plist"),
    ("GPU drawing, smoothing, glass blur", "MetalRenderer.swift, Canvas.swift"),
]

rows = []
for f in sorted(src.glob("*.swift")):
    holds, needs, gives = [], "", ""
    for line in f.read_text().splitlines():
        if not line.startswith("//"):
            break
        t = line[2:].strip()
        if t.startswith("Needs:"):
            needs = t[6:].strip()
        elif t.startswith("Gives:"):
            gives = t[6:].strip()
        else:
            holds.append(t)
    what = " ".join(holds).split("·", 1)[-1].strip()
    rows.append((f.name, len(f.read_text().splitlines()), what, needs, gives))

out = ["# Dock Wave · code map", "",
       "Built by `make_map.py` from each file's opening lines; don't edit by hand.",
       "Swift builds all files together, so there is no load order. `./test.sh` tests the update rules, "
       "the picture colours and the YouTube links; the rest is checked by `./build.sh`, `./run.sh` and the status file "
       "`~/Library/Logs/DockPulse-status.txt` (written only after `defaults write com.zoke.dockpulse statusFile -bool true`).", "",
       "| File | Lines | Holds | Needs | Gives |", "|---|---|---|---|---|"]
out += [f"| {n} | {l} | {w} | {nd} | {g} |" for n, l, w, nd, g in rows]
out += ["", "## To change X, open Y", ""] + [f"- {x}: {y}" for x, y in CHANGE] + [""]
(here / "MAP.md").write_text("\n".join(out))
print(f"MAP.md: {len(rows)} files")
