#!/bin/sh
set -eu
HERE=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
PREFIX="${FREERDP_PREFIX:-$(brew --prefix 2>/dev/null || echo /usr/local)}"
OUT="${TMPDIR:-/tmp}/attoy-rdp-poc-client"
clang -I"$PREFIX/include/freerdp3" -I"$PREFIX/include/winpr3" -L"$PREFIX/lib" \
  -Wl,-rpath,"$PREFIX/lib" "$HERE/freerdp_client.c" -lfreerdp3 -lwinpr3 -o "$OUT"
cd "$HERE"
GOPROXY="${GOPROXY:-https://proxy.golang.org,direct}" \
ATTOY_RDP_POC=1 ATTOY_FREERDP_POC_CLIENT="$OUT" \
go test ./internal/rdpcore -run TestFreeRdpTlsNlaBitmapInputPoc -count=1 -v
