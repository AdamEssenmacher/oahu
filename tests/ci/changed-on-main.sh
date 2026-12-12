#!/usr/bin/env bash
set -euo pipefail

# Decides whether a job that runs on main only runs for this push: it prints run=true or run=false, the line a
# workflow step appends to its outputs, and says why on standard error.
#   changed-on-main.sh EVENT REPOSITORY JOB INPUT...
# EVENT is the workflow's event name, REPOSITORY the owner and name, and JOB the start of the job's name, which for
# a job with several legs is what their names share. The job runs when a path under one of the inputs changed since
# the last commit on main at which the job passed, every leg of it. So a job that failed, was cancelled or has not
# finished runs again on the next push, whatever that push changes, until it passes. It also runs whenever that
# cannot be told: another event, such as a run started by hand, no such commit among the latest runs, or a failed
# call. Only a comparison that found nothing says no. It reads runs with gh, which needs GH_TOKEN.
if (( $# < 4 )) || [[ -z $2 || -z $3 ]]; then
    echo 'Usage: changed-on-main.sh EVENT REPOSITORY JOB INPUT...' >&2
    exit 2
fi
event=$1 repository=$2 job=$3
shift 3

runs() {
    echo "$1: the job runs." >&2
    echo run=true
    exit 0
}

if [[ $event != push ]]; then
    runs "The event is $event, not a push"
fi

# The latest runs of this workflow on main, newest first. A run's jobs are those of its latest attempt.
listed=$(gh api "repos/$repository/actions/workflows/ci.yml/runs?branch=main&per_page=30" \
    --jq '.workflow_runs[] | "\(.id) \(.head_sha)"') || runs 'Could not list the runs on main'
passed=
while read -r id commit; do
    [[ -n $id ]] || continue
    jobs=$(gh api --paginate "repos/$repository/actions/runs/$id/jobs?per_page=100" \
        --jq '.jobs[] | "\(.conclusion) \(.name)"') || runs "Could not list the jobs of run $id"
    legs=0 failed=0
    while read -r conclusion name; do
        if [[ $name == "$job"* ]]; then
            legs=$((legs + 1))
            if [[ $conclusion != success ]]; then
                failed=$((failed + 1))
            fi
        fi
    done <<< "$jobs"
    if (( legs > 0 && failed == 0 )); then
        passed=$commit
        echo "'$job' last passed on main in run $id, at $commit." >&2
        break
    fi
done <<< "$listed"
if [[ ! $passed =~ ^[0-9a-f]{40}$ ]]; then
    runs "'$job' passed in none of the latest runs on main"
fi

# The checkout has the pushed commit alone.
if ! git fetch --quiet --no-tags --depth=1 origin "$passed" >&2; then
    runs "Could not fetch $passed"
fi
# Without rename detection, so a watched file moved elsewhere is seen as removed from its watched path. Literal
# pathspecs: a watched name is a path, never a pattern, and a path git would print quoted is still seen.
matched=$(git --literal-pathspecs diff --name-only --no-renames "$passed" HEAD -- "$@") ||
    runs "Could not compare $passed with the push"
if [[ -n $matched ]]; then
    printf 'Changed since then:\n%s\n' "$matched" >&2
    echo run=true
else
    echo "Nothing among the job's inputs changed since then." >&2
    echo run=false
fi
