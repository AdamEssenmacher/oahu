# Android JNI smoke test

The smoke activity creates a managed exporter on the Android UI thread and passes its port to a Kotlin screen fixture. The fixture connects an `OahuConnection`, calls a member during replay, passes read-only slices of direct and heap buffers, runs a member with an empty argument, and unsubscribes. The activity then invokes the port's JVM `run` method itself, with a buffer a managed caller owns and with a fresh Java view of it, for heap and direct storage. Each call carries its own value. The activity checks that the value arrived, that the caller's peer is still the registered one, and that the fresh view gained no managed peer. It also calls a Kotlin forwarding port through the managed binding. A raw Kotlin sink checks that messages arrive read-only, and a Java fixture passes a null sink and a null argument buffer through the JNI wrapper. The activity also checks that a disposed port's Java object still resolves to a managed peer. A call to that peer ends the app with Oahu's message instead of throwing into the JVM. A second exporter sends a list batch whose second operation is invalid. The fixture checks that Kotlin retains the preceding snapshot and the managed host receives one fault with the operation position, list size and managed call stack.

The Android binding builds the Kotlin runtime with the Gradle wrapper. It generates managed bindings from the two interfaces in the ABI package and includes the full runtime JAR in the app. For each message the managed sink pins the bytes and passes a read-only direct buffer to Kotlin for the duration of the callback. Member calls read the remaining bytes of the supplied buffer and preserve its position. `OahuPort.run` is bound by hand in `OahuPort.Run.cs`, and `Transforms/Metadata.xml` removes it from the generated interface, so the exporter's port reads the JNI reference for the duration of the call and registers no managed peer for the caller's buffer. The port reports a native fault synchronously through the exporter's own loop, and reports a null sink or argument buffer there as well. The test supplies a recording fault sink to inspect the diagnostic.

## Run on an ARM64 emulator

Use the .NET 11 SDK with the Android workload, its Android SDK platform, JDK 21, and a running ARM64 emulator at API 28 or later. From the repository root, substitute your emulator serial for `emulator-5554`.

```sh
dotnet build tests/android/AdamE.Oahu.Android.Smoke/AdamE.Oahu.Android.Smoke.csproj -c Debug -p:RuntimeIdentifier=android-arm64
adb -s emulator-5554 install -r tests/android/AdamE.Oahu.Android.Smoke/bin/Debug/net11.0-android/android-arm64/com.adamessenmacher.oahu.jnismoke-Signed.apk
adb -s emulator-5554 shell am start -S -n com.adamessenmacher.oahu.jnismoke/.ProbeActivity
adb -s emulator-5554 logcat -s OahuJniSmoke:I
```

Read the entry for this launch and stop logcat with Ctrl-C. Only a fresh `PASS` confirms that all checks completed. The activity logs `FAIL` for a caught exception and finishes without drawing a window. A fatal bridge error can terminate the process before either entry appears. If the process exits without a result, treat the run as failed and inspect the crash log with `adb -s emulator-5554 logcat -b crash -d`. The smoke fixture is built from the Kotlin test source set and packaged only in the test app.
