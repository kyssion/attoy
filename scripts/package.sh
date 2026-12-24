#!/usr/bin/env bash
# Publishes self-contained Attoy binaries for the host platform into artifacts/.
# Signing, notarization, native installers (dmg/msi/deb/rpm/AppImage) and Velopack
# auto-update packaging are documented in docs/packaging.md.
set -euo pipefail

cd "$(dirname "$0")/.."
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1; then
  DOTNET="dotnet"
fi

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

mkdir -p artifacts
"$DOTNET" publish src/Attoy.App/Attoy.App.csproj \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=false \
  -o "artifacts/attoy-$RID"

echo "Published self-contained Attoy to artifacts/attoy-$RID"
