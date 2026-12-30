#!/usr/bin/env bash
set -euo pipefail

# Stable bundle-relative launcher (no hardcoded /Volumes DMG paths).
MACOS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SERVER_BIN="$MACOS_DIR/CaseSnap.Server"

if [[ ! -x "$SERVER_BIN" ]]; then
  echo "CaseSnap.Server executable missing at $SERVER_BIN" >&2
  exit 1
fi

# Direct CLI invocation (e.g. stdio, host, setup, doctor, stop, uninstall).
if (( $# > 0 )); then
  exec "$SERVER_BIN" "$@"
fi

# Double-click launch from Finder opens Terminal so interactive setup can complete.
if [[ ! -t 1 ]] && command -v osascript >/dev/null 2>&1; then
  ESCAPED_BIN="${SERVER_BIN//\"/\\\"}"
  osascript -e "tell application \"Terminal\" to do script \"\\\"$ESCAPED_BIN\\\" setup\"" -e 'tell application "Terminal" to activate'
  exit 0
fi

exec "$SERVER_BIN" setup
