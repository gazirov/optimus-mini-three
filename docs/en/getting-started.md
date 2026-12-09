# Build and run

## Requirements

- Windows 11 x64 is the target environment. WPF and WinUSB require Windows.
- Stable **.NET 10 SDK**, not only the runtime. `global.json` requests 10.0.100 and allows newer stable .NET 10 feature bands.
- PowerShell 7 (`pwsh`) for experiment scripts.
- Internet access for the initial NuGet restore.
- Administrator access **only when changing driver bindings**, not ordinarily to run the application.

Install the SDK normally and confirm `dotnet --info`. Do not rely on a development SDK stored under a temporary directory: Windows cleanup can remove parts of it.

## Build and software checks

Run from the repository root:

```powershell
dotnet restore OptimusMini.slnx
dotnet build OptimusMini.slnx
dotnet test OptimusMini.slnx
pwsh -NoProfile -File scripts/test-display-arguments.ps1
dotnet run --project src/OptimusMini.Diagnostic -- --simulate --smoke --latency-ms 0
```

The simulator passes through the real codec, parser and session, but cannot validate USB initialization, OLED health, actual color order, key contacts or electrical timing.

## Console

```powershell
dotnet run --project src/OptimusMini.Diagnostic -- --help
dotnet run --project src/OptimusMini.Diagnostic -- --simulate
```

Interactive commands: `1`/`2`/`3` simulate key events, `P` pings, `I` reads ID, `O`/`F` turn OLEDs on/off, and `Q` exits. `Ctrl+C` cancels. Real transports must be explicitly selected.

Use `--listen-seconds 30` to observe a real display for a fixed interval. With redirected stdin or `--smoke`, the application otherwise finishes after its work and attempts to turn displays off. Immediate darkness at exit is expected, not evidence that a display cannot retain an image.

Exit codes: `0` scenario complete, `1` error, `2` expected injected fault detected, `130` cancellation. Shutdown OFF is best-effort; inspect `CLOSE`/`ERROR` even when the process exits with `0`.

## WPF laboratory

```powershell
dotnet run --project src/OptimusMini.App
```

1. Start with **Имитатор** (Simulator), then **Подключить** (Connect).
2. Wait for `Ready` and the initial image transfer.
3. Use **Нажать в имитаторе** (Simulate press) to exercise key counters.
4. **Картинка…** loads PNG/BMP/JPEG; **Шаблон** restores the pattern.
5. **Передать 3 изображения** uploads the three previews. Editing a preview alone does not transmit it.
6. **OLED вкл. / OLED выкл.** control display power; **Яркость** applies the selected documented value (20/40/60).
7. **Отключить** disconnects. After a fault, disconnect and create a fresh connection rather than retrying commands in the same stream.

The preview is the intended RGB24 image, **not framebuffer readback**.

For hardware, first complete the [driver guide](windows-driver-setup.md) and console check. Then select **WinUSB (HX)** in the transport selector. Normally leave the interface GUID empty; use only the GUID actually published for your device if automatic discovery fails. Test the latest handshake in the console first: the GUI has no controls for the console's experimental synchronization gap/deadline.

Settings are saved only on **Сохранить настройки** (Save settings), under `%LOCALAPPDATA%\OptimusMini\lab-settings.json`. They include RGB image data and transport settings. Startup does not reconnect automatically.

## Script launcher and logs

`scripts/run-lab.ps1` provides `build`, `test`, `app` and `diagnostic` modes. It checks `dotnet` in PATH, then a historical local-development fallback. For another SDK location:

```powershell
pwsh -File scripts/run-lab.ps1 -Mode diagnostic -DotnetPath 'C:\Tools\dotnet\dotnet.exe' --simulate --smoke --latency-ms 0
```

Default logs: `%LOCALAPPDATA%\OptimusMini\Logs\session-*.log`. To keep a console trace in a chosen folder, pass `--trace-dir artifacts/traces`. Each trace is bounded in size; old traces are not automatically deleted.

Logs include TX/RX image bytes, device identifiers, timestamps and local paths. Review them before sharing. Neither logs nor saved settings belong in a public commit.
