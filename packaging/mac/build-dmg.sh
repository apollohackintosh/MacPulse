#!/bin/bash
# Builds MacPulse.app (with smartctl bundled inside) and packs it into a drag-to-Applications DMG.
# Usage: packaging/mac/build-dmg.sh <version>      (run on an Apple Silicon Mac with Xcode + Homebrew)
# Output: dist/MacPulse.dmg

set -euo pipefail
cd "$(dirname "$0")/../.."

VERSION="${1:-1.0.0}"
APP_NAME="MacPulse"
BUNDLE_ID="com.aimindslab.macpulse"
MIN_OS="14.0"
BUILD="build/release"
APP="$BUILD/$APP_NAME.app"

SWIFTC="$(xcrun -f swiftc)"; CLANG="$(xcrun -f clang)"; SDK="$(xcrun --sdk macosx --show-sdk-path)"
"$SWIFTC" --version | head -n 1

echo "==> Building $APP_NAME $VERSION"
rm -rf "$BUILD" dist
mkdir -p "$BUILD" dist
"$CLANG" -isysroot "$SDK" -c Sources/Sensors.c -o "$BUILD/Sensors.o" -O2 -arch arm64 -mmacosx-version-min="$MIN_OS"
"$SWIFTC" -sdk "$SDK" -O -swift-version 5 -parse-as-library \
  -target "arm64-apple-macos$MIN_OS" \
  -import-objc-header Sources/Sensors.h \
  Sources/*.swift "$BUILD/Sensors.o" \
  -framework AppKit -framework SwiftUI -framework IOKit \
  -framework SystemConfiguration -framework Combine -framework ServiceManagement \
  -o "$BUILD/$APP_NAME"

echo "==> Assembling the app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BUILD/$APP_NAME" "$APP/Contents/MacOS/$APP_NAME"

# SSD health: ship smartctl so users don't need Homebrew. It must only link system libraries.
SMARTCTL="$(brew --prefix)/sbin/smartctl"
[ -x "$SMARTCTL" ] || SMARTCTL="$(brew --prefix)/bin/smartctl"
if otool -L "$SMARTCTL" | tail -n +2 | grep -v -E '^\s+/(usr/lib|System/Library)/' ; then
  echo "smartctl links non-system libraries; refusing to bundle it" >&2; exit 1
fi
cp "$SMARTCTL" "$APP/Contents/MacOS/smartctl"
SMART_VERSION="$("$SMARTCTL" --version | head -n 1)"
echo "    bundled: $SMART_VERSION"

# Icon from the shared 1024 px artwork
ICONSET="$BUILD/AppIcon.iconset"
mkdir -p "$ICONSET"
for s in 16 32 128 256 512; do
  sips -z $s $s packaging/icons/pulse-1024.png --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
  sips -z $((s*2)) $((s*2)) packaging/icons/pulse-1024.png --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$APP_NAME</string>
  <key>CFBundleDisplayName</key><string>$APP_NAME</string>
  <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
  <key>CFBundleExecutable</key><string>$APP_NAME</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>$MIN_OS</string>
  <key>LSUIElement</key><true/>
  <key>LSArchitecturePriority</key><array><string>arm64</string></array>
  <key>NSHumanReadableCopyright</key><string>© 2026 AI Minds Lab</string>
</dict>
</plist>
PLIST

# Ad-hoc signature (Apple Silicon refuses to run unsigned code). Sign the helper first, then the app.
codesign --force --sign - "$APP/Contents/MacOS/smartctl"
codesign --force --sign - "$APP"
codesign --verify --deep --strict "$APP"

echo "==> Making the DMG"
STAGE="$BUILD/dmg"
mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
cat > "$STAGE/Read Me First.txt" <<TXT
Drag MacPulse onto Applications, then open it from your Applications folder.

The first time, macOS may say it can't check MacPulse for malicious software
(this build isn't notarised by Apple). Open System Settings > Privacy & Security,
scroll down and click "Open Anyway" next to MacPulse. You only do this once.

MacPulse then adds itself to your login items so it starts every time you log in.
Includes smartctl from smartmontools (GPL-2.0, https://www.smartmontools.org) for SSD health.
TXT
hdiutil create -volname "$APP_NAME" -srcfolder "$STAGE" -ov -format UDZO -fs HFS+ "dist/$APP_NAME.dmg"
hdiutil verify "dist/$APP_NAME.dmg"
ls -lh "dist/$APP_NAME.dmg"
