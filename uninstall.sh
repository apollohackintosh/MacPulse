#!/bin/bash
# MacPulse – stop it, remove it from login and delete the app.
set -u
BUNDLE_ID="com.aimindslab.macpulse"
launchctl bootout "gui/$(id -u)/$BUNDLE_ID" 2>/dev/null || true
pkill -x MacPulse 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/$BUNDLE_ID.plist"
rm -rf "$HOME/Applications/MacPulse.app"
defaults delete "$BUNDLE_ID" 2>/dev/null || true
echo "MacPulse removed."
