#!/usr/bin/env bash
# Check the editable sample copy with previews disabled, enabled, then disabled again.
set -euo pipefail
[[ $# == 3 ]] || { echo 'Usage: bash check-previews.sh ios|android APP VERSION' >&2; exit 2; }
platform=$1
app=$2
version=$3
cd "$app"
case "$platform" in
    ios) project=iOS; rid=iossimulator-arm64; target=OahuBuildSwiftPackage ;;
    android) project=Android; rid=android-arm64; target=OahuBuildGradleModule ;;
    *) echo "Unknown platform: $platform" >&2; exit 2 ;;
esac
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
# As CI does. Otherwise the CLI gives each build a telemetry session ID in its environment, and SwiftPM, whose cache of
# an evaluated Package.swift is by its text and the environment, never reuses one: that hides a stale evaluation.
export DOTNET_CLI_TELEMETRY_OPTOUT=true
for enabled in false true false true; do
    echo "Checking $platform with OahuPreviews=$enabled"
    dotnet build "$project" -c Debug -r "$rid" "-t:$target" "-p:OahuVersion=$version" "-p:OahuPreviews=$enabled"
    if [[ $platform == ios ]]; then
        catalog=iOS/Screens/Sources/Screens/Generated/ControlsViewModelPreviews.swift
        buildlog=iOS/obj/Debug/net11.0-ios/$rid/oahu/swift/xcodebuild.log
        if [[ $enabled == true ]]; then
            [[ -f $catalog ]] || { echo "Missing iOS preview catalog" >&2; exit 1; }
            grep -q -- '-DOAHU_PREVIEWS' "$buildlog" || { echo "Missing Swift preview flag" >&2; exit 1; }
        else
            [[ ! -e $catalog ]] || { echo "Disabled iOS preview catalog remains" >&2; exit 1; }
            if grep -q -- '-DOAHU_PREVIEWS' "$buildlog"; then
                echo "Swift preview flag is still set" >&2; exit 1
            fi
        fi
    else
        catalog=Android/Screens/src/debug/kotlin/generated/com/adamessenmacher/referenceapp/ControlsViewModelPreviews.kt
        aar=Android/obj/Debug/net11.0-android/$rid/oahu/gradle/module.aar
        unzip -p "$aar" classes.jar > "$work/classes.jar"
        jar tf "$work/classes.jar" > "$work/classes.txt"
        if [[ $enabled == true ]]; then
            [[ -f $catalog ]] || { echo "Missing Android preview catalog" >&2; exit 1; }
            grep -q 'referenceapp/WeeklyAlertsKt.class' "$work/classes.txt" || { echo "Missing Compose preview" >&2; exit 1; }
        else
            [[ ! -e $catalog ]] || { echo "Disabled Android preview catalog remains" >&2; exit 1; }
            if grep -q 'referenceapp/WeeklyAlertsKt.class' "$work/classes.txt"; then
                echo "Disabled Compose preview remains" >&2; exit 1
            fi
        fi
    fi
done
