# Roadmap

This roadmap separates what exists from what's being tested and what might come later. Items in the last section are
ideas, not promises: beta feedback decides the order.

## Currently implemented (v0.1.0-beta.1)

- CPU temperature, per-core temperatures, load, clock/power (Windows), top CPU apps, sustained-high-CPU flags.
- Throttling detection (Intel on Windows; thermal pressure on macOS).
- Battery charge, state, voltage, current, power, health; battery temperature where the hardware allows.
- SSD temperature (and on Windows, limit and wear).
- Live disk read/write speed (Windows: system disk; macOS: all disks combined).
- RAM, top memory apps, storage use.
- 5-minute chart with hover values and line toggles; critical-reading pop-ups.
- Rolling 24-hour per-second CSV log.
- Resizing with automatic unfolding, size presets, card on/off, layouts, edge snapping.
- Tray / menu-bar icon, start at login, background start, optional outdoor weather.

## Being tested in this beta

- Compatibility across laptop brands, Intel and AMD, Apple Silicon and Intel Macs.
- Sensor accuracy: CPU, battery and SSD temperatures; battery power and health.
- Disk read/write speed accuracy and idle detection.
- Resizing smoothness and layout at different resolutions and scaling settings.
- Overhead of the widget itself; behaviour across sleep/wake and charger/battery.
- The macOS interface on real Macs (so far only built and self-tested on build machines).
- Installation, PawnIO driver set-up and uninstallation.

## Potential future improvements

Release and security
- Code signing (Windows) and notarisation (macOS), then published installers.
- Weather requests from a non-elevated helper process on Windows.
- Confirm PawnIO installer redistribution terms with its author.

Monitoring
- Per-drive disk speeds, including external drives.
- An optional, on-demand internet speed test (sends test data to a third-party server, so only when you ask).
- Wi-Fi download/upload lines on the chart.
- GPU temperature and load.
- Fan information where laptops expose it (most don't).
- AMD throttling detection.
- Lenovo / other vendors' cooling mode (read-only), and a "heat-sink" temperature where available.

History and diagnostics
- Longer history and daily summaries; an export or report for help desks and repair shops.
- More alert options (for example, battery health warnings, quiet hours).

Interface
- Resizing from any edge; keyboard shortcuts; more layout presets.
- Localisation.
