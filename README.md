<div align="center">

# DisplayUnplug

**Turn monitors and TVs off in Windows 11 as if you had pulled the cable, and keep them off.**

[![Latest release](https://img.shields.io/github/v/release/HumBukPL/display-unplug?label=release&color=0078d4&sort=semver)](https://github.com/HumBukPL/display-unplug/releases/latest)
![Windows 11](https://img.shields.io/badge/runs_on-Windows_11-5b8def)
![.NET 10 and WPF](https://img.shields.io/badge/made_with-.NET_10_·_WPF-b07cff)
![No administrator rights](https://img.shields.io/badge/admin_rights-not_needed-7fc98b)
![No network access](https://img.shields.io/badge/network-never_used-d97757)
[![MIT license](https://img.shields.io/badge/license-MIT-8e8e99)](LICENSE)

### [⬇ Download the installer](https://github.com/HumBukPL/display-unplug/releases/latest/download/DisplayUnplug-Setup.exe)

[Portable .exe](https://github.com/HumBukPL/display-unplug/releases/latest/download/DisplayUnplug.exe) · [Small .exe](https://github.com/HumBukPL/display-unplug/releases/latest/download/DisplayUnplug-small.exe) · [All releases](https://github.com/HumBukPL/display-unplug/releases)

![The main window with three active displays and a hidden TV](docs/screenshot.png)

[Why](#why) · [Features](#features) · [Install](#install) · [How to use it](#how-to-use-it) · [Known limitations](#known-limitations) · [Black screen?](#if-your-screen-goes-black) · [Build](#build-from-source) · [License](#license)

</div>

## Why

A TV or monitor that is connected but not in use still takes part in the desktop. Windows moves windows and games onto it, and turns it back on after sleep or when the TV wakes up. DisplayUnplug removes the display from the desktop and hides it again when Windows brings it back.

## Features

- Hide and activate displays. Resolution, refresh rate, HDR and position come back as they were. Color profiles are left to Windows, see [Known limitations](#known-limitations).
- Switch to a single display with one click, e.g. only the TV.
- Save configurations and apply them from the window, the tray or with a shortcut.
- See which sound output Windows uses with each configuration, and which displays support Dolby Vision.
- A guard that keeps hidden displays hidden, also after sleep or a restart of the app.
- Every bigger change goes back by itself after 15 seconds unless you confirm it.
- Light and dark theme and an accent color, from Windows or your own choice.
- No administrator rights, no driver, no network access.

## Requirements

- Windows 11
- A 64-bit PC

Tested on Windows 11 Pro 26H2 (build 26300.10251) with an NVIDIA graphics card. Other Windows 11 versions and AMD or Intel graphics should work but have not been tested.

## Install

| File | What it is | Needs |
|---|---|---|
| [`DisplayUnplug-Setup.exe`](https://github.com/HumBukPL/display-unplug/releases/latest/download/DisplayUnplug-Setup.exe) | **Installer, recommended.** Adds the app to the Start menu and to Windows Settings > Apps | Nothing else |
| [`DisplayUnplug.exe`](https://github.com/HumBukPL/display-unplug/releases/latest/download/DisplayUnplug.exe) | Portable, about 140 MB. Runs without installing | Nothing else |
| [`DisplayUnplug-small.exe`](https://github.com/HumBukPL/display-unplug/releases/latest/download/DisplayUnplug-small.exe) | Portable, about 2 MB. Runs without installing | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |

The installer works for your account only and needs no administrator rights. To update, run a newer one: it closes the app, replaces it and keeps your settings.

Put a portable `.exe` in a folder where it can stay. All three use the same settings, so you can switch between them.

The files are not signed, so SmartScreen may warn you: choose **More info > Run anyway** if you trust them.

## How to use it

- **Hide or activate:** select a display and use the buttons, or right-click it.
- **Configurations:** set up your displays, choose **Save configuration** and give it a name. The `...` menu lets you update it or set a shortcut.
- **Tray:** closing the window keeps the app running in the tray. The guard works only while the app runs, so turn on **Start with Windows** in Settings.
- **Report a problem:** open **Settings > Activity log**, choose **Copy report** and paste it into an issue. The report has no serial numbers and no user name.

## Known limitations

**Windows can mix up color profiles while a display is hidden.** Two displays may share one HDR or ICC profile, and changing it for one changes it for the other.

Windows assigns a profile to an output of the graphics card and uses the first monitor it lists there. A display that is hidden but still connected is listed on every output, in the order in which the displays were connected. If the hidden display was connected first, the others get its profile. This does not depend on how the display is turned off, so DisplayUnplug cannot prevent it. The app never changes color profiles, and the profiles saved for the other displays are not lost.

What helps:

- Change color profiles only while all displays are active.
- Unplug the cable of the hidden display for a few seconds. It should then be listed last, until the other displays reconnect, e.g. after sleep.
- If your monitors have a setting such as **DisplayPort Deep Sleep**, turning it off may keep them from reconnecting after sleep.

## If your screen goes black

1. Wait 15 seconds. An unconfirmed change goes back by itself.
2. Press **Ctrl+Alt+Shift+F12**. It activates every display while the app is running.
3. Press **Win+P**, then the down arrow and Enter, to pick another Windows mode.
4. Press **Win+R** and run `"%LocalAppData%\Programs\DisplayUnplug\DisplayUnplug.exe" --activate-all`, or the path of your portable `.exe`.
5. Restart the PC, or unplug the cable of the display you do not need.

## How it works

The app uses the Windows display configuration API (`QueryDisplayConfig` and `SetDisplayConfig`), like the Settings app. A new layout is applied in one step and then read back. When the result is wrong, the previous layout is restored.

The guard listens to Windows events and does not poll. It tells a display that came back by itself from one you turned on with Win+P, and leaves the second one on.

## Limitations

- DPI scaling and SDR brightness are left to Windows, which normally remembers them.
- At least one display always stays active.
- The guard pauses while the session is locked, remote, or the displays sleep.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then:

```powershell
dotnet build
dotnet test --solution DisplayUnplug.slnx
dotnet run --project src/DisplayUnplug -- --demo
```

`--demo` uses simulated displays and never touches the real ones. In VS Code, install the **C# Dev Kit** extension and open the folder.

Release builds:

```powershell
# Small, needs the .NET 10 Desktop Runtime
dotnet publish src/DisplayUnplug -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=embedded -o artifacts/small

# Full, needs nothing else
dotnet publish src/DisplayUnplug -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o artifacts/full

# Installer with the full build, needs Inno Setup 6
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\DisplayUnplug.iss
```

## Uninstall

1. Choose **Activate all** in the app. Otherwise hidden displays stay off until you turn them on in Windows Settings.
2. Uninstall DisplayUnplug in **Windows Settings > Apps**. It asks whether to delete your settings too.

Without the installer: turn off **Start with Windows**, choose **Exit** in the tray menu, then delete the `.exe`, `%AppData%\DisplayUnplug` and `%LocalAppData%\DisplayUnplug`.

## License

[MIT](LICENSE). Parts of the display code are based on [DisplayConfig](https://github.com/MartinGC94/DisplayConfig), see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
