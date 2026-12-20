#!/usr/bin/env bash
# Run on a trusted release machine. Do not commit/upload the private key.
set -euo pipefail
export LC_ALL=C

die() { printf '%s\n' "$*" >&2; exit 1; }
[[ $# == 4 ]] || die "Usage: $0 windows-vX.Y.Z installer.exe private-key.pem public-key.pem"
tag=$1
installer=$2
private_key=$3
public_key=$4
[[ "$tag" =~ ^windows-v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || die "Invalid Windows release tag"
for part in "${BASH_REMATCH[@]:1}"; do
    [[ ${#part} -le 10 ]] && (( 10#$part <= 2147483647 )) || die "Version component out of range"
done
name="net-merge-desktop-setup-${tag#windows-v}-win-x64.exe"
[[ "${installer##*/}" == "$name" ]] || die "Expected installer filename: $name"
for input in "$installer" "$private_key" "$public_key"; do
    [[ -f "$input" ]] || die "Not a regular file: $input"
done
dest="$installer.update-sig"
[[ ! -e "$dest" && ! -L "$dest" ]] || die "Refusing to overwrite: $dest"
tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
openssl pkey -pubin -in "$public_key" -text -noout > "$tmp/key-info"
grep -qx 'ASN1 OID: prime256v1' "$tmp/key-info" || die "Expected an ECDSA P-256 public key"
size=$(wc -c < "$installer" | tr -d '[:space:]')
(( size > 0 && size <= 256 * 1024 * 1024 )) || die "Installer size outside updater limits"
digest=$(openssl dgst -sha256 -r < "$installer")
digest=${digest%% *}
[[ "$digest" =~ ^[0-9a-f]{64}$ ]] || die "Could not read SHA-256"
printf 'NetMerge Desktop update v1\n%s\n%s\n%s\n%s\n' "$tag" "$name" "$size" "$digest" > "$tmp/message"
openssl dgst -sha256 -sign "$private_key" -out "$tmp/signature" "$tmp/message"
openssl dgst -sha256 -verify "$public_key" -signature "$tmp/signature" "$tmp/message"
encoded=$(openssl base64 -A -in "$tmp/signature")
(set -o noclobber; printf '%s\n' "$encoded" > "$dest")
printf 'Created %s (%s installer bytes)\nSHA-256: %s\n' "$dest" "$size" "$digest"
