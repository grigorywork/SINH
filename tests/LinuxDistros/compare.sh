# Sourced by run.sh in a disposable container, after the installed app and engine passed.
set -euo pipefail
rounds=${4:-80}
span=${3:-15000}
[[ $span =~ ^[1-9][0-9]*$ && $rounds =~ ^[1-9][0-9]*$ ]] || exit 2
cp -R checks/baseline "$HOME/baseline"
previous=$HOME/baseline/Sinh.LinuxChecks
if [[ $platform == nixos ]]; then patchelf --set-interpreter "$CHECK_LOADER" "$previous"; fi
(cd "$HOME/baseline" && sha256sum -c "$out/baseline.sha256")
(cd "$HOME/Sinh.LinuxChecks" && sha256sum -c "$out/installed.sha256")
mkdir "$HOME/fixture"
date -u +%FT%TZ >"$out/begin.txt"
failed=0
ui_pid=
finish_ui(){
    if [[ -n $ui_pid ]]; then
        wait "$ui_pid" || failed=1
        tail -2 "$out/desktop-$ui_index.log"
        ui_pid=
    fi
}
for ((i=0;i<rounds;i++)); do
    if ((i%10==0)); then
        finish_ui
        ui_index=$i
        gui "$ui" >"$out/desktop-$i.log" 2>&1 &
        ui_pid=$!
    fi
    if ((i%2==0)); then arms=(before after); else arms=(after before); fi
    for arm in "${arms[@]}"; do
        runner=$ui
        if [[ $arm == before ]]; then runner=$previous; fi
        timeout 240 "$runner" --measure-group "$HOME/fixture" "$span" >"$out/$i-$arm.json"
    done
    echo "$(date -u +%FT%TZ) paired group benchmark $((i+1))/$rounds"
done
finish_ui
date -u +%FT%TZ >"$out/end.txt"
exit "$failed"
