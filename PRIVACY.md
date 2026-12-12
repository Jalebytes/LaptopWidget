# Privacy

This describes what Laptop Widget v0.1.0-beta.1 actually does with data, as checked against its source code
(`src/` for Windows, `mac/Sources/` for macOS). If the app ever behaves differently from this page, that's a bug:
please report it (privately if it's a security problem, see [SECURITY.md](SECURITY.md)).

## Summary

- **No telemetry, no analytics, no crash reporting, no accounts.** Nothing is sent to the developer, ever. There is no
  developer server.
- **The only network traffic is the optional outdoor weather** in the header. Switch weather off and the app makes no
  network connections at all. (The Windows installer also downloads the PawnIO driver from GitHub if you choose to
  install it; see below.)
- Everything else (sensor readings, logs, settings) stays on your computer.

## What stays on your computer

| Data | Where | Contains |
|---|---|---|
| Settings | Windows: `%APPDATA%\LaptopWidget\settings.ini`. macOS: the app's preferences (UserDefaults) | Thresholds, layout, widget size, hidden cards and chart lines, "start in background", weather on/off. No personal information. |
| 24-hour log | Windows: `C:\Program Files\Laptop Widget\logs\` (fallback `%LOCALAPPDATA%\LaptopWidget\logs`). macOS: `~/Library/Application Support/LaptopWidget/logs/` | See below. |
| Live readings | Memory only | Shown in the widget; the 5-minute chart history is not saved. |

### What the log records

One row per second (`last-24h.csv`, built from hourly part files in `logs/parts/`):

- timestamp (local time);
- CPU temperature (median and per core), package temperature, load, clock speed, package power, throttling flags
  (Windows) or thermal-pressure level and Low Power Mode (macOS);
- battery temperature, charge %, charging state, voltage, current, power;
- SSD temperature, **disk read and write speed** (MB/s) of the measured disk;
- Wi-Fi connection speed, receive/send link speeds, signal %, and live download/upload speed (Mbps). **Not** the Wi-Fi
  network name;
- RAM used/total, system drive used/total;
- **the name of the process using the most CPU** and its share (for example `chrome`, `Teams`), and on Windows,
  when that process is `svchost`, the names of the Windows services it was running (for example "Windows Update");
- the outdoor temperature and humidity, if weather is on.

It does **not** record: your location or coordinates, IP address, place name, user name, computer name, file names,
window titles, web addresses, keystrokes or the contents of anything.

Process names can still reveal what you were doing and when. **Review a log before sharing it**, and delete rows or the
`top_cpu_app` / `top_cpu_services` columns if you prefer. Sharing logs with this project is always optional; the app
never uploads them.

On Windows the logs folder is inside Program Files, which **every account on the PC can read**. Uninstalling deletes it.

## Wi-Fi

The Wi-Fi card reads the connection from the operating system: network name, connection speed, signal, Wi-Fi generation,
channel, and how much the laptop is downloading and uploading right now (from the adapter's byte counters). It sends
and downloads **nothing** to measure this; it isn't a speed test. The network name is shown in the widget only, never
logged. Windows 11 (24H2 and later) and macOS (14 and later) give apps the network name and some details only when
Location is allowed; on Windows the widget then falls back to Windows' own name for the network.

## Network connections (outdoor weather only)

All requests use HTTPS and send the header `User-Agent: LaptopWidget/1.0`, which identifies the app but not you or
your computer. No cookies, account or API key are used.

| Service | When | What it receives | Why |
|---|---|---|---|
| [ipwho.is](https://ipwho.is) | Windows: at most once an hour, when device location isn't available. macOS: when location permission is declined or unavailable | Your **public IP address** (inherent in any internet request) | To estimate your city and its coordinates |
| [BigDataCloud](https://www.bigdatacloud.com) (Windows only) | At most once an hour, only when Windows location services give the app a position | **Latitude and longitude rounded to 2 decimals (about 1 km)**, and your IP address | To turn the coordinates into a place name for the tooltip |
| Apple (macOS only) | When macOS location services give the app a position | The coordinates, via Apple's own geocoder (`CLGeocoder`), under Apple's privacy policy | Place name for the tooltip |
| [Open-Meteo](https://open-meteo.com) | At most every 15 minutes | **Latitude and longitude rounded to 2 decimals (about 1 km)**, and your IP address | Current temperature, humidity and weather |

### Location

- **Windows:** the app asks the Windows location service only if you allow desktop apps to use location
  (Settings → Privacy & security → Location). Otherwise it uses the IP-based estimate.
- **macOS:** macOS asks you once for permission ("While Using"). If you decline, the IP-based estimate is used.
- The place name is shown in the weather tooltip and is not saved or logged.

### Turning it off

Weather can be switched off in the Windows installer, the widget's right-click menu ("Outdoor weather (uses the
internet)"), the Windows tray menu, the macOS menu-bar menu, and the macOS welcome box. When off, the weather service
stops completely: no location lookups, no weather requests, nothing shown. On macOS the weather service stays off on
the very first launch until you've answered the welcome box.

## The Windows installer

If you leave "Install the PawnIO driver" ticked, the installer downloads PawnIO's official installer from GitHub
(`github.com`, which redirects to GitHub's file server). GitHub receives your IP address and the header
`User-Agent: LaptopWidget-Setup/<version>`. Nothing else is sent. Untick the option (or install PawnIO yourself) and the
installer makes no network connections.

## Operating-system permissions

- **Windows:** administrator rights (granted once at install through a scheduled task) and the PawnIO driver are used
  to read hardware sensors; see [SECURITY.md](SECURITY.md) for exactly what is read. Location: only if you allow it.
- **macOS:** no administrator rights. Location: only if you allow it. Login item: only if you choose "Open at Login".

## Testers and bug reports

Issues and comments on GitHub are public. Don't include serial numbers, service tags, your name, email address,
location or anything else personal. Screenshots and logs are optional; check them before attaching. The beta does not
collect anything automatically.
