# Support

Laptop Widget is a volunteer beta project. There is no phone or email support; everything happens on GitHub, in public.

## Where to get help

| You want to… | Go to |
|---|---|
| Report something broken or a wrong reading | [Bug report](../../issues/new?template=bug_report.yml) |
| Tell us how it works on your laptop | [Hardware compatibility report](../../issues/new?template=hardware_compatibility.yml) |
| Ask a question or join the beta | the repository's **Discussions** tab, or [general feedback](../../issues/new?template=general_feedback.yml) |
| Suggest a feature | [Feature request](../../issues/new?template=feature_request.yml) |
| Report a security problem | privately, see [SECURITY.md](SECURITY.md) |

Please search existing issues first. Responses usually come within a week.

## Supported systems

- Targets: **Windows 10 and 11, 64-bit** and **macOS 13 or newer** (Apple Silicon and Intel).
- Actually tested so far: Windows 11 on one Intel laptop, and macOS build machines without a display. See the
  [compatibility table](README.md#d-supported-systems).
- Not supported: 32-bit Windows, Windows on ARM, Linux, desktop PCs (most features work, but the app is designed for laptops).

## Common questions

**The CPU temperature shows "--".** On Windows, temperatures need administrator rights and the PawnIO driver (both set
up by the installer, which downloads PawnIO from GitHub). If you declined PawnIO or were offline while installing,
re-run the installer while online, or install PawnIO from pawnio.eu. A restart may be needed after PawnIO is installed.

**There's no battery temperature.** Many laptops don't report it. That's expected, but please say so in a hardware report.

**The disk speed doesn't change when I copy to a USB drive.** On Windows, the widget measures only the disk that holds
Windows (its name is shown in the Disk card). macOS shows all disks combined.

**Windows or my antivirus warns about the app.** It isn't code-signed yet. Don't disable your security software;
report the warning (with the exact message) as a bug.

**Where are the logs?** Tray / menu-bar icon → Open logs folder. See [PRIVACY.md](PRIVACY.md) for what they contain.

**How do I stop all internet access?** Switch off "Outdoor weather" in the right-click, tray or menu-bar menu.

**How do I remove it?** See [Uninstalling](README.md#uninstalling).

## Known limitations

See [README → Known limitations](README.md#f-known-limitations).
