<img src="docs/logo.svg" alt="MOTIVE FIX logo" width="96">

# MOTIVE FIX

**A tiny, native Windows app for controlling the Shure MV7+ microphone. No Electron, no installer, no virtual audio driver.**

The official MOTIV Mix app is around 700 MB, is built on Electron, installs a kernel audio driver and only supports Windows 11.
MOTIVE FIX is a single ~50 KB `.exe` that talks to the microphone directly. It runs on Windows 10 and 11.

![MOTIVE FIX screenshot](docs/screenshot.png)

> **Not affiliated with Shure.** Shure, MOTIV and MV7+ are trademarks of Shure Incorporated.
> This is an independent community project that controls hardware you own.

## Features

Everything MOTIV Mix can change on the MV7+:

| Section | Controls |
|---|---|
| Microphone | Mute (big button), Disable Mute Button (touch panel) |
| Gain | Auto-level, manual gain 0 to +36 dB, gain lock |
| Dynamics | Compressor (Off / Light / Med / Heavy), Limiter |
| Monitor Mix | Mic level, playback level |
| Tone | Dark to Bright |
| Reverb | Reverb on Output, Apply to Direct Monitoring, Studio / Plate / Hall, intensity |
| Clean-up | Real-time Denoiser, Popper Stopper, High Pass Filter (Off / 75 Hz / 150 Hz) |
| LEDs | Behavior, brightness, meter colour theme, custom colour |
| Presets | Save and load all settings as a small JSON file |

The app also:

- **stays in sync live**: changes from the mic's touch panel (or any other app) show up immediately;
- **reconnects automatically** when the mic is unplugged and plugged back in;
- stores **nothing on your PC**: all settings live in the microphone itself, so they keep working on any computer, even with the app closed;
- needs **no admin rights**, no drivers and no background service.

## Download

1. Go to [**Releases**](../../releases) and download `MotiveFix.exe`.
2. Run it. That's it.

Windows SmartScreen may warn you the first time because the exe isn't code-signed. Click *More info*, then *Run anyway*.
If you prefer, build it yourself from source (below). It takes a few seconds.

Requirements: Windows 10 or 11 (64-bit). The .NET Framework 4.8 it needs is already part of Windows.

## Supported devices

| Device | USB ID | Status |
|---|---|---|
| Shure MV7+ | `14ED:1019` | ✅ Fully supported (tested on firmware 1.6.0.1) |
| Shure MV7, MV7X, MV6, … | | ❓ Not yet. [Help us add yours!](CONTRIBUTING.md#adding-support-for-another-microphone) |

## Building from source

You need nothing but Windows. Clone the repo and run:

```bat
build.cmd
```

This creates `dist\MotiveFix.exe`. If the [.NET SDK](https://dotnet.microsoft.com/download) is installed it uses `dotnet build`;
otherwise it falls back to the C# compiler built into Windows.

You can also open `MotiveFix.sln` in Visual Studio 2022 or JetBrains Rider, or use the command line:

```bat
dotnet build -c Release
```

## How it works

The MV7+ exposes a vendor-specific USB HID interface next to its normal USB audio interface.
MOTIVE FIX sends small 64-byte HID reports to read and write settings, exactly like the official app does.
Audio itself is untouched and keeps going through Windows' built-in USB audio driver, so it works fine alongside Voicemeeter, OBS, Discord and the rest.

The full protocol is documented in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Contributing

Bug reports, new device support, UI polish and translations are all welcome. See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE)
