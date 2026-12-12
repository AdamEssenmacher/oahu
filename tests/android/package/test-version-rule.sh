#!/usr/bin/env bash
set -uo pipefail

# The versions the Android binding accepts for its Kotlin modules and package, and the ones it refuses before Gradle
# starts: CheckKotlinModuleVersion in AdamE.Oahu.Android.csproj. Needs the Android workload, as any build of the
# project does.
project="$(cd "$(dirname "$0")/../../.." && pwd)/src/android/AdamE.Oahu.Android/AdamE.Oahu.Android.csproj"
status=0
check() {
    local expected=$1 version=$2
    shift 2
    local output
    if output=$(dotnet msbuild "$project" -t:CheckKotlinModuleVersion -p:Version="$version" "$@" -nologo -v:q 2>&1); then
        actual=accepted
    elif grep -qE 'cannot name the Kotlin modules|differs from the version' <<< "$output"; then
        actual=refused
    else
        # A failure for another reason, such as a missing workload, is neither.
        actual="failed: $output"
    fi
    if [[ $actual == "$expected" ]]; then
        echo "$actual: $version $*"
    else
        echo "::error::Expected the version '$version' $* to be $expected, but it was $actual."
        status=1
    fi
}
check accepted 1.2.3
check accepted 0.0.0-local
check accepted 1.2.3-preview.1
check accepted 1.2.3-rc.1.beta-2
check accepted 10.20.30
check refused 1.0                 # NuGet writes 1.0.0
check refused 1.2.3.4             # four parts
check refused 1.2.3.0             # NuGet writes 1.2.3
check refused 01.2.3              # NuGet writes 1.2.3
check refused 1.2.3-preview.01    # not SemVer 2.0
check refused 1.2.3+meta          # build metadata, not part of NuGet's identity
check refused 1.2.3-SNAPSHOT      # timestamped Maven file names
check refused 1.2.3-snapshot
check refused 1.2.3-preview-SNAPSHOT
check refused 1.2.3 -p:PackageVersion=1.2.4
check refused 1.2.3-preview.1 -p:PackageVersion=1.2.3-PREVIEW.1   # differs only in case
check accepted 1.2.3-Preview.1    # the label's case is kept everywhere; see the README
check accepted 1.2.3-preview.1 -p:PackageVersion=1.2.3-preview.1
exit $status
