# Laptop Widget

**Laptop health at a glance.** A small, always-visible desktop widget for Windows and macOS that shows how hot
your laptop is running, what your battery is doing, which app is keeping the processor busy, and how hard your
disk is working, in plain language and colour, without the wall of numbers of a full hardware monitor.

> **Status: experimental public beta (v0.1.0-beta.1).** Laptop Widget is not a finished product. It has been
> tested on very little hardware so far (see [Supported systems](#d-supported-systems)). The purpose of this beta is
> to find out where it works, where it doesn't, and what to fix next.
> [Report a problem](../../issues/new?template=bug_report.yml) ·
> [Tell us how it works on your laptop](../../issues/new?template=hardware_compatibility.yml)

---

## A. What it is and why it exists

Laptops throttle, run hot, drain their batteries and slow down for reasons that are hard to see. The usual tools
(HWiNFO, HWMonitor, iStat Menus and others) are excellent, but they are built for enthusiasts: hundreds of
sensors, no explanation of what is normal, and no answer to *"why is my laptop hot right now?"*

Laptop Widget is for ordinary laptop owners, students on thin laptops, and the people who help them (IT support,
repair shops). It:

- puts the few readings that matter for a laptop in one compact panel, each with a **NORMAL / ELEVATED /
  CRITICAL** status you can adjust;
- shows the **cause** next to the number: the apps using the most CPU, apps that keep it busy for minutes, whether
  the processor is slowing itself down (throttling), and whether the battery is charging;
- shows **disk read and write speed next to disk and CPU temperature**, so you can see whether a hot SSD or a slow
  laptop comes from heavy disk activity (updates, indexing, backups) or from something else;
- pops up a short alert when a reading becomes critical, naming the likely cause;
- keeps a **rolling 24-hour log** (one row per second) you can open in a spreadsheet or send to someone helping you;
- can be **resized**: small, it shows the essentials; wider, the cards unfold to show details; you choose which
  cards appear at all.

It is a diagnostics assistant. It is **not** an overclocking tool, a gaming overlay or an automatic
"performance optimiser": it reads, it does not change your hardware settings.

## B. Current beta status

Laptop Widget is **experimental beta software**. This beta tests:

- hardware compatibility across laptop brands, Intel and AMD processors, Apple Silicon and Intel Macs;
- sensor accuracy (CPU, battery and SSD temperature, battery power and health, disk speed);
- reliability over days of use, including sleep/wake and charging/battery;
- performance overhead of the widget itself;
- resizing and layout at different screen sizes and scaling settings;
- installation, logging and overall ease of use.

The results decide what gets fixed and built next. Please [report problems](../../issues/new/choose) and anything
that surprised you, including "it worked fine": a successful hardware report is as useful as a bug report.

## C. Features

Status key: **verified** = checked on real hardware during development; **hardware-dependent** = works only where
the laptop exposes the sensor; **experimental** = implemented but barely tested. See
[Supported systems](#d-supported-systems) for exactly what was tested.

| Area | What you get | Windows | macOS |
|---|---|---|---|
| **CPU monitoring** | CPU temperature (median of the cores, 5-second steps), each core on click, CPU load %, clock and package power (Windows) | verified (Intel); needs admin + PawnIO driver | experimental (Apple Silicon sensors / Intel SMC) |
| **Thermal monitoring** | Throttling status: thermal vs power-limit throttling over the last 30 s | verified on Intel; AMD not supported | uses macOS thermal pressure (not a hardware throttle flag) |
| **Application usage** | Top 5 CPU users, apps flagged for sustained high CPU (about one full core for over a minute), and on Windows the Windows service names when `svchost` is the busy app | verified | experimental; your own apps only (macOS hides system processes) |
| **Battery monitoring** | Charge %, charging / discharging / plugged in, voltage, current, power, health (full-charge vs design capacity), battery temperature | verified; battery temperature is **hardware-dependent** (detected from the laptop's firmware tables; verified on one model) | experimental |
| **SSD monitoring** | SSD temperature, the drive's own slow-down limit and wear (Windows) | verified (NVMe); needs admin | experimental (Apple Silicon NAND sensors, Intel SMC keys) |
| **Disk read/write speeds** | Live read and write speed in MB/s, "0" when idle, chart lines with their own scale | verified; **the disk that holds Windows** only | experimental; **all disks combined** |
| **Wi-Fi** | Network name, connection speed and signal; unfolded: live download and upload speed (what the laptop is using now, not a speed test), receive/send link speeds, Wi-Fi generation and channel | verified (Intel Wi-Fi 6); the name and details need Location allowed for desktop apps on recent Windows 11, otherwise Windows' network name is shown and some details are hidden | experimental; the name needs Location permission |
| **Memory and storage** | RAM used/total, top 3 memory users, system drive used/total | verified | experimental |
| **Historical graphs** | 5-minute chart (5-second points) of CPU, battery and disk temperature, CPU load, disk read/write; hover for values; click a legend entry to hide a line | verified | experimental |
| **Alerts** | Pop-up in the bottom-left corner when a reading enters CRITICAL, naming the reading and likely cause; clicking it brings the widget forward | verified | experimental |
| **Automatic logging** | One CSV row per second, rolling 24 hours of recorded time (sleep doesn't count) | verified | experimental |
| **Resizable interface** | Corner grip: wider cards and taller chart; cards unfold automatically when wide; Compact / Standard / Expanded presets; switch cards on/off; size remembered | verified | experimental (not yet tried on a real Mac screen) |
| **Other** | Time, date, local outdoor temperature and humidity (can be switched off), tray / menu-bar icon, start at login, start in background, vertical or horizontal layout | verified | experimental |

Not available: an internet speed test (the Wi-Fi card shows the connection's speed and what is in use, without sending test traffic), fan speed (most laptops don't expose it to the operating system), GPU monitoring, per-drive disk
speeds for secondary drives on Windows.

## D. Supported systems

The targets are **Windows 10 and 11 (64-bit)** and **macOS 13 or newer (Apple Silicon and Intel)**. These are
targets, not verified compatibility. What has actually been tested:

| System | Hardware | What was tested | Result |
|---|---|---|---|
| Windows 11 Home (64-bit) | Lenovo Yoga C940-14IIL, Intel Core i7-1065G7, NVMe SSD | All Windows features, installer, uninstall entry, resizing at 1280 × 672 work area (150% scaling) | Working (see [Known limitations](#f-known-limitations)) |
| macOS 15 (Intel) | GitHub Actions virtual machine (no battery, no display) | Builds; sensor self-test (CPU, SSD, disk speed, load), log self-test, unit checks | Builds and self-tests pass; **the widget window has not been used on a real Mac** |
| Windows 10 | — | — | Untested |
| AMD laptops | — | — | Untested (throttling detection is Intel-only) |
| Apple Silicon Macs | — | — | Untested beyond compiling for arm64 |
| Multiple monitors, high-DPI external displays | — | — | Untested |

Please help fill this table with a [hardware compatibility report](../../issues/new?template=hardware_compatibility.yml).

## E. Installation

### Signing status (please read)

- The **Windows installer is not code-signed**, and the **macOS app is not notarised** (it is ad-hoc signed only).
  No signing certificate or Apple Developer ID exists for this project yet.
- Because of that, **no prebuilt installers are published on this repository for this beta**. Testers build the app
  from source with the scripts below, which takes a few minutes and needs no extra tools on Windows.
  A build you make yourself is not downloaded from the internet, so it doesn't trigger the "unknown publisher"
  warnings meant for downloaded files.
- Never turn off antivirus, SmartScreen or Gatekeeper to run Laptop Widget. If your security software objects to
  a build, please [report it](../../issues/new?template=bug_report.yml) instead.

### Windows (build from source)

Requirements: Windows 10 or 11, 64-bit, with .NET Framework 4.8 (built in to current Windows). No Visual Studio needed.

1. Download this repository (**Code → Download ZIP**) and extract it, or `git clone` it.
2. Open **Windows PowerShell** in the extracted folder and run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   ```
   PowerShell doesn't run downloaded scripts by default; `-ExecutionPolicy Bypass` lets this one run, for this one
   command only (it changes no setting). Please read `build.ps1` first: it is short, and running a script is a
   decision only you should make. The script downloads LibreHardwareMonitor 0.9.6 from its
   official GitHub release and stops unless each file matches its pinned SHA-256. It produces
   `dist\LaptopWidget-Setup.exe` and prints its SHA-256.
3. Run `dist\LaptopWidget-Setup.exe`. Windows asks once for administrator permission, because the installer:
   - copies the app to `C:\Program Files\Laptop Widget`;
   - optionally installs the **PawnIO** driver, which is what lets the app read CPU, battery and SSD temperatures.
     Laptop Widget doesn't include PawnIO: the installer downloads PawnIO's official, signed installer (3.4 MB) from
     its GitHub release, runs it only if it matches the expected SHA-256 and signature, and deletes it afterwards.
     This needs an internet connection; offline, the rest installs normally and you can add PawnIO later from
     [pawnio.eu](https://pawnio.eu) or by running the installer again;
   - creates a scheduled task so the widget can start with administrator rights without asking at every login,
     plus an optional "open at login" task;
   - adds Start-menu (and optionally desktop) shortcuts and an entry in **Settings → Apps**.

   Options in the installer: install PawnIO, open at login, start in the background, desktop shortcut, and
   outdoor weather (the only feature that uses the internet).
4. The widget appears in the bottom-right corner, and a thermometer icon appears in the notification area by the
   clock. Left-click the icon to show or hide the widget; right-click it for options.

Why administrator rights? Reading CPU temperatures, the battery's temperature and SSD health requires the PawnIO
driver and the Windows storage service, both of which only answer administrator programs. Without them the widget
still shows CPU load, top apps, memory, storage, disk speed, battery charge and power, and the weather.

To build just the app without the installer: `.\build.ps1 -NoInstaller` (output in `app\`).

### macOS (build from source)

Requirements: macOS 13 or newer and Apple's command-line developer tools (`xcode-select --install`).

1. Download or clone this repository.
2. In Terminal, in the repository folder:
   ```sh
   cd mac && ./build-app.sh
   ```
   This builds `mac/build/Laptop Widget.app` (Apple Silicon and Intel) with an ad-hoc signature.
3. Drag **Laptop Widget.app** into **Applications** and open it. A welcome box asks whether to open it at login,
   start in the background, and show the outdoor weather. macOS asks separately for location permission if
   weather is on (you can decline; it then uses an approximate location from your IP address).
4. Use the thermometer icon in the menu bar to show or hide the widget, change thresholds, open the logs folder or quit.

No administrator rights are needed on macOS.

### Using it

- **Click a card** (CPU, Battery, Disk) to fold its details open or closed.
- **Hover the chart** to see the values at that moment; **click a legend entry** to hide or show that line.
- **Resize**: drag the small diagonal grip on the corner away from the screen edge the widget is snapped to.
  Sideways makes every card wider (240-560 px); up/down makes the chart taller (100-420 px). At 320 px wide or more
  the cards unfold automatically. **Right-click → Size** offers Compact, Standard and Expanded; the size is
  remembered.
- **Right-click → Cards** switches individual cards on or off. **Right-click → Thresholds** sets the ELEVATED and
  CRITICAL levels.
- Drag the widget anywhere; it snaps to nearby screen edges and never goes off screen.

### Log locations

- Windows: `C:\Program Files\Laptop Widget\logs\last-24h.csv` (or `%LOCALAPPDATA%\LaptopWidget\logs` if that folder
  isn't writable). Tray icon → **Open logs folder** brings the file up to date first.
- macOS: `~/Library/Application Support/LaptopWidget/logs/last-24h.csv`. Menu-bar icon → **Open Logs Folder**.

### Uninstalling

- Windows: **Settings → Apps → Laptop Widget → Uninstall** (or run `C:\Program Files\Laptop Widget\Uninstall.exe`).
  You are asked whether to remove the PawnIO driver too. Settings stay in `%APPDATA%\LaptopWidget` (delete that
  folder to remove them).
- macOS: quit it from the menu-bar icon, turn off **Open at Login** first if you enabled it, drag the app to the
  Bin, and delete `~/Library/Application Support/LaptopWidget` if you want the logs gone.

## F. Known limitations

- **Unsigned / not notarised**, so no published binaries yet (see [Installation](#e-installation)).
- **Barely tested hardware**: one Windows laptop (Intel) and macOS build machines only. Expect missing or wrong
  readings on other models; that is exactly what this beta is for.
- **Battery temperature on Windows** is hardware-dependent. Windows rarely reports it; the widget looks for the
  battery-temperature register in the laptop's own firmware tables and reads it (read-only). This was verified on
  one Lenovo model; on others it may be missing or, in the worst case, show an unrelated value.
- **Throttling detection on Windows needs an Intel CPU** (it reads Intel's thermal status register). On AMD it falls
  back to the temperature limit reported by LibreHardwareMonitor, or shows "can't be detected".
- **Disk speed**: Windows measures the disk that holds Windows (other internal or external drives are not shown
  separately); macOS shows all disks combined. Speeds are averaged per second (shown) and per 5 seconds (chart).
- **SSD temperature** needs administrator rights on Windows and a drive that reports it.
- **Fan speed** is not shown: on most laptops the fan is controlled by firmware that doesn't expose its speed.
- **Resizing** uses one corner grip (not every edge). The macOS grip and layouts have not been used on a real Mac yet.
- **macOS**: top-app lists include only your own apps (macOS keeps system processes private); "throttling" is
  macOS's thermal-pressure level rather than a hardware flag.
- **Windows**: the widget runs with administrator rights (to read sensors) and also performs the weather requests
  from that process; switch weather off if you prefer no network activity from it.
- **Logs on Windows** are in the program folder, which every account on the PC can read.
- **Sleep**: a long sleep doesn't wipe the log, but the chart restarts its 5-minute window after waking.

## G. Privacy and data

Short version: **no telemetry, no analytics, nothing is ever sent to the developer.** The only network traffic is the
optional outdoor weather. Full details: [PRIVACY.md](PRIVACY.md).

- **Stays on your computer:** all sensor readings, the 24-hour CSV log, settings (thresholds, layout, size, hidden
  cards and lines). Nothing is uploaded anywhere.
- **The log records** per second: timestamps, temperatures, CPU load/clock/power, throttling flags, battery
  values, disk temperature, **disk read/write speeds**, **Wi-Fi link speed, signal and download/upload speed (never
  the network name)**, RAM and storage use, **the name of the app using the most
  CPU** (and, on Windows, the names of Windows services when that app is `svchost`), and the outdoor temperature
  and humidity. It does **not** record your location, IP address, file names, window titles or user name.
- **External connections (weather only, switchable off):**
  - Windows: your approximate location from your IP address via **ipwho.is** (receives your IP address), or, if
    Windows location services are on for desktop apps, your device location with the place name looked up at
    **BigDataCloud** (receives coordinates rounded to about 1 km); then the weather from **Open-Meteo** (receives
    coordinates rounded to about 1 km). Every hour for location, every 15 minutes for weather.
  - macOS: location from macOS location services (with your permission; the place name is looked up by Apple's
    geocoder, so Apple receives those coordinates) or from **ipwho.is**; weather from **Open-Meteo** (coordinates
    rounded to about 1 km).
  - All requests use HTTPS and identify themselves only as `LaptopWidget/1.0`.
- **The Windows installer** connects once, to GitHub, to download the PawnIO driver, and only if you tick that option.
- **Switching weather off** (installer option, right-click menu, tray or menu-bar menu, or the macOS welcome box)
  stops all of these requests; the app then makes no network connections.
- **Before sharing a log**, open it and check it: it shows which apps you were using and when. Sharing logs is
  always optional.

## H. How to report a problem

- **Bug:** [open a bug report](../../issues/new?template=bug_report.yml). Say which version, operating system and
  laptop model, what you expected, what happened, and how to make it happen again. Screenshots and log files are
  optional; if you attach a log, remove anything you'd rather not share.
- **Hardware compatibility:** [report how each feature works on your laptop](../../issues/new?template=hardware_compatibility.yml).
- **Ideas:** [feature request](../../issues/new?template=feature_request.yml) ·
  [general feedback](../../issues/new?template=general_feedback.yml).
- **Security vulnerabilities:** do **not** open a public issue; follow [SECURITY.md](SECURITY.md).

Every report is reviewed, labelled, and either reproduced or followed up with questions. Problems that can't be
reproduced on the maintainer's laptop are not closed for that reason alone; see
[CONTRIBUTING.md](CONTRIBUTING.md#how-reports-are-handled).

## I. Beta testing objectives

This beta tries to answer:

- Does it install and run across laptop brands (Lenovo, Dell, HP, ASUS, Acer, MSI, others), Intel and AMD, Apple
  Silicon and Intel Macs?
- Are CPU, battery and SSD temperatures accurate? Does battery monitoring (charge, power, health) work reliably?
- Does the widget identify overheating and throttling correctly, and name the right cause?
- Is CPU load accurate? Are disk read and write speeds accurate, and does the disk show as idle when it is idle?
- Does the 24-hour log work, including across sleep and restarts?
- Does resizing work smoothly; does the layout adapt correctly; are sizes remembered after restarting?
- How much CPU, memory and disk activity does the widget itself use?
- Does it behave correctly after sleep/wake, on charger and on battery?
- Are there installation, permission or driver problems?
- Is it easy to understand?

The full procedure and checklist are in [TESTING.md](TESTING.md).

## J. Roadmap

See [ROADMAP.md](ROADMAP.md). In short:

- **Implemented:** everything in [Features](#c-features).
- **Being tested:** hardware compatibility, sensor accuracy, disk speed accuracy, resizing and layout, overhead, sleep/wake.
- **Possible future work (not promises):** code signing and notarisation with published installers, GPU monitoring,
  per-drive disk speeds, longer history and reports, fan information where laptops expose it, edge resizing,
  more alert options, broader hardware support.

## Licence and credits

Laptop Widget is released under the [MIT licence](LICENSE). It uses LibreHardwareMonitor (MPL-2.0) and the PawnIO
driver and modules (GPL-2.0 / LGPL-2.1); see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Weather data:
[Open-Meteo](https://open-meteo.com) (CC BY 4.0).
