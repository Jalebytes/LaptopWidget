# Beta testing guide

Thank you for helping test Laptop Widget. This guide explains who we're looking for, what to try, and how to report
what you find. You don't need to do everything: even one hardware report from a laptop we haven't seen is valuable.

## Who we're looking for

The first round aims for **10-20 testers** with a mix of:

- **Windows laptops** from Lenovo, Dell, HP, ASUS, Acer, MSI and others, with **Intel and AMD** processors;
- **Macs**: Apple Silicon and Intel;
- different screen sizes and display scaling (100%, 125%, 150%, 200%), with and without an external monitor.

Categories overlap: one Dell with an AMD processor on a 4K screen covers several at once. If you'd like to take part,
say so in the repository's Discussions (or a [general feedback](../../issues/new?template=general_feedback.yml)
issue) with your laptop's make, model and processor. Never post serial numbers or service tags.

## Before you start

- Read the [README](README.md), especially **Installation**, **Known limitations** and **Privacy**.
- Laptop Widget is unsigned beta software. You build it yourself from this repository (see the README). Don't disable
  antivirus, SmartScreen or Gatekeeper; if your security software objects, report that as a bug.
- On Windows, the installer asks for administrator permission and offers to install the PawnIO driver, which it
  downloads from PawnIO's official GitHub release (so be online while installing). You can say no to PawnIO;
  temperatures then won't be available, but the rest works, and that's a useful test too.
- Have a trusted monitoring tool for comparison: **Task Manager** (Performance and Processes tabs) and optionally
  **HWiNFO** or **HWMonitor** on Windows; **Activity Monitor** on macOS.

## How to use it during the beta

Please use the widget over a few days in normal life:

1. **Normal use**: browsing, documents, video calls.
2. **Heavy use**: a game, video export, a large compile or many browser tabs for 10-15 minutes. No need to run stress
   tests or anything you wouldn't normally do.
3. **On the charger** and **on battery**, including charging from low.
4. **Sleep and wake**: close the lid for a while (and once overnight), then open it.
5. **Restart** the laptop at least once.

## Checklist

Mark each item Working / Not working / Incorrect reading / Not available / Not tested in a
[hardware compatibility report](../../issues/new?template=hardware_compatibility.yml). Open a
[bug report](../../issues/new?template=bug_report.yml) for anything that's wrong.

### Installation and start-up
1. **Installation**: the build script and installer complete; the options you chose took effect.
2. **First launch**: the widget appears; the tray/menu-bar icon appears; the welcome box (macOS) makes sense.
3. **Sensor detection**: which cards show values and which show "--" or are missing.

### Readings
4. **Temperature accuracy**: compare CPU temperature with HWiNFO/HWMonitor (Windows) at idle and under load. A few
   degrees' difference is normal (the widget shows a 5-second median); report bigger gaps.
5. **Battery monitoring**: charge %, charging/discharging, watts, health; compare charge % with the system battery icon.
   If a battery temperature is shown, does it stay plausible (usually 25-45 °C)?
6. **CPU load**: compare with Task Manager / Activity Monitor.
7. **Application identification**: is the top CPU app the one Task Manager shows? Does a busy app get flagged after
   about a minute?
8. **Thermal throttling**: under heavy load, does the throttling line change? (Intel on Windows; thermal pressure on macOS.)

### Disk monitoring
9. **Disk read speed** and 10. **Disk write speed**: unfold the Disk card. Copy a large file (a few GB) to another
   folder on the same drive and compare the widget with Task Manager → Performance → Disk (or Activity Monitor → Disk).
   Don't run disk benchmarks or anything that writes huge amounts of data repeatedly; one ordinary file copy is enough.
11. **Disk activity when idle**: with nothing happening, the values should drop to 0 or near it.
12. **Per-drive measurements**: Windows measures the disk that holds Windows (its name is shown in the Disk card, for
    example "0 C:"); copying to a USB drive or second disk should *not* show there. macOS shows all disks combined.
    Tell us if that's confusing or wrong.

### Wi-Fi
- **Wi-Fi card**: is the network name right? (On Windows 11 24H2+ and macOS 14+, the name and some details need
  Location allowed; tell us what you see either way.) Is the connection speed plausible (compare with Windows'
  Settings > Network > Wi-Fi > Properties, or the Mac's Option-click on the Wi-Fi icon)?
- Unfold it and start a large download or a video call: do the **download / upload** figures follow Task Manager's
  Performance > Wi-Fi graph (or Activity Monitor's Network tab)? They should drop to about 0 when idle.

### Chart and log
13. **Historical graph**: lines appear after about 5 seconds and fill 5 minutes; hovering shows values; clicking a
    legend entry hides and shows that line.
14. **CSV logging**: tray / menu-bar → Open logs folder → open `last-24h.csv` in a spreadsheet. Do rows appear once a
    second? After sleep, are the earlier rows still there?

### Size and layout
15. **Initial dimensions**: is the default size readable on your screen?
16. **Resizing**: drag the diagonal grip on the corner away from the screen edge. Is it smooth? Does the opposite
    corner stay put?
17. **Minimum and maximum**: drag as small and as large as it goes. Is anything clipped or overlapping?
18. **Layout adaptation**: past about 320 px wide, cards unfold; narrower, they fold. Does the chart redraw correctly?
19. **Readability at compact sizes**: are the CPU, battery, load and disk speed readings clear at the smallest size?
20. **Expanded sizes**: does extra information appear without breaking the layout? Try **right-click → Size → Expanded**
    and **right-click → Cards** to hide cards.
21. **Persistence**: quit and restart: is the size (and hidden cards/lines) remembered?
22. **Resolutions and scaling**: if you can, try another display-scaling setting or an external monitor. Does the
    widget stay on screen and readable?

### Running it day to day
23. **Startup**: with "open at login", does it start after a restart without asking for permission?
24. **Resource consumption**: in Task Manager / Activity Monitor, how much CPU and memory does Laptop Widget use?
    (Expect around 1-3% CPU on a modern laptop; tell us if it's more.)
25. **Sleep and wake**: after waking, do readings resume within a few seconds? Does the weather refresh?
26. **Uninstallation**: Windows: Settings → Apps. macOS: delete the app. Is everything removed as described in the README?

## What to include in reports

- App version (tray / menu-bar tooltip), OS and version, laptop make and **model**, processor.
- What you did, what you expected, what happened, and whether it happens again.
- Screenshots and logs are **optional**. Before sharing a log, open it and remove anything you don't want to share:
  it contains the names of the apps you were using (see [PRIVACY.md](PRIVACY.md)). Never include serial numbers,
  service tags, account names or your location.

Nothing is collected automatically: the project only sees what you choose to post.

## After you report

Your report is reviewed and labelled, you may be asked for more detail, and confirmed problems are fixed in a later
beta. When a fix lands you'll be asked to check that it works for you. See
[CONTRIBUTING.md](CONTRIBUTING.md#how-reports-are-handled).
