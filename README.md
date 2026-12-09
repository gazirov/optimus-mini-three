# Optimus mini three · Windows 11 laboratory

An independent C#/.NET 10 application and diagnostic toolkit for the **Optimus mini three**: three physical keys with 96 × 96 OLED displays.

The goal is to preserve the communication work for owners of surviving hardware. This is a **research prototype, not a finished replacement for the original configurator**. It does not depend on the old x86 DLL.

## Status — read before connecting

- USB communication through **WinUSB + PL2303HX**, command acknowledgements and physical key events were observed on real hardware.
- Image rows, power, brightness and show commands were acknowledged. **A complete, correct image has not been demonstrated on the available keyboards.**
- Two keyboards were tested. One showed faint greenish edge lines on screens 1 and 2 for green/white images; no full image was visible. The owner suspects aged/degraded OLEDs, but panel failure, display power faults and initialization differences have **not** been conclusively distinguished.
- The latest connection code requires a device-ID response to verify packet alignment. This revision is tested in software but **has not yet been validated on physical hardware**.

An ACK confirms a protocol response, not a healthy OLED. Please do not interpret a successful test or the WPF preview as proof of physical display operation.

## Start here

1. [Build and run](docs/en/getting-started.md) — prerequisites, simulator, console and WPF.
2. **[Driver installation and complete connection guide](docs/en/windows-driver-setup.md)** — identify the keyboard, back up the old binding, install WinUSB using Zadig, test, and restore Prolific.
3. [Diagnostics and hardware findings](docs/en/diagnostics.md) — colors, brightness, repeated uploads, troubleshooting and useful reports.
4. [Protocol and transport notes](docs/en/protocol.md) — framing, color packing, synchronization and limitations.
5. [Development and contributions](docs/en/development.md) — layout, tests and safe changes.

## Quick start without hardware

Requirements: **Windows 11 x64**, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows) for the scripts. NuGet access is needed for the first restore.

```powershell
git clone https://github.com/gazirov/optimus-mini-three.git
cd optimus-mini-three
dotnet build OptimusMini.slnx
dotnet test OptimusMini.slnx
dotnet run --project src/OptimusMini.Diagnostic -- --simulate --smoke --latency-ms 0
dotnet run --project src/OptimusMini.App
```

The GUI initially uses the simulator and never connects automatically. Its current labels are in Russian; the English guide includes the main button translations. The diagnostic console and experiment prompts are in English.

## First real-device check

**Install and verify the correct driver first.** Do not bind WinUSB to a random PL2303 adapter.

```powershell
dotnet run --project src/OptimusMini.Diagnostic -- --list-usb
dotnet run --project src/OptimusMini.Diagnostic -- --usb-ping --sync-gap-ms 40 --sync-timeout-ms 30000
```

The second command configures the USB–UART bridge, verifies synchronization with a device-ID query, and sends ten ping commands. It sends **no image, brightness or OLED power commands**. A 40 ms synchronization gap reduces the likelihood of extra sync bytes; it does not guarantee alignment under arbitrary USB latency. A failed check must stop the session.

Keep only **one** matching keyboard connected. Close all other applications using it. Continue with the [connection guide](docs/en/windows-driver-setup.md), not directly with prolonged OLED tests.

## Included

- Packet codec and incremental ACK/key/ID parser.
- Serialized session, independent reader, heartbeat, deadlines and fail-closed stream errors.
- Simulator, COM transport and experimental native WinUSB transport.
- WPF image laboratory, settings, physical key counters and traces.
- Reproducible display/color/brightness experiments and automated tests.

Not implemented: a full macro/action system, tray application, widgets, automatic hot-plug recovery, or a firmware repair tool. No firmware flashing or electrical OLED telemetry is provided.

## Licensing and historical material

**No project license has been granted yet.** Public availability is not an open-source license or a general permission to reuse/redistribute the code. Dependencies retain their own licenses.

Historical vendor installers, protocol documents, DLL sources/examples, ZIP archives and raw local test artifacts are **not included** in the publication. See [NOTICE.md](NOTICE.md) for references and scope.

This project is not affiliated with or endorsed by Art. Lebedev Studio, Prolific, Microsoft or Zadig.
