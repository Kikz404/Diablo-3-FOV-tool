# Diablo 3 FOV Tool

Raises Diablo III's camera zoom-out limit (a wider field of view) on Windows.

D3Fov finds the camera zoom value in the running game and writes your chosen zoom to it.
It runs in the system tray and has a small settings window.

## Requirements

- Windows 10/11 (64-bit) with the built-in .NET Framework 4 (no extra install needed)
- Diablo III (64-bit client)

## Install

1. Download or clone this repository.
2. Double-click **`Setup.bat`**. It compiles `D3Fov.cs` with the .NET compiler that ships with Windows,
   creates a desktop shortcut and starts the tool.

## First-time setup (once)

1. Start Diablo III and enter a game.
2. Press **F7** while Diablo is the focused window.
3. Don't touch the mouse for about 30 seconds. The tool scrolls the camera in and out by itself,
   locates the zoom value and saves how to find it again.

On every later launch it finds the zoom value automatically, so there is nothing to press.

## Hotkeys

They only work while Diablo III is the focused window.

| Key | Action |
|-----|--------|
| F6 | Zoom further out |
| F5 | Zoom closer |
| F7 | Turn on/off (hold for 2 seconds to redo the setup) |

Hotkeys and values can be changed in `settings.ini`, in the settings window,
or through the tray icon menu (right-click, then "Reload settings").

## Settings (`settings.ini`)

- `Zoom`: the value written into the camera. Fully zoomed in is 0.5 and the normal zoom-out limit is 0.
  Lower values go further out (for example -1 or -2).
- `Step`: how much one F5/F6 press changes the zoom.
- `Enabled`: `true` or `false`.
- `SetupAddress`: optional. Paste a zoom address found with Cheat Engine and the tool sets itself up from it.

## Troubleshooting

- **"can't open Diablo - run D3Fov as administrator"**: right-click `D3Fov.exe` and choose *Run as administrator*.
  If Diablo itself runs as administrator, D3Fov must too.
- **Nothing happens after F7**: Diablo must be the focused window and you must be in a game, not the menu.
  Leave the mouse alone while the setup runs (about 30 seconds).
- **The zoom stopped working after a game patch**: hold F7 for 2 seconds to redo the setup.
- **Close or restart the tool**: right-click the tray icon. Running `Setup.bat` again also restarts it.
- **Build failed**: `Setup.bat` shows `build.log`. It needs the .NET Framework 4 compiler (`csc.exe`) that ships with Windows.

## Download without compiling

Prebuilt `D3Fov.exe` files are attached to each [release](../../releases).
Keep `settings.ini` next to the exe.

## Notes

- The tool reads and writes Diablo III's memory. Use it at your own risk, and not on accounts you can't afford to lose.
- Not affiliated with or endorsed by Blizzard Entertainment.
- `camera.txt`, `log.txt`, `status.txt` and `D3Fov.exe` are created locally and are not part of the repository.

## License

[MIT](LICENSE)
