#!/usr/bin/env bash
set -euo pipefail

# Checks shared libraries needed by Playwright Chromium and CaseSnap.Server on Linux.
# Never elevates privileges automatically; prints exact manual install instructions if missing.

APP_DIR="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)}"
REQUIRED_LIBS=(
  "libnss3.so"
  "libnspr4.so"
  "libatk-1.0.so.0"
  "libatk-bridge-2.0.so.0"
  "libcups.so.2"
  "libdrm.so.2"
  "libxkbcommon.so.0"
  "libXcomposite.so.1"
  "libXdamage.so.1"
  "libXfixes.so.3"
  "libXrandr.so.2"
  "libgbm.so.1"
  "libasound.so.2"
  "libpango-1.0.so.0"
  "libcairo.so.2"
)

MISSING=()
if command -v ldconfig >/dev/null 2>&1; then
  CACHE="$(ldconfig -p 2>/dev/null || true)"
  for lib in "${REQUIRED_LIBS[@]}"; do
    if ! grep -qF "$lib" <<<"$CACHE"; then
      MISSING+=("$lib")
    fi
  done
fi

if [[ -x "$APP_DIR/CaseSnap.Server" ]] && command -v ldd >/dev/null 2>&1; then
  if ldd "$APP_DIR/CaseSnap.Server" 2>/dev/null | grep -q "not found"; then
    echo "Missing native runtime libraries for CaseSnap.Server:" >&2
    ldd "$APP_DIR/CaseSnap.Server" | grep "not found" >&2
    MISSING+=("CaseSnap.Server-native-dep")
  fi
fi

if (( ${#MISSING[@]} > 0 )); then
  echo "Warning: Missing Linux libraries required for Chromium / CaseSnap MCP:" >&2
  printf '  - %s\n' "${MISSING[@]}" >&2
  echo >&2
  echo "Install dependencies manually (Ubuntu 24.04 x64 reference):" >&2
  echo "  sudo apt-get update && sudo apt-get install -y libnss3 libnspr4 libatk1.0-0t64 libatk-bridge2.0-0t64 libcups2t64 libdrm2 libxkbcommon0 libxcomposite1 libxdamage1 libxfixes3 libxrandr2 libgbm1 libasound2t64 libpango-1.0-0 libcairo2" >&2
  exit 1
fi

echo "Linux Chromium and native dependencies check passed."
