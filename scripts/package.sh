#!/usr/bin/env bash
# Builds self-contained Attoy release artifacts for a RID.
# - macOS: Attoy.app bundle (Info.plist registers attoy:// and .xsh), zip and dmg;
#   optional Developer ID signing/notarization when MACOS_SIGN_IDENTITY and
#   NOTARY_PROFILE (or NOTARY_APPLE_ID/TEAM_ID/APP_PASSWORD) are set.
# - Linux: tar.gz and optionally .deb when dpkg-deb exists.
# - Windows: zip (PowerShell Compress-Archive or zip).
set -euo pipefail

cd "$(dirname "$0")/.."
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1; then DOTNET="dotnet"; fi

RID="${1:-}"
if [ -z "$RID" ]; then
  case "$(uname -s)-$(uname -m)" in
    Darwin-arm64) RID="osx-arm64" ;;
    Darwin-x86_64) RID="osx-x64" ;;
    Linux-x86_64) RID="linux-x64" ;;
    Linux-aarch64) RID="linux-arm64" ;;
    MINGW*|MSYS*|CYGWIN*) RID="win-x64" ;;
    *) echo "Unknown platform; pass a RID explicitly (osx-arm64, osx-x64, linux-x64, linux-arm64, win-x64)" >&2; exit 1 ;;
  esac
fi

VERSION="${ATTOY_VERSION:-0.1.0-dev}"
PUBLISH_DIR="artifacts/attoy-$RID"
rm -rf "$PUBLISH_DIR"
mkdir -p "$PUBLISH_DIR"

"$DOTNET" publish src/Attoy.App/Attoy.App.csproj \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=false -p:Version="${VERSION%%-*}" \
  -o "$PUBLISH_DIR"

echo "Published self-contained Attoy to $PUBLISH_DIR"

case "$RID" in
  osx-*)
    APP_DIR="artifacts/Attoy.app"
    rm -rf "$APP_DIR"
    mkdir -p "$APP_DIR/Contents/MacOS" "$APP_DIR/Contents/Resources"
    cp -R "$PUBLISH_DIR/"* "$APP_DIR/Contents/MacOS/"
    cp src/Attoy.App/Assets/attoy.png "$APP_DIR/Contents/Resources/attoy.png"
    cat > "$APP_DIR/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Attoy</string>
  <key>CFBundleDisplayName</key><string>Attoy</string>
  <key>CFBundleIdentifier</key><string>com.kyssion.attoy</string>
  <key>CFBundleVersion</key><string>${VERSION}</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleExecutable</key><string>attoy</string>
  <key>CFBundleIconFile</key><string>attoy.png</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>CFBundleURLTypes</key>
  <array>
    <dict>
      <key>CFBundleURLName</key><string>com.kyssion.attoy.url</string>
      <key>CFBundleURLSchemes</key><array><string>attoy</string></array>
    </dict>
  </array>
  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key><string>Attoy SSH Session</string>
      <key>CFBundleTypeRole</key><string>Viewer</string>
      <key>CFBundleTypeExtensions</key><array><string>xsh</string></array>
    </dict>
  </array>
</dict>
</plist>
PLIST
    if [ -n "${MACOS_SIGN_IDENTITY:-}" ]; then
      echo "Signing $APP_DIR with $MACOS_SIGN_IDENTITY"
      codesign --deep --force --options runtime --sign "$MACOS_SIGN_IDENTITY" "$APP_DIR"
    else
      echo "MACOS_SIGN_IDENTITY not set; skipping codesign (ad-hoc signing bundle)"
      codesign --deep --force --sign - "$APP_DIR" >/dev/null 2>&1 || true
    fi
    rm -f "artifacts/Attoy-$RID.zip"
    ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" "artifacts/Attoy-$RID.zip"
    if [ -n "${MACOS_SIGN_IDENTITY:-}" ]; then
      if [ -n "${NOTARY_PROFILE:-}" ]; then
        echo "Submitting zip for notarization with profile $NOTARY_PROFILE"
        xcrun notarytool submit "artifacts/Attoy-$RID.zip" --keychain-profile "$NOTARY_PROFILE" --wait
        xcrun stapler staple "$APP_DIR"
      elif [ -n "${NOTARY_APPLE_ID:-}" ] && [ -n "${NOTARY_TEAM_ID:-}" ] && [ -n "${NOTARY_APP_PASSWORD:-}" ]; then
        xcrun notarytool submit "artifacts/Attoy-$RID.zip" --apple-id "$NOTARY_APPLE_ID" --team-id "$NOTARY_TEAM_ID" --password "$NOTARY_APP_PASSWORD" --wait
        xcrun stapler staple "$APP_DIR"
      else
        echo "No notarization credentials; skipping notarytool"
      fi
    fi
    if command -v hdiutil >/dev/null 2>&1; then
      STAGE="artifacts/dmg-stage"
      rm -rf "$STAGE"
      mkdir -p "$STAGE"
      cp -R "$APP_DIR" "$STAGE/Attoy.app"
      ln -s /Applications "$STAGE/Applications"
      rm -f "artifacts/Attoy-$RID.dmg"
      hdiutil create -volname "Attoy" -srcfolder "$STAGE" -ov -format UDZO "artifacts/Attoy-$RID.dmg" >/dev/null
      rm -rf "$STAGE"
    fi
    (cd artifacts && shasum -a 256 "Attoy-$RID.zip" > "SHA256SUMS-$RID.txt" && [ ! -f "Attoy-$RID.dmg" ] || shasum -a 256 "Attoy-$RID.dmg" >> "SHA256SUMS-$RID.txt")
    ;;
  linux-*)
    STAGE_LINUX="artifacts/linux-stage"
    rm -rf "$STAGE_LINUX"
    mkdir -p "$STAGE_LINUX"
    cp -R "$PUBLISH_DIR" "$STAGE_LINUX/attoy-$RID"
    cp scripts/attoy.desktop "$STAGE_LINUX/attoy.desktop"
    cp src/Attoy.App/Assets/attoy.png "$STAGE_LINUX/attoy.png"
    rm -f "artifacts/Attoy-$RID.tar.gz"
    tar -czf "artifacts/Attoy-$RID.tar.gz" -C "$STAGE_LINUX" "attoy-$RID" "attoy.desktop" "attoy.png"
    rm -rf "$STAGE_LINUX"
    if command -v appimagetool >/dev/null 2>&1; then
      APPIMAGE_DIR="artifacts/AppDir-$RID"
      rm -rf "$APPIMAGE_DIR"
      mkdir -p "$APPIMAGE_DIR/usr/bin" "$APPIMAGE_DIR/usr/share/applications" "$APPIMAGE_DIR/usr/share/icons/hicolor/64x64/apps"
      cp -R "$PUBLISH_DIR/"* "$APPIMAGE_DIR/usr/bin/"
      cp src/Attoy.App/Assets/attoy.png "$APPIMAGE_DIR/usr/share/icons/hicolor/64x64/apps/attoy.png"
      cp src/Attoy.App/Assets/attoy.png "$APPIMAGE_DIR/attoy.png"
      sed 's|^Exec=.*|Exec=attoy %u|' scripts/attoy.desktop > "$APPIMAGE_DIR/attoy.desktop"
      cat > "$APPIMAGE_DIR/AppRun" <<'APPRUN'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/bin/attoy" "$@"
APPRUN
      chmod +x "$APPIMAGE_DIR/AppRun"
      ARCH_APPIMAGE="x86_64"; [ "$RID" = "linux-arm64" ] && ARCH_APPIMAGE="aarch64"
      ARCH="$ARCH_APPIMAGE" appimagetool "$APPIMAGE_DIR" "artifacts/Attoy-$RID.AppImage" >/dev/null 2>&1 || true
      rm -rf "$APPIMAGE_DIR"
    fi
    if command -v rpmbuild >/dev/null 2>&1; then
      RPM_TOP="artifacts/rpmbuild-$RID"
      rm -rf "$RPM_TOP"
      mkdir -p "$RPM_TOP"/{BUILD,RPMS,SOURCES,SPECS,SRPMS}
      cp "artifacts/Attoy-$RID.tar.gz" "$RPM_TOP/SOURCES/"
      cp scripts/attoy.desktop "$RPM_TOP/SOURCES/attoy.desktop"
      cp src/Attoy.App/Assets/attoy.png "$RPM_TOP/SOURCES/attoy.png"
      ARCH_RPM="x86_64"; [ "$RID" = "linux-arm64" ] && ARCH_RPM="aarch64"
      sed -e "s/__VERSION__/${VERSION%%-*}/g" -e "s/__ARCH__/$ARCH_RPM/g" -e "s/__RID__/$RID/g" scripts/rpm/attoy.spec.in > "$RPM_TOP/SPECS/attoy.spec"
      rpmbuild --define "_topdir $PWD/$RPM_TOP" -bb "$RPM_TOP/SPECS/attoy.spec" >/dev/null 2>&1 || true
      find "$RPM_TOP/RPMS" -name '*.rpm' -exec cp {} artifacts/ \;
      rm -rf "$RPM_TOP"
    fi
    if command -v dpkg-deb >/dev/null 2>&1; then
      DEB_ROOT="artifacts/deb-$RID"
      rm -rf "$DEB_ROOT"
      mkdir -p "$DEB_ROOT/DEBIAN" "$DEB_ROOT/usr/lib/attoy" "$DEB_ROOT/usr/bin" "$DEB_ROOT/usr/share/applications" "$DEB_ROOT/usr/share/icons/hicolor/64x64/apps"
      cp -R "$PUBLISH_DIR/"* "$DEB_ROOT/usr/lib/attoy/"
      cp src/Attoy.App/Assets/attoy.png "$DEB_ROOT/usr/share/icons/hicolor/64x64/apps/attoy.png"
      ln -s /usr/lib/attoy/attoy "$DEB_ROOT/usr/bin/attoy"
      cat > "$DEB_ROOT/usr/share/applications/attoy.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Attoy
Comment=Cross-platform SSH terminal
Exec=/usr/lib/attoy/attoy %u
Icon=attoy
Terminal=false
Categories=Network;TerminalEmulator;
MimeType=x-scheme-handler/attoy;application/x-attoy-xsh;
DESKTOP
      ARCH="amd64"; [ "$RID" = "linux-arm64" ] && ARCH="arm64"
      cat > "$DEB_ROOT/DEBIAN/control" <<CONTROL
Package: attoy
Version: ${VERSION%%-*}
Section: net
Priority: optional
Architecture: $ARCH
Maintainer: Kyssion <attoy@users.noreply.github.com>
Description: Attoy SSH/terminal workspace
CONTROL
      dpkg-deb --build "$DEB_ROOT" "artifacts/Attoy-$RID.deb" >/dev/null
      rm -rf "$DEB_ROOT"
    fi
    (cd artifacts && sha256sum "Attoy-$RID.tar.gz" > "SHA256SUMS-$RID.txt")
    ;;
  win-*)
    if [ -n "${WINDOWS_CERT_PFX:-}" ] && [ -f "${WINDOWS_CERT_PFX}" ]; then
      SIGNC="$(command -v signtool.exe 2>/dev/null || command -v signtool 2>/dev/null || true)"
      if [ -n "$SIGNC" ]; then
        echo "Signing Windows executable with ${WINDOWS_CERT_PFX}"
        "$SIGNC" sign /fd SHA256 /f "${WINDOWS_CERT_PFX}" /p "${WINDOWS_CERT_PASSWORD:-}" \
          /tr "${WINDOWS_TIMESTAMP_URL:-http://timestamp.digicert.com}" /td SHA256 "$PUBLISH_DIR/attoy.exe" || true
      else
        echo "signtool not found; skipping Windows signing"
      fi
    fi
    rm -f "artifacts/Attoy-$RID.zip"
    if command -v zip >/dev/null 2>&1; then
      (cd artifacts && zip -qr "Attoy-$RID.zip" "attoy-$RID")
    elif command -v powershell.exe >/dev/null 2>&1; then
      powershell.exe -NoProfile -Command "Compress-Archive -Path 'artifacts/attoy-$RID' -DestinationPath 'artifacts/Attoy-$RID.zip' -Force"
    else
      echo "Neither zip nor powershell.exe found" >&2; exit 1
    fi
    (cd artifacts && certutil -hashfile "Attoy-$RID.zip" SHA256 > "SHA256SUMS-$RID.txt" 2>/dev/null || shasum -a 256 "Attoy-$RID.zip" > "SHA256SUMS-$RID.txt")
    if command -v iscc >/dev/null 2>&1 || command -v ISCC.exe >/dev/null 2>&1; then
      ISCC_BIN="$(command -v iscc 2>/dev/null || command -v ISCC.exe 2>/dev/null)"
      "$ISCC_BIN" "scripts/windows/attoy.iss" >/dev/null 2>&1 || true
    fi
    ;;
esac

echo "Artifacts:"
ls -lh artifacts | tail -n +2
