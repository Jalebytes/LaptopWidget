## What this changes

<!-- One or two sentences. Link the issue it fixes: "Fixes #123". -->

## How it was tested

- [ ] Windows: `.\build.ps1`, `--unit-tests` and `--log-selftest` pass
- [ ] macOS: `./build-app.sh` and `--selftest` pass
- [ ] Tried on real hardware (which laptop, OS and display scaling?):

## Checklist

- [ ] Hardware access stays read-only (no writes to the EC, MSRs, fan or power settings)
- [ ] No new network calls, telemetry or dependencies (or discussed in an issue first, and PRIVACY.md updated)
- [ ] New calculations have a unit test
- [ ] README / PRIVACY / CHANGELOG updated if behaviour changed
- [ ] No personal information, logs with personal data, credentials or binaries committed
