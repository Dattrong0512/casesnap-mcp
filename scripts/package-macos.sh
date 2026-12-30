#!/usr/bin/env bash
set -euo pipefail

ARCH="arm64"
VERSION="${VERSION:-1.0.0}"
CONFIGURATION="${CONFIGURATION:-Release}"
PUBLISH_DIR="${PUBLISH_DIR:-}"
OUTPUT_DIR="${OUTPUT_DIR:-}"
ONNXRUNTIME_OSX_X64_LIB="${CASESNAP_OSX_X64_ONNXRUNTIME_LIB:-}"
CODESIGN_IDENTITY="${MACOS_CODESIGN_IDENTITY:-}"
NOTARY_PROFILE="${MACOS_NOTARY_PROFILE:-}"
APPLE_ID="${APPLE_ID:-}"
APPLE_APP_PASSWORD="${APPLE_APP_PASSWORD:-}"
APPLE_TEAM_ID="${APPLE_TEAM_ID:-}"
REQUIRE_SIGNING="${REQUIRE_SIGNING:-0}"

while (( $# > 0 )); do
  case "$1" in
    --arch) ARCH="$2"; shift 2 ;;
    --version) VERSION="$2"; shift 2 ;;
    --configuration) CONFIGURATION="$2"; shift 2 ;;
    --publish-dir) PUBLISH_DIR="$2"; shift 2 ;;
    --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
    --onnxruntime-lib) ONNXRUNTIME_OSX_X64_LIB="$2"; shift 2 ;;
    --require-signing) REQUIRE_SIGNING=1; shift ;;
    -h|--help)
      echo "Usage: ./scripts/package-macos.sh --arch arm64|x64 [--version 1.0.0] [--publish-dir DIR] [--output-dir DIR] [--onnxruntime-lib PATH] [--require-signing]"
      exit 0
      ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

case "$ARCH" in
  arm64) RID="osx-arm64"; EXPECTED_MACHO="arm64"; PW_ARCH="mac-arm64" ;;
  x64)   RID="osx-x64";   EXPECTED_MACHO="x86_64"; PW_ARCH="mac-x64" ;;
  *) echo "Unsupported macOS arch: $ARCH (expected arm64 or x64)" >&2; exit 2 ;;
esac

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUTPUT_DIR="${OUTPUT_DIR:-$REPO_ROOT/artifacts/dist}"
mkdir -p "$OUTPUT_DIR"

APP_STAGE="${PUBLISH_DIR:-$REPO_ROOT/artifacts/stage/$RID}"
if [[ -z "$PUBLISH_DIR" ]]; then
  rm -rf "$APP_STAGE"
  mkdir -p "$APP_STAGE"
  dotnet publish "$REPO_ROOT/backend/CaseSnap.Server/CaseSnap.Server.csproj" \
    -c "$CONFIGURATION" \
    -r "$RID" \
    --self-contained true \
    --disable-build-servers \
    -p:Version="$VERSION" \
    -p:PublishTrimmed=false \
    -o "$APP_STAGE"
fi

# Inject verified native Intel libonnxruntime.dylib if provided (upstream NuGet 1.32.0 omits runtimes/osx-x64)
if [[ "$ARCH" == "x64" && -n "$ONNXRUNTIME_OSX_X64_LIB" ]]; then
  if [[ ! -f "$ONNXRUNTIME_OSX_X64_LIB" ]]; then
    echo "Error: --onnxruntime-lib not found: $ONNXRUNTIME_OSX_X64_LIB" >&2
    exit 1
  fi
  cp -f "$ONNXRUNTIME_OSX_X64_LIB" "$APP_STAGE/libonnxruntime.dylib"
fi

assert_macho_arch() {
  local binary="$1"
  local label="$2"
  if [[ ! -f "$binary" ]]; then
    echo "Error: missing required binary for $RID ($label): $binary" >&2
    exit 1
  fi
  if command -v lipo >/dev/null 2>&1; then
    local archs
    archs="$(lipo -archs "$binary" 2>/dev/null || true)"
    if [[ " $archs " != *" $EXPECTED_MACHO "* ]]; then
      echo "Error: $label ($binary) architecture mismatch for $RID: expected $EXPECTED_MACHO, got '$archs'" >&2
      exit 1
    fi
  elif command -v file >/dev/null 2>&1; then
    local info
    info="$(file "$binary")"
    if [[ "$info" != *"$EXPECTED_MACHO"* ]]; then
      echo "Error: $label ($binary) architecture mismatch for $RID: expected $EXPECTED_MACHO, got '$info'" >&2
      exit 1
    fi
  fi
}

# Validate required runtime payload and native CPU architecture
assert_macho_arch "$APP_STAGE/CaseSnap.Server" "CaseSnap.Server"
if [[ ! -f "$APP_STAGE/wwwroot/index.html" ]]; then
  echo "Error: missing wwwroot/index.html in $APP_STAGE" >&2
  exit 1
fi

if [[ -f "$APP_STAGE/CaseSnap.Server.deps.json" ]]; then
  if grep -q "Microsoft\.Playwright" "$APP_STAGE/CaseSnap.Server.deps.json"; then
    PW_NODE="$APP_STAGE/.playwright/node/$PW_ARCH/node"
    if [[ -f "$PW_NODE" ]]; then
      assert_macho_arch "$PW_NODE" "Playwright Node driver"
    elif [[ ! -f "$APP_STAGE/playwright.sh" ]]; then
      echo "Error: Microsoft.Playwright referenced, but macOS driver missing from $APP_STAGE" >&2
      exit 1
    fi
  fi
  if grep -q "Microsoft\.ML\.OnnxRuntime" "$APP_STAGE/CaseSnap.Server.deps.json"; then
    ONNX_LIB="$APP_STAGE/libonnxruntime.dylib"
    [[ ! -f "$ONNX_LIB" && -f "$APP_STAGE/runtimes/$RID/native/libonnxruntime.dylib" ]] && ONNX_LIB="$APP_STAGE/runtimes/$RID/native/libonnxruntime.dylib"
    assert_macho_arch "$ONNX_LIB" "ONNX Runtime native library (libonnxruntime.dylib)"
  fi
  if grep -Eq "SQLitePCLRaw|Microsoft\.Data\.Sqlite" "$APP_STAGE/CaseSnap.Server.deps.json"; then
    SQLITE_LIB="$APP_STAGE/libe_sqlite3.dylib"
    [[ ! -f "$SQLITE_LIB" && -f "$APP_STAGE/runtimes/$RID/native/libe_sqlite3.dylib" ]] && SQLITE_LIB="$APP_STAGE/runtimes/$RID/native/libe_sqlite3.dylib"
    assert_macho_arch "$SQLITE_LIB" "SQLite native library (libe_sqlite3.dylib)"
  fi
fi

# Assemble .app bundle
BUNDLE_STAGE="$REPO_ROOT/artifacts/stage/$RID-dmg"
APP_BUNDLE="$BUNDLE_STAGE/CaseSnap MCP.app"
rm -rf "$BUNDLE_STAGE"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

cp -a "$APP_STAGE/." "$APP_BUNDLE/Contents/MacOS/"
cp "$REPO_ROOT/packaging/macos/launcher.sh" "$APP_BUNDLE/Contents/MacOS/casesnap-mcp-launcher"
cp "$REPO_ROOT/packaging/macos/uninstall.sh" "$APP_BUNDLE/Contents/Resources/uninstall.sh"
chmod +x "$APP_BUNDLE/Contents/MacOS/CaseSnap.Server" "$APP_BUNDLE/Contents/MacOS/casesnap-mcp-launcher" "$APP_BUNDLE/Contents/Resources/uninstall.sh"

sed "s/__VERSION__/$VERSION/g" "$REPO_ROOT/packaging/macos/Info.plist.template" > "$APP_BUNDLE/Contents/Info.plist"
ln -s /Applications "$BUNDLE_STAGE/Applications"

# Developer ID code signing + notarization when configured
if [[ -n "$CODESIGN_IDENTITY" ]]; then
  echo "Signing macOS bundle with identity: $CODESIGN_IDENTITY"
  find "$APP_BUNDLE/Contents/MacOS" -type f \( -name "*.dylib" -o -perm -111 \) | while read -r bin; do
    codesign --force --options runtime --timestamp --sign "$CODESIGN_IDENTITY" "$bin"
  done
  codesign --force --deep --options runtime --timestamp --sign "$CODESIGN_IDENTITY" "$APP_BUNDLE"
  codesign --verify --deep --strict --verbose=2 "$APP_BUNDLE"
elif (( REQUIRE_SIGNING == 1 )); then
  echo "Error: --require-signing set but MACOS_CODESIGN_IDENTITY is empty." >&2
  exit 1
else
  echo "Skipping Developer ID codesign (MACOS_CODESIGN_IDENTITY not set)."
fi

DMG_PATH="$OUTPUT_DIR/casesnap-mcp-$ARCH.dmg"
rm -f "$DMG_PATH"
hdiutil create -volname "CaseSnap MCP" -srcfolder "$BUNDLE_STAGE" -ov -format UDZO "$DMG_PATH"

if [[ -n "$CODESIGN_IDENTITY" ]]; then
  codesign --force --timestamp --sign "$CODESIGN_IDENTITY" "$DMG_PATH"
  if [[ -n "$NOTARY_PROFILE" ]]; then
    xcrun notarytool submit "$DMG_PATH" --keychain-profile "$NOTARY_PROFILE" --wait
    xcrun stapler staple "$DMG_PATH"
  elif [[ -n "$APPLE_ID" && -n "$APPLE_APP_PASSWORD" && -n "$APPLE_TEAM_ID" ]]; then
    xcrun notarytool submit "$DMG_PATH" --apple-id "$APPLE_ID" --password "$APPLE_APP_PASSWORD" --team-id "$APPLE_TEAM_ID" --wait
    xcrun stapler staple "$DMG_PATH"
  elif (( REQUIRE_SIGNING == 1 )); then
    echo "Error: notarization credentials missing while --require-signing is enabled." >&2
    exit 1
  fi
fi

# Verify DMG mounts cleanly, app copies out, DMG detaches, and launcher works with no /Volumes dependency
VERIFY_TMP="$(mktemp -d)"
MOUNT_DIR="$VERIFY_TMP/mnt"
mkdir -p "$MOUNT_DIR"
cleanup() {
  hdiutil detach "$MOUNT_DIR" -quiet 2>/dev/null || true
  rm -rf "$VERIFY_TMP"
}
trap cleanup EXIT

hdiutil attach "$DMG_PATH" -nobrowse -readonly -mountpoint "$MOUNT_DIR" -quiet
cp -R "$MOUNT_DIR/CaseSnap MCP.app" "$VERIFY_TMP/CaseSnap MCP.app"
hdiutil detach "$MOUNT_DIR" -quiet
test -x "$VERIFY_TMP/CaseSnap MCP.app/Contents/MacOS/casesnap-mcp-launcher"
test -x "$VERIFY_TMP/CaseSnap MCP.app/Contents/MacOS/CaseSnap.Server"
test -f "$VERIFY_TMP/CaseSnap MCP.app/Contents/MacOS/wwwroot/index.html"

echo "Created and verified macOS DMG: $DMG_PATH"
