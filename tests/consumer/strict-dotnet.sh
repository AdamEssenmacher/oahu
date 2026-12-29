#!/usr/bin/env bash
set -euo pipefail

# Apply the same policy to the isolated package consumer and the native host smoke apps.
# -warnaserror covers MSBuild and implicit restore as well as compiler diagnostics.
log=$(mktemp)
trap 'rm -f "$log"' EXIT
dotnet "$@" --tl:off -warnaserror -p:TreatWarningsAsErrors=true \
    -p:ILLinkTreatWarningsAsErrors=true -p:IlcTreatWarningsAsErrors=true \
    -p:TrimmerSingleWarn=false 2>&1 | tee "$log"

# Some native tools report warnings as plain text that MSBuild forwards as messages.
if grep -Ei '(^|[[:space:]])warning([[:space:]]+[[:alnum:]]+)?:|^[[:space:]]*w: ' "$log"; then
    echo "The build emitted a warning." >&2
    exit 1
fi
