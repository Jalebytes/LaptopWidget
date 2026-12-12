# Security policy

## Reporting a vulnerability

**Please don't report security problems in public issues.** Use GitHub's private vulnerability reporting instead:
open the repository's **Security** tab → **Report a vulnerability**
([direct link](../../security/advisories/new)). Only the maintainers can see the report.

Please include what you found, how to reproduce it, the affected version and operating system, and what an attacker
could achieve. Please don't test against other people's computers or publish details before a fix is available.

What to expect: an acknowledgement within 7 days, an assessment, and a fix or mitigation in a beta release for
confirmed issues, with credit in the release notes if you'd like it. This is a small, volunteer-run beta project:
there is no bug bounty.

## Supported versions

Only the latest beta receives fixes.

| Version | Supported |
|---|---|
| 0.1.0-beta.1 | yes |

## Security status of this beta

Laptop Widget is **experimental software that has not been independently audited**. Please read this section before
installing it on Windows, where it runs with administrator rights.

### Not signed or notarised

- The Windows installer and app are **not code-signed**; the macOS app is **ad-hoc signed and not notarised**.
- There is no signing certificate or Apple Developer ID for this project yet. Therefore no prebuilt binaries are
  published for this beta; testers build from source (see the README). Never disable antivirus, SmartScreen or
  Gatekeeper to run Laptop Widget.

### What runs with administrator rights (Windows)

| Component | Privilege | Why |
|---|---|---|
| Installer (`LaptopWidget-Setup.exe`) | Administrator (asks once) | Installs to Program Files, installs the PawnIO driver (optional), creates scheduled tasks, registers the uninstaller |
| `LaptopWidget` scheduled task | Runs the widget with highest available rights at your sign-in, without a prompt | CPU, battery and SSD temperatures need administrator rights (PawnIO driver, Windows storage service) |
| "Laptop Widget at login" task (optional) | Same | Starts the widget when you sign in |
| PawnIO driver (optional, third-party) | Kernel driver, signed by its author | Gives administrator programs controlled access to specific hardware registers through small signed modules |

The app also works without administrator rights (CPU load, top apps, memory, storage, disk speed, battery charge and
power, weather); only the temperature readings and throttling flags need them.

### Hardware access is read-only

Verified in the source:

- **CPU sensors** come from LibreHardwareMonitor 0.9.6 with only its CPU module enabled (`IsCpuEnabled`), no
  motherboard, GPU, fan or storage modules.
- **Embedded controller** (battery temperature): through PawnIO's signed `LpcACPIEC` module, which only allows the
  standard ACPI EC ports 0x62/0x66. The app only ever sends the ACPI **read** command (0x80) followed by a register
  address; it never sends the write command (0x81). It shares the system's EC mutex (`Global\Access_EC`) so it doesn't
  collide with Windows' own EC use.
- **Throttling flags**: through PawnIO's signed `IntelMSR` module, reading only MSR 0x1B1 (package thermal status).
- **Battery** values come from the Windows battery driver (`IOCTL_BATTERY_QUERY_*`), and **SSD temperature/wear** from
  Windows' storage service (WMI `MSFT_StorageReliabilityCounter`): both read-only queries.
- **Disk speed** comes from Windows performance counters (`PhysicalDisk`), which need no extra privileges.
- No fan, clock, voltage or power settings are ever changed.

macOS uses only documented or read-only interfaces (IOKit battery and block-storage statistics, the IOHID thermal
sensor service, SMC key reads on Intel) and needs no administrator rights.

### Installer safeguards

- PawnIO is **not bundled**. When you choose to install it, `LaptopWidget-Setup.exe` downloads PawnIO's official
  installer (release 2.2.0) over HTTPS from `github.com/namazso/PawnIO.Setup`, with a 60-second timeout and a size
  limit, into the admin-only install folder (not the user's temp folder). It is held open read-only and runs only if
  it matches the pinned SHA-256 (`1F519A22…3032`, the digest GitHub publishes for that release asset) and carries
  its author's signature; it is deleted afterwards. A failed download or a mismatch is reported and nothing is run.
  CI checks the real download, an unreachable address and a wrong file on every build.
- LibreHardwareMonitor's DLLs are downloaded from its official 0.9.6 release and each one is checked against
  `lib/lhm.sha256`; CI repeats this check.
- Laptop Widget's own executables are built without debug symbols, so they contain no build paths. (The third-party
  DLLs keep whatever their authors' builds contain.)

### Known weaknesses (accepted for the beta, tracked for fixing)

- Unsigned binaries (see above).
- On Windows the elevated widget process also performs the weather requests and parses their JSON. Switch weather off
  to remove all network activity from the elevated process. Moving weather into a non-elevated helper is planned.
- Logs in Program Files are readable by all local accounts.
- LibreHardwareMonitor and PawnIO are third-party; their security is outside this project's control.

### What the app never does

No telemetry, no auto-updates, no downloads at run time, no listening network ports, no browser or file access beyond
its own settings and logs.
