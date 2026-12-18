#!/usr/bin/env bash
# Builds the portable Linux package of App Launcher:
#   dist/GameDock-<version>-<rid>.tar.gz  ->  GameDock/ (native executable, Skia/HarfBuzz libraries, icon, install.sh)
#
# The app is compiled with Native AOT (PublishAot in GameDock.csproj), which needs clang and zlib1g-dev and has to
# run on the target architecture: build linux-arm64 on an arm64 machine. The executable needs the glibc of the
# build machine or newer, so release builds run on the oldest supported distribution (see the workflow).
#
# Usage: packaging/build-linux.sh <linux-x64|linux-arm64> [version] [output dir]
set -euo pipefail

RID="${1:?runtime identifier required: linux-x64 or linux-arm64}"
VERSION="${2:-0.1.0}"
OUT="${3:-dist}"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/GameDock/GameDock/GameDock.csproj"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
APP_DIR="$STAGE/GameDock"

dotnet publish "$PROJECT" \
  -c Release \
  -r "$RID" \
  -p:Version="$VERSION" \
  -p:DebugType=none \
  -o "$APP_DIR"

# Fails the build when the folder is not a native build (a .NET runtime in it, missing libraries, ...).
bash "$ROOT/packaging/tests/native-aot-tests.sh" publish "$APP_DIR" "$RID"

cp "$ROOT/packaging/linux/app-launcher.png" "$APP_DIR/"
cp "$ROOT/packaging/linux/install.sh" "$APP_DIR/"
chmod +x "$APP_DIR/GameDock" "$APP_DIR/install.sh"

mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"
tar -C "$STAGE" -czf "$OUT/GameDock-$VERSION-$RID.tar.gz" GameDock
echo "Created $OUT/GameDock-$VERSION-$RID.tar.gz"
