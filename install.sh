#!/bin/bash
# MacPulse – build, install to ~/Applications and start automatically at login.
# Usage:  cd MacPulse && ./install.sh
# Needs Xcode or the Xcode command line tools (xcode-select --install).

set -euo pipefail
cd "$(dirname "$0")"

APP_NAME="MacPulse"
BUNDLE_ID="com.aimindslab.macpulse"
MIN_OS="14.0"
LOG="$PWD/build.log"
exec > >(tee "$LOG") 2>&1

echo "==> Checking tools"
# Use Xcode's toolchain via xcrun so a Swiftly/other swiftc on PATH can't shadow it.
if ! SWIFTC="$(xcrun -f swiftc 2>/dev/null)" || ! CLANG="$(xcrun -f clang 2>/dev/null)"; then
  echo "Swift isn't installed. Run:  xcode-select --install   then run this script again."
  exit 1
fi
SDK="$(xcrun --sdk macosx --show-sdk-path)"
if [ "$(uname -m)" != "arm64" ]; then
  echo "MacPulse is built for Apple Silicon Macs."
  exit 1
fi
"$SWIFTC" --version 2>&1 | head -n 1

echo "==> Building"
rm -rf build
mkdir -p build
"$CLANG" -isysroot "$SDK" -c Sources/Sensors.c -o build/Sensors.o -O2 -arch arm64 -mmacosx-version-min="$MIN_OS"
"$SWIFTC" -sdk "$SDK" -O -swift-version 5 -parse-as-library \
  -target "arm64-apple-macos$MIN_OS" \
  -import-objc-header Sources/Sensors.h \
  Sources/*.swift build/Sensors.o \
  -framework AppKit -framework SwiftUI -framework IOKit \
  -framework SystemConfiguration -framework Combine \
  -o "build/$APP_NAME"

echo "==> Packaging"
APP="build/$APP_NAME.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "build/$APP_NAME" "$APP/Contents/MacOS/$APP_NAME"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$APP_NAME</string>
  <key>CFBundleDisplayName</key><string>$APP_NAME</string>
  <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
  <key>CFBundleExecutable</key><string>$APP_NAME</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>$MIN_OS</string>
  <key>LSUIElement</key><true/>
  <key>NSHumanReadableCopyright</key><string>© 2026 AI Minds Lab</string>
</dict>
</plist>
PLIST
codesign --force --sign - "$APP"

echo "==> Installing to ~/Applications"
DEST="$HOME/Applications/$APP_NAME.app"
PLIST_PATH="$HOME/Library/LaunchAgents/$BUNDLE_ID.plist"
launchctl bootout "gui/$(id -u)/$BUNDLE_ID" 2>/dev/null || true
pkill -x "$APP_NAME" 2>/dev/null || true
mkdir -p "$HOME/Applications" "$HOME/Library/LaunchAgents"
rm -rf "$DEST"
cp -R "$APP" "$DEST"

echo "==> Starting at login"
cat > "$PLIST_PATH" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>$BUNDLE_ID</string>
  <key>ProgramArguments</key>
  <array><string>$DEST/Contents/MacOS/$APP_NAME</string></array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key>
  <dict><key>SuccessfulExit</key><false/></dict>
  <key>LimitLoadToSessionType</key><string>Aqua</string>
  <key>ProcessType</key><string>Interactive</string>
</dict>
</plist>
PLIST
launchctl bootstrap "gui/$(id -u)" "$PLIST_PATH"

echo
echo "MacPulse is running and will start every time you log in."
echo "Drag the dashboard anywhere; use the gauge icon in the menu bar for options."
if ! command -v smartctl >/dev/null 2>&1; then
  echo
  echo "Optional: for SSD health (wear, TB written, power-on hours) run:"
  echo "  brew install smartmontools"
fi
