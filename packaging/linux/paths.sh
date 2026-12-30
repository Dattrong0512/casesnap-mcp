#!/usr/bin/env bash
set -euo pipefail

fail() { echo "CaseSnap: $*" >&2; exit 1; }

safe_dir() {
  local dir
  [[ -n "$1" && "$1" != *$'\n'* ]] || fail "Invalid path"
  dir="$(realpath -ms -- "$1")" || exit 1
  [[ "$dir" != / && "$dir" != "$(realpath -m -- "$HOME")" ]] || fail "Unsafe directory: $dir"
  [[ "$dir" == "$(realpath -m -- "$1")" ]] || fail "Linked path: $1"
  [[ ! -e "$dir" || -d "$dir" ]] || fail "Not a directory: $dir"
  printf '%s\n' "$dir"
}

overlap() { [[ "$1/" == "$2/"* || "$2/" == "$1/"* ]]; }

validate_paths() {
  INSTALL_DIR="$(safe_dir "$INSTALL_DIR")"
  DATA_DIR="$(safe_dir "$DATA_DIR")"
  BIN_DIR="$(safe_dir "$BIN_DIR")"
  if overlap "$INSTALL_DIR" "$DATA_DIR" || overlap "$INSTALL_DIR" "$BIN_DIR" || overlap "$BIN_DIR" "$DATA_DIR"; then
    fail "Application, data and launcher directories must be separate."
  fi
  LAUNCHER="$BIN_DIR/casesnap-mcp"
  SERVER="$INSTALL_DIR/CaseSnap.Server"
  [[ ! -L "$SERVER" ]] || fail "Linked executable: $SERVER"
  if [[ -d "$INSTALL_DIR" ]]; then
    if [[ "$1" == install && -z "$(find "$INSTALL_DIR" -mindepth 1 -maxdepth 1 -print -quit)" ]]; then
      return
    fi
    owns "$INSTALL_DIR/.casesnap-install" || fail "Not a CaseSnap installation: $INSTALL_DIR"
  fi
}

owns() { [[ -f "$1" && ! -L "$1" && "$(cat -- "$1")" == "casesnap-mcp/v1" ]]; }
own_launcher() { [[ -L "$LAUNCHER" && "$(readlink -- "$LAUNCHER")" == "$SERVER" ]]; }
