# Razer Battery Tray

**See your Razer wireless mouse battery percentage in the Windows taskbar, all the time.**

Razer Battery Tray is a tiny, open-source Windows system tray app that shows the battery level of a Razer wireless mouse as a live number next to the clock. It talks to the mouse directly over HID, so it works with or without Razer Synapse running, uses no background services, and has zero dependencies.

<p align="center">
  <img src="docs/taskbar.png" alt="Razer mouse battery percentage shown in the Windows 11 taskbar tray, dark and light theme" width="600">
</p>

## Features

- **Battery percentage in the tray.** A crisp number you can read at a glance, drawn pixel by pixel for 100% scaling (16 px tray icons).
- **Two styles.** *Number + bar* (digits with a level bar underneath) or *Color badge*. Switch from the right-click menu.
- **Color-coded state.** Green above 50%, orange 21–50%, red at 20% and below, blue while charging, gray when the mouse is asleep.
- **Low battery notification** at 15%.
- **Follows your theme.** Adapts to light and dark taskbars automatically.
- **Start with Windows** option.
- **Built-in diagnostics** window that shows every Razer HID interface and how it responds. Useful for bug reports.
- **Lightweight and private.** Single exe, no installer, no network access, no telemetry, no admin rights. Reads the battery once a minute (left-click to refresh).

## Screenshots

<p align="center">
  <img src="docs/tray-styles.png" alt="Razer Battery Tray icon styles: number with level bar and color badge, in good, medium, low, charging and asleep states" width="800">
</p>

## Download and build

There is nothing to install. Windows already ships the C# compiler this project needs.

1. Download or clone this repository.
2. Double-click **`build.bat`**. It compiles `RazerBatteryTray.exe` using the .NET Framework 4.x compiler that comes with Windows 10 and 11.
3. Run **`RazerBatteryTray.exe`**. The battery percentage appears in the tray.

> **Tip:** Windows 11 hides new tray icons under the **^** arrow. Drag the icon onto the taskbar, or turn it on in *Settings > Personalization > Taskbar > Other system tray icons*.

Move the exe to a permanent folder before enabling *Start with Windows*, because the startup entry points to the exe's location.

## Usage

| Action | What it does |
|---|---|
| Hover | Shows the mouse name and battery level, e.g. `Razer Viper V3 HyperSpeed: 78%` |
| Left-click | Refreshes immediately |
| Right-click > **Style** | Switches between *Number + bar* and *Color badge* (remembered) |
| Right-click > **Start with Windows** | Adds or removes the app from startup |
| Right-click > **Diagnostics** | Shows a copyable report of all Razer HID interfaces |

## Supported devices

Tested with the **Razer Viper V3 HyperSpeed**. It should work with other Razer wireless mice and HyperSpeed dongles that use Razer's standard HID protocol (DeathAdder, Basilisk, Viper, Naga, Orochi, Cobra and others). The app automatically finds the control interface and tries the known transaction IDs (`0x1F`, `0x3F`, `0xFF`, `0x9F`).

If your mouse isn't detected, open **Diagnostics**, click **Copy to clipboard**, and paste the report into a new issue.

## How it works

Razer devices accept 90-byte HID feature reports (the same protocol documented by [OpenRazer](https://github.com/openrazer/openrazer)). The app sends two read-only commands:

| Command | Class | ID | Result |
|---|---|---|---|
| Get battery level | `0x07` | `0x80` | `arguments[1]`, 0–255 |
| Get charging status | `0x07` | `0x84` | `arguments[1]`, 1 = charging |

These are "get" commands only, so no mouse setting is ever changed. Everything is in a single C# file (`RazerBatteryTray.cs`) using plain Win32 APIs (`hid.dll`, `setupapi.dll`) and WinForms, with no NuGet packages or third-party code.

## Privacy and safety

- No network access, no telemetry, no files written.
- Registry writes are limited to `HKCU`: the startup entry (only if you enable it) and the chosen icon style.
- No admin rights required.

## FAQ

**How do I see my Razer mouse battery level on Windows without opening Synapse?**
Run Razer Battery Tray. The percentage stays visible in the taskbar tray.

**Does it work with Razer Synapse running?**
Yes. Both can run at the same time.

**Does it work on Windows 10?**
Yes. Windows 10 and Windows 11 both include the required .NET Framework 4.x.

**Why build from source instead of downloading an exe?**
So you can see exactly what runs on your machine. The whole app is one readable C# file.

## License

[MIT](LICENSE)

*Razer is a trademark of Razer Inc. This project is not affiliated with, endorsed by, or sponsored by Razer Inc.*
