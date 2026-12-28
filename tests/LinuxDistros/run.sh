#!/usr/bin/env bash
# Run only inside the disposable test container, under an isolated display and session bus.
set -euo pipefail
platform=$1
phase=$2
seconds=${3:-7200}
out=${REPORT_DIR:-/work/report}
mkdir -p "$out"
HOME=$(mktemp -d)
export SITHI_SOFTWARE=1 HOME
export XDG_CONFIG_HOME=$HOME/config XDG_DATA_HOME=$HOME/data XDG_RUNTIME_DIR=$HOME/runtime
mkdir -p "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_RUNTIME_DIR"
chmod 700 "$XDG_RUNTIME_DIR"
trap 'rm -rf -- "$HOME"' EXIT
dbus=(dbus-run-session)
if [[ $platform == nixos ]]; then
    dbus+=("--config-file=$DBUS_CONFIG")
    app=$(dirname "$(command -v sithi)")/../lib/sithi
    seed=3800000
elif [[ $platform == fedora46 ]]; then
    app=/usr/lib64/sithi
    seed=5800000
else exit 2; fi
gui() {
    timeout 165 xvfb-run -a -s '-screen 0 1600x1080x24 -dpi 96 -nolisten tcp' "${dbus[@]}" -- "$@"
}
for p in Sinh.Checks Sinh.LinuxChecks; do
    mkdir "$HOME/$p"
    cp -R "checks/$p/." "$HOME/$p"
    if [[ $platform == nixos ]]; then patchelf --set-interpreter "$CHECK_LOADER" "$HOME/$p/$p"; fi
done
core=$HOME/Sinh.Checks/Sinh.Checks
ui=$HOME/Sinh.LinuxChecks/Sinh.LinuxChecks
if [[ $phase == preflight ]]; then
    echo "$platform" >"$out/platform.txt"
    (cd "$app" && sha256sum Sinh.Core.dll SITHI.dll Sinh.Settings.dll) >"$out/installed.sha256"
    (cd "$HOME/Sinh.LinuxChecks" && sha256sum -c "$out/installed.sha256")
    (cd "$HOME/Sinh.Checks" && grep ' Sinh.Core.dll$' "$out/installed.sha256" | sha256sum -c -)
    gui bash /repo/tests/LinuxDistros/open.sh 2>&1 | tee "$out/installed.log"
    if [[ $platform == fedora46 ]]; then
        rpm -V sithi
        rpm -q sithi fedora-release-common >"$out/environment.txt"
    else
        echo "$app" >"$out/environment.txt"
        nix --version >>"$out/environment.txt"
    fi
fi
if [[ $platform == nixos ]]; then export LD_LIBRARY_PATH=$CHECK_LIBS; fi
if [[ $phase == preflight ]]; then
    timeout 480 "$core" 2>&1 | tee "$out/core.log"
    gui "$ui" 2>&1 | tee "$out/desktop.log"
    exit 0
fi
if [[ $phase == compare ]]; then
    source /repo/tests/LinuxDistros/compare.sh
fi
[[ $phase == audit ]] || exit 2
"$core" --soak "$seconds" "$seed" "$out/soak.json" >"$out/soak.log" 2>&1 &
pid=$!
failed=0
start=$SECONDS
for ((i=0;i<seconds;i+=900)); do
    while ((SECONDS-start<i)); do
        if ! kill -0 "$pid" 2>/dev/null; then tail "$out/soak.log"; exit 1; fi
        sleep 5
    done
    date -u +%FT%TZ >"$out/ui-$i.start"
    gui "$ui" >"$out/ui-$i.log" 2>&1 || failed=1
    tail -3 "$out/ui-$i.log"
    tail -1 "$out/soak.log"
done
wait "$pid" || failed=1
tail -3 "$out/soak.log"
exit "$failed"
