#!/usr/bin/env bash
# Tests for packaging/update-signing.sh with throw-away keys (run by the "test" job of release-installer.yml).
# Usage: packaging/tests/update-signing-tests.sh
set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/update-signing.sh"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

failures=0
pass() { echo "ok   - $1"; }
fail() { echo "FAIL - $1"; failures=$((failures + 1)); }

# expect_ok <name> <command...> / expect_fail <name> <expected message> <command...>
expect_ok() {
  local name="$1"; shift
  if "$@" > "$WORK/out" 2>&1; then pass "$name"; else fail "$name: $(cat "$WORK/out")"; fi
}
expect_fail() {
  local name="$1" message="$2"; shift 2
  if "$@" > "$WORK/out" 2>&1; then
    fail "$name: succeeded"
  elif grep -q -- "$message" "$WORK/out"; then
    pass "$name"
  else
    fail "$name: unexpected output: $(cat "$WORK/out")"
  fi
}

# Keys
openssl ecparam -name prime256v1 -genkey -noout -out "$WORK/ec.key"
openssl pkey -in "$WORK/ec.key" -pubout -out "$WORK/ec.pub"
openssl pkey -in "$WORK/ec.key" -out "$WORK/ec.pk8"
openssl ecparam -name prime256v1 -genkey -noout -out "$WORK/other.key"
openssl pkey -in "$WORK/other.key" -pubout -out "$WORK/other.pub"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$WORK/rsa.key" 2> /dev/null
openssl pkey -in "$WORK/rsa.key" -pubout -out "$WORK/rsa.pub"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:1024 -out "$WORK/weak.key" 2> /dev/null
openssl pkey -in "$WORK/weak.key" -pubout -out "$WORK/weak.pub"
openssl genpkey -algorithm ED25519 -out "$WORK/ed.key"
openssl pkey -in "$WORK/ed.key" -pubout -out "$WORK/ed.pub"
openssl pkey -in "$WORK/ec.key" -aes256 -passout pass:secret -out "$WORK/encrypted.key"

with_keys() { # <private file> <public file> <command...>
  local private="$1" public="$2"; shift 2
  UPDATE_SIGNING_KEY="$(cat "$private")" UPDATE_PUBLIC_KEY="$(cat "$public")" "$@"
}

# ===== check =====
expect_ok "check: ECDSA pair (PEM)" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" check
expect_ok "check: RSA pair" with_keys "$WORK/rsa.key" "$WORK/rsa.pub" bash "$SCRIPT" check
expect_ok "check: base64-encoded secrets" env \
  UPDATE_SIGNING_KEY="$(openssl base64 -A -in "$WORK/ec.key")" \
  UPDATE_PUBLIC_KEY="$(openssl base64 -A -in "$WORK/ec.pub")" \
  bash "$SCRIPT" check
expect_ok "check: CRLF line endings" env \
  UPDATE_SIGNING_KEY="$(sed 's/$/\r/' "$WORK/ec.key")" \
  UPDATE_PUBLIC_KEY="$(sed 's/$/\r/' "$WORK/ec.pub")" \
  bash "$SCRIPT" check
expect_fail "check: keys of different pairs" "not a key pair" \
  with_keys "$WORK/ec.key" "$WORK/other.pub" bash "$SCRIPT" check
expect_fail "check: missing signing key" "Missing: UPDATE_SIGNING_KEY\." \
  env UPDATE_SIGNING_KEY= UPDATE_PUBLIC_KEY="$(cat "$WORK/ec.pub")" bash "$SCRIPT" check
expect_fail "check: both keys missing are reported together" "Missing: UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY" \
  env -u UPDATE_SIGNING_KEY -u UPDATE_PUBLIC_KEY bash "$SCRIPT" check
expect_fail "sign: missing keys" "Missing: UPDATE_SIGNING_KEY" \
  env -u UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY="$(cat "$WORK/ec.pub")" bash "$SCRIPT" sign "$WORK"
expect_fail "check: missing public key" "Missing: UPDATE_PUBLIC_KEY" \
  env -u UPDATE_PUBLIC_KEY UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" bash "$SCRIPT" check
expect_fail "check: garbage secret" "neither a PEM key" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="not a key" bash "$SCRIPT" check
expect_fail "check: private key given as public key" "holds a private key" \
  with_keys "$WORK/ec.key" "$WORK/ec.key" bash "$SCRIPT" check
expect_fail "check: PKCS#8 private key given as public key" "holds a private key" \
  with_keys "$WORK/ec.key" "$WORK/ec.pk8" bash "$SCRIPT" check
expect_fail "check: base64 private key given as public key" "holds a private key" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" UPDATE_PUBLIC_KEY="$(openssl base64 -A -in "$WORK/ec.key")" \
  bash "$SCRIPT" check
expect_fail "check: certificate-like garbage as public key" "is not a public key" \
  env UPDATE_SIGNING_KEY="$(cat "$WORK/ec.key")" \
  UPDATE_PUBLIC_KEY="$(printf -- '-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----')" bash "$SCRIPT" check
expect_fail "check: Ed25519" "Ed25519 is not supported" \
  with_keys "$WORK/ed.key" "$WORK/ed.pub" bash "$SCRIPT" check
expect_fail "check: RSA-1024" "at least 2048" \
  with_keys "$WORK/weak.key" "$WORK/weak.pub" bash "$SCRIPT" check
expect_fail "check: password-protected key" "password-protected" \
  with_keys "$WORK/encrypted.key" "$WORK/ec.pub" bash "$SCRIPT" check

# ===== public-key =====
expect_ok "public-key: writes the key" \
  env UPDATE_PUBLIC_KEY="$(openssl base64 -A -in "$WORK/ec.pub")" bash "$SCRIPT" public-key "$WORK/embedded/key.pem"
if cmp -s "$WORK/embedded/key.pem" "$WORK/ec.pub"; then pass "public-key: normalized SPKI PEM"; else fail "public-key: content differs"; fi

# ===== sign =====
mkdir -p "$WORK/dist"
printf 'installer' > "$WORK/dist/App-Setup-1.0.0.exe"
head -c 2000000 /dev/urandom > "$WORK/dist/App-1.0.0-linux-x64.tar.gz"

expect_ok "sign: signs every file" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/dist"
for file in "$WORK/dist/App-Setup-1.0.0.exe" "$WORK/dist/App-1.0.0-linux-x64.tar.gz"; do
  name="$(basename "$file")"
  if [ -s "$file.sig" ] && [ "$(wc -l < "$file.sig")" -eq 0 ]; then pass "sign: $name.sig is one base64 line"; else fail "sign: $name.sig"; fi
  openssl base64 -d -A -in "$file.sig" -out "$WORK/sig.bin"
  expect_ok "sign: $name.sig verifies" openssl dgst -sha256 -verify "$WORK/ec.pub" -signature "$WORK/sig.bin" "$file"
done
if [ ! -e "$WORK/dist/App-Setup-1.0.0.exe.sig.sig" ]; then pass "sign: .sig files are not signed again"; else fail "sign: signed a .sig"; fi

expect_ok "sign: re-running replaces signatures" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/dist"
if [ "$(find "$WORK/dist" -name '*.sig' | wc -l)" -eq 2 ]; then pass "sign: still one .sig per file"; else fail "sign: .sig count"; fi

printf 'tampered' >> "$WORK/dist/App-Setup-1.0.0.exe"
openssl base64 -d -A -in "$WORK/dist/App-Setup-1.0.0.exe.sig" -out "$WORK/sig.bin"
expect_fail "sign: tampered file no longer verifies" "Verification failure" \
  openssl dgst -sha256 -verify "$WORK/ec.pub" -signature "$WORK/sig.bin" "$WORK/dist/App-Setup-1.0.0.exe"

mkdir -p "$WORK/empty"
expect_fail "sign: empty folder" "Nothing to sign" with_keys "$WORK/ec.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/empty"
expect_fail "sign: mismatched keys" "not a key pair" with_keys "$WORK/other.key" "$WORK/ec.pub" bash "$SCRIPT" sign "$WORK/dist"

# ===== usage =====
expect_fail "unknown command" "Usage" bash "$SCRIPT" nope

echo
if [ "$failures" -eq 0 ]; then echo "All update signing tests passed."; else echo "$failures update signing test(s) failed."; exit 1; fi
