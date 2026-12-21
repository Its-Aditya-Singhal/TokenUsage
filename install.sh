#!/bin/bash
# Token Usage installer for macOS.
#   Install:    curl -fsSL https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.sh | bash
#   Uninstall:  curl -fsSL https://raw.githubusercontent.com/Its-Aditya-Singhal/TokenUsage/main/install.sh | bash -s -- --uninstall
set -euo pipefail

REPO="Its-Aditya-Singhal/TokenUsage"
APP_NAME="TokenUsage.app"

say() { printf '\033[1m==>\033[0m %s\n' "$*"; }
die() { printf '\033[31mError:\033[0m %s\n' "$*" >&2; exit 1; }

[[ "$(uname -s)" == "Darwin" ]] || die "This installer is for macOS. On Windows, run install.ps1 (see the README)."

major="$(sw_vers -productVersion | cut -d. -f1)"
(( major >= 14 )) || die "Token Usage needs macOS 14 (Sonoma) or newer. This Mac has $(sw_vers -productVersion)."

# Prefer /Applications, fall back to ~/Applications when it is not writable.
DEST="/Applications"
[[ -w "$DEST" ]] || { DEST="$HOME/Applications"; mkdir -p "$DEST"; }

if [[ "${1:-}" == "--uninstall" ]]; then
  pkill -x TokenUsage 2>/dev/null || true
  rm -rf "/Applications/$APP_NAME" "$HOME/Applications/$APP_NAME"
  defaults delete app.tokenusage.TokenUsage 2>/dev/null || true
  say "Token Usage removed."
  exit 0
fi

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

say "Downloading the latest release…"
if curl -fsSL -o "$tmp/TokenUsage-macos.zip" "https://github.com/$REPO/releases/latest/download/TokenUsage-macos.zip"; then
  ditto -x -k "$tmp/TokenUsage-macos.zip" "$tmp/out"
  app="$tmp/out/$APP_NAME"
else
  say "No release download available, building from source instead…"
  command -v swift >/dev/null 2>&1 || die "Building needs the Xcode command line tools. Run: xcode-select --install, then run this installer again."
  git clone --depth 1 "https://github.com/$REPO.git" "$tmp/src"
  "$tmp/src/macos/build.sh"
  app="$tmp/src/macos/build/$APP_NAME"
fi
[[ -d "$app" ]] || die "The download did not contain $APP_NAME."

say "Installing to $DEST…"
pkill -x TokenUsage 2>/dev/null || true
rm -rf "$DEST/$APP_NAME"
ditto "$app" "$DEST/$APP_NAME"
# The app is not notarized; clear the download flag so Gatekeeper lets it open.
xattr -dr com.apple.quarantine "$DEST/$APP_NAME" 2>/dev/null || true

open "$DEST/$APP_NAME"
say "Done. Move the pointer to the right edge of your main screen, a little above the middle."
