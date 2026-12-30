#!/usr/bin/env bash
set -euo pipefail

VERSION="${VERSION:-1.0.0}"
CONFIGURATION="${CONFIGURATION:-Release}"
PUBLISH_DIR="${PUBLISH_DIR:-}"
OUTPUT_DIR="${OUTPUT_DIR:-}"

while (( $# > 0 )); do
  case "$1" in
    --version) VERSION="$2"; shift 2 ;;
    --configuration) CONFIGURATION="$2"; shift 2 ;;
    --publish-dir) PUBLISH_DIR="$2"; shift 2 ;;
    --output-dir) OUTPUT_DIR="$2"; shift 2 ;;
    -h|--help)
      echo "Usage: ./scripts/package-linux.sh [--version 1.0.0] [--configuration Release] [--publish-dir DIR] [--output-dir DIR]"
      exit 0
      ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUTPUT_DIR="${OUTPUT_DIR:-$REPO_ROOT/artifacts/dist}"
mkdir -p "$OUTPUT_DIR"

STAGE_ROOT="$REPO_ROOT/artifacts/stage/linux-x64-bundle"
APP_STAGE="${PUBLISH_DIR:-$REPO_ROOT/artifacts/stage/linux-x64}"

if [[ -z "$PUBLISH_DIR" ]]; then
  rm -rf "$APP_STAGE"
  mkdir -p "$APP_STAGE"
  dotnet publish "$REPO_ROOT/backend/CaseSnap.Server/CaseSnap.Server.csproj" \
    -c "$CONFIGURATION" \
    -r linux-x64 \
    --self-contained true \
    --disable-build-servers \
    -p:Version="$VERSION" \
    -p:PublishTrimmed=false \
    -o "$APP_STAGE"
fi

# Validate required runtime payload
if [[ ! -f "$APP_STAGE/CaseSnap.Server" ]]; then
  echo "Error: missing CaseSnap.Server in $APP_STAGE" >&2
  exit 1
fi
if [[ ! -f "$APP_STAGE/wwwroot/index.html" ]]; then
  echo "Error: missing wwwroot/index.html in $APP_STAGE" >&2
  exit 1
fi

if [[ -f "$APP_STAGE/CaseSnap.Server.deps.json" ]]; then
  if grep -q "Microsoft\.Playwright" "$APP_STAGE/CaseSnap.Server.deps.json"; then
    if [[ ! -d "$APP_STAGE/.playwright/node/linux-x64" && ! -f "$APP_STAGE/playwright.sh" ]]; then
      echo "Error: Microsoft.Playwright referenced, but Linux Playwright driver missing from $APP_STAGE" >&2
      exit 1
    fi
  fi
  if grep -q "Microsoft\.ML\.OnnxRuntime" "$APP_STAGE/CaseSnap.Server.deps.json"; then
    if [[ ! -f "$APP_STAGE/libonnxruntime.so" && ! -f "$APP_STAGE/runtimes/linux-x64/native/libonnxruntime.so" ]]; then
      echo "Error: Microsoft.ML.OnnxRuntime referenced, but libonnxruntime.so missing from $APP_STAGE" >&2
      exit 1
    fi
  fi
  if grep -Eq "SQLitePCLRaw|Microsoft\.Data\.Sqlite" "$APP_STAGE/CaseSnap.Server.deps.json"; then
    if [[ ! -f "$APP_STAGE/libe_sqlite3.so" && ! -f "$APP_STAGE/runtimes/linux-x64/native/libe_sqlite3.so" ]]; then
      echo "Error: SQLite referenced, but libe_sqlite3.so missing from $APP_STAGE" >&2
      exit 1
    fi
  fi
fi

rm -rf "$STAGE_ROOT"
BUNDLE_DIR="$STAGE_ROOT/casesnap-mcp-linux-x64"
mkdir -p "$BUNDLE_DIR/app"
cp -a "$APP_STAGE/." "$BUNDLE_DIR/app/"
cp "$REPO_ROOT/packaging/linux/install.sh" "$BUNDLE_DIR/install.sh"
cp "$REPO_ROOT/packaging/linux/uninstall.sh" "$BUNDLE_DIR/uninstall.sh"
cp "$REPO_ROOT/packaging/linux/check-deps.sh" "$BUNDLE_DIR/check-deps.sh"
cp "$REPO_ROOT/packaging/linux/paths.sh" "$BUNDLE_DIR/paths.sh"

chmod +x "$BUNDLE_DIR/app/CaseSnap.Server" "$BUNDLE_DIR/install.sh" "$BUNDLE_DIR/uninstall.sh" "$BUNDLE_DIR/check-deps.sh"
if [[ -f "$BUNDLE_DIR/app/.playwright/node/linux-x64/node" ]]; then
  chmod +x "$BUNDLE_DIR/app/.playwright/node/linux-x64/node"
fi

ARCHIVE="$OUTPUT_DIR/casesnap-mcp-linux-x64.tar.gz"
tar -C "$STAGE_ROOT" -czf "$ARCHIVE" "casesnap-mcp-linux-x64"
echo "Created Linux tarball: $ARCHIVE"
