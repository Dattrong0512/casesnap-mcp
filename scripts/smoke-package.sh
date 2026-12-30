#!/usr/bin/env bash
set -euo pipefail

ARTIFACT=""
EXPECTED_ARCH=""
COMMIT_SHA=""
ATTESTATION_OUT=""
SKIP_LIVE_HOST=0

while (( $# > 0 )); do
  case "$1" in
    --artifact) ARTIFACT="$2"; shift 2 ;;
    --expected-arch) EXPECTED_ARCH="$2"; shift 2 ;;
    --commit-sha) COMMIT_SHA="$2"; shift 2 ;;
    --attestation-out) ATTESTATION_OUT="$2"; shift 2 ;;
    --skip-live-host) SKIP_LIVE_HOST=1; shift ;;
    -h|--help)
      echo "Usage: ./scripts/smoke-package.sh --artifact PATH [--expected-arch arm64|x86_64] [--commit-sha SHA] [--attestation-out FILE] [--skip-live-host]"
      exit 0
      ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

if [[ -z "$ARTIFACT" || ! -f "$ARTIFACT" ]]; then
  echo "Error: --artifact must point to an existing .tar.gz or .dmg file" >&2
  exit 2
fi

TMP_ROOT="$(mktemp -d)"
MOUNT_DIR="$TMP_ROOT/mnt"
DATA_DIR="$TMP_ROOT/data"
mkdir -p "$DATA_DIR"
echo "preserve-me" > "$DATA_DIR/sentinel-evidence.txt"

HOST_PID=""
PASSED=false
PLATFORM="linux"
ARCH_LABEL="x64"

sha256_file() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  else
    shasum -a 256 "$1" | awk '{print $1}'
  fi
}

cleanup() {
  if [[ -n "$HOST_PID" ]]; then
    kill "$HOST_PID" 2>/dev/null || true
    wait "$HOST_PID" 2>/dev/null || true
  fi
  if [[ -d "$MOUNT_DIR" ]] && command -v hdiutil >/dev/null 2>&1; then
    hdiutil detach "$MOUNT_DIR" -quiet 2>/dev/null || true
  fi
  if [[ -n "$ATTESTATION_OUT" ]]; then
    mkdir -p "$(dirname "$ATTESTATION_OUT")"
    ASSET_NAME="$(basename "$ARTIFACT")"
    ASSET_SHA="$(sha256_file "$ARTIFACT")"
    TS="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    cat > "$ATTESTATION_OUT" <<EOF
{
  "platform": "$PLATFORM",
  "arch": "$ARCH_LABEL",
  "commitSha": "$COMMIT_SHA",
  "assetName": "$ASSET_NAME",
  "assetSha256": "$ASSET_SHA",
  "passed": $PASSED,
  "timestampUtc": "$TS"
}
EOF
  fi
  rm -rf "$TMP_ROOT"
}
trap cleanup EXIT

SERVER_BIN=""
APP_DIR=""

if [[ "$ARTIFACT" == *.tar.gz ]]; then
  PLATFORM="linux"
  ARCH_LABEL="x64"
  EXTRACT_DIR="$TMP_ROOT/extract"
  INSTALL_DIR="$TMP_ROOT/install/app"
  BIN_DIR="$TMP_ROOT/install/bin"
  mkdir -p "$EXTRACT_DIR"
  tar -xzf "$ARTIFACT" -C "$EXTRACT_DIR"
  BUNDLE_ROOT="$EXTRACT_DIR/casesnap-mcp-linux-x64"
  test -x "$BUNDLE_ROOT/install.sh"
  test -x "$BUNDLE_ROOT/uninstall.sh"
  test -x "$BUNDLE_ROOT/check-deps.sh"

  "$BUNDLE_ROOT/install.sh" \
    --install-dir "$INSTALL_DIR" \
    --bin-dir "$BIN_DIR" \
    --data-dir "$DATA_DIR" \
    --skip-dep-check \
    --no-setup

  SERVER_BIN="$INSTALL_DIR/CaseSnap.Server"
  APP_DIR="$INSTALL_DIR"
  test -x "$SERVER_BIN"
  test -L "$BIN_DIR/casesnap-mcp"
  test -f "$APP_DIR/wwwroot/index.html"
elif [[ "$ARTIFACT" == *.dmg ]]; then
  PLATFORM="macos"
  if [[ "$ARTIFACT" == *arm64* ]]; then ARCH_LABEL="arm64"; else ARCH_LABEL="x64"; fi
  mkdir -p "$MOUNT_DIR"
  hdiutil attach "$ARTIFACT" -nobrowse -readonly -mountpoint "$MOUNT_DIR" -quiet
  cp -R "$MOUNT_DIR/CaseSnap MCP.app" "$TMP_ROOT/CaseSnap MCP.app"
  hdiutil detach "$MOUNT_DIR" -quiet

  APP_DIR="$TMP_ROOT/CaseSnap MCP.app/Contents/MacOS"
  SERVER_BIN="$APP_DIR/CaseSnap.Server"
  test -x "$APP_DIR/casesnap-mcp-launcher"
  test -x "$SERVER_BIN"
  test -f "$APP_DIR/wwwroot/index.html"

  if [[ -n "$EXPECTED_ARCH" ]]; then
    if command -v lipo >/dev/null 2>&1; then
      ARCHS="$(lipo -archs "$SERVER_BIN")"
      [[ " $ARCHS " == *" $EXPECTED_ARCH "* ]] || { echo "Arch mismatch on CaseSnap.Server: $ARCHS != $EXPECTED_ARCH" >&2; exit 1; }
      if [[ -f "$APP_DIR/libonnxruntime.dylib" ]]; then
        ONNX_ARCHS="$(lipo -archs "$APP_DIR/libonnxruntime.dylib")"
        [[ " $ONNX_ARCHS " == *" $EXPECTED_ARCH "* ]] || { echo "Arch mismatch on libonnxruntime.dylib: $ONNX_ARCHS != $EXPECTED_ARCH" >&2; exit 1; }
      fi
    fi
  fi
else
  echo "Unsupported artifact extension: $ARTIFACT" >&2
  exit 2
fi

if (( SKIP_LIVE_HOST == 0 )); then
  PORT="$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1]); s.close()')"
  BASE_URL="http://127.0.0.1:$PORT"
  CaseSnap__DataDirectory="$DATA_DIR" CaseSnap__Port="$PORT" \
    "$SERVER_BIN" host >"$TMP_ROOT/host.out" 2>"$TMP_ROOT/host.err" &
  HOST_PID=$!

  READY=0
  for _ in $(seq 1 30); do
    sleep 0.5
    if ! kill -0 "$HOST_PID" 2>/dev/null; then
      cat "$TMP_ROOT/host.err" >&2
      echo "Server exited early during smoke test." >&2
      exit 1
    fi
    if [[ -s "$DATA_DIR/runtime/host.json" ]] && curl -sf "$BASE_URL/health" | grep -q '"status":"ok"'; then
      READY=1
      break
    fi
  done
  (( READY == 1 )) || { echo "Server failed /health readiness check" >&2; exit 1; }

  auth_header() {
    python3 -c 'import json,sys; h=json.load(open(sys.argv[1])); assert h["pid"] == int(sys.argv[2]) and h["port"] == int(sys.argv[3]); print("Authorization: Bearer "+h["mcpToken"])' "$DATA_DIR/runtime/host.json" "$HOST_PID" "$PORT"
  }
  auth_header | curl -sf -X POST "$BASE_URL/mcp" -H @- -H 'Content-Type: application/json' \
    -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}' | grep -q 'casesnap-mcp'
  TOOL_COUNT="$(auth_header | curl -sf -X POST "$BASE_URL/mcp" -H @- -H 'Content-Type: application/json' \
    -d '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}' \
    | python3 -c 'import json,sys; print(len(json.load(sys.stdin)["result"]["tools"]))')"
  (( TOOL_COUNT == 12 )) || { echo "Expected exactly 12 MCP tools, got $TOOL_COUNT" >&2; exit 1; }

  kill "$HOST_PID" 2>/dev/null || true
  wait "$HOST_PID" 2>/dev/null || true
  HOST_PID=""
fi

# Verify uninstall preserves isolated user data
if [[ "$ARTIFACT" == *.tar.gz ]]; then
  "$APP_DIR/uninstall.sh" --install-dir "$APP_DIR" --bin-dir "$TMP_ROOT/install/bin" --data-dir "$DATA_DIR"
  test ! -e "$SERVER_BIN"
  test -f "$DATA_DIR/sentinel-evidence.txt"
else
  "$TMP_ROOT/CaseSnap MCP.app/Contents/Resources/uninstall.sh" --app-bundle "$TMP_ROOT/CaseSnap MCP.app" --data-dir "$DATA_DIR"
  test ! -d "$TMP_ROOT/CaseSnap MCP.app"
  test -f "$DATA_DIR/sentinel-evidence.txt"
fi

PASSED=true
echo "$PLATFORM ($ARCH_LABEL) isolated smoke test PASSED."
