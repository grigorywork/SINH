#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
platform=$1
shift
common=(--name sithi -v "$PWD:/repo:ro" -v "$PWD/artifacts:/work" -w /work)
case "$platform" in
    fedora46)
        image=registry.fedoraproject.org/fedora@sha256:1bbed99dd8806c20dfd915c4f155e0a4417043616fe3058d63ca3ac770bd61ae
        runner=(docker exec sithi)
        ;;
    nixos)
        image=nixos/nix@sha256:c6d705b3a31501522d4492c4c136d785618a593ea0f30a6be1cbf3e5d8e0fc90
        common+=(-e 'NIX_CONFIG=experimental-features = nix-command flakes')
        runner=(docker exec sithi /tmp/tools/bin/test-shell)
        ;;
    *) exit 2 ;;
esac
if [[ $1 == setup ]]; then
    echo "$image" >artifacts/report/image.txt
    docker run -d "${common[@]}" "$image" sleep infinity
    if [[ $platform == fedora46 ]]; then
        install=(docker exec sithi dnf -y --setopt=install_weak_deps=False install)
        "${install[@]}" rpm-build desktop-file-utils dbus-daemon xorg-x11-server-Xvfb xorg-x11-xauth xdotool dejavu-sans-fonts
        docker exec sithi bash /repo/scripts/package-fedora.sh /work
        "${install[@]}" /work/sithi-1.0-fedora46-x86_64.rpm
        cp artifacts/sithi-1.0-fedora46-x86_64.sha256 artifacts/report/
    else
        bash scripts/package-nixos.sh
        tar -C artifacts -xzf artifacts/SITHI-1.0-NixOS-x86_64.tar.gz
        cp artifacts/SITHI-1.0-NixOS-x86_64.sha256 artifacts/report/
        docker exec sithi nix build --no-link --print-out-paths -L /work/SITHI-NixOS
        docker exec sithi nix build --impure --file /repo/tests/LinuxDistros/harness.nix --argstr folder /work/SITHI-NixOS --out-link /tmp/tools -L
    fi
    exit 0
fi
"${runner[@]}" bash /repo/tests/LinuxDistros/run.sh "$platform" "$@"
