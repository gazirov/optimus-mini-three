# Diagnostics and hardware findings

## What has actually been observed

During development, WinUSB communication, differing row checksums, power/show acknowledgements and physical key events were captured. Two keyboards behaved differently in key repetition. Neither produced a complete correct image.

On one unit, screens 1 and 2 showed faint greenish edge lines:

- Visible on green and white fills; not visibly present on red, blue or black.
- Visible with both repeated uploads and a single upload followed by ping.
- Disappeared when the test finished and OFF was sent.
- No brightness difference was noticed by eye between 20/40/60.

This is consistent with partial display response and possibly aged OLEDs, but **does not establish the failure mechanism**. Panel degradation, display power/drive faults and initialization differences remain unresolved. No independent known-good software/display comparison or internal rail measurement was completed.

Earlier successful hardware sessions predate the latest mandatory ID alignment check. Do not claim that the latest revision is physically validated based on those sessions.

## Start with the non-display connection check

Complete [driver setup](windows-driver-setup.md), then run `--usb-ping` before display tests. Keep only one matching device connected and close all competing applications.

The `--sync-gap-ms 40 --sync-timeout-ms 30000` settings used below allow slower synchronization. They mitigate latency but do not guarantee recovery.

## Reproducible experiments

Run from the root using PowerShell 7:

```powershell
# White frame and ordinary keep-alive
pwsh -NoProfile -File scripts/test-display-hypotheses.ps1 -Case baseline -ColdStart -ObserveSeconds 20 -SyncGapMs 40 -SyncTimeoutMs 30000

# Historical ON -> brightness -> images order
pwsh -NoProfile -File scripts/test-display-hypotheses.ps1 -Case legacy -ColdStart -ObserveSeconds 20 -SyncGapMs 40 -SyncTimeoutMs 30000

# White, black, red, green, blue, then white again
pwsh -NoProfile -File scripts/test-display-hypotheses.ps1 -Case colors -ColdStart -ObserveSeconds 20 -SyncGapMs 40 -SyncTimeoutMs 30000

# Green image; brightness 20 -> 40 -> 60 -> 20
pwsh -NoProfile -File scripts/test-display-hypotheses.ps1 -Case brightness -ColdStart -ObserveSeconds 20 -SyncGapMs 40 -SyncTimeoutMs 30000
```

Before each case, `-ColdStart` asks you to unplug for 20 seconds, reconnect, then press ENTER. This is an operator procedure, not a measured reset. Each color/brightness value uses a **separate connection**, not a seamless transition.

Wait for `OLED ON`. First observe without pressing anything, then press/release each key briefly. Record which screens lit, the actual color, line position, flicker and repetition after release. Fix camera exposure for brightness comparisons.

The case name/description is printed before the test. The observation prompt appears **after** the session closes, so inspect before the displays are turned off.

Other `-Case` choices:

| Case | Difference from white baseline |
| --- | --- |
| `delay` | 1,000 ms pauses after OFF and ON |
| `dtr` / `rts` / `both` | UART control-line combinations |
| `show` | Repeat buffered show every 500 ms instead of ping |
| `reload` | Re-upload complete white frames at a target 1,500 ms cycle |
| `id` | Explicit ID query and ten ping commands, no display/power changes |
| `all` | Nine original cases; excludes the separate color/brightness series |

If a complete transfer takes longer than its target interval, reload extends the cycle instead of building a catch-up queue. DTR/RTS relationships to OLED hardware are not established.

`-Automatic` skips prompts, but cannot record a physical observation and cannot be combined with `-ColdStart`.

## Reports and interpretation

Each run creates `artifacts/display-experiments/<timestamp-id>/`:

- `results.json`: conditions, arguments, durations, observations and evidence counts.
- Per-case `console.txt`.
- Per-case `session-*.log`: raw TX/RX, ACK, ID, KEY and states.

`FRAME ... displayed` is historical diagnostic wording for **row/show acknowledgements**, not optical confirmation. `RowCommands=288` is one upload to all three screens. KEY counts may include firmware repeats or contact bounce. A missing KEY count is not proof of failure if that key was not pressed.

Exit code `0` alone is insufficient: inspect `Evidence.Errors`, console warnings and the final close. A final OFF can time out independently of a successful observation period.

The runner stops subsequent cases on a nonzero process result. Some best-effort close warnings do not change that result.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| COM exists but cannot open | HXA-blocking Prolific driver; use the documented WinUSB path or a separately compatible environment |
| No matching WinUSB interface | Present-device status, service, interface GUID, Zadig binding and actual USB port |
| More than one match | Disconnect the other matching adapters/keyboards |
| Access/open failure | Close GUI/original configurator/other sessions; check the selected device |
| Unsupported descriptor | Stop; this USB implementation targets a specific HX revision |
| Checksum mismatch / late response | Stop the session, preserve the trace, reconnect; do not ignore the response |
| ID check fails | Latest alignment verification did not complete; capture the response order, do not bypass the probe |
| OLEDs dark but ACK/KEY work | ACK/KEY establish communication, not display power or panel health |
| Screens go dark at exit | Expected best-effort OFF; observe during `--listen-seconds` |
| Repeated KEY events | Compare brief press, hold and release; keep raw events for diagnosis before adding debounce |
| SDK missing `hostpolicy.dll` / runtime config | Reinstall a complete SDK; temporary development SDK files may have been cleaned |

## Useful next independent checks

- A different known-good USB data cable/port; separately try a powered USB hub.
- Original configurator on an appropriate, compatible system after restoring Prolific. This is not verified on current Windows 11.
- A data-pass-through USB power meter comparing whole-device voltage/current OFF versus ON. It does not measure each OLED separately.
- Board/component identification and qualified electrical diagnosis if software-independent tests also fail.

There is no documented software query for OLED rail voltage or current. Do not infer measured current from the USB descriptor's advertised power. Do not inject power or guess OLED pin voltages.

## Sharing a report

Open an issue with Windows build, driver provider/version/service, hardware IDs, source revision, exact command, scenario, expected/observed behavior and whether another application was open. Add a short photo/video if possible.

Review traces first: they contain local paths, device identifiers, key events and uploaded image pixels. Remove personal/sensitive content, and identify different units as A/B rather than publishing unnecessary unique identifiers. Logs are intentionally ignored by Git.
