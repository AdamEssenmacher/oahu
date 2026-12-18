#!/usr/bin/env bash
# Standalone test instrumentation. No changes to the app or its signing key.
set -euo pipefail
if [[ $# != 1 || ! $1 =~ ^emulator-[0-9]+$ ]]; then
    echo 'Usage: install.sh emulator-PORT' >&2
    exit 2
fi
if [[ $(adb -s "$1" shell getprop ro.build.version.sdk | tr -d '\r') != 28 ]]; then
    echo "The reader requires a running API 28 emulator. Check $1." >&2
    exit 1
fi
: "${JAVA_HOME:?Set JAVA_HOME to JDK 21}"
: "${ANDROID_HOME:?Set ANDROID_HOME to the Android SDK}"
src=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
sdk="$ANDROID_HOME/platforms/android-37.0/android.jar"
tools="$ANDROID_HOME/build-tools/36.0.0"
cat > AndroidManifest.xml <<'XML'
<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="com.adamessenmacher.testreader">
  <uses-sdk android:minSdkVersion="28" android:targetSdkVersion="28"/>
  <application/>
  <instrumentation android:name=".Snapshot" android:targetPackage="com.adamessenmacher.testreader"/>
</manifest>
XML
"$JAVA_HOME/bin/javac" --release 11 -cp "$sdk" -d . "$src/Snapshot.java"
"$tools/d8" --min-api 28 --lib "$sdk" com/adamessenmacher/testreader/Snapshot.class
"$tools/aapt" package -M AndroidManifest.xml -I "$sdk" -F unsigned.apk
"$tools/aapt" add unsigned.apk classes.dex
"$tools/zipalign" 4 unsigned.apk aligned.apk
"$JAVA_HOME/bin/keytool" -genkeypair -keystore test.p12 -storepass android -alias debug -keyalg RSA -dname CN=Emulator -validity 1
"$tools/apksigner" sign --ks test.p12 --ks-pass pass:android --out reader.apk aligned.apk
adb -s "$1" install reader.apk
