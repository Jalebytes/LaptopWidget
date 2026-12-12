# Contributing

Laptop Widget is in public beta. The most valuable contributions right now are **reproducible bug reports** and
**hardware compatibility reports** from laptops we haven't tested. Code contributions are welcome too.

## Reporting issues

Use the forms (they ask for exactly what's needed):

- [Bug report](../../issues/new?template=bug_report.yml): something doesn't work or shows the wrong value.
- [Hardware compatibility report](../../issues/new?template=hardware_compatibility.yml): how each feature behaves on your laptop.
- [Feature request](../../issues/new?template=feature_request.yml) · [General feedback](../../issues/new?template=general_feedback.yml).
- Security vulnerabilities: privately, see [SECURITY.md](SECURITY.md). Never in a public issue.

A good bug report is **reproducible**:

1. Search existing issues first; add your laptop and details to a matching one instead of opening a duplicate.
2. Give the app version, OS version/build, laptop make and model, processor, and whether it was on charger or battery.
3. List exact steps: what you did, what you expected, what you saw.
4. Say how often it happens and whether restarting the widget fixes it.
5. For a wrong reading, say what a trusted tool (Task Manager, HWiNFO, Activity Monitor) showed at the same time.
6. Screenshots and logs are optional. Check a log before attaching it; it lists the apps you were using.
   Never post serial numbers, service tags, names, email addresses or locations.

## How reports are handled

Every issue goes through the same lifecycle:

1. **Submitted**: gets the `needs-triage` label.
2. **Initial review** within about a week.
3. **Missing information requested** (`needs-information`). Issues waiting for the reporter for 30 days may be closed;
   they can be reopened at any time.
4. **Classified** by area (`cpu`, `battery`, `disk-read`, `resizing`…), platform (`windows`, `macos`) and priority
   (`critical`, `high`, `medium`, `low`). The laptop model and OS go into the issue title or first comment, so we keep
   a record of which hardware is affected.
5. **Reproduction attempted** (`reproducible` once it can be triggered). Hardware-specific problems often can't be
   reproduced on the maintainer's laptop; that alone is **not** a reason to close an issue. We may ask the reporter to
   try a diagnostic build instead.
6. **Confirmed** issues (`confirmed`) enter the development queue for a beta milestone.
7. **Fix implemented** (`in-progress`).
8. **Fix tested** against the original steps and, where possible, the original hardware.
9. **Released** in a beta (`fixed`, milestone set).
10. **Reporter asked to verify** the fix on their laptop.
11. **Closed** after verification, or after 30 days without a reply to the verification request.

Other outcomes: `duplicate` (linked to the original), `wontfix` (with an explanation, e.g. outside the project's
purpose).

Priorities:

- **critical**: data loss, security problem, crash on start, can't install or uninstall.
- **high**: a main feature broken or a reading clearly wrong on common hardware.
- **medium**: a feature partly wrong, or broken on less common hardware.
- **low**: cosmetic or minor.

## Code contributions

### Project layout

| Path | What |
|---|---|
| `src/` | Windows app (C# 5, WPF, .NET Framework 4.8): `Sampler.cs` reads sensors, `WidgetWindow.cs` is the UI, `CsvLog.cs` the 24-hour log, `Calc.cs` shared calculations, `UnitTests.cs` / `LogSelfTest.cs` tests |
| `installer/` | Windows installer/uninstaller (`Setup.cs`) |
| `build.ps1` | Builds the Windows app and installer with the C# compiler built into Windows; downloads pinned dependencies |
| `lib/lhm.sha256` | Pinned SHA-256 of each LibreHardwareMonitor DLL (the DLLs themselves are downloaded, not committed) |
| `mac/` | macOS app (Swift 5, SwiftUI, Swift Package Manager) and `build-app.sh` |
| `.github/` | Issue forms, CI workflows, Dependabot |

### Building and testing

- **Windows:** `.\build.ps1 -NoInstaller`, then
  `app\LaptopWidget.exe --unit-tests <folder>` and `app\LaptopWidget.exe --log-selftest <folder>`
  (results in `unit-tests.txt` / `log-selftest.txt`; exit code 0 = passed). `--demo --test <folder> <seconds>` runs the
  widget with simulated sensors and writes screenshots and layout measurements.
- **macOS:** `cd mac && swift build && swift run LaptopWidget --selftest` (sensor read-out, rolling-log test and unit
  checks; non-zero exit on failure). `--demo` shows simulated sensors.
- CI runs all of these on every pull request. A green build shows the code compiles and the logic tests pass; it
  **doesn't** prove sensors work on real laptops.

### Guidelines

- Keep the Windows code compatible with the C# 5 compiler built into Windows (no `$""`, `?.`, expression-bodied members).
- Hardware access must stay **read-only**. Pull requests that write to the embedded controller, MSRs or fan/power
  settings won't be accepted.
- Don't add network calls, telemetry or new third-party dependencies without discussing it in an issue first;
  privacy-relevant changes must update [PRIVACY.md](PRIVACY.md).
- Add a test to `src/UnitTests.cs` (or the macOS self-test) for new calculations.
- Describe what you tested and on which hardware in the pull request.
- By contributing you agree your contribution is licensed under the project's [MIT licence](LICENSE).
- Be respectful: see the [Code of Conduct](CODE_OF_CONDUCT.md).
