#!/usr/bin/env bash
set -uo pipefail

# Builds the text-editing harness and runs its cases, then its measurement mode, which prints how this version of
# macOS treats a text control and checks nothing. Each run goes through ../run-smoke.sh, which bounds its time and
# checks the last line and the exit status. The measurements are taken whether or not the cases pass.
#
# The app is not activated: it takes neither the front nor the keyboard from whoever is at the Mac. With --active the
# cases run a second time with the app active and its window key, and so do the measurements. The app then receives
# what is typed at the Mac, so use it on a machine nobody is using.
#
# Usage: run.sh [--active] OUTPUT
usage='Usage: run.sh [--active] OUTPUT'
active=
if [[ ${1-} == --active ]]; then
    active=1
    shift
fi
if (( $# != 1 )) || [[ -z $1 || $1 == -* ]]; then
    echo "$usage" >&2
    exit 2
fi
here=$(cd "$(dirname "$0")" && pwd)
bash "$here/build-app.sh" "$1" || exit 1
app="$1/TextEditing.app"
# A run takes about a minute on a Mac with 18 cores under load; a hosted runner is slower.
export SMOKE_TIMEOUT_SECONDS=${SMOKE_TIMEOUT_SECONDS:-600}
status=0

echo '== The cases, with the app not active'
bash "$here/../run-smoke.sh" "$app" 'PASS macOS text editing' || status=1
if [[ -n $active ]]; then
    echo '== The cases, with the app active'
    bash "$here/../run-smoke.sh" "$app" 'PASS macOS text editing' --active || status=1
    echo '== Measurements, with the app active'
    bash "$here/../run-smoke.sh" "$app" 'Measured.' --measure --active || status=1
else
    echo '== Measurements, with the app not active'
    bash "$here/../run-smoke.sh" "$app" 'Measured.' --measure || status=1
fi
exit "$status"
