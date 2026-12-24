#!/usr/bin/env bash
# Registers attoy:// URL scheme and .xsh session-file association for the current user.
# Usage: scripts/register-protocol.sh [--binary /path/to/attoy] [--generate-only DIR]
set -euo pipefail

BINARY=""
GENERATE_ONLY=""
while [ $# -gt 0 ]; do
  case "$1" in
    --binary) BINARY="${2:?missing path}"; shift 2 ;;
    --generate-only) GENERATE_ONLY="${2:?missing dir}"; shift 2 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

if [ -z "$BINARY" ]; then
  if [ -x "artifacts/Attoy.app/Contents/MacOS/attoy" ]; then
    BINARY="$(cd "$(dirname "artifacts/Attoy.app/Contents/MacOS/attoy")" && pwd)/attoy"
  elif [ -x "artifacts/attoy-osx-arm64/attoy" ]; then
    BINARY="$(pwd)/artifacts/attoy-osx-arm64/attoy"
  elif command -v attoy >/dev/null 2>&1; then
    BINARY="$(command -v attoy)"
  else
    echo "Cannot find attoy binary; pass --binary /path/to/attoy" >&2; exit 1
  fi
fi
BINARY="$(cd "$(dirname "$BINARY")" && pwd)/$(basename "$BINARY")"

case "$(uname -s)" in
  Darwin)
    APP="${GENERATE_ONLY:-$HOME/Applications}/AttoyURL.app"
    mkdir -p "$APP/Contents/MacOS"
    cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>Attoy</string>
  <key>CFBundleIdentifier</key><string>com.kyssion.attoy.url</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>attoy-url</string>
  <key>CFBundleURLTypes</key><array><dict>
    <key>CFBundleURLName</key><string>com.kyssion.attoy.url</string>
    <key>CFBundleURLSchemes</key><array><string>attoy</string></array>
  </dict></array>
  <key>CFBundleDocumentTypes</key><array><dict>
    <key>CFBundleTypeName</key><string>Attoy SSH Session</string>
    <key>CFBundleTypeRole</key><string>Viewer</string>
    <key>CFBundleTypeExtensions</key><array><string>xsh</string></array>
  </dict></array>
</dict></plist>
PLIST
    cat > "$APP/Contents/MacOS/attoy-url" <<SCRIPT
#!/bin/sh
exec "$BINARY" "\$@"
SCRIPT
    chmod +x "$APP/Contents/MacOS/attoy-url"
    if [ -z "$GENERATE_ONLY" ]; then
      LSREG="/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister"
      [ -x "$LSREG" ] && "$LSREG" -f "$APP" || true
      echo "Registered attoy:// and .xsh via $APP"
    fi
    ;;
  Linux)
    DIR="${GENERATE_ONLY:-$HOME/.local/share/applications}"
    mkdir -p "$DIR"
    DESKTOP="$DIR/attoy.desktop"
    cat > "$DESKTOP" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Attoy
Comment=Cross-platform SSH terminal
Exec="$BINARY" %u
Icon=attoy
Terminal=false
Categories=Network;TerminalEmulator;
MimeType=x-scheme-handler/attoy;application/x-attoy-xsh;
DESKTOP
    if [ -z "$GENERATE_ONLY" ]; then
      command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$HOME/.local/share/applications" >/dev/null 2>&1 || true
      command -v xdg-mime >/dev/null 2>&1 && xdg-mime default attoy.desktop x-scheme-handler/attoy || true
      echo "Registered attoy:// and .xsh via $DESKTOP"
    fi
    ;;
  MINGW*|MSYS*|CYGWIN*)
    SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
    if [ -n "$GENERATE_ONLY" ]; then
      mkdir -p "$GENERATE_ONLY"
      sed "s|__BINARY__|${BINARY//\\/\\\\}|g" "$SCRIPT_DIR/attoy-url.reg.in" > "$GENERATE_ONLY/attoy-url.reg"
    else
      powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$SCRIPT_DIR/register-protocol.ps1" -BinaryPath "$BINARY"
    fi
    ;;
  *) echo "Unsupported OS" >&2; exit 1 ;;
esac
