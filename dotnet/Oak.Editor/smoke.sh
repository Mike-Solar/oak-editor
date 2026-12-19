#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
media=$(realpath "${1:?provide a test video}")
unset DISPLAY WAYLAND_SOCKET SESSION_MANAGER
runtime=$(mktemp -d)
export XDG_RUNTIME_DIR="$runtime" XDG_CONFIG_HOME="$runtime/config" XDG_DATA_HOME="$runtime/data"
export XDG_CACHE_HOME="$runtime/cache" XDG_STATE_HOME="$runtime/state" WAYLAND_DISPLAY=oak-editor-test
trap 'rm -rf -- "$runtime"' EXIT
mkdir -p "$XDG_DATA_HOME"
export runtime
dbus-run-session -- bash -euo pipefail -s -- "$media" <<'SESSION'
cleanup() {
    if [[ -n ${kwin:-} ]]; then kill "$kwin" 2>/dev/null || true; wait "$kwin" || true; fi
}
trap cleanup EXIT
kwin_wayland --virtual --width 1600 --height 1000 --output-count 1 --socket "$WAYLAND_DISPLAY" \
    --no-lockscreen --no-global-shortcuts --no-kactivities >artifacts/kwin.log 2>&1 &
kwin=$!
for n in {1..100}; do
    kill -0 "$kwin"
    if [[ -S "$runtime/$WAYLAND_DISPLAY" ]]; then break; fi
    sleep .1
done
test -S "$runtime/$WAYLAND_DISPLAY"
for input in "$1" recover; do
    language=en_US.UTF-8
    if [[ $input == recover ]]; then language=zh_CN.UTF-8; fi
    timeout 25 env LC_ALL="$language" PATH=/nonexistent DOTNET_ROOT=/nonexistent artifacts/aot/Oak.Editor --smoke "$input" >artifacts/editor.log 2>&1 || { tail -30 artifacts/editor.log; exit 1; }
    grep -x "UI_LANG=${language:0:2}" artifacts/editor.log
    grep -x OAK_EDITOR_OK artifacts/editor.log
done
SESSION
