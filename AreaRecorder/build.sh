#!/bin/bash
# Builds "build/Area Recorder.app" (universal: Apple Silicon + Intel), macOS 15+.
set -euo pipefail
cd "$(dirname "$0")"

APP="build/Area Recorder.app"
rm -rf "$APP" build/obj
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" build/obj

for ARCH in arm64 x86_64; do
  swiftc -swift-version 5 -O -target "$ARCH-apple-macos15.0" Sources/*.swift \
    -o "build/obj/AreaRecorder-$ARCH"
done
lipo -create build/obj/AreaRecorder-arm64 build/obj/AreaRecorder-x86_64 \
  -output "$APP/Contents/MacOS/AreaRecorder"

cp Info.plist "$APP/Contents/Info.plist"
codesign --force --sign - "$APP"
echo "Built: $APP"
