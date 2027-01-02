#!/usr/bin/env bash
set -euo pipefail

strict=$(dirname "$0")/strict-dotnet.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# A native tool can report a warning as an ordinary message after a successful publish.
# Use real MSBuild logging, without an SDK project or a package restore.
cat > "$work/fixture.proj" <<'XML'
<Project>
    <Target Name="Publish">
        <Message Importance="High" Text="Published successfully" />
    </Target>
    <Target Name="NativeDiagnostics" AfterTargets="Publish">
        <Message Condition="'$(Diagnostic)' == 'native'" Importance="Normal"
                 Text="ld: warning: diagnostic forwarded from native build" />
        <Warning Condition="'$(Diagnostic)' == 'msbuild'" Code="TEST0001" Text="Packaging failed" />
    </Target>
</Project>
XML

publish() {
    bash "$strict" publish "$work/fixture.proj" --no-restore "$@"
}

expect_failure() {
    local diagnostic=$1 expected=$2
    if publish "-p:Diagnostic=$diagnostic" > "$work/output" 2>&1 || ! grep -Fq "$expected" "$work/output"; then
        cat "$work/output" >&2
        echo "Expected the $diagnostic diagnostic to fail the publish with '$expected'." >&2
        exit 1
    fi
}

publish
expect_failure native 'ld: warning: diagnostic forwarded from native build'
expect_failure msbuild 'error TEST0001'
