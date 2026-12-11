# Android JNI smoke test

The smoke activity creates a managed exporter on the Android UI thread and passes its port to a Kotlin screen fixture. The fixture connects an `OahuConnection`, calls a member during replay, passes read-only slices of direct and heap buffers, runs a member with an empty argument, and unsubscribes. A raw Kotlin sink checks that messages arrive read-only, and a Java fixture passes a null sink and a null argument buffer through the JNI wrapper. The activity also checks that a disposed port's Java object still resolves to a managed peer. A call to that peer ends the app with Oahu's message instead of throwing into the JVM. A second exporter sends a list batch whose second operation is invalid. The fixture checks that Kotlin retains the preceding snapshot and the managed host receives one fault with the operation position, list size and managed call stack.

The Android binding builds the Kotlin runtime with the Gradle wrapper. It generates managed bindings from the two interfaces in the ABI package and includes the full runtime JAR in the app. For each message the managed sink pins the bytes and passes a read-only direct buffer to Kotlin for the duration of the callback. Member calls read the remaining bytes of the supplied buffer and preserve its position. The port reports a native fault synchronously through the exporter's own loop, and reports a null sink or argument buffer there as well. The test supplies a recording fault sink to inspect the diagnostic.

## Automated emulator check

CI builds the ARM64 and x86-64 Debug APKs and runs the x86-64 one on an API 28 emulator. To use the same result check locally, use Perl and `adb` from your PATH, set `ANDROID_SERIAL` to a dedicated test emulator, and run `bash tests/android/run-smoke.sh path/to/the-Signed.apk`. The script clears the emulator's main log before launch, retrying while the log is busy, and fails if the launch is rejected or the activity logs `FAIL`. It gives the process five seconds to appear after launch and polls for a result for up to 60 seconds. It bounds each `adb` call so a stalled transport cannot hold the poll open past the deadline. If the process disappears without a result or the deadline expires, the script prints any available main and crash logs, allowing up to three seconds for each diagnostic read.

## Run on an ARM64 emulator

Use the .NET 11 SDK with the Android workload, its Android SDK platform, JDK 21, and a running ARM64 emulator at API 28 or later. From the repository root, substitute your emulator serial for `emulator-5554`.

```sh
dotnet build tests/android/AdamE.Oahu.Android.Smoke/AdamE.Oahu.Android.Smoke.csproj -c Debug -p:RuntimeIdentifier=android-arm64
adb -s emulator-5554 install -r tests/android/AdamE.Oahu.Android.Smoke/bin/Debug/net11.0-android/android-arm64/com.adamessenmacher.oahu.jnismoke-Signed.apk
adb -s emulator-5554 shell am start -S -n com.adamessenmacher.oahu.jnismoke/.ProbeActivity
adb -s emulator-5554 logcat -s OahuJniSmoke:I
```

Read the entry for this launch and stop logcat with Ctrl-C. Only a fresh `PASS` confirms that all checks completed. The activity logs `FAIL` for a caught exception and finishes without drawing a window. A fatal bridge error can terminate the process before either entry appears. If the process exits without a result, treat the run as failed and inspect the crash log with `adb -s emulator-5554 logcat -b crash -d`. The smoke fixture is built from the Kotlin test source set and packaged only in the test app.
