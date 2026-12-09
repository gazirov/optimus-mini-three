# Windows driver installation and complete connection procedure

## 1. Understand the two driver paths

The keyboard uses a **Prolific PL2303 USB–UART bridge**. A COM port appearing in Device Manager does not prove that the installed Prolific driver can open this older bridge.

On the development machine, the modern Prolific driver displayed:

> PL2303HXA PHASED OUT SINCE 2012. PLEASE CONTACT YOUR SUPPLIER.

It assigned a COM port, but opening it failed. The experimental alternative is to bind Microsoft's **WinUSB** driver using Zadig. The application then configures the HX bridge itself and exchanges the Optimus serial protocol over USB bulk endpoints.

| Binding | Application transport | Historical COM software |
| --- | --- | --- |
| Working Prolific serial driver | `--port COMx` | Potentially usable with a compatible environment |
| WinUSB | `--usb-ping`, `--usb-screen`, `--usb-all` | Cannot use this interface as a COM port |

**Only one driver can own the interface.** This project does not supply a signed Prolific driver, a driver installer or a method to bypass Windows security.

The implemented USB transport accepts a specific HX descriptor: VID `067B`, PID `2303`, `bcdDevice=0300`, EP0 max packet size 64, interface 0 / alternate setting 0. The observed `bcdUSB` was `0110`; code also accepts `0101`, which is not independently hardware-validated. Other bridges may share the same VID/PID and are not supported merely because they appear in Zadig.

## 2. Identify the physical keyboard

1. Disconnect other PL2303 adapters and other Optimus keyboards.
2. Connect one keyboard directly to a known-good USB data port/cable.
3. Open **Device Manager**, locate it, and compare the list while unplugging/replugging it.
4. Open **Properties → Details** and record:
   - Device instance path.
   - Hardware IDs.
   - INF name, service and driver provider/version.
   - COM port and location path, if present.

Read-only PowerShell inventory:

```powershell
Get-PnpDevice -PresentOnly |
    Where-Object InstanceId -match 'VID_067B&PID_2303' |
    Format-List FriendlyName, Status, InstanceId
```

Copy your device's actual instance ID, then:

```powershell
$id = 'USB\VID_067B&PID_2303\YOUR_ACTUAL_INSTANCE'
Get-PnpDeviceProperty -InstanceId $id |
    Where-Object KeyName -match 'HardwareIds|DriverInfPath|Service|ProblemCode|LocationPaths' |
    Format-List KeyName, Data
```

The placeholder is not a usable instance ID. Do not copy a developer's COM number, INF name or interface GUID from an old report.

## 3. Prepare rollback before replacing anything

Record the original driver information outside this repository. Where possible, export the installed third-party driver package using an **administrator** terminal:

```powershell
# Replace oemNN.inf with the actual recorded INF name.
# Create C:\DriverBackup\OptimusMini first, or choose another existing folder.
pnputil /export-driver oemNN.inf C:\DriverBackup\OptimusMini
```

Do not delete the original Prolific driver package. Restoring it later restores the binding, but does **not** make an incompatible modern Prolific driver support HXA.

## 4. Bind WinUSB using Zadig

1. Download Zadig from **https://zadig.akeo.ie/**. Check the publisher/signature against the official distribution; do not use a bundled executable from an unknown archive.
2. Close the laboratory, original configurator and other software that might open the keyboard.
3. Run Zadig as administrator.
4. Select **Options → List All Devices**.
5. Select the physically identified PL2303/Optimus device. Confirm **USB ID `067B:2303`**, and verify by disconnecting/reconnecting if uncertain.
6. Select **WinUSB** as the target driver. **Do not choose libusbK or libusb-win32**: this transport calls `winusb.dll`.
7. Review the selected device and click **Replace Driver** (or Install Driver, depending on the current binding).
8. Reconnect if requested. In Device Manager, check there is no device error and the service is `WinUSB`.

**Important:** a driver package can match multiple instances with the same VID/PID. Unplug unrelated devices, review Zadig's target carefully, and check their bindings afterward. Do not replace drivers on arbitrary USB devices.

The COM port disappearing after the change is expected. WinUSB is not an extra layer on top of a Prolific COM port.

## 5. Discover the interface without opening it

From the repository root:

```powershell
dotnet run --project src/OptimusMini.Diagnostic -- --list-usb
```

Expected: exactly one matching device, its interface GUID and a `\\?\usb#...` path. This mode lists present interfaces; it sends no Optimus or vendor initialization commands.

If none appears:

- Confirm the keyboard is present, not a disconnected/hidden Device Manager record.
- Confirm its service is **WinUSB**, not `ser2pl_1` or another serial service.
- Check the published `DeviceInterfaceGUIDs` property. It may be under the instance's `Device Parameters` registry key.
- Replug into the same USB port and check again.
- If automatic discovery misses an existing interface GUID, supply **your actual GUID** with `--usb-guid '{YOUR-GUID}'`.

A GUID is not a unique keyboard selector when two devices expose the same interface class. The transport requires exactly one matching candidate: keep only one connected.

## 6. Verify communication before touching displays

```powershell
dotnet run --project src/OptimusMini.Diagnostic -- --usb-ping --sync-gap-ms 40 --sync-timeout-ms 30000 --trace-dir artifacts/traces
```

This performs:

1. Descriptor validation and PL2303HX initialization.
2. 1,000,000 baud, 8N1, no flow control; DTR/RTS default off.
3. Bounded Optimus stream synchronization.
4. **A device-ID query to verify alignment**, then ten acknowledged ping commands.

It sends **no images, brightness changes or OLED power commands**, including on disposal in this mode. It is not completely passive: the bridge is initialized and protocol commands are sent.

Look for `ID`, `Ready`, ten ping acknowledgements and normal closing. The latest ID-based handshake has software test coverage but **no recorded physical validation yet**. ID-only and ACK-before-ID responses are supported; a separate ACK after ID is not yet supported. Stop and retain the trace if your unit differs.

The 40 ms gap is conservative, not a guarantee against arbitrary delayed USB input. Synchronization may take roughly 10 seconds. An alignment failure is deliberately fatal; do not bypass the checksum check or continue uploading.

## 7. First display and physical key test

Only after the previous check succeeds:

```powershell
dotnet run --project src/OptimusMini.Diagnostic -- --usb-screen 1 --solid-white --brightness 20 --legacy-power-order --show-after-power --listen-seconds 30 --sync-gap-ms 40 --sync-timeout-ms 30000 --trace-dir artifacts/traces
```

Observe **screen 1** during the 30-second window and briefly press each physical key. `KEY 1/2/3` are physical events. A `FRAME` line means upload/show were acknowledged, not that an image was seen.

Then, if appropriate, try all screens:

```powershell
dotnet run --project src/OptimusMini.Diagnostic -- --usb-all --rgb-test --brightness 20 --legacy-power-order --show-after-power --listen-seconds 30 --sync-gap-ms 40 --sync-timeout-ms 30000 --trace-dir artifacts/traces
```

Screens 1/2/3 receive red/green/blue respectively. The application attempts OFF when the session ends. Inspect the displays **before** exit.

Use only documented brightness values **20, 40, 60**. They are protocol values, not an established percentage scale. Do not assume 80/100 are supported.

## 8. Use the GUI or the COM alternative

For WPF, select WinUSB (HX); see [the UI guide](getting-started.md). Do not run console and GUI sessions at the same time.

If you have a compatible, working Prolific serial driver instead of WinUSB:

```powershell
dotnet run --project src/OptimusMini.Diagnostic -- --list-ports
dotnet run --project src/OptimusMini.Diagnostic -- --port COM3 --id-only --sync-gap-ms 40 --sync-timeout-ms 30000
```

Replace COM3 with the actual port. Port enumeration is not a hardware identity check. The COM path is experimental; modern HXA-blocking Prolific drivers did not work on the development machine. We do not recommend installing random unsigned legacy driver packages.

## 9. Restore the original driver

1. Close all applications using the keyboard.
2. In Device Manager, select the **same device instance**.
3. Use **Properties → Driver → Roll Back Driver**, if available. Otherwise use **Update driver → Browse my computer → Let me pick**, and select the previously installed Prolific package.
4. If necessary, use **Have Disk** with the backed-up, appropriate INF. Prefer selecting the individual device in Device Manager.
5. Replug and verify the driver service, device status and COM port against your saved inventory.

As an administrator, `pnputil /add-driver <path-to-INF> /install` can stage/install a saved package, but Windows ranking may retain another driver and the operation may affect other matching devices. Verify the actual binding; do not assume command success means this instance switched.

**Do not use forced driver-package deletion as a generic fix.** Do not remove shared Prolific or WinUSB packages blindly. Returning to the original driver does not fix that driver's HXA compatibility restrictions.

## When to stop

Stop on unsupported descriptors, unexpected/late responses, checksum mismatch or repeated connection errors. Create a fresh session; do not send random vendor requests, disable signature enforcement or inject power into OLED pins. See [diagnostics](diagnostics.md) for what a useful report contains.
