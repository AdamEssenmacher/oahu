#!/usr/bin/env bash
set -euo pipefail

# Builds the benchmark's Android app for a device, in Release, installs it on the device and runs it, and writes the
# run's result and its summary to results/android/<time>-<form>/. Run pack.sh first.
#
# Usage: run-android.sh SERIAL [default|aot] [BUILD_ARGUMENT...]
#   SERIAL is the device's serial, as `adb devices` gives it. It must be unlocked. An emulator is refused: its
#   figures are the host machine's.
#   default, which is used when neither is given, is the SDK's own Release build; aot is NativeAOT.
#   Each BUILD_ARGUMENT goes to the build.
# JAVA_HOME, when set, is the JDK of the .NET build and of Gradle; otherwise the machine's JDK 21 is.
#
# The app writes its result to its external files folder when the run is done. The script installs the app, has the
# device compile all of its Java and Kotlin ahead of time, as an installed app's hot code is and a fresh install's is
# not, deletes a result an earlier run left, starts the app and waits for the file. It changes nothing else of the
# device, and leaves the app installed. It fails unless the run wrote its last line and the summary finds samples and
# no failed check.
#
# The aot form builds, and today the app ends at its first call from Kotlin: the type map NativeAOT uses calls the
# port's connector by a name AdamE.Oahu.Android does not give it. The script prints the app's last errors when the
# app ends before its result.
if (( $# < 1 )); then
    echo 'Usage: run-android.sh SERIAL [default|aot] [BUILD_ARGUMENT...]' >&2
    exit 2
fi
serial=$1
form=${2:-default}
shift
(( $# == 0 )) || shift
case $form in
    default) arguments=(); bin=bin ;;
    aot) arguments=(-p:SeamBenchAot=true); bin=bin/aot ;;
    *) echo 'Usage: run-android.sh SERIAL [default|aot] [BUILD_ARGUMENT...]' >&2; exit 2 ;;
esac
if [[ $(adb -s "$serial" shell getprop ro.kernel.qemu | tr -d '\r') == 1 ]]; then
    echo "run-android.sh: $serial is an emulator. The benchmark runs on a device." >&2
    exit 2
fi
here=$(cd "$(dirname "$0")" && pwd -P)
package=com.adamessenmacher.oahu.seambench
file=/sdcard/Android/data/$package/files/result.csv
out=$here/results/android/$(date +%Y%m%d-%H%M%S)-$form
mkdir -p "$here/.work"
export JAVA_HOME=${JAVA_HOME:-$(/usr/libexec/java_home -v 21)}

dotnet build "$here/Android/App/SeamBench.Android.csproj" -c Release "-p:JavaSdkDirectory=$JAVA_HOME" ${arguments[@]+"${arguments[@]}"} "$@" \
    > "$here/.work/android-build.log" 2>&1 \
    || { tail -30 "$here/.work/android-build.log" >&2; echo "run-android.sh: the build failed; its log is $here/.work/android-build.log" >&2; exit 1; }
apk=$here/Android/App/$bin/Release/net11.0-android/android-arm64/$package-Signed.apk

adb -s "$serial" install -r "$apk" > /dev/null
adb -s "$serial" shell cmd package compile -m speed -f "$package" > /dev/null
adb -s "$serial" shell am force-stop "$package"
adb -s "$serial" shell rm -f "$file"
adb -s "$serial" shell am start -W -n "$package/.MainActivity" > /dev/null

deadline=$((SECONDS + 600))
until adb -s "$serial" shell "[ -f $file ]" 2> /dev/null; do
    if (( SECONDS > deadline )); then
        echo 'run-android.sh: the run did not finish in 10 minutes.' >&2
        exit 1
    fi
    if [[ -z $(adb -s "$serial" shell pidof "$package") ]]; then
        echo 'run-android.sh: the app ended before it wrote its result. Its last errors:' >&2
        adb -s "$serial" logcat -d -s 'DOTNET:E' 'AndroidRuntime:E' | tail -8 >&2
        exit 1
    fi
    sleep 2
done
mkdir -p "$out"
adb -s "$serial" shell cat "$file" > "$out/result.csv"
adb -s "$serial" shell am force-stop "$package"
grep -q '^SEAMBENCH-DONE' "$out/result.csv" || { echo 'run-android.sh: the result has no last line.' >&2; exit 1; }
{
    echo "build: $form"
    echo "build arguments: ${*:-none}"
    echo "commit: $(git -C "$here" rev-parse HEAD)$(git -C "$here" diff --quiet HEAD -- . ../../src || echo ' with changes')"
    echo "dotnet: $(dotnet --version)"
    echo "java: $("$JAVA_HOME/bin/java" -version 2>&1 | head -1)"
    echo "dexopt: $(adb -s "$serial" shell dumpsys package "$package" | grep -m1 -o 'status=[a-z-]*' || echo unknown)"
} > "$out/host.txt"
python3 -I "$here/summarize.py" "$out/result.csv" | tee "$out/summary.md"
echo "results: $out"
