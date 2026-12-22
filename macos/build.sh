#!/bin/zsh
# Builds TokenUsage.app into ./build.
#   --install    copy it to /Applications and launch it
#   --universal  build for both Apple silicon and Intel (used for releases)
set -euo pipefail
cd "$(dirname "$0")"

ARGS=(-c release)
for a in "$@"; do
  [[ "$a" == "--universal" ]] && ARGS+=(--arch arm64 --arch x86_64)
done

swift build "${ARGS[@]}"
BIN="$(swift build "${ARGS[@]}" --show-bin-path)/TokenUsage"
APP="build/TokenUsage.app"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/TokenUsage"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>TokenUsage</string>
  <key>CFBundleDisplayName</key><string>Token Usage</string>
  <key>CFBundleIdentifier</key><string>app.tokenusage.TokenUsage</string>
  <key>CFBundleExecutable</key><string>TokenUsage</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>2.0.0</string>
  <key>CFBundleVersion</key><string>2</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

codesign --force --sign - "$APP" >/dev/null
echo "Built $APP"

if [[ " $* " == *" --install "* ]]; then
  pkill -x TokenUsage 2>/dev/null || true
  rm -rf /Applications/TokenUsage.app
  cp -R "$APP" /Applications/
  open /Applications/TokenUsage.app
  echo "Installed to /Applications and launched"
fi
