#!/usr/bin/env bash
# Guards the Native AOT build of App Launcher (PublishAot in GameDock.csproj): one native executable instead of
# the app's assemblies plus a .NET runtime.
#
#   native-aot-tests.sh                        repository checks (project, scripts, workflow) and a self-test of
#                                              the publish check; run by the "test" job of release-installer.yml
#   native-aot-tests.sh publish <dir> <rid>    checks a `dotnet publish -r <rid>` folder; run for every release
#                                              build (packaging/build-linux.sh, the Windows build job)
#   native-aot-tests.sh start <dir> [seconds]  Linux: starts <dir>/GameDock on a virtual display (xvfb-run) and
#                                              expects it to still run after [seconds] (default 8). Code that
#                                              trimming broke fails on start, not at build time.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

failures=0
pass() { echo "ok   - $1"; }
fail() { echo "FAIL - $1"; failures=$((failures + 1)); }

# Files of a publish that runs on the .NET runtime (self-contained or not); none may be in a native build.
MANAGED_FILES=(
  GameDock.dll GameDock.deps.json GameDock.runtimeconfig.json
  System.Private.CoreLib.dll Avalonia.Base.dll
  coreclr.dll clrjit.dll hostfxr.dll hostpolicy.dll createdump.exe
  libcoreclr.so libclrjit.so libhostfxr.so libhostpolicy.so libSystem.Native.so createdump
)

# check_publish <dir> <rid>: records pass/fail for one publish folder.
check_publish() {
  local dir="$1" rid="$2" exe magic name file
  local -a natives

  case "$rid" in
    win-*)
      exe="GameDock.exe"; magic="4d5a" # MZ
      natives=(libSkiaSharp.dll libHarfBuzzSharp.dll av_libglesv2.dll)
      ;;
    linux-*)
      exe="GameDock"; magic="7f454c46" # \x7fELF
      natives=(libSkiaSharp.so libHarfBuzzSharp.so)
      ;;
    *)
      fail "publish: unknown runtime '$rid' (expected win-* or linux-*)"
      return
      ;;
  esac

  if [ ! -d "$dir" ]; then fail "publish: folder '$dir' not found"; return; fi

  if [ ! -f "$dir/$exe" ]; then
    fail "publish: $exe is missing"
  elif [ "$(od -An -tx1 -N $((${#magic} / 2)) "$dir/$exe" | tr -d ' \n')" != "$magic" ]; then
    fail "publish: $exe is not a native $rid executable"
  else
    pass "publish: $exe is a native executable"
  fi

  for name in "${natives[@]}"; do
    if [ -f "$dir/$name" ]; then pass "publish: $name"; else fail "publish: native library $name is missing"; fi
  done

  for name in "${MANAGED_FILES[@]}"; do
    if [ -e "$dir/$name" ]; then fail "publish: $name belongs to the .NET runtime build, PublishAot is not in effect"; fi
  done

  # On Linux a native build has no .dll at all; on Windows only the native libraries listed above.
  while IFS= read -r file; do
    name="$(basename "$file")"
    case " ${natives[*]} " in
      *" $name "*) ;;
      *) fail "publish: unexpected $name" ;;
    esac
  done < <(find "$dir" -type f \( -iname '*.dll' -o -iname '*.pdb' -o -iname '*.dbg' \) | sort)

  [ "$failures" -eq 0 ] && pass "publish: no .NET runtime, assemblies or debug symbols in $(basename "$dir")"
}

# check_start <dir> <seconds>: the app must come up and keep running.
check_start() {
  local dir="$1" seconds="$2" home status
  if [ ! -x "$dir/GameDock" ]; then fail "start: $dir/GameDock is missing or not executable"; return; fi
  if ! command -v xvfb-run > /dev/null; then fail "start: xvfb-run is not installed"; return; fi

  # Own home folder: never touches (or is confused by) real settings and the single-instance lock.
  home="$(mktemp -d)"
  env HOME="$home" XDG_CONFIG_HOME="$home/.config" XDG_DATA_HOME="$home/.local/share" XDG_CACHE_HOME="$home/.cache" \
    xvfb-run --auto-servernum --server-args="-screen 0 1280x800x24" \
    timeout --signal=TERM --kill-after=5 "$seconds" "$dir/GameDock" > "$home/output.log" 2>&1
  status=$?

  # timeout returns 124 when it had to stop the app: it was still running.
  if [ "$status" -eq 124 ]; then
    pass "start: still running after ${seconds}s"
  else
    fail "start: exited with code $status within ${seconds}s: $(tail -n 20 "$home/output.log")"
  fi
  rm -rf "$home"
}

# ===== publish <dir> <rid> =====
if [ "${1:-}" = "publish" ]; then
  if [ "$#" -ne 3 ]; then echo "Usage: $0 publish <dir> <rid>" >&2; exit 2; fi
  check_publish "$2" "$3"
  [ "$failures" -eq 0 ] || { echo "$failures Native AOT publish check(s) failed."; exit 1; }
  exit 0
fi

# ===== start <dir> [seconds] =====
if [ "${1:-}" = "start" ]; then
  if [ "$#" -lt 2 ] || [ "$#" -gt 3 ]; then echo "Usage: $0 start <dir> [seconds]" >&2; exit 2; fi
  check_start "$2" "${3:-8}"
  [ "$failures" -eq 0 ] || { echo "Native AOT start check failed."; exit 1; }
  exit 0
fi

if [ "$#" -ne 0 ]; then echo "Usage: $0 [publish <dir> <rid> | start <dir> [seconds]]" >&2; exit 2; fi

# ===== self-test of the publish check (fixture folders) =====
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# fixture <name> <rid>: a folder that looks like a correct native publish.
fixture() {
  local dir="$WORK/$1"
  mkdir -p "$dir"
  case "$2" in
    win-*)
      printf 'MZ\x90\x00rest' > "$dir/GameDock.exe"
      touch "$dir/libSkiaSharp.dll" "$dir/libHarfBuzzSharp.dll" "$dir/av_libglesv2.dll"
      ;;
    *)
      printf '\x7fELF\x02rest' > "$dir/GameDock"
      touch "$dir/libSkiaSharp.so" "$dir/libHarfBuzzSharp.so"
      ;;
  esac
  echo "$dir"
}

# expect_publish <name> <dir> <rid> <expected output, or "" for a clean pass>
expect_publish() {
  local name="$1" dir="$2" rid="$3" expected="$4" out
  out="$(bash "${BASH_SOURCE[0]}" publish "$dir" "$rid" 2>&1)"
  local status=$?
  if [ -z "$expected" ]; then
    if [ "$status" -eq 0 ]; then pass "self-test: $name"; else fail "self-test: $name: $out"; fi
  elif [ "$status" -eq 0 ]; then
    fail "self-test: $name: passed, expected '$expected'"
  elif grep -qF -- "$expected" <<< "$out"; then
    pass "self-test: $name"
  else
    fail "self-test: $name: missing '$expected' in: $out"
  fi
}

expect_publish "linux native folder" "$(fixture linux-ok linux-x64)" linux-x64 ""
expect_publish "linux arm64 native folder" "$(fixture arm-ok linux-arm64)" linux-arm64 ""
expect_publish "windows native folder" "$(fixture win-ok win-x64)" win-x64 ""

dir="$(fixture linux-managed linux-x64)"; touch "$dir/GameDock.dll" "$dir/libcoreclr.so" "$dir/GameDock.runtimeconfig.json"
expect_publish "linux folder with the .NET runtime" "$dir" linux-x64 "GameDock.dll belongs to the .NET runtime build"
expect_publish "linux folder with the .NET runtime (native part)" "$dir" linux-x64 "libcoreclr.so belongs to the .NET runtime build"

dir="$(fixture win-managed win-x64)"; touch "$dir/GameDock.dll" "$dir/coreclr.dll"
expect_publish "windows folder with the .NET runtime" "$dir" win-x64 "coreclr.dll belongs to the .NET runtime build"

dir="$(fixture win-assembly win-x64)"; touch "$dir/CommunityToolkit.Mvvm.dll"
expect_publish "windows folder with a managed assembly" "$dir" win-x64 "unexpected CommunityToolkit.Mvvm.dll"

dir="$(fixture linux-dll linux-x64)"; touch "$dir/Avalonia.Controls.dll"
expect_publish "linux folder with a managed assembly" "$dir" linux-x64 "unexpected Avalonia.Controls.dll"

dir="$(fixture linux-symbols linux-x64)"; touch "$dir/GameDock.dbg"
expect_publish "linux folder with debug symbols" "$dir" linux-x64 "unexpected GameDock.dbg"

dir="$(fixture win-symbols win-x64)"; touch "$dir/GameDock.pdb"
expect_publish "windows folder with debug symbols" "$dir" win-x64 "unexpected GameDock.pdb"

dir="$(fixture linux-script linux-x64)"; printf '#!/bin/sh\nexec dotnet GameDock.dll\n' > "$dir/GameDock"
expect_publish "linux launcher that is not a native executable" "$dir" linux-x64 "GameDock is not a native linux-x64 executable"

dir="$(fixture linux-no-exe linux-x64)"; rm "$dir/GameDock"
expect_publish "linux folder without the executable" "$dir" linux-x64 "GameDock is missing"

dir="$(fixture linux-no-skia linux-x64)"; rm "$dir/libSkiaSharp.so"
expect_publish "linux folder without Skia" "$dir" linux-x64 "native library libSkiaSharp.so is missing"

dir="$(fixture win-no-angle win-x64)"; rm "$dir/av_libglesv2.dll"
expect_publish "windows folder without ANGLE" "$dir" win-x64 "native library av_libglesv2.dll is missing"

expect_publish "missing folder" "$WORK/nope" linux-x64 "folder '$WORK/nope' not found"
expect_publish "unknown runtime" "$(fixture mac osx-arm64)" osx-arm64 "unknown runtime 'osx-arm64'"

# ===== repository: project, scripts and workflow stay set up for Native AOT =====
PROJECT="$ROOT/GameDock/GameDock/GameDock.csproj"
BUILD_LINUX="$ROOT/packaging/build-linux.sh"
WORKFLOW="$ROOT/.github/workflows/release-installer.yml"
INSTALLER="$ROOT/installer/GameDock.iss"

# has <file> <label> <fixed text> / lacks <file> <label> <extended regex> / has_line; comment lines don't count.
# The text is read into a variable first, never piped into `grep -q`: grep -q exits on the first match, the
# command still writing into the pipe dies of SIGPIPE, and with pipefail the check then fails at random.
code_of() { grep -vE '^[[:space:]]*(#|;|//|<!--)' "$1"; }
has() {
  local code; code="$(code_of "$1")"
  if grep -qF -- "$3" <<< "$code"; then pass "$2"; else fail "$2: '$3' not found in $(basename "$1")"; fi
}
lacks() {
  local code; code="$(code_of "$1")"
  if grep -qE -- "$3" <<< "$code"; then fail "$2: $(basename "$1") has '$3'"; else pass "$2"; fi
}
has_line() { # <file> <label> <the whole line, without indentation>
  local code; code="$(code_of "$1" | sed -E 's/^[[:space:]]*(- )?//')"
  if grep -qxF -- "$3" <<< "$code"; then pass "$2"; else fail "$2: line '$3' not found in $(basename "$1")"; fi
}

has "$PROJECT" "project: Native AOT is on" "<PublishAot>true</PublishAot>"
# Each of these replaces or breaks the native build.
lacks "$PROJECT" "project: no ReadyToRun" "<PublishReadyToRun>"
lacks "$PROJECT" "project: no single-file bundle" "<PublishSingleFile>"
lacks "$PROJECT" "project: trimming is not turned off" "<PublishTrimmed>[[:space:]]*false"
# Avalonia's reflection bindings don't survive trimming.
has "$PROJECT" "project: compiled bindings by default" "<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>"

for file in "$BUILD_LINUX" "$WORKFLOW"; do
  name="$(basename "$file")"
  lacks "$file" "$name: no --self-contained switch (implied by Native AOT)" "--self-contained"
  lacks "$file" "$name: Native AOT is not overridden" "PublishAot=|PublishReadyToRun|PublishSingleFile|PublishTrimmed"
done

has "$BUILD_LINUX" "build-linux.sh: checks the published folder" 'native-aot-tests.sh" publish "$APP_DIR" "$RID"'
has "$WORKFLOW" "workflow: checks the Windows publish folder" 'native-aot-tests.sh publish publish "$RUNTIME"'
has "$WORKFLOW" "workflow: starts the packaged Linux app" "native-aot-tests.sh start smoke/GameDock"
has_line "$WORKFLOW" "workflow: runs these tests" "run: bash packaging/tests/native-aot-tests.sh"
has "$WORKFLOW" "workflow: installs the Linux native toolchain" "clang zlib1g-dev"
# No cross-compilation, and the oldest supported glibc: one fixed runner per architecture.
has_line "$WORKFLOW" "workflow: linux-x64 builds on Ubuntu 22.04 x64" "os: ubuntu-22.04"
has_line "$WORKFLOW" "workflow: linux-arm64 builds on Ubuntu 22.04 arm64" "os: ubuntu-22.04-arm"
lacks "$WORKFLOW" "workflow: no Linux architecture is cross-compiled" "rid:[[:space:]]*\[.*linux"

has "$INSTALLER" "installer: removes the old .NET runtime on upgrade" 'Name: "{app}\*.dll"; Check: HasManagedRuntime'

echo
if [ "$failures" -eq 0 ]; then echo "All Native AOT tests passed."; else echo "$failures Native AOT test(s) failed."; exit 1; fi
