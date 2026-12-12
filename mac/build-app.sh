#!/bin/sh
# Builds "Laptop Widget.app" (Apple Silicon + Intel) from source with an ad-hoc signature.
# Needs macOS 13+ and Apple's command-line developer tools (xcode-select --install).
#   cd mac && ./build-app.sh        -> build/Laptop Widget.app
set -eu
cd "$(dirname "$0")"
swift build -c release --arch arm64 --arch x86_64
BIN="$(swift build -c release --arch arm64 --arch x86_64 --show-bin-path)/LaptopWidget"
APP="build/Laptop Widget.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/LaptopWidget"
cp Info.plist "$APP/Contents/Info.plist"
codesign --force --deep --sign - "$APP"   # ad-hoc signature (no Developer ID; not notarised)
echo "Built: $(pwd)/$APP"
echo "Drag it into Applications and open it."
