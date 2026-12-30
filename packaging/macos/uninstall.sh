#!/usr/bin/env bash
set -euo pipefail

APP_BUNDLE="${CASESNAP_APP_BUNDLE:-/Applications/CaseSnap MCP.app}"
DATA_DIR="${CASESNAP_DATA_DIR:-$HOME/Library/Application Support/casesnap-mcp}"
PURGE_DATA=0

while (( $# > 0 )); do
  case "$1" in
    --app-bundle) APP_BUNDLE="$2"; shift 2 ;;
    --data-dir) DATA_DIR="$2"; shift 2 ;;
    --purge-data) PURGE_DATA=1; shift ;;
    -h|--help)
      echo "Usage: uninstall.sh [--app-bundle PATH] [--data-dir DIR] [--purge-data]"
      exit 0
      ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

SERVER_BIN="$APP_BUNDLE/Contents/MacOS/CaseSnap.Server"
if [[ -x "$SERVER_BIN" ]]; then
  CaseSnap__DataDirectory="$DATA_DIR" "$SERVER_BIN" uninstall || true
fi

if [[ -d "$APP_BUNDLE" ]]; then
  rm -rf "$APP_BUNDLE"
fi

if (( PURGE_DATA == 1 )); then
  rm -rf "$DATA_DIR"
  echo "Removed CaseSnap MCP and purged data directory: $DATA_DIR"
else
  echo "Uninstalled CaseSnap MCP. Preserved user data at: $DATA_DIR"
fi
