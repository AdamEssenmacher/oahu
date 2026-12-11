# Android JNI smoke test

The smoke activity creates a managed exporter on the Android UI thread and passes its port to a Kotlin screen fixture. The fixture connects an `OahuConnection`, calls a member during replay, passes read-only slices of direct and heap buffers, runs a member with an empty argument, and unsubscribes. The activity then invokes the port's JVM `run` method itself, with a buffer a managed caller owns and with a fresh Java view of it, for heap and direct storage. Each call carries its own value. The activity checks that the value arrived, that the caller's peer is still the registered one, and that the fresh view gained no managed peer. It also calls a Kotlin forwarding port through the managed binding. A raw Kotlin sink checks that messages arrive read-only, and a Java fixture passes a null sink and a null argument buffer through the JNI wrapper. The activity also checks that a disposed port's Java object still resolves to a managed peer. A call to that peer ends the app with Oahu's message instead of throwing into the JVM. A second exporter sends a list batch whose second operation is invalid. The fixture checks that Kotlin retains the preceding snapshot and the managed host receives one fault with the operation position, list size and managed call stack.

The Android binding builds the Kotlin runtime with the Gradle wrapper. It generates managed bindings from the two interfaces in the ABI package and includes the full runtime JAR in the app. For each message the managed sink pins the bytes and passes a read-only direct buffer to Kotlin for the duration of the callback. Member calls read the remaining bytes of the supplied buffer and preserve its position. `OahuPort.run` is bound by hand in `OahuPort.Run.cs`, and `Transforms/Metadata.xml` removes it from the generated interface, so the exporter's port reads the JNI reference for the duration of the call and registers no managed peer for the caller's buffer. The port reports a native fault synchronously through the exporter's own loop, and reports a null sink or argument buffer there as well. The test supplies a recording fault sink to inspect the diagnostic.

After those checks the activity checks the host's main-thread loop. While the main thread still has no process loop, it checks that `OahuScreens.Initialize` refuses a main thread that already has a loop of the app's own and refuses a call from a worker thread. Through the host's internal constructor, which takes the call that ends the process, it checks the order after a fault. A failure handler that throws runs the fault handler with what it threw, then the end call. A fault raised on a worker thread runs the fault handler and the end call on that worker, once each, and posts nothing. The logcat defaults are run on a worker thread with an exception whose `Message` and `ToString` throw and whose `StackTrace` blocks for good. They must call none of them, list an `AggregateException`'s inner exception types, and end the process once. Inner exceptions are listed breadth first, bounded by depth, by count and by a 3,000-byte budget, with a notice of how many are left out. With fifteen nested aggregates followed by a distinct cleanup failure, that failure must still appear within the budget. An over-long generic type name is cut with a marker. A post the handler refuses, or one that throws, must never run its action. It must also not take the run of an accepted post, which runs its own action once and in order. The check uses a stub in place of `Handler.post`. The posted-action backstop is checked too. A posted action that throws runs the fault handler and then the end call, and never reaches the JVM. If the fault handler throws there, the process ends through a fail-fast that names both exception types. Without the backstop, .NET Android passes the exception into the JVM as a `JavaProxyThrowable`. The activity then initializes the process loop with recording handlers. A second parameterless call must do nothing. A call with options must throw, and so must a call from a worker thread. Posts from the main thread and from a worker must run on the main thread, in order, and a post from the main thread never inside `TryPost`. A method that throws must reach `OnFailure` on the main thread inside the call. A `Task` method must suspend at an await of a task that a worker completes only after the call has returned. It must then resume on the main thread, and its failure must reach `OnFailure` on the main thread. Because the process loop is never disposed, these checks run last and once per process. An activity recreated in the same process finishes without logging a result. A fault ending the process cannot be checked in the same run. The order of the fault handler and the end call is checked through the internal constructor instead.

## Automated emulator check

CI builds the ARM64 and x86-64 Debug APKs and runs the x86-64 one on an API 28 emulator. The same emulator then runs the fully trimmed Release build of the [registration probe](../analyzers/RegistrationProbe). To use the same result check locally, use Perl and `adb` from your PATH, set `ANDROID_SERIAL` to a dedicated test emulator, and run `bash tests/android/run-smoke.sh path/to/the-Signed.apk`. For another app, add its package, its activity, its log tag and the exact line it logs on success, as CI does for the probe; the app logs a line starting with `FAIL` for a failure. The script clears the emulator's main log before launch, retrying while the log is busy, and fails if the launch is rejected or the activity logs `FAIL`. It polls for a result for up to 60 seconds, however long the process takes to appear. It bounds each `adb` call so a stalled transport cannot hold the poll open past the deadline. If a process the script has seen exits without a result or the deadline expires, the script prints any available main and crash logs, allowing up to three seconds for each diagnostic read.

## Run on an ARM64 emulator

Use the .NET 11 SDK with the Android workload, its Android SDK platform, JDK 21, and a running ARM64 emulator at API 28 or later. From the repository root, substitute your emulator serial for `emulator-5554`.

```sh
dotnet build tests/android/AdamE.Oahu.Android.Smoke/AdamE.Oahu.Android.Smoke.csproj -c Debug -p:RuntimeIdentifier=android-arm64
adb -s emulator-5554 install -r tests/android/AdamE.Oahu.Android.Smoke/bin/Debug/net11.0-android/android-arm64/com.adamessenmacher.oahu.jnismoke-Signed.apk
adb -s emulator-5554 shell am start -S -n com.adamessenmacher.oahu.jnismoke/.ProbeActivity
adb -s emulator-5554 logcat -s OahuJniSmoke:I
```

Read the entry for this launch and stop logcat with Ctrl-C. Only a fresh `PASS` confirms that all checks completed. The activity logs `FAIL` for a caught exception and finishes without drawing a window. A fatal bridge error can terminate the process before either entry appears. If the process exits without a result, treat the run as failed and inspect the crash log with `adb -s emulator-5554 logcat -b crash -d`. The smoke fixture is built from the Kotlin test source set and packaged only in the test app.

## Verify the shrunk JNI interfaces

To check a release consumer, build the same project with `-c Release -p:AndroidLinkTool=r8 -p:RuntimeIdentifier=android-arm64`. Install the signed APK from the corresponding `bin/Release` directory and run the activity as above. A fresh `PASS` exercises the managed lookup of the Kotlin sink and calls through the port after shrinking. The Kotlin runtime JAR ships the consumer rules for both interfaces in `META-INF/proguard/oahu-jni.pro`.

The .NET Android build generates additional keep rules for the bound interfaces. To check the rules in the runtime JAR itself, run R8 directly from the repository root. This example uses JDK 21 (`JAVA_HOME`) and Android SDK Build Tools 36.0.0 (`ANDROID_HOME`).

```sh
./src/android/gradlew -p src/android :oahu-runtime:jar
runtime_jar=src/android/oahu-runtime/build/libs/oahu-runtime.jar
r8_jar="$ANDROID_HOME/build-tools/36.0.0/lib/d8.jar"
check_dir=$(mktemp -d)
# The full Kotlin runtime has external dependencies. This ABI check uses only JDK types.
printf '%s\n' '-dontwarn **' > "$check_dir/isolated.pro"
"$JAVA_HOME/bin/java" -cp "$r8_jar" com.android.tools.r8.R8 \
    --release --classfile --lib "$JAVA_HOME" --pg-conf "$check_dir/isolated.pro" \
    --output "$check_dir/shrunk.jar" "$runtime_jar"
"$JAVA_HOME/bin/javap" -s -classpath "$check_dir/shrunk.jar" \
    com.adamessenmacher.oahu.abi.OahuPort com.adamessenmacher.oahu.abi.OahuSink
```

Both interfaces must appear under their original names. Check the method names and JVM descriptors printed by `javap -s`:

| Interface | Method | Descriptor |
| --- | --- | --- |
| `OahuPort` | `connect` | `(Lcom/adamessenmacher/oahu/abi/OahuSink;)V` |
| `OahuPort` | `subscribe` | `(I)V` |
| `OahuPort` | `unsubscribe` | `(I)V` |
| `OahuPort` | `run` | `(ILjava/nio/ByteBuffer;)V` |
| `OahuPort` | `reportFault` | `(Ljava/lang/String;)V` |
| `OahuSink` | `receive` | `(ILjava/nio/ByteBuffer;)V` |

As a negative control, copy the input JAR, remove `META-INF/proguard/oahu-jni.pro` from the copy with `zip -d`, and repeat the R8 and `javap` commands using that input and a fresh output path. R8 should remove both interfaces and `javap` should report both classes missing.
