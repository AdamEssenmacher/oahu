#!/usr/bin/env bash
set -euo pipefail
echo "JAVA_HOME=$JAVA_HOME_21_X64" >> "$GITHUB_ENV"
dotnet workload install android
dotnet build tests/android/AdamE.Oahu.Android.Smoke -t:InstallAndroidDependencies -p:AndroidSdkDirectory="$ANDROID_HOME" -p:AcceptAndroidSdkLicenses=true -p:AndroidInstallJavaDependencies=false
"$ANDROID_HOME/cmdline-tools/latest/bin/sdkmanager" "platforms;android-37.0" "build-tools;36.0.0"
