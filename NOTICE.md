# Publication scope and references

This repository contains the new .NET implementation and its documentation. No project license has been selected; no general reuse or redistribution permission is granted by publication alone.

Third-party NuGet packages remain subject to their respective licenses. This notice does not replace them.

## Documentation artwork

`docs/assets/optimus-mini-three.svg` is an original stylized illustration, not a vendor photograph. Its colored screens are illustrative, not a record of successful rendering on the tested hardware. `docs/assets/architecture.svg` is an original logical data-flow diagram, not an electrical schematic. Matching PNG files are exports of those SVG sources. No third-party product photograph is bundled. The project's current no-license status also applies to these original assets.

## Historical inputs

Development used the historical Optimus mini three protocol document, the C++ library and C# usage example, and plugin samples supplied with the device's software materials. These materials informed the protocol investigation; the original documents, archives, installers and example/library directories are excluded from this repository because their redistribution terms have not been established.

The new application does not load or ship the historical DLL. Build/test operations do not require the excluded materials.

## Public references

- [Optimus mini three product information — Art. Lebedev Studio](https://www.artlebedev.com/optimus/mini-three/overview/)
- [Zadig official website](https://zadig.akeo.ie/) — obtain the driver-binding utility from its publisher, not this repository.
- [Microsoft WinUSB documentation](https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/winusb)
- [Linux PL2303 driver](https://github.com/torvalds/linux/blob/master/drivers/usb/serial/pl2303.c) — reference for HX control transactions and divisor encoding; this repository does not distribute that driver. The Linux source has its own GPL licensing.
- [.NET](https://dotnet.microsoft.com/) and [PowerShell](https://learn.microsoft.com/powershell/)

Product names belong to their respective owners. There is no claimed vendor affiliation or certification.
