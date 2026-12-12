#!/usr/bin/env bash
set -euo pipefail

# Decides whether a job that runs on main only runs for this push: it prints run=true or run=false, the line a
# workflow step appends to its outputs, and says why on standard error.
#   changed-on-main.sh EVENT REPOSITORY JOB INPUT...
# EVENT is the workflow's event name, REPOSITORY the owner and name, and JOB the start of the job's name, which for
# a job with several legs is what their names share. The job runs when a path under one of the inputs changed since
# the commit of the latest run on main that ran the job, when every leg of it there passed or has not finished: an
# unfinished run answers for its own commit, so pushes that follow one another closely do not each start the job.
# When a leg of that run failed or was cancelled, the job runs whatever this push changes: so a job that failed
# runs again on the next push, also one that failed in a run started by hand with nothing changed, and one that
# fails after a later push was compared with it. While that run is waiting or running, it is the latest, and a
# further push starts the job only for a change of its own. And it runs whenever this cannot be told: another event,
# such as a run started by hand, no such run among the latest, or a failed call. Only a comparison that found
# nothing says no. It reads runs with gh, which needs GH_TOKEN, and leaves out the run it is part of,
# GITHUB_RUN_ID, whose legs have not started.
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
    [[ -n $id && $id != "${GITHUB_RUN_ID-}" ]] || continue
    jobs=$(gh api --paginate "repos/$repository/actions/runs/$id/jobs?per_page=100" \
        --jq '.jobs[] | "\(.conclusion) \(.name)"') || runs "Could not list the jobs of run $id"
    # A skipped leg says nothing: the job was not asked for in that run. A leg with no conclusion has not finished.
    legs=0 stopped=0 unfinished=0
    while read -r conclusion name; do
        if [[ $name == "$job"* && $conclusion != skipped ]]; then
            legs=$((legs + 1))
            if [[ $conclusion == null || -z $conclusion ]]; then
                unfinished=$((unfinished + 1))
            elif [[ $conclusion != success ]]; then
                stopped=$((stopped + 1))
            fi
        fi
    done <<< "$jobs"
    if (( stopped > 0 )); then
        runs "'$job' did not pass in run $id, the latest on main that ran it"
    fi
    if (( legs > 0 )); then
        passed=$commit
        if (( unfinished > 0 )); then
            echo "'$job' is running or waiting on main in run $id, at $commit, which answers for that commit." >&2
        else
            echo "'$job' last passed on main in run $id, at $commit." >&2
        fi
        break
    fi
done <<< "$listed"
if [[ ! $passed =~ ^[0-9a-f]{40}$ ]]; then
    runs "None of the latest runs on main ran '$job'"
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
