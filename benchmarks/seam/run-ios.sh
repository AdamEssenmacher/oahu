#!/usr/bin/env bash
set -euo pipefail

# Builds the benchmark's iOS app for a device, in Release, installs it on the device and runs it, and writes the run's
# result and its summary to results/ios/<time>-<label>/. Run pack.sh first.
#
# Usage: run-ios.sh DEVICE [default|aot] [BUILD_ARGUMENT...]
#   DEVICE is the device's identifier, as `xcrun devicectl list devices` gives it. It must be unlocked.
#   default, which is used when neither is given, is the SDK's own Release build; aot is NativeAOT.
#   Each BUILD_ARGUMENT goes to the build.
# The build signs the app with the development identity and the provisioning profile the iOS SDK finds for the app's
# ID, com.adamessenmacher.oahu.seambench; a team's wildcard profile that holds the device will do. To choose, give
# -p:CodesignKey=... and -p:CodesignProvision=... as build arguments.
#
# The app prints its result to its console, which devicectl gives while the app runs, and ends itself. The script
# fails unless the run printed its last line and the summary finds samples and no failed check.
if (( $# < 1 )); then
    echo 'Usage: run-ios.sh DEVICE [default|aot] [BUILD_ARGUMENT...]' >&2
    exit 2
fi
device=$1
form=${2:-default}
shift
(( $# == 0 )) || shift
case $form in
    default) build=(build); bin=bin ;;
    # The iOS SDK compiles with NativeAOT only in a publish, which here stops at the signed app.
    aot) build=(publish -p:SeamBenchAot=true -p:BuildIpa=false); bin=bin/aot ;;
    *) echo 'Usage: run-ios.sh DEVICE [default|aot] [BUILD_ARGUMENT...]' >&2; exit 2 ;;
esac
here=$(cd "$(dirname "$0")" && pwd -P)
bundle=com.adamessenmacher.oahu.seambench
out=$here/results/ios/$(date +%Y%m%d-%H%M%S)-$form
mkdir -p "$here/.work" "$out"

dotnet "${build[@]}" "$here/iOS/App/SeamBench.iOS.csproj" -c Release "$@" > "$here/.work/ios-build.log" 2>&1 \
    || { tail -30 "$here/.work/ios-build.log" >&2; echo "run-ios.sh: the build failed; its log is $here/.work/ios-build.log" >&2; exit 1; }
app=$here/iOS/App/$bin/Release/net11.0-ios/ios-arm64/SeamBench.iOS.app

xcrun devicectl device install app --device "$device" "$app" > /dev/null
# The console's lines, with the log's own prefix cut from each. devicectl's status is the app's: nonzero for a failed check.
xcrun devicectl device process launch --device "$device" --console --terminate-existing "$bundle" > "$here/.work/ios-console.txt" 2>&1 || true
grep -q '^.*SEAMBENCH-DONE' "$here/.work/ios-console.txt" \
    || { tail -20 "$here/.work/ios-console.txt" >&2; echo 'run-ios.sh: the run did not finish.' >&2; exit 1; }
sed -n 's/^.*SEAMBENCH //p' "$here/.work/ios-console.txt" > "$out/result.csv"
{
    echo "build: $form"
    echo "build arguments: ${*:-none}"
    echo "commit: $(git -C "$here" rev-parse HEAD)$(git -C "$here" diff --quiet HEAD -- . ../../src || echo ' with changes')"
    echo "xcode: $(xcodebuild -version | tr '\n' ' ')"
    echo "dotnet: $(dotnet --version)"
} > "$out/host.txt"
python3 -I "$here/summarize.py" "$out/result.csv" | tee "$out/summary.md"
echo "results: $out"
