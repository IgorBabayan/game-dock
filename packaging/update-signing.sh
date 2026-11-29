#!/usr/bin/env bash
# Update signing for .github/workflows/release-installer.yml, using the repository secrets
#   UPDATE_SIGNING_KEY  private key (PEM, or that PEM base64-encoded on one line), not password-protected
#   UPDATE_PUBLIC_KEY   the matching public key (same formats)
# Supported keys: ECDSA P-256 / P-384 / P-521, or RSA with at least 2048 bits. For example:
#   openssl ecparam -name prime256v1 -genkey -noout | openssl pkey -out update-signing.pem
#   openssl pkey -in update-signing.pem -pubout -out update-public.pem
#
# Usage:
#   update-signing.sh check              both secrets are valid and form a key pair (fails the run early)
#   update-signing.sh public-key <file>  writes UPDATE_PUBLIC_KEY as a normalized PEM (embedded into the app)
#   update-signing.sh sign <dir>         writes <file>.sig next to every file in <dir> and verifies each one
#
# A .sig file holds the base64 `openssl dgst -sha256 -sign` signature of its file. Manual check:
#   openssl base64 -d -A -in file.sig -out file.sig.bin
#   openssl dgst -sha256 -verify update-public.pem -signature file.sig.bin file
set -euo pipefail

die() {
  echo "::error::$*" >&2
  exit 1
}

WORK="$(mktemp -d)"
chmod 700 "$WORK"
trap 'rm -rf "$WORK"' EXIT

# decode <secret name> <out file>: the secret's PEM text, decoded from base64 when needed.
decode() {
  local name="$1" out="$2" value="${!1:-}"
  [ -n "$value" ] || die "The $name secret is not set (Settings > Secrets and variables > Actions)."

  if [[ "$value" == *"-----BEGIN"* ]]; then
    printf '%s\n' "$value" | tr -d '\r' > "$out"
  else
    printf '%s' "$value" | tr -d ' \r\n\t' | openssl base64 -d -A > "$out" 2>/dev/null ||
      die "$name is neither a PEM key nor a base64-encoded PEM key."
    grep -q -- "-----BEGIN" "$out" || die "$name is neither a PEM key nor a base64-encoded PEM key."
  fi
}

# public_key <out>: UPDATE_PUBLIC_KEY as SubjectPublicKeyInfo PEM ("BEGIN PUBLIC KEY"), after checking its type.
public_key() {
  local out="$1" text bits
  decode UPDATE_PUBLIC_KEY "$WORK/public.in"
  # Some OpenSSL 3 builds accept a private key for -pubin and silently use its public half: refuse it explicitly,
  # so the signing key can never end up embedded in (or confused with) the public one.
  if grep -q -- "PRIVATE KEY-----" "$WORK/public.in"; then
    die "UPDATE_PUBLIC_KEY holds a private key; it must be the public key ('BEGIN PUBLIC KEY')."
  fi
  openssl pkey -pubin -in "$WORK/public.in" -out "$out" 2>/dev/null ||
    die "UPDATE_PUBLIC_KEY is not a public key (expected a 'BEGIN PUBLIC KEY' PEM block)."

  text="$(openssl pkey -pubin -in "$out" -noout -text)"
  if grep -q '^Modulus:' <<< "$text"; then
    bits="$(sed -n 's/^Public-Key: (\([0-9]*\) bit).*/\1/p' <<< "$text" | head -n1)"
    [ "${bits:-0}" -ge 2048 ] || die "The RSA update key has ${bits:-?} bits; use at least 2048."
  elif ! grep -Eq 'ASN1 OID: (prime256v1|secp384r1|secp521r1)' <<< "$text"; then
    die "Unsupported update key type: use ECDSA (P-256, P-384, P-521) or RSA (2048+ bits). Ed25519 is not supported."
  fi
}

# private_key <out>: UPDATE_SIGNING_KEY as an unencrypted PKCS#8 PEM.
private_key() {
  local out="$1"
  decode UPDATE_SIGNING_KEY "$WORK/private.in"
  (umask 077 && openssl pkey -in "$WORK/private.in" -passin pass: -out "$out" 2>/dev/null) ||
    die "UPDATE_SIGNING_KEY is not a private key, or it is password-protected (not supported)."
}

# check_pair <private> <public>
check_pair() {
  openssl pkey -in "$1" -pubout -out "$WORK/derived.pem"
  cmp -s "$WORK/derived.pem" "$2" || die "UPDATE_SIGNING_KEY and UPDATE_PUBLIC_KEY are not a key pair."
}

# require_secrets <name...>: reports every missing one at once, not just the first.
require_secrets() {
  local name missing=()
  for name in "$@"; do
    [ -n "${!name:-}" ] || missing+=("$name")
  done
  [ "${#missing[@]}" -eq 0 ] && return 0
  for name in "${missing[@]}"; do
    echo "::error::The $name secret is empty in this run." >&2
  done
  die "Missing: ${missing[*]}. Add them under Settings > Secrets and variables > Actions > Secrets > Repository secrets" \
    "(names are case-sensitive; not Environment, Dependabot or Codespaces secrets; UPDATE_PUBLIC_KEY may also be a repository variable)."
}

case "${1:-}" in
  check)
    require_secrets UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY
    public_key "$WORK/public.pem"
    private_key "$WORK/private.pem"
    check_pair "$WORK/private.pem" "$WORK/public.pem"
    echo "Update signing keys are valid and match."
    ;;

  public-key)
    target="${2:?output file required}"
    public_key "$WORK/public.pem"
    mkdir -p "$(dirname "$target")"
    cp "$WORK/public.pem" "$target"
    echo "Wrote update public key to $target"
    ;;

  sign)
    dir="${2:?directory required}"
    [ -d "$dir" ] || die "$dir is not a directory."
    require_secrets UPDATE_SIGNING_KEY UPDATE_PUBLIC_KEY
    public_key "$WORK/public.pem"
    private_key "$WORK/private.pem"
    check_pair "$WORK/private.pem" "$WORK/public.pem"

    count=0
    shopt -s nullglob
    for file in "$dir"/*; do
      [ -f "$file" ] || continue
      [[ "$file" == *.sig ]] && continue

      openssl dgst -sha256 -sign "$WORK/private.pem" -out "$WORK/signature.bin" "$file"
      # Self-check with the public key the app embeds, so a release can never ship a signature it rejects.
      openssl dgst -sha256 -verify "$WORK/public.pem" -signature "$WORK/signature.bin" "$file" > /dev/null ||
        die "Signature of $(basename "$file") does not verify."
      openssl base64 -A -in "$WORK/signature.bin" -out "$file.sig"
      echo "Signed $(basename "$file")"
      count=$((count + 1))
    done

    [ "$count" -gt 0 ] || die "Nothing to sign in $dir."
    ;;

  *)
    echo "Usage: $0 check | public-key <file> | sign <dir>" >&2
    exit 2
    ;;
esac
