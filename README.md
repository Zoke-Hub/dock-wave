# Dock Wave

Dock Wave makes your Dock (Mac) or taskbar (Windows) move with whatever is playing: bars or waves beside and inside it,
in colours you pick or taken from the wallpaper or the cover art. It listens to what your computer plays, records
nothing, and works fully offline. When it's online it checks this repo for new versions once a day.

## Download

Get the setup file for your computer from the [latest release](https://github.com/Zoke-Hub/dock-wave/releases/latest).

### Windows 10 (1809 or later) and 11

1. Download `Dock-Wave-<version>-windows-setup.exe` and open it.
   From 0.9.6 on, the setup file looks here for a newer version first and installs that one; offline, it installs its own.
2. The file isn't code-signed yet, so Windows may say **"Windows protected your PC"**. Click **More info**, then
   **Run anyway**.
3. The setup installs for you only (no administrator password needed) and asks whether to open Dock Wave when you sign
   in. Dock Wave lives in the tray, by the clock: click its icon for the menu.

Uninstall from **Settings → Apps**. Your settings are kept in case you install it again.

### Mac (macOS 14.2 or later)

1. Download `Dock-Wave-<version>-mac.dmg`, open it, and drag Dock Wave into Applications.
2. Open it. The app isn't notarized by Apple, so macOS says **"Dock Wave Not Opened"**. Click **Done** (not Move to
   Trash), then go to **System Settings → Privacy & Security**, scroll down to Dock Wave and click **Open Anyway**.
3. It asks for **Accessibility** (to find the Dock) and **System Audio Recording** (to hear the music). With the cover
   colour it also asks for Automation once per music app, and with some wallpapers, Screen Recording.

## Updates

Both apps check this repo's latest release 10 seconds after they start and then once a day (switch it off in the menu).
When a new version is found, they offer it: **Install now**, **Later**, or **What's new**. Switch on **Install updates
automatically** to skip the question. A download is installed only if its SHA-256 matches the one GitHub lists for the
file. Offline, nothing happens and the app keeps working.

## What's in this repo

| Folder | What it holds |
|---|---|
| `mac/` | The Mac app (Swift). `mac/README.md` says how to build, test and make the dmg. |
| `windows/` | The Windows app (C#, .NET 8). `windows/setup/build-setup.ps1` builds the setup file with Inno Setup 6. |

## Making a release

1. Raise the version: `mac/Resources/Info.plist` (`CFBundleShortVersionString`, and `CFBundleVersion` = major × 10000 +
   minor × 100 + patch) and `windows/src/DockWave/DockWave.csproj` (`<Version>`).
2. Build `Dock-Wave-<version>-mac.dmg` (`mac/make-dmg.sh`, on the Mac that holds the signing certificate) and
   `Dock-Wave-<version>-windows-setup.exe` (`windows/setup/build-setup.ps1`).
3. Make a release tagged `v<version>` with both files, named exactly so. A release with only one of them updates only
   that computer.

## Licence

MIT: see [LICENSE](LICENSE).
