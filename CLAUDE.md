# CLAUDE.md

Notes for Claude Code (and anyone else) working on MOTIVE FIX. Read CONTRIBUTING.md and docs/PROTOCOL.md for the full picture.

## What this is

A native Windows control app for the Shure MV7+ microphone: a .NET Framework 4.8 WinForms app, a single ~50 KB exe,
no runtime dependencies. It replaces the official Electron app "MOTIV Mix" for changing mic settings.

## Build and run

```bat
build.cmd            :: dotnet build if the SDK exists, otherwise the csc.exe built into Windows
build.cmd legacy     :: force the built-in C# 5 compiler (CI runs this too)
dist\MotiveFix.exe
```

## Hard rules

- **C# 5 syntax only.** `build.cmd legacy` uses the compiler built into Windows. No `$"..."`, `?.`, `nameof`, `out var`,
  expression-bodied members, tuples, or `is` patterns. Always run `build.cmd legacy` after changing code.
- **No NuGet or runtime dependencies.** P/Invoke to hid.dll/setupapi/kernel32 is how device access works.
- **Never write to the mic without a user action.** Reads are harmless; writes change settings stored on the device.
- **Threading:** controls are touched only on the UI thread (`UI(...)` → `BeginInvoke`). HID I/O runs only on the
  worker thread (MainForm) or the reader thread (Mv7Device).
- **Never commit device serial numbers, USB captures or personal presets.** The status bar shows the serial, so
  blank it in screenshots.

## Protocol gotchas (learned the hard way)

- Every set must be followed by the short status request (`70 05 01 00 00`), and **the next set must wait for the
  mic's op `09` reply**. Without waiting, the mic silently drops sets: a fast slider drag ended on the wrong value.
  `Mv7Device.Set()` handles this; keep it that way.
- The mic broadcasts op `04` notifications for every change, including our own writes. `MainForm.OnReported` ignores
  stale echoes for 600 ms after a local write, so the UI doesn't jump back during drags.
- Replies (op `03`) are matched to requests by address only.
- `led-brightness` values are 3..6, not 0..3. `mute-button` = 1 means the touch-panel button is *enabled*; the UI shows
  the inverse ("Disable Mute Button").

## Testing

There's no simulator; testing needs a real MV7+.

- To see the whole window without scrolling, compile a small harness with the sources that creates `MainForm`
  off-screen, waits ~4 s for it to connect, then `DrawToBitmap`s the header, content and footer panels.
  That's how `docs/screenshot.png` was made.
- To check writes, read values back with a second HID client (the device allows several at once) and compare.
- Put back any settings you changed while testing.

## Releases

Bump the version in `src/MotiveFix/Properties/AssemblyInfo.cs` and `app.manifest`, update `CHANGELOG.md`, then push a tag `vX.Y.Z`.
The Release workflow attaches `MotiveFix.exe` and a `.sha256`. If GitHub Actions isn't available, build locally and run
`gh release create vX.Y.Z dist/MotiveFix.exe dist/MotiveFix.exe.sha256 --title "MOTIVE FIX X.Y.Z" --notes-file <notes>`.

## Ideas not done yet

- Support more Shure mics (MV7, MV7X, MV6, …): make `Mv7Device.PidMv7Plus` a device table with per-device settings.
- Identify the unknown addresses listed in docs/PROTOCOL.md.
- Optional tray icon with a quick mute toggle.
