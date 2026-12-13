# Changelog

All notable changes are listed here. Versions follow [Semantic Versioning](https://semver.org) with `-beta.N` for
beta releases.

## 0.1.0-beta.1 (unreleased: awaiting maintainer approval)

First public beta.

### Monitoring
- CPU temperature (median of cores, per-core on click), load, clock and package power (Windows), top 5 CPU apps,
  sustained-high-CPU flags, Windows service names for busy `svchost`.
- Throttling detection: Intel thermal/power-limit flags (Windows), macOS thermal pressure.
- Battery: charge, state, voltage, current, power, health vs design capacity, temperature where available
  (Windows: detected from the laptop's firmware tables; read-only).
- SSD temperature, slow-down limit and wear (Windows, administrator); NAND/SMC sensors (macOS).
- Live disk read/write speed (Windows: the system disk; macOS: all disks combined), with "0" when idle.
- RAM, top memory apps, storage use; local outdoor temperature and humidity (optional).
- Wi-Fi card: network name, signal and live download / upload speed (Mbps); unfolded, link speed both ways, signal in
  dBm, band, channel and width, Wi-Fi generation, security, and the router's details from its beacon (supported
  generation, antenna streams, maximum width, maker / model when broadcast). No test traffic, no contact with the
  router; the name, router model and BSSID are never logged.

### Interface
- 5-minute chart with hover values, separate disk-speed scale, and clickable legend to hide/show each line.
- Critical-reading pop-up naming the likely cause; clicking it brings the widget forward and keeps it on top.
- Resizing with a corner grip (cards 240-560 px wide, chart 100-420 px tall), automatic unfolding when wide,
  Compact / Standard / Expanded presets, cards can be switched on/off, all remembered.
- Vertical/horizontal layout, edge snapping, tray (Windows) and menu-bar (macOS) icon, start at login, start hidden.

### Logging
- One CSV row per second; `last-24h.csv` always holds the last 24 hours of recorded time, so sleep can't empty it.
- Disk speed and the busy app (and its Windows services) are logged.
- The log adds about 16 MB of disk writes a day; the full file is rebuilt only at start, sleep, quit and when the
  logs folder is opened.

### Security and privacy
- Hardware access is read-only (EC read command only, MSR 0x1B1 read, LibreHardwareMonitor CPU module only).
- The installer verifies the bundled PawnIO installer against a pinned SHA-256 and runs it from the admin-only
  install folder.
- Third-party downloads are pinned by SHA-256.
- Weather can be switched off, which stops all network connections.

### Known issues
- Not code-signed or notarised; no prebuilt binaries published.
- Tested on one Windows laptop; the macOS interface hasn't been used on a real Mac yet.
- See [README → Known limitations](README.md#f-known-limitations).
