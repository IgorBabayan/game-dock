#!/usr/bin/env bash
# Guards the GitHub Actions used by the workflows against Node.js 20 versions, which GitHub deprecated
# ("Node.js 20 is deprecated ... forced to run on Node.js 24" warnings in every job).
# Every known action must be at least the first major that runs on Node 24; an unknown action fails too,
# so a new one gets its minimum added here instead of slipping through. Run by the "test" job of
# release-installer.yml.
# Usage: packaging/tests/workflow-actions-tests.sh [workflow files...]   (default: .github/workflows/*.yml)
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

# action -> first major version whose action.yml declares `runs.using: node24`
declare -A MIN_MAJOR=(
  [actions/checkout]=5
  [actions/setup-dotnet]=5
  [actions/upload-artifact]=6
  [actions/download-artifact]=7
  [softprops/action-gh-release]=3
)

failures=0
pass() { echo "ok   - $1"; }
fail() { echo "FAIL - $1"; failures=$((failures + 1)); }

# check_uses <location> <uses value>: prints nothing, records pass/fail.
check_uses() {
  local where="$1" uses="$2" action ref major
  action="${uses%@*}"
  ref="${uses#*@}"
  case "$uses" in
    ./* | docker://*) pass "$where: $uses (local/docker, no Node runtime)"; return ;;
  esac
  if [ "$action" = "$uses" ]; then fail "$where: $uses has no version"; return; fi
  if [ -z "${MIN_MAJOR[$action]+set}" ]; then
    fail "$where: $action is not known to this test, add its first Node 24 major to MIN_MAJOR"
    return
  fi
  if [[ "$ref" =~ ^v([0-9]+)(\.[0-9]+){0,2}$ ]]; then
    major="${BASH_REMATCH[1]}"
    if [ "$major" -ge "${MIN_MAJOR[$action]}" ]; then
      pass "$where: $uses"
    else
      fail "$where: $uses runs on Node 20, use @v${MIN_MAJOR[$action]} or newer"
    fi
  else
    # A commit SHA or branch can't be judged here; require a version tag so the check stays meaningful.
    fail "$where: $uses is not pinned to a version tag (vN[.N[.N]])"
  fi
}

# scan <workflow file>: checks every `uses:` line of the file.
scan() {
  local file="$1" line_no=0 line uses
  while IFS= read -r line || [ -n "$line" ]; do
    line_no=$((line_no + 1))
    if [[ "$line" =~ ^[[:space:]]*(-[[:space:]]+)?uses:[[:space:]]*[\"\']?([^\"\'[:space:]#]+) ]]; then
      uses="${BASH_REMATCH[2]}"
      check_uses "$(basename "$file"):$line_no" "$uses"
    fi
  done < "$file"
}

# ===== self-test of the checker (a fixture with known good and bad entries) =====
self_test() {
  local work out
  work="$(mktemp -d)"
  cat > "$work/fixture.yml" <<'EOF'
steps:
  - uses: actions/checkout@v7
  - uses: "actions/upload-artifact@v6.1.0"
  - name: old
    uses: actions/download-artifact@v4
  - uses: some/unknown-action@v1
  - uses: actions/setup-dotnet@0123456789abcdef0123456789abcdef01234567
  - uses: ./local-action
EOF
  out="$(failures=0; scan "$work/fixture.yml"; echo "failures=$failures")"
  rm -rf "$work"
  local expect
  for expect in \
    "ok   - fixture.yml:2: actions/checkout@v7" \
    "ok   - fixture.yml:3: actions/upload-artifact@v6.1.0" \
    "FAIL - fixture.yml:5: actions/download-artifact@v4 runs on Node 20" \
    "FAIL - fixture.yml:6: some/unknown-action is not known" \
    "FAIL - fixture.yml:7: actions/setup-dotnet@0123456789abcdef0123456789abcdef01234567 is not pinned" \
    "ok   - fixture.yml:8: ./local-action" \
    "failures=3"; do
    if grep -qF -- "$expect" <<< "$out"; then pass "self-test: $expect"; else fail "self-test: missing '$expect' in: $out"; fi
  done
}
self_test

# ===== real workflows =====
if [ "$#" -gt 0 ]; then files=("$@"); else files=("$ROOT"/.github/workflows/*.yml "$ROOT"/.github/workflows/*.yaml); fi
scanned=0
for file in "${files[@]}"; do
  [ -f "$file" ] || continue
  scan "$file"
  scanned=$((scanned + 1))
done
if [ "$scanned" -gt 0 ]; then pass "scanned $scanned workflow file(s)"; else fail "no workflow files found"; fi

echo
if [ "$failures" -eq 0 ]; then echo "All workflow action tests passed."; else echo "$failures workflow action test(s) failed."; exit 1; fi
