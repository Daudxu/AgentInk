#!/usr/bin/env bash
set -euo pipefail

TAG="${1:-dev}"
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
cd "$SCRIPT_DIR"

python3 -m pip install --upgrade pip >/dev/null
python3 -m pip install -r requirements.txt pyinstaller >/dev/null

rm -rf build dist dmg_stage
python3 -m PyInstaller \
  --noconfirm \
  --clean \
  --windowed \
  --name EInkMonitorManager \
  --add-data "../windows/ui.html:." \
  app.py

APP_PATH="dist/EInkMonitorManager.app"
PLIST="$APP_PATH/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Delete :NSBluetoothAlwaysUsageDescription" "$PLIST" >/dev/null 2>&1 || true
/usr/libexec/PlistBuddy -c "Add :NSBluetoothAlwaysUsageDescription string AgentInk 需要蓝牙权限以扫描并连接 EInkMonitor 墨水屏。" "$PLIST"
/usr/libexec/PlistBuddy -c "Set :CFBundleIdentifier com.agentink.einkmonitormanager" "$PLIST" 2>/dev/null || \
  /usr/libexec/PlistBuddy -c "Add :CFBundleIdentifier string com.agentink.einkmonitormanager" "$PLIST"

codesign --force --deep --sign - "$APP_PATH"

mkdir -p dmg_stage
cp -R "$APP_PATH" dmg_stage/
ln -s /Applications dmg_stage/Applications

DMG_PATH="dist/AgentInk-${TAG}-macos-arm64.dmg"
hdiutil create -volname "EInkMonitorManager" -srcfolder dmg_stage -ov -format UDZO "$DMG_PATH"
rm -rf dmg_stage

echo "$SCRIPT_DIR/$DMG_PATH"
