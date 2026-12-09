# Development and contributions

## Layout

| Path | Responsibility |
| --- | --- |
| `src/OptimusMini.Protocol` | 197-byte packets, RGB packing, test images, incremental response parser |
| `src/OptimusMini.Device` | One-shot session, COM/WinUSB transports, discovery, simulator, settings/traces |
| `src/OptimusMini.Diagnostic` | Console and reproducible device experiments |
| `src/OptimusMini.App` | WPF/MVVM laboratory and image previews |
| `tests/OptimusMini.Tests` | Protocol, stream/session and HX setup tests |
| `scripts` | Launchers, argument regression checks, display experiments and UI smoke test |
| `docs/en` | Current public documentation |

Historical vendor material and raw local research artifacts are not build dependencies and are excluded from publication. See [NOTICE](../../NOTICE.md). No project license has been selected.

## Verification

On Windows x64 with .NET 10 SDK:

```powershell
dotnet build OptimusMini.slnx
dotnet test OptimusMini.slnx
pwsh -NoProfile -File scripts/test-display-arguments.ps1
pwsh -NoProfile -File scripts/test-display-hypotheses.ps1 -Simulate -Automatic -ObserveSeconds 1
pwsh -NoProfile -File scripts/test-display-hypotheses.ps1 -Case colors -Simulate -Automatic -ObserveSeconds 1
pwsh -NoProfile -File scripts/test-display-hypotheses.ps1 -Case brightness -Simulate -Automatic -ObserveSeconds 1
```

The experiment runner checks transmitted rows, solid-color payloads, brightness, command order, pauses and repeated uploads/show. The ID-only case includes a connection-alignment ID query and the case's explicit ID query.

The recorded synchronization revision passed **39 xUnit tests** and the nine original simulator scenarios. Additional color/brightness scenarios have also been checked in software. These statements describe recorded software checks, not a claim that physical OLED rendering works.

An interactive Windows desktop is required for the optional WPF smoke test:

```powershell
powershell.exe -NoProfile -File scripts/smoke-ui.ps1 -DotnetPath 'C:\Program Files\dotnet\dotnet.exe'
```

The script opens a simulator window, exercises connect/upload/keys/disconnect and closes it. This is not a hardware test. VS Code launch/tasks configurations are provided; use a normal SDK installation for the debugger.

## Session invariants

- Exactly one reader parses all responses and keys.
- Exactly one ordinary command is in flight.
- Snapshot image bytes before asynchronous upload.
- Never interpret a mismatched or late ACK as success.
- Synchronization ACK checksum tolerance applies **only to the initial partial-packet completion**.
- Require the nonzero-ID alignment transaction before `Ready`.
- On timeout, corruption or cancellation after a write, fault and create a new session.
- No connection, driver installation or firmware action on application startup.

The protocol has no transaction identifiers. Longer sleeps are mitigations, not a proof of correct framing. Keep regression coverage where the ACK header is delivered only after an extra sync byte was written, and where the first checksum is nonzero.

## Where work would help most

1. A known-good OLED unit and a documented visual test.
2. Physical validation of the current ID-based connection handshake and response ordering.
3. Independent comparison against original software and a compatible Prolific driver.
4. Correlated USB/serial traces if setup differences are found.
5. English GUI localization, followed by updated UI smoke coverage.

Avoid guessing undocumented commands or claiming hardware repair from acknowledgements alone. Automatic reconnect, macros, tray integration and widgets are future work, not existing features.

## Publication hygiene

Do not commit vendor installers/archives, DLL examples, driver backups, private notes, settings, SDKs or raw traces. `.gitignore` keeps the local historical inputs out of the public tree without deleting them.

Use synthetic images in tests and redact identifiers/paths before attaching logs. Explain which checks are simulator-only and which were physically observed.
