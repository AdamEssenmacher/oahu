#!/usr/bin/env bash
# Exercise the packaged planner with a real Plasma shell and window manager on
# a private X server. Never start a second shell on the developer's display.
set -euo pipefail
cd -P "$(dirname "$0")/../.."

if [[ $# == 0 ]]; then
    home=$(mktemp -d)
    trap 'rm -rf -- "$home"' EXIT
    export DOTNET_CLI_HOME=${DOTNET_CLI_HOME:-$HOME} NUGET_PACKAGES=${NUGET_PACKAGES:-$HOME/.nuget/packages}
    export HOME="$home" XDG_RUNTIME_DIR="$home/runtime"
    mkdir -m 700 "$XDG_RUNTIME_DIR"
    unset XDG_CONFIG_HOME XDG_CACHE_HOME XDG_DATA_HOME WAYLAND_DISPLAY SESSION_MANAGER KDE_FULL_SESSION
    unset QT_QUICK_CONTROLS_STYLE
    export XDG_SESSION_TYPE=x11 QT_QPA_PLATFORM=xcb QT_QUICK_BACKEND=software
    export LIBGL_ALWAYS_SOFTWARE=1 KWIN_COMPOSE=N
    xvfb-run -a -s '-screen 0 1440x900x24 -nolisten tcp' \
        dbus-run-session -- bash tests/qt/plasma.sh --session
    exit
fi

[[ $1 == --session && $QT_QPA_PLATFORM == xcb && $XDG_RUNTIME_DIR == "$HOME/runtime" ]]
out=$PWD/artifacts/qt/Plasma
mkdir -p "$out"
startplasma-x11 >"$HOME/plasma.log" 2>&1 &
session=$!
cleanup() {
    if [[ $? != 0 ]] && ! desktop_ready; then tail -30 "$HOME/plasma.log" >&2; fi
    kill "$session" 2>/dev/null || true
}
trap cleanup EXIT

desktop_ready() {
    local names wm
    kill -0 "$session" 2>/dev/null || return 1
    names=$(dbus-send --session --print-reply --dest=org.freedesktop.DBus \
        /org/freedesktop/DBus org.freedesktop.DBus.ListNames) || return 1
    grep -Fq '"org.kde.plasmashell"' <<<"$names" || return 1
    grep -Fq '"org.kde.KWin"' <<<"$names" || return 1
    wm=$(xprop -root _NET_SUPPORTING_WM_CHECK | awk '{print $NF}')
    [[ $wm == 0x* ]] && xprop -id "$wm" _NET_WM_NAME | grep -Fiq kwin
}
for _ in {1..90}; do
    if desktop_ready; then break; fi
    sleep 0.5
done
desktop_ready || { echo "Plasma Shell and KWin did not start" >&2; exit 1; }
export XDG_CURRENT_DESKTOP=KDE KDE_SESSION_VERSION=6 KDE_FULL_SESSION=true
echo "PASS Plasma Shell and KWin running on $(uname -m), display $DISPLAY"
for configuration in Debug Release; do
    export OAHU_QT_CAPTURE="$out/$configuration"
    mkdir -p "$OAHU_QT_CAPTURE"
    bash tests/qt/planner.sh "$configuration"
    desktop_ready
    echo "PASS $configuration planner on Plasma X11"
done

# Confirm the normal (non-test) app is mapped and can be closed through KWin.
artifacts/qt/Planner/app/OahuPlanner &
app=$!
for _ in {1..100}; do
    window=$(wmctrl -lp | awk -v pid="$app" '$3 == pid && /Oahu Planner$/ {print $1}')
    if [[ -n $window ]]; then break; fi
    sleep 0.2
done
[[ -n $window ]] || { echo "KWin did not list the planner window" >&2; exit 1; }
wmctrl -i -a "$window"
for _ in {1..40}; do
    active=$(xprop -root _NET_ACTIVE_WINDOW | awk '{print $NF}')
    if [[ $active == 0x* ]] && (( active == window )); then break; fi
    sleep 0.1
done
if [[ $active != 0x* ]] || (( active != window )); then
    echo "KWin did not activate the planner" >&2
    exit 1
fi
sleep 1
scrot --overwrite "$out/Desktop.png"
wmctrl -i -c "$window"
timeout 15 tail --pid="$app" -f /dev/null
wait "$app"
desktop_ready
echo "PASS Native AOT desktop launch, activation and close"
