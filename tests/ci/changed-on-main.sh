#!/usr/bin/env bash
set -euo pipefail

# Decides whether a job that runs on main only runs for this push: it prints run=true or run=false, the line a
# workflow step appends to its outputs, and says why on standard error.
#   changed-on-main.sh EVENT REPOSITORY JOB INPUT...
# EVENT is the workflow's event name, REPOSITORY the owner and name, and JOB the start of the job's name, which for
# a job with several legs is what their names share. Compare against the latest run
# that requested the job, including a pending run. Retry unsuccessful jobs unless the
# only failed step is COMPARE_FAILED_STEP. A cancellation or an unknown result always
# requires another run. On errors or missing history, default to running the job.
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
baseline=
while read -r id commit; do
    [[ -n $id && $id != "${GITHUB_RUN_ID-}" ]] || continue
    jobs=$(gh api --paginate "repos/$repository/actions/runs/$id/jobs?per_page=100" |
        jq -r --arg step "${COMPARE_FAILED_STEP-}" '
            .jobs[] |
            (if .conclusion == "failure" and $step != "" and
                ([.steps[]? | select(.conclusion == "failure") | .name] == [$step])
            then "compare"
            else .conclusion
            end) as $result | "\($result) \(.name)"') || runs "Could not list the jobs of run $id"
    # A skipped leg says nothing: the job was not asked for in that run. A leg with no conclusion has not finished.
    legs=0 stopped=0 unfinished=0 failed=0
    while read -r conclusion name; do
        if [[ $name == "$job"* && $conclusion != skipped ]]; then
            legs=$((legs + 1))
            if [[ $conclusion == null || -z $conclusion ]]; then
                unfinished=$((unfinished + 1))
            elif [[ $conclusion == compare ]]; then
                failed=$((failed + 1))
            elif [[ $conclusion != success ]]; then
                stopped=$((stopped + 1))
            fi
        fi
    done <<< "$jobs"
    if (( stopped > 0 )); then
        runs "'$job' did not pass in run $id, the latest on main that ran it"
    fi
    if (( legs > 0 )); then
        baseline=$commit
        if (( failed > 0 )); then
            echo "'$job' failed in run $id. Retry on changed inputs or by hand." >&2
        elif (( unfinished > 0 )); then
            echo "'$job' is running or waiting on main in run $id, at $commit, which answers for that commit." >&2
        else
            echo "'$job' last passed on main in run $id, at $commit." >&2
        fi
        break
    fi
done <<< "$listed"
if [[ ! $baseline =~ ^[0-9a-f]{40}$ ]]; then
    runs "None of the latest runs on main ran '$job'"
fi

# The checkout has the pushed commit alone.
if ! git fetch --quiet --no-tags --depth=1 origin "$baseline" >&2; then
    runs "Could not fetch $baseline"
fi
# Without rename detection, so a watched file moved elsewhere is seen as removed from its watched path. Literal
# pathspecs: a watched name is a path, never a pattern, and a path git would print quoted is still seen.
matched=$(git --literal-pathspecs diff --name-only --no-renames "$baseline" HEAD -- "$@") ||
    runs "Could not compare $baseline with the push"
if [[ -n $matched ]]; then
    printf 'Changed since then:\n%s\n' "$matched" >&2
    echo run=true
else
    echo "Nothing among the job's inputs changed since then." >&2
    echo run=false
fi
