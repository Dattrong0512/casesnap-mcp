#!/usr/bin/env bash
set -euo pipefail

INSTALL_DIR="${CASESNAP_INSTALL_DIR:-$HOME/.local/lib/casesnap-mcp}"
BIN_DIR="${CASESNAP_BIN_DIR:-$HOME/.local/bin}"
DATA_DIR="${CASESNAP_DATA_DIR:-${CaseSnap__DataDirectory:-${XDG_DATA_HOME:-$HOME/.local/share}/casesnap-mcp}}"
PURGE_DATA=0

while (( $# > 0 )); do
  case "$1" in
    --install-dir) INSTALL_DIR="$2"; shift 2 ;;
    --bin-dir) BIN_DIR="$2"; shift 2 ;;
    --data-dir) DATA_DIR="$2"; shift 2 ;;
    --purge-data) PURGE_DATA=1; shift ;;
    -h|--help)
      echo "Usage: ./uninstall.sh [--install-dir DIR] [--bin-dir DIR] [--data-dir DIR] [--purge-data]"
      exit 0
      ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

source "$(dirname "${BASH_SOURCE[0]}")/paths.sh"
validate_paths uninstall
if (( PURGE_DATA )) && ! owns "$DATA_DIR/.casesnap-data"; then
  fail "Cannot confirm data ownership: $DATA_DIR"
fi
if [[ -x "$SERVER" ]]; then
  CaseSnap__DataDirectory="$DATA_DIR" "$SERVER" uninstall
fi

if own_launcher; then rm -- "$LAUNCHER"; fi
if [[ -d "$INSTALL_DIR" ]]; then rm -rf -- "$INSTALL_DIR"; fi

if (( PURGE_DATA == 1 )); then
  rm -rf -- "$DATA_DIR"
  echo "Removed CaseSnap MCP and purged data directory: $DATA_DIR"
else
  echo "Uninstalled CaseSnap MCP. Preserved user data at: $DATA_DIR"
fi
