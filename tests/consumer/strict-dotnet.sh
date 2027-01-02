#!/usr/bin/env bash
set -euo pipefail

# Apply the same policy to the isolated package consumer and the native host smoke apps.
# -warnaserror covers MSBuild and implicit restore as well as compiler diagnostics.
# Capture normal-importance messages even when the console shows only the build summary.
# Keep the console output too, since some tools write directly to stdout or stderr.
logs=$(mktemp -d)
trap 'rm -rf "$logs"' EXIT
dotnet "$@" --tl:off -warnaserror -p:TreatWarningsAsErrors=true \
    -p:ILLinkTreatWarningsAsErrors=true -p:IlcTreatWarningsAsErrors=true \
    -p:TrimmerSingleWarn=false "-flp:logfile=$logs/msbuild.log;verbosity=normal" 2>&1 | tee "$logs/console.log"

# Some native tools report warnings as plain text that MSBuild forwards as messages.
if [[ ! -s $logs/msbuild.log ]]; then
    echo "MSBuild did not produce its diagnostic log." >&2
    exit 1
fi
if LC_ALL=C grep -Eih '(^|[[:space:]])warning([[:space:]]+[[:alnum:]]+)?:|^[[:space:]]*w: ' "$logs/msbuild.log" "$logs/console.log"; then
    echo "The build emitted a warning." >&2
    exit 1
else
    # A grep error must fail the check too. Only status 1 means no matches.
    test "$?" -eq 1
fi
