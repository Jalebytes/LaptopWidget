# Third-party components

Laptop Widget's own code is MIT-licensed (see [LICENSE](LICENSE)). It uses the components below, each under its own
licence. None of them is modified.

## Windows

### LibreHardwareMonitor 0.9.6 (in the app)
- Files: `LibreHardwareMonitorLib.dll` and its dependencies (`BlackSharp.Core`, `DiskInfoToolkit`, `RAMSPDToolkit-NDD`,
  `HidSharp`, and the `System.*` / `Microsoft.Bcl.*` .NET libraries).
- Source of the binaries: the official release
  <https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6> (`LibreHardwareMonitor.zip`,
  SHA-256 `086d9f1b5a99e643edc2cfaaac16051685b551e4c5ac0b32a57c58c0e529c001`). Each DLL is pinned in `lib/lhm.sha256`.
  They are downloaded at build time and not stored in this repository.
- Licence: Mozilla Public License 2.0 (MPL-2.0), <https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/master/LICENSE>.
  Source code: <https://github.com/LibreHardwareMonitor/LibreHardwareMonitor>.
- `System.*` and `Microsoft.Bcl.*` assemblies: .NET, MIT licence, <https://github.com/dotnet/runtime>.
- HidSharp: Apache License 2.0, <https://github.com/IntergatedCircuits/HidSharp>.
- BlackSharp.Core, DiskInfoToolkit, RAMSPDToolkit: distributed with LibreHardwareMonitor; see that release for their licences.

### PawnIO modules (inside LibreHardwareMonitorLib.dll)
- The signed `LpcACPIEC` and `IntelMSR` modules embedded in LibreHardwareMonitor are loaded by Laptop Widget to read the
  embedded controller and Intel's thermal status register (read-only).
- Licence: LGPL-2.1-or-later, source <https://github.com/namazso/PawnIO.Modules>.

### PawnIO driver installer 2.2.0 (in the installer)
- `LaptopWidget-Setup.exe` **includes** the official `PawnIO_setup.exe` 2.2.0, unmodified and signed by its author, and
  runs it only if you leave the "Install PawnIO" option ticked. Earlier notes said the driver was "not included"; that
  was out of date and is corrected here.
- Source of the binary: <https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0>, SHA-256
  `1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032` (checked at build and install time).
- The PawnIO driver is licensed GPL-2.0-or-later with a special exception for independently licensed modules and
  programs, source <https://github.com/namazso/PawnIO>; project site <https://pawnio.eu>.
- The PawnIO.Setup repository does not state a licence for the installer package itself. Until its author confirms the
  redistribution terms, this project does **not** publish installers that bundle it (testers build the installer
  themselves, which downloads the official file). You can also install PawnIO yourself from <https://pawnio.eu> and
  untick the option.

## macOS
- No third-party code. Uses Apple frameworks (IOKit, AppKit, SwiftUI, CoreLocation, ServiceManagement).

## Services
- Weather data: [Open-Meteo](https://open-meteo.com), licensed CC BY 4.0.
- Approximate location: [ipwho.is](https://ipwho.is). Place names: [BigDataCloud](https://www.bigdatacloud.com) (Windows)
  and Apple's geocoder (macOS). See [PRIVACY.md](PRIVACY.md).
