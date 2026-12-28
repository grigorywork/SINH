#!/usr/bin/env bash
# Package the private runtime and pinned Nix expression together, without embedding a Nix store.
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
artifacts=${1:-"$repo/artifacts"}
artifacts=$(realpath "$artifacts")
(cd "$artifacts" && sha256sum -c SITHI-1.0-linux-x64.sha256)
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
pkg="$stage/SITHI-NixOS"
mkdir -p "$pkg"
cp "$repo"/packaging/linux/nixos/{default.nix,flake.nix,flake.lock} "$repo/packaging/linux/sithi.desktop" "$pkg/"
cp "$artifacts"/SITHI-1.0-linux-x64.{tar.gz,sha256} "$pkg/"
cp "$repo/docs/linux/README.md" "$pkg/"
chmod -R u+rwX,go+rX "$pkg"
tar --sort=name --owner=0 --group=0 -C "$stage" -czf "$artifacts/SITHI-1.0-NixOS-x86_64.tar.gz" SITHI-NixOS
(cd "$artifacts" && sha256sum SITHI-1.0-NixOS-x86_64.tar.gz >SITHI-1.0-NixOS-x86_64.sha256)
