#!/usr/bin/env bash
set -euo pipefail
tmp=$(mktemp -d)
export HOME=$tmp XDG_DATA_HOME=$tmp/data XDG_CONFIG_HOME=$tmp/config XDG_CACHE_HOME=$tmp/cache XDG_RUNTIME_DIR=$tmp/runtime SITHI_SOFTWARE=1
mkdir -p "$XDG_DATA_HOME" "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME"
chmod 700 "$XDG_RUNTIME_DIR"
sithi & pid=$!
trap 'kill "$pid" 2>/dev/null || true; rm -rf -- "$tmp"' EXIT
await_window(){
  local id
  for ((n=0;n<150;n++));do
    kill -0 "$pid"
    for id in $(xdotool search --onlyvisible --name .);do
      if [ "$(xdotool getwindowname "$id")" = "$1" ];then echo "$id";return;fi
    done
    sleep .2
  done
  return 1
}
main=$(await_window SITHI)
echo "Main window $main"
sleep 1
xdotool getwindowgeometry "$main"
if [[ ${1:-} == compact ]]; then
    xdotool getwindowgeometry "$main" | grep -q 'Position: 0,0'
    xdotool getwindowgeometry "$main" | grep -q 'Geometry: 640x480'
    xdotool mousemove --window "$main" 616 34 click 1
    wait "$pid"
    echo 'Compact OK'
    exit 0
fi
xdotool mousemove --window "$main" 453 416 click 1
edit=$(await_window "Новая пара")
echo "Editor $edit";sleep .7
xdotool mousemove --window "$edit" 687 34 click 1
sleep .5
xdotool mousemove --window "$main" 876 34 click 1
wait "$pid"
echo 'SITHI OK'
