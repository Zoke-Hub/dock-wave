# Dock Wave for the Mac

A menu-bar app that makes the Dock move with whatever your Mac is playing: bars or waves beside and inside the Dock,
and along the bottom of the screen in full screen. It listens to your music and video apps only, records nothing, and
works fully offline.

Needs macOS 14.2 or later, on Apple silicon or Intel.

## Build it

Apple's Command Line Tools are enough (`xcode-select --install`); Xcode isn't needed.

| Command | What it does |
|---|---|
| `./build.sh` | Builds `build/Dock Wave.app` for this Mac |
| `./run.sh` | Closes a running copy and opens the new build |
| `./test.sh` | Runs the tests (update rules, colours from a picture, YouTube links) |
| `./make-dmg.sh` | Builds the setup file `build/Dock-Wave-<version>-mac.dmg` for both kinds of Mac and prints its SHA-256 |

`MAP.md` says which file holds what. After changing a file's opening lines, run `python3 make_map.py`.

## A new version

1. In `Resources/Info.plist`, set `CFBundleShortVersionString` (e.g. `0.9.6`) and `CFBundleVersion`
   (major × 10000 + minor × 100 + patch, so `906`).
2. Run `./test.sh` and `./make-dmg.sh`.
3. Put `Dock-Wave-0.9.6-mac.dmg` in the GitHub release tagged `v0.9.6`. The name must be exactly that, or the app won't
   see the update.

## Signing

`build.sh` signs with the certificate the releases are made with, when it is on the Mac. Elsewhere it signs ad-hoc: the
app works, but it won't install release updates by itself, because an update must be signed like the copy it replaces.
Use your own certificate with `SIGN="<its name or SHA-1>" ./build.sh`.

## Testing an update without GitHub

`open "/Applications/Dock Wave.app" --args --update-feed file:///path/to/reply.json` checks that file, shaped like GitHub's
"latest release" reply, for this one launch. `VERSION=0.9.6 ./make-dmg.sh` makes a setup file to offer.
