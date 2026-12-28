#!/usr/bin/env bash
# Run in a Fedora 46 build environment with rpm-build and desktop-file-utils.
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
artifacts=${1:-"$repo/artifacts"}
artifacts=$(realpath "$artifacts")
test "$(rpm --eval '%fedora')" = 46
(cd "$artifacts" && sha256sum -c SITHI-1.0-linux-x64.sha256)
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
mkdir -p "$stage/SOURCES"
cp "$artifacts/SITHI-1.0-linux-x64.tar.gz" "$repo/packaging/linux/sithi.desktop" "$stage/SOURCES/"
rpmbuild --define "_topdir $stage" -bb "$repo/packaging/linux/fedora/sithi.spec"
package=("$stage"/RPMS/x86_64/sithi-*.rpm)
test "${#package[@]}" = 1
rpmkeys --checksig --nosignature "${package[0]}"
rpm -qpR "${package[0]}"
install -m 0644 "${package[0]}" "$artifacts/sithi-1.0-fedora46-x86_64.rpm"
(cd "$artifacts" && sha256sum sithi-1.0-fedora46-x86_64.rpm >sithi-1.0-fedora46-x86_64.sha256)
