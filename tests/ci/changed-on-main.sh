#!/usr/bin/env bash
set -euo pipefail

# Decides whether a job that runs on main only runs for this push: it prints run=true or run=false, the line a
# workflow step appends to its outputs, and says why on standard error.
#   changed-on-main.sh EVENT BEFORE INPUT...
# EVENT is the workflow's event name and BEFORE the commit main was at before the push. The job runs when the push
# changed a path under one of the inputs, and whenever that cannot be told: another event, such as a run started
# by hand, no commit before, or one that cannot be fetched. Only a comparison that found nothing says no.
if (( $# < 3 )); then
    echo 'Usage: changed-on-main.sh EVENT BEFORE INPUT...' >&2
    exit 2
fi
event=$1 before=$2
shift 2

if [[ $event != push ]]; then
    echo "The event is $event, not a push: the job runs." >&2
    echo run=true
    exit 0
fi
if [[ ! $before =~ ^[0-9a-f]{40}$ || $before =~ ^0+$ ]]; then
    echo "The push names no commit before it ('$before'): the job runs." >&2
    echo run=true
    exit 0
fi
# The checkout has the pushed commit alone.
if ! git fetch --quiet --no-tags --depth=1 origin "$before" >&2; then
    echo "Could not fetch $before, the commit before the push: the job runs." >&2
    echo run=true
    exit 0
fi
# Without rename detection, so a watched file moved elsewhere is seen as removed from its watched path. Literal
# pathspecs: a watched name is a path, never a pattern, and a path git would print quoted is still seen.
matched=$(git --literal-pathspecs diff --name-only --no-renames "$before" HEAD -- "$@")
if [[ -n $matched ]]; then
    printf 'The push changes:\n%s\n' "$matched" >&2
    echo run=true
else
    echo "The push changes none of the job's inputs." >&2
    echo run=false
fi
