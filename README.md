# OneColor

[![Test](https://github.com/ianchesal/OneColor/actions/workflows/test.yml/badge.svg)](https://github.com/ianchesal/OneColor/actions/workflows/test.yml)

A tiny Windows tray app that sets every RGB light in your PC to **one steady color**. You pick the color and the brightness. It has no effects, animations, profiles or account, and it doesn't run a pile of background services.

OneColor is a thin front end for [OpenRGB](https://openrgb.org), which does the actual hardware work. That means it supports whatever OpenRGB supports: motherboards, RAM, GPUs, coolers, fans and strips from most vendors.

## Features

- **One color everywhere.** Every detected device gets the same solid color.
- **Brightness slider.** Dims by scaling the color, so every device dims the same way.
- **Off switch.** Turns everything off and remembers your color and brightness for when you turn it back on.
- **Presets and a custom color picker.**
- **Stays applied.** OneColor reapplies the color after sleep or unlock, when OpenRGB restarts, and when devices appear or disappear.
- **Per-device color correction.** Corrects for LEDs that aren't equally strong, so one color looks the same on every device.
- **Small.** A single small exe with no dependencies beyond .NET and OpenRGB.

## Requirements

- Windows 10 or 11
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (the SDK, if you're building from source)
- [OpenRGB](https://openrgb.org) 1.1 or later, with its SDK server running (the default with the Windows installer)

## Installation

### 1. Install OpenRGB

```powershell
winget install OpenRGB.OpenRGB
```

The OpenRGB 1.1 installer sets up:

- an **`OpenRGB` Windows service** that starts automatically and runs the SDK server on `127.0.0.1:6742`. OneColor talks to this, so nothing else needs to be started.
- the **PawnIO** SMBus driver, which OpenRGB needs to reach RAM and most GPUs.

Open the OpenRGB window once to check that it detected your devices.

**Addressable RGB headers:** motherboard ARGB headers (for example `D_LED1` and `D_LED2` on Gigabyte boards) start with 0 LEDs configured. OneColor uses each device's Static mode, and on most boards Static colors the whole header no matter how many LEDs are configured. If a header stays dark, select the board in OpenRGB and use *Resize* to set the header's LED count.

### 2. Get OneColor

**Download:** grab `OneColor.exe` from the [latest release](https://github.com/ianchesal/OneColor/releases/latest) and put it wherever you like. It's a single file. It needs the .NET 10 Desktop Runtime:

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
```

The exe isn't code-signed, so Windows SmartScreen may warn the first time you run it. Choose *More info → Run anyway*.

**Or build it yourself:**

```powershell
git clone https://github.com/ianchesal/OneColor.git
cd OneColor
dotnet publish OneColor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Then run `OneColor.exe`. A colored dot shows up in the system tray. Tick **Start with Windows** in its right-click menu to have it start at login.

### 3. Remove the other RGB software

Uninstall or disable vendor RGB tools such as Armoury Crate / Aura, Gigabyte RGB Fusion / Control Center, MSI Mystic Light, iCUE, SignalRGB and Cooler Master MasterPlus. They fight with OpenRGB over the same controllers.

## Usage

| Action | What it does |
|---|---|
| **Left-click** the tray dot | Opens the panel: color presets, *Custom color…*, *Off* / *Turn on*, and the brightness slider |
| **Right-click** the tray dot | Shows device status and the *Lights off*, *Reapply now*, *Start with Windows* and *Exit* items |
| **Devices** submenu | Lists each device with the mode it's in and its LED count, or why it was skipped |
| **Start with Windows** | Adds or removes OneColor from your login startup (`HKCU\...\Run`) |

The tray dot shows your current color, or a hollow ring when the lights are off.

When you exit OneColor, the lights keep their color. Static mode is stored in each device's firmware.

## Configuration

Settings live in `%APPDATA%\OneColor\settings.json` and save automatically. You only need to edit the file to change color correction or the server address. Restart OneColor after editing it.

```json
{
  "Color": "#0000FF",
  "Brightness": 100,
  "Off": false,
  "Host": "127.0.0.1",
  "Port": 6742,
  "ChannelGains": {
    "Crucial DRAM": [1.0, 1.0, 0.5]
  }
}
```

| Key | Meaning |
|---|---|
| `Color` | Base color, `#RRGGBB` |
| `Brightness` | 0–100 |
| `Off` | `true` turns everything off; `Color` and `Brightness` are kept |
| `Host`, `Port` | OpenRGB SDK server address |
| `ChannelGains` | Per-device color correction (see below) |

### Color matching

LEDs from different vendors aren't equally strong. The same RGB value can look noticeably different on the RAM than on the GPU, and the blue channel varies the most. `ChannelGains` scales each device's red, green and blue before the color is sent:

- **Key:** any part of the device name as OpenRGB reports it (shown in the *Devices* menu), case-insensitive. The first matching key wins.
- **Value:** `[R, G, B]` multipliers. A device with no matching key gets `[1, 1, 1]`.

To tune it, pick a pure primary (for example blue) and compare devices side by side. Then turn down the channel on the brighter device until they match. The default (`"Crucial DRAM": [1, 1, 0.5]`) was measured on Crucial Ballistix RGB RAM next to a Gigabyte X570 Aorus Ultra.

You can only turn a channel down. If one device's channel is much weaker than the rest, matching everything to it dims that color everywhere. It's often better to leave that one device unmatched.

## How it works

```
 tray UI ──► LightApplier (background thread) ──► OpenRgbClient ──TCP──► OpenRGB service ──► hardware
```

- **`OpenRgbClient`** is a small, dependency-free implementation of the [OpenRGB SDK network protocol](https://gitlab.com/CalcProgrammer1/OpenRGB/-/wikis/OpenRGB-SDK-Documentation). It negotiates protocol version 3 and handles device descriptions, mode updates and LED updates.
- **`LightApplier`** owns the connection on a background thread. Rapid changes, like dragging the slider, collapse into the latest value. It reconnects when OpenRGB goes away, and polls every 30 s to catch restarts and device changes.
- **Mode selection.** For each device, OneColor picks:
  1. `Static`, if it can take a color,
  2. otherwise `Direct`,
  3. otherwise `Custom`,
  4. otherwise any mode that isn't animated and can take a color.

  Devices with none of these are skipped. Static goes first because the device's own firmware holds the color, so it persists without OpenRGB. It also avoids a problem seen with OpenRGB 1.1, where `Direct` mode on some controllers loses most of the blue channel.
- **Brightness.** Hardware brightness is pinned at maximum, and OneColor dims by scaling the RGB values. Devices that do have a brightness control all handle it differently, and devices without one can only be dimmed this way, so scaling makes every device dim the same.

## Tested hardware

| Device | Controller | Status |
|---|---|---|
| Gigabyte X570 Aorus Ultra (onboard LEDs, RGB and ARGB headers) | RGB Fusion 2 (ITE 8297, USB) | ✅ Works (Static mode) |
| Crucial Ballistix RGB DDR4 | SMBus via PawnIO | ✅ Works |
| ASUS TUF RTX 3090 Gaming OC | ENE, GPU I²C | ✅ Works (blue channel is physically weak; see [Color matching](#color-matching)) |
| Cooler Master H500M case ARGB hub | USB `2516:1001` | ❌ Not supported by OpenRGB 1.1 |
| EVGA CLC liquid cooler (Asetek 690LC) | USB `2433:B200` | ❌ Not supported by OpenRGB 1.1 |

Anything else OpenRGB supports should work as well. Reports for other hardware are welcome.

## Troubleshooting

- **The tooltip says "Waiting for OpenRGB server…".** Check that the `OpenRGB` service is running (`Get-Service OpenRGB`) and listening on port 6742. If you run OpenRGB yourself instead of as a service, start it with `--server`.
- **A device is missing.** If OpenRGB doesn't list it, OneColor can't control it. RAM and GPUs need OpenRGB to run with admin rights (the service does) and the PawnIO driver installed.
- **A device shows "0 LEDs" in the Devices menu.** Resize its zones once in the OpenRGB window.
- **Colors are wrong or flicker back.** Some other RGB software is probably still running. See [step 3 of Installation](#3-remove-the-other-rgb-software).
- **One device's colors look off next to the others.** See [Color matching](#color-matching).

## Development

```powershell
dotnet build OneColor.csproj
dotnet test tests/OneColor.Tests
```

The app is at the top level of the repository. The tests in `tests/OneColor.Tests` use xUnit, and run the protocol client and `LightApplier` against a fake OpenRGB server that speaks the real wire protocol, so they don't need hardware or OpenRGB. GitHub Actions runs the build and tests on every push and pull request (`.github/workflows/test.yml`).

Run your everyday copy from `publish\`, not `bin\`. While OneColor runs, Windows locks its exe, so builds into the folder it's running from would fail.

### Releasing

Push a version tag:

```powershell
git tag v1.2.3
git push origin v1.2.3
```

`.github/workflows/release.yml` runs the tests, builds the single-file exe with that version number, and publishes a GitHub release with the exe, its SHA256 and generated notes. A tag with a suffix, like `v1.2.3-beta.1`, is published as a prerelease.

To try the build without publishing, run the *Release* workflow by hand from the Actions tab. It attaches the exe to the run instead.

## License

[MIT](LICENSE) © 2026 Ian Chesal
