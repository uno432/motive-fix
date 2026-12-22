# Contributing to MOTIVE FIX

Thanks for helping! This project is deliberately small, so it's easy to find your way around.

## Quick start

```bat
git clone https://github.com/uno432/motive-fix.git
cd motive-fix
build.cmd
dist\MotiveFix.exe
```

Any of these work for development:

- **Visual Studio 2022** (".NET desktop development" workload): open `MotiveFix.sln` and press F5.
- **JetBrains Rider** or **VS Code** with the C# extension, plus the [.NET SDK](https://dotnet.microsoft.com/download).
- **Nothing installed at all**: `build.cmd` falls back to the C# compiler that ships with Windows.

## Project layout

```
src/MotiveFix/
  Program.cs       entry point (single instance, DPI awareness)
  MainForm.cs      the window: layout, connect/reconnect worker, live sync, presets
  Controls.cs      owner-drawn dark controls: ToggleSwitch, Segmented, Slider
  Settings.cs      the settings map: name, address, encoding for every setting
  Mv7Device.cs     USB HID transport + protocol (framing, CRC, get/set, notifications)
  app.ico          app icon (exe, title bar, taskbar)
docs/
  PROTOCOL.md      everything known about the MV7+ control protocol
  logo.svg         the logo as a vector file
```

### How a setting flows

1. `Settings.cs` describes the setting (address, kind and value range).
2. `MainForm.BuildContent()` creates a row for it (`Toggle`, `SegmentRow`, `SliderRow` or `ColorRow`).
3. When the user changes the control, `Send()` queues the new value. The worker thread writes it with `Mv7Device.Set()`, which waits for the mic to confirm it.
4. When the mic reports a value (touch panel, another app, or our own write), `OnReported()` updates the control.

## Adding a setting

1. Find its address and encoding (see [Mapping unknown settings](#mapping-unknown-settings)).
2. Add a `Setting` to `Settings.cs`, add it to `Settings.All`, and give it a preset name in `kebab-case`.
3. Add a row in `MainForm.BuildContent()`.
4. Document it in the table in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Mapping unknown settings

The mic announces every change with a *notification* (op `04`, see the protocol doc).
The easiest way to find an address is to change the setting somewhere else and watch what the mic announces:

- Change it in the official MOTIV Mix app, or on the mic's touch panel.
- Capture the USB traffic with [Wireshark](https://www.wireshark.org/) + [USBPcap](https://desowin.org/usbpcap/) and look for 64-byte HID reports starting with `01 nn 11 22`.
- Decode them with the frame layout in [docs/PROTOCOL.md](docs/PROTOCOL.md).

When you report a new setting, please include the address, the values you saw and what each one means in the official app.

## Adding support for another microphone

Other Shure USB mics (MV7, MV7X, MV6, MV7i, …) probably speak a very similar protocol.
To add one:

1. Open a **Device support** issue with the mic's USB VID:PID. Find it in Device Manager under *Details*, then *Hardware Ids*.
2. Note which HID collection has usage page `0xFF01` (see `Mv7Device.FindControlPath`).
3. Capture a session of the official app changing settings (see above) and attach it, or the decoded addresses.

The code currently hard-codes the MV7+ PID in `Mv7Device.PidMv7Plus`. Supporting several devices means turning that into a small table of device IDs, plus a per-device settings list. PRs for that are very welcome.

## Coding guidelines

- Keep it **dependency-free**: no NuGet packages at runtime. The whole app should stay one small exe.
- Target **.NET Framework 4.8 / C# 5-compatible syntax**, so `build.cmd` keeps working with the compiler built into Windows. That means no string interpolation `$"..."`, no `?.`, no `nameof`, no `out var`. CI checks this.
- UI updates happen **only on the UI thread** (`UI(...)` / `BeginInvoke`). Device I/O happens **only on the worker or reader thread**.
- Never write to the mic without a user action. Reading is always safe; writing changes stored settings.
- Formatting follows `.editorconfig` (4 spaces, braces on new lines).

## Testing your change

There's no hardware simulator yet, so please test on a real device and tick the checklist in the pull request template:

- The app connects on start and shows the mic's real values.
- Changing a control changes the mic, and it survives an app restart.
- Changing the setting on the mic (touch panel or official app) updates the app live.
- Unplugging and replugging the mic reconnects within a few seconds.

## Making a release (maintainers)

1. Bump the version in `src/MotiveFix/Properties/AssemblyInfo.cs` and `src/MotiveFix/app.manifest`.
2. Add a short entry to `CHANGELOG.md`.
3. Commit, then tag and push:
   ```bat
   git tag v0.2.0
   git push origin v0.2.0
   ```
4. The **Release** workflow builds `MotiveFix.exe` and publishes a GitHub release with it attached.

## Code of conduct

Be kind and constructive. Assume good intent, help newcomers, and keep discussions about the code.
Maintainers may remove comments or contributors that make the project unpleasant for others.
