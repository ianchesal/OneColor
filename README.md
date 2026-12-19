# OneColor

A tray app that does one thing: every RGB light in the PC gets the same steady color, at a brightness you pick. There are no effects and no flashing.

- Left-click the tray icon to open presets, a custom color picker and a brightness slider.
- **Off** (popup button, or *Lights off* in the right-click menu) turns every light off and keeps your color and brightness. Turning back on, picking a color, or moving the slider brings them back.
- Right-click it for device status, *Reapply now*, *Start with Windows* and *Exit*.
- The color is reapplied after sleep and unlock, and when OpenRGB restarts.
- Settings are saved in `%APPDATA%\OneColor\settings.json`.

## How it works

OneColor does not talk to the hardware itself. It drives **OpenRGB**, which runs headless in the background and already supports everything in this PC:

| Light | Controller | OpenRGB access |
|---|---|---|
| Motherboard, plus its 12V RGB and ARGB headers (cooler, fans, strips) | Gigabyte X570 Aorus Ultra (RGB Fusion 2, USB) | Detected |
| RAM (2 sticks) | Crucial Ballistix RGB | Detected (SMBus via PawnIO) |
| GPU logo | ASUS TUF RTX 3090 Gaming OC | Detected (GPU I²C) |
| Case | Cooler Master H500M (USB 2516:1001) | **Not supported** by OpenRGB 1.1 |

For each device, OneColor picks the firmware's own `Static` mode, and falls back to `Direct` only when a device has no Static mode. The firmware stores a Static color, so it survives OpenRGB stopping. It also matters on this PC: in OpenRGB 1.1, `Direct` on the ASUS TUF 3090 and the X570 board drops most of the blue, so white comes out yellow. OneColor pins the hardware brightness to max and dims by scaling the color, so every device dims the same way.

### Color matching

Different devices' LEDs aren't equally strong, so the same RGB value can look different from one device to the next. `ChannelGains` in `settings.json` scales each device's [R, G, B], keyed by part of the device name. Restart OneColor after editing it. Measured on this PC:

- Crucial RAM blue is about twice as strong as the board's: `"Crucial DRAM": [1, 1, 0.5]` (default).
- The ASUS TUF 3090's blue is far weaker, about 3% of the RAM's, even in Static mode. Matching it would make white look yellow and blues dim on everything, so it's deliberately left unmatched. Blue-heavy colors will look dimmer and warmer on the GPU.

The EVGA CPU cooler (Asetek 690LC, USB `2433:B200`) isn't supported by OpenRGB, and Windows has no driver bound to it.

The case fans hang off the H500M case's ARGB hub, which OpenRGB can't drive. To bring them in, connect the hub's ARGB input cable to the board's `D_LED1` header. The board's Static color also drives that header.

## Setup (once)

1. Install OpenRGB 1.1 or later: `winget install OpenRGB.OpenRGB`. Its installer sets up an `OpenRGB` Windows service (automatic start, SYSTEM) and the PawnIO SMBus driver. The service runs the SDK server on `127.0.0.1:6742`, so nothing else needs to start it.
2. If something is wired to the board's addressable headers (`D_LED1` / `D_LED2`), they start at 0 LEDs and get nothing. Open the OpenRGB GUI, select the X570 Aorus Ultra, and use *Resize* to set each header's LED count. The 12V `LED_C1/LED_C2` header needs no setup.
3. Build and run OneColor, then tick **Start with Windows** in its menu.

   ```powershell
   dotnet publish -c Release -o publish
   ```

Uninstall Gigabyte RGB Fusion, Armoury Crate / Aura, and Cooler Master MasterPlus, or at least disable them. They fight over the same controllers.
