#!/usr/bin/env bash
# Build and run the self-contained e2esshd SSH/SFTP/forwarding fixture used by
# Attoy's gated integration tests.
#
# Usage:
#   scripts/ssh-fixture.sh start   # build, start 4 servers, write artifacts/ssh-fixture.env
#   scripts/ssh-fixture.sh stop    # stop servers started by `start`
#   scripts/ssh-fixture.sh status
#
# After `start`:
#   set -a; source artifacts/ssh-fixture.env; set +a
#   dotnet test Attoy.slnx
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ARTIFACTS="$ROOT/artifacts"
ENV_FILE="$ARTIFACTS/ssh-fixture.env"
PID_FILE="$ARTIFACTS/ssh-fixture.pids"
BIN="$ARTIFACTS/e2esshd"

if [ "$(uname -s)" = "MINGW"* ] || [ "$(uname -s)" = "MSYS"* ] || [ "$(uname -s)" = "CYGWIN"* ]; then
  echo "e2esshd requires a Unix pty and is not supported on Windows." >&2
  exit 2
fi

stop_fixture() {
  if [ -f "$PID_FILE" ]; then
    while read -r pid; do
      if [ -n "${pid:-}" ] && kill -0 "$pid" 2>/dev/null; then
        kill "$pid" 2>/dev/null || true
      fi
    done < "$PID_FILE"
    rm -f "$PID_FILE"
  fi
}

pick_ports() {
  if command -v python3 >/dev/null 2>&1; then
    python3 - <<'PY'
import socket
socks = []
for _ in range(5):
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    socks.append(s)
print(" ".join(str(s.getsockname()[1]) for s in socks))
for s in socks:
    s.close()
PY
  else
    echo "22261 22262 22263 22264 22265"
  fi
}

wait_for_line() {
  local log="$1" pattern="$2" tries=100
  while [ "$tries" -gt 0 ]; do
    if [ -f "$log" ] && grep -q "$pattern" "$log"; then return 0; fi
    sleep 0.1
    tries=$((tries - 1))
  done
  echo "Timed out waiting for '$pattern' in $log" >&2
  return 1
}

start_fixture() {
  stop_fixture
  mkdir -p "$ARTIFACTS"
  echo "Building e2esshd fixture..."
  (cd "$ROOT/tools/e2esshd" && go build -o "$BIN" .)

  local ports main_port kbi_port jump_port jump2_port scp_port
  if [ -n "${ATTOY_FIXTURE_PORTS:-}" ]; then
    ports="$ATTOY_FIXTURE_PORTS"
  else
    ports="$(pick_ports)"
  fi
  read -r main_port kbi_port jump_port jump2_port scp_port <<< "$ports"

  local main_log="$ARTIFACTS/e2esshd-main.log"
  local kbi_log="$ARTIFACTS/e2esshd-kbi.log"
  local jump_log="$ARTIFACTS/e2esshd-jump.log"
  local jump2_log="$ARTIFACTS/e2esshd-jump2.log"
  local scp_log="$ARTIFACTS/e2esshd-scp.log"
  : > "$main_log"; : > "$kbi_log"; : > "$jump_log"; : > "$jump2_log"; : > "$scp_log"

  # main allows direct-tcpip to the jump fixture (one/two-hop tests)
  E2E_ALLOW_EXEC=1 "$BIN" "$main_port" "127.0.0.1:$jump_port" > "$main_log" 2>&1 &
  local p1=$!
  E2ESSHD_KBI=1 "$BIN" "$kbi_port" > "$kbi_log" 2>&1 &
  local p2=$!
  "$BIN" "$jump_port" > "$jump_log" 2>&1 &
  local p3=$!
  # jump2 allows direct-tcpip to main (two-hop test)
  "$BIN" "$jump2_port" "127.0.0.1:$main_port" > "$jump2_log" 2>&1 &
  local p4=$!
  # scp-only server: refuses SFTP subsystem, accepts scp/ls/mkdir/rm/rmdir/mv/chmod
  E2E_NO_SFTP=1 "$BIN" "$scp_port" > "$scp_log" 2>&1 &
  local p5=$!

  printf '%s\n%s\n%s\n%s\n%s\n' "$p1" "$p2" "$p3" "$p4" "$p5" > "$PID_FILE"

  wait_for_line "$main_log" "echo 127.0.0.1:"
  wait_for_line "$kbi_log" "listening on 127.0.0.1:"
  wait_for_line "$jump_log" "listening on 127.0.0.1:"
  wait_for_line "$jump2_log" "listening on 127.0.0.1:"
  wait_for_line "$scp_log" "listening on 127.0.0.1:"

  local identity echo_port
  identity="$(sed -n 's/^identity //p' "$main_log" | head -1)"
  echo_port="$(sed -n 's/^echo 127\.0\.0\.1://p' "$main_log" | head -1)"
  if [ -z "$identity" ] || [ -z "$echo_port" ]; then
    echo "Failed to parse fixture output" >&2
    cat "$main_log" >&2
    stop_fixture
    exit 1
  fi

  cat > "$ENV_FILE" <<EOF
ATTOY_SSH_IT_PORT=$main_port
ATTOY_SSH_IT_KBI_PORT=$kbi_port
ATTOY_SSH_IT_JUMP_PORT=$jump_port
ATTOY_SSH_IT_JUMP2_PORT=$jump2_port
ATTOY_SSH_IT_ECHO_PORT=$echo_port
ATTOY_SSH_IT_SCP_PORT=$scp_port
ATTOY_SSH_IT_IDENTITY=$identity
EOF
  if [ -n "${GITHUB_ENV:-}" ]; then
    cat "$ENV_FILE" >> "$GITHUB_ENV"
  fi
  echo "e2esshd fixture started:"
  cat "$ENV_FILE"
  echo "Env written to $ENV_FILE (loading with: set -a; source \"$ENV_FILE\"; set +a)"
}

case "${1:-start}" in
  start) start_fixture ;;
  stop) stop_fixture; rm -f "$ENV_FILE"; echo "e2esshd fixture stopped." ;;
  status)
    if [ -f "$PID_FILE" ] && while read -r pid; do kill -0 "$pid" 2>/dev/null || exit 1; done < "$PID_FILE"; then
      echo "running"
      [ -f "$ENV_FILE" ] && cat "$ENV_FILE"
    else
      echo "stopped"
      exit 1
    fi
    ;;
  *) echo "Usage: $0 {start|stop|status}" >&2; exit 2 ;;
esac
