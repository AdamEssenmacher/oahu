# Android JNI smoke test

The smoke activity creates a managed exporter on the Android UI thread and passes its port to a Kotlin screen fixture. The fixture connects an `OahuConnection`, calls a member during replay, passes read-only slices of direct and heap buffers, runs a member with an empty argument, and unsubscribes. The activity then invokes the port's JVM `run` method itself, with a buffer a managed caller owns and with a fresh Java view of it, for heap and direct storage. Each call carries its own value. The activity checks that the value arrived, that the caller's peer is still the registered one, and that the fresh view gained no managed peer. It also calls a Kotlin forwarding port through the managed binding. A raw Kotlin sink checks that messages arrive read-only, and a Java fixture passes a null sink and a null argument buffer through the JNI wrapper. The activity also checks that a disposed port's Java object still resolves to a managed peer. A call to that peer ends the app with Oahu's message instead of throwing into the JVM. A second exporter sends a list batch whose second operation is invalid. The fixture checks that Kotlin retains the preceding snapshot and the managed host receives one fault with the operation position, list size and managed call stack.

The Android binding builds the Kotlin runtime with the Gradle wrapper. It generates managed bindings from the two interfaces in the ABI package and includes the full runtime JAR in the app. For each message the managed sink pins the bytes and passes a read-only direct buffer to Kotlin for the duration of the callback. Member calls read the remaining bytes of the supplied buffer and preserve its position. `OahuPort.run` is bound by hand in `OahuPort.Run.cs`, and `Transforms/Metadata.xml` removes it from the generated interface, so the exporter's port reads the JNI reference for the duration of the call and registers no managed peer for the caller's buffer. The port reports a native fault synchronously through the exporter's own loop, and reports a null sink or argument buffer there as well. The test supplies a recording fault sink to inspect the diagnostic.

## Automated emulator check

CI builds the ARM64 and x86-64 Debug APKs and runs the x86-64 one on an API 28 emulator. The same emulator then runs the x86-64 Release build of the smoke app, published with the SDK's Release defaults, and the fully trimmed Release build of the [registration probe](../analyzers/RegistrationProbe). Each run requires its own fresh success line. To use the same result check locally, use Perl and `adb` from your PATH, set `ANDROID_SERIAL` to a dedicated test emulator, and run `bash tests/android/run-smoke.sh path/to/the-Signed.apk`. For another app, add its package, its activity, its log tag and the exact line it logs on success, as CI does for the probe; the app logs a line starting with `FAIL` for a failure. The script clears the emulator's main and event logs before launch, retrying while the logs are busy, and fails if the launch is rejected or the activity logs `FAIL`. It polls for a result about once a second for up to 60 seconds, however long the process takes to appear. It bounds each `adb` call so a stalled transport cannot hold the poll open past the deadline, and keeps two seconds of each poll for reading the main log. A result counts only if a read that started before the deadline returns it. The script has seen the process once the activity manager logs the process's `am_proc_bound` event for exactly the package's process name, or once `pidof` names it. Once an event gives the process's ID, the script checks the process by that ID and no longer asks `pidof`, because Android 9 logs the event before the process takes the package's name. So a process that dies within its first second still counts as seen, and one still starting is not taken as gone. Only an `adb` call that answered counts as evidence that the process exited; a failed or stalled one does not. If a process the script has seen exits without a result, the script fails at its next poll; otherwise it fails when the deadline expires. Either way it prints any available main and crash logs, allowing up to three seconds for each diagnostic read.

## Run on an ARM64 emulator

Use the .NET 11 SDK with the Android workload, its Android SDK platform, JDK 21, and a running ARM64 emulator at API 28 or later. From the repository root, substitute your emulator serial for `emulator-5554`.

```sh
dotnet build tests/android/AdamE.Oahu.Android.Smoke/AdamE.Oahu.Android.Smoke.csproj -c Debug -p:RuntimeIdentifier=android-arm64
adb -s emulator-5554 install -r tests/android/AdamE.Oahu.Android.Smoke/bin/Debug/net11.0-android/android-arm64/com.adamessenmacher.oahu.jnismoke-Signed.apk
adb -s emulator-5554 shell am start -S -n com.adamessenmacher.oahu.jnismoke/.ProbeActivity
adb -s emulator-5554 logcat -s OahuJniSmoke:I
```

Read the entry for this launch and stop logcat with Ctrl-C. Only a fresh `PASS` confirms that all checks completed. The activity logs `FAIL` for a caught exception and finishes without drawing a window. A fatal bridge error can terminate the process before either entry appears. If the process exits without a result, treat the run as failed and inspect the crash log with `adb -s emulator-5554 logcat -b crash -d`. The smoke fixture is built from the Kotlin test source set and packaged only in the test app.

## Run the Release build

A .NET 11 Android app runs on CoreCLR. Its Release build trims with `TrimMode=partial`, which still trims the binding because the binding is marked trimmable, and compiles the app ahead of time with composite ReadyToRun. It does not shrink Java code with R8 unless the app sets `AndroidLinkTool`. Marshal methods are off under CoreCLR, the default runtime. The trimmer keeps the hand-written `run` connector because the SDK's `PreserveRegistrations` linker step reads the `[Register]` attribute on `IOahuPort.Run` and keeps the handler it names, `IOahuPortInvoker.GetRunHandler`. The handler returns a static delegate created from `NativeRun`, so ordinary references keep the callback and `DispatchRun`. The Debug build is not trimmed, so only the Release run checks this.

Publish and run the Release build with the same runner. The APK has the Debug build's package name and replaces it on the emulator.

```sh
dotnet publish tests/android/AdamE.Oahu.Android.Smoke/AdamE.Oahu.Android.Smoke.csproj -c Release -r android-arm64 -p:AndroidPackageFormats=apk
ANDROID_SERIAL=emulator-5554 bash tests/android/run-smoke.sh tests/android/AdamE.Oahu.Android.Smoke/bin/Release/net11.0-android/android-arm64/publish/com.adamessenmacher.oahu.jnismoke-Signed.apk
```

## Verify the shrunk JNI interfaces

To check a release consumer that also shrinks Java code, build the same project with `-c Release -p:AndroidLinkTool=r8 -p:RuntimeIdentifier=android-arm64`. Install the signed APK from the corresponding `bin/Release` directory and run the activity as above. A fresh `PASS` exercises the managed lookup of the Kotlin sink and calls through the port after shrinking. The Kotlin runtime JAR ships the consumer rules for both interfaces in `META-INF/proguard/oahu-jni.pro`.

The .NET Android build generates additional keep rules for the bound interfaces, so the smoke APK cannot show that the runtime JAR's own rules are sufficient. The Kotlin runtime build checks them on its own. From the repository root, run:

```sh
./src/android/gradlew -p src/android :oahu-runtime:jniKeepRulesCheck
```

The task runs a pinned R8 in full mode, with shrinking and obfuscation, on the runtime JAR and a consumer app that references nothing in the runtime and adds no rules for it. R8 reads only the rules embedded in the JAR. The task then requires every class in the `com.adamessenmacher.oahu.abi` package to keep its name, and each of its public methods to keep its name and JVM descriptor. A failure lists each class or method that R8 removed or renamed. As a negative control, the task repeats the run with the embedded rules removed and fails if R8 still keeps any of those methods, because the check could not then detect a missing rule for it. `:oahu-runtime:build` runs the task, so the `Build and test the Kotlin runtime` CI job covers it.
