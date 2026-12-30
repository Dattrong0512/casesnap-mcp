#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
INSTALL_DIR="${CASESNAP_INSTALL_DIR:-$HOME/.local/lib/casesnap-mcp}"
BIN_DIR="${CASESNAP_BIN_DIR:-$HOME/.local/bin}"
DATA_DIR="${CASESNAP_DATA_DIR:-${CaseSnap__DataDirectory:-${XDG_DATA_HOME:-$HOME/.local/share}/casesnap-mcp}}"
NO_SETUP=0
SKIP_DEP_CHECK=0
SETUP_ARGS="setup"

while (( $# > 0 )); do
  case "$1" in
    --install-dir) INSTALL_DIR="$2"; shift 2 ;;
    --bin-dir) BIN_DIR="$2"; shift 2 ;;
    --data-dir) DATA_DIR="$2"; shift 2 ;;
    --repair) shift ;;
    --no-setup) NO_SETUP=1; shift ;;
    --skip-dep-check) SKIP_DEP_CHECK=1; shift ;;
    --setup-args) SETUP_ARGS="$2"; shift 2 ;;
    -h|--help)
      echo "Usage: ./install.sh [--install-dir DIR] [--bin-dir DIR] [--data-dir DIR] [--repair] [--no-setup] [--skip-dep-check] [--setup-args ARGS]"
      exit 0
      ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

source "$SCRIPT_DIR/paths.sh"
validate_paths install
if [[ -e "$LAUNCHER" || -L "$LAUNCHER" ]]; then
  own_launcher || fail "Launcher already belongs to another application: $LAUNCHER"
fi
PAYLOAD_DIR="$SCRIPT_DIR/app"
if [[ ! -f "$PAYLOAD_DIR/CaseSnap.Server" ]]; then
  echo "Invalid package: missing $PAYLOAD_DIR/CaseSnap.Server" >&2
  exit 1
fi

if (( SKIP_DEP_CHECK == 0 )) && [[ -x "$SCRIPT_DIR/check-deps.sh" ]]; then
  "$SCRIPT_DIR/check-deps.sh" "$PAYLOAD_DIR" || echo "Continuing installation; install missing Chromium libraries before running browser tests." >&2
fi

export CaseSnap__DataDirectory="$DATA_DIR"
mkdir -p -- "$(dirname "$INSTALL_DIR")" "$BIN_DIR"
WORK="$(mktemp -d -- "$INSTALL_DIR.XXXXXXXX")"
swapped=0
linked=0
rollback() {
  if (( linked )) && own_launcher; then rm -- "$LAUNCHER"; fi
  if (( swapped )); then
    "$SERVER" stop || true
    mv -T -- "$INSTALL_DIR" "$WORK/failed"
  fi
  if [[ -d "$WORK/previous" ]]; then mv -T -- "$WORK/previous" "$INSTALL_DIR"; fi
  rm -rf -- "$WORK"
}
trap rollback EXIT
cp -a -- "$PAYLOAD_DIR" "$WORK/new"
cp -- "$SCRIPT_DIR"/{uninstall,check-deps,paths}.sh "$WORK/new/"
chmod +x "$WORK/new"/{CaseSnap.Server,uninstall.sh,check-deps.sh}
echo casesnap-mcp/v1 > "$WORK/new/.casesnap-install"

if [[ -x "$SERVER" ]]; then "$SERVER" stop || true; fi
if [[ -d "$INSTALL_DIR" ]]; then mv -T -- "$INSTALL_DIR" "$WORK/previous"; fi
mv -T -- "$WORK/new" "$INSTALL_DIR"
swapped=1
if ! own_launcher; then
  ln -sT -- "$SERVER" "$LAUNCHER"
  linked=1
fi
if (( NO_SETUP == 0 )); then
  if [[ ! -d "$DATA_DIR" ]]; then
    mkdir -p -- "$(dirname "$DATA_DIR")"
    mkdir -m 700 -- "$DATA_DIR"
    echo casesnap-mcp/v1 > "$DATA_DIR/.casesnap-data"
  fi
  read -r -a ARGS_ARRAY <<< "$SETUP_ARGS"
  "$SERVER" "${ARGS_ARRAY[@]}"
fi
trap - EXIT
rm -rf -- "$WORK"
echo "Installed CaseSnap MCP to $INSTALL_DIR (launcher: $LAUNCHER)"
