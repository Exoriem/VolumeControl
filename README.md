# VolumeControl

A volume mixer for Windows with a limiter that turns down sounds that are too loud. Use it to set the volume of every app separately, send apps to different speakers or headphones, and hear quiet sounds such as footsteps in a game without being hit by loud shots.

## Download and run

1. Download `VolumeControl.exe` from the [latest release](https://github.com/Exoriem/VolumeControl/releases/latest).
2. Run the file from any folder. The .NET 10 runtime is included.

Requires 64-bit Windows 10 or 11. The file is not digitally signed, so Windows may show a warning on the first start. Choose **More info → Run anyway**.

**To update**, close the program (right-click its icon → **Quit VolumeControl**) and replace the file. Your settings stay.

## How to use it

The program lives next to the clock:

- **left click** opens the mixer
- **middle click** mutes or unmutes the system
- **right click** opens the menu
- **mouse wheel** over the icon changes the volume

In the mixer, drag a slider, turn the mouse wheel over it, or click the number and type a value. While the mixer is open, the wheel changes the system volume anywhere on the screen until you click somewhere else. Over an app's slider it changes that app.

**To limit loud sounds**, turn on **Limit** for one app or **Limit everything** for the whole system and drag the yellow marker. 20 means: never louder than at system volume 20. Then turn the volume up so that quiet sounds are easy to hear.

If the icon is hidden, drag it from under the **^** arrow to the taskbar.

## Features

- **Mixer**: system volume, volume and mute for every app, and quick change of the output device
- **Separate device for an app**: for example a game on headphones and music on speakers (the **…** menu next to the app)
- **Limiter**: for one app or for everything, with instant, fast, normal or slow recovery after a loud sound
- **Mute in the background**: an app goes silent while its window is not active
- **Tray icon**: can replace the Windows volume icon; its waves turn yellow while the limiter is working
- **Keyboard shortcuts**: open the mixer, turn the limit on or off, mute the active window or change its volume, also in games
- **Settings**: English or Polish interface and starting with Windows

## How the limiter works

- About every 4 ms the program reads the level of each app and turns down only the one that goes over the limit. It does not touch the system volume.
- It reacts in about 12 ms, so the very beginning of a loud sound still gets through.
- When the program closes, all apps return to their own volume. After a crash this happens at the next start.

## Experimental Windows 11 speaker replacement

On Windows 11 x64, enabling **Replace the Windows volume icon** loads a bundled XAML diagnostics module into Windows Explorer. The app extracts the module to `%LOCALAPPDATA%\VolumeControl\Modules`. It targets the speaker in Quick Settings on the primary taskbar. No Windhawk installation is required. The Windows 10 path remains unchanged.

To test, toggle replacement, check that the speaker disappears and network and battery remain usable, then quit VolumeControl and check that the speaker returns. The module stays loaded until Explorer exits. Windows updates or other XAML tools can interfere. If the taskbar misbehaves, quit VolumeControl and restart Windows Explorer from Task Manager.

## Build from source

Run `build.ps1` from an x64 Visual Studio developer PowerShell with MSVC, the Windows SDK and the .NET 10 SDK installed. The output is `dist\VolumeControl.exe`.

- `src\Audio\`: Windows audio sessions and devices (`AudioEngine.cs`), limiter (`Limiter.cs`), Core Audio (`CoreAudio.cs`)
- `src\Shell\`: tray icon, keyboard shortcuts, starting with Windows
- `src\UI\`: window, sliders, meters and colors
- `src\Loc.cs`: English and Polish texts

Command line: `--tray` starts without a window and `--quit` closes the running program. Settings and the log are in `%APPDATA%\VolumeControl`; the `VOLUMECONTROL_DATA` variable points to another folder, for example for tests.

---

Made by [Exoriem](https://github.com/Exoriem)
