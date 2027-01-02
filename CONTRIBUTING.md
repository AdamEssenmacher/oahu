# Contributing to Oahu

Oahu is under construction. It is being built in a planned sequence of small pull requests.

- Bug reports and questions are welcome as [issues](https://github.com/AdamEssenmacher/oahu/issues).
- For anything beyond a small fix (a typo, a broken link, a bug with an obvious fix), open an issue before you write code. The core is being assembled in a fixed order, so a feature pull request that was not discussed first will probably be closed, however good it is. Asking first saves you that work.
- Report security vulnerabilities privately as described in [SECURITY.md](SECURITY.md), not in an issue.

## Build and test

You need the .NET 11 SDK, version 11.0.101 or any later 11.0 release; `global.json` enforces this and does not allow preview SDKs. Run these commands from the repository root:

```sh
cd -P .
dotnet build Oahu.slnx -c Release
dotnet test Oahu.slnx -c Release
Configuration=Release dotnet format Oahu.slnx --verify-no-changes
dotnet pack Oahu.slnx -c Release -o artifacts/packages
```

`cd -P .` moves to the checkout's physical path: packed through a symbolic link, such as `/tmp` on macOS, a package loses its dependency on `AdamE.Oahu` without a warning. In PowerShell, which has no such option, leave that line out.

Tests live in `tests/<area>/<Project>.Tests`, such as `tests/core/AdamE.Oahu.Tests`, and run on Microsoft.Testing.Platform through xUnit v3, so VSTest options such as `--logger` and `--collect` do not apply. Packages are written to `artifacts/packages`, which git ignores. Each package comes with a `.snupkg` symbol package.

The format check needs the build before it. It compiles the solution in memory and builds nothing, and a test project, `tests/analyzers/AdamE.Oahu.Generated.Tests`, takes the source generator as a project reference. Without the generator's built assembly the check stops on `CS0246` for each generated exporter. It reads the Debug configuration unless the `Configuration` environment variable names another, which is what the prefix of the `dotnet format` command sets; in PowerShell, run `$env:Configuration = "Release"` first and then the command without its prefix. To fix formatting rather than check it, leave out `--verify-no-changes`.

CI runs these .NET steps on every pull request. The `Build and test (Linux)`, `Build and test (Windows)` and `Build and test (macOS)` checks build and test on each operating system. On macOS only, pull requests confined to the platform hosts, Swift, Android, their platform tests, samples or documentation skip the build integration and analyzer suites. A change to `docs/contracts.md` runs both because the analyzer tests read it. Linux, Windows and pushes to `main` still run the full solution. The macOS check also runs the Swift steps, such as `Test Swift runtime with the debug build`, `Test Swift runtime` and `Test the Swift emitter's output`, when the pull request changes `src/swift/`, `tests/swift/`, `tests/conformance/` or the CI workflow; they always run on `main` and when the workflow is started by hand. `Format and pack` builds, verifies formatting, packs, and checks that `AdamE.Oahu`, `AdamE.Oahu.Testing` and `AdamE.Oahu.TerminalGui` are present and every package has its symbol package. All four checks must pass.

### Packed consumer with warnings as errors

The `Packed consumer with warnings as errors` job builds the [registration probe](tests/analyzers/RegistrationProbe) outside the checkout. Its contract library references `AdamE.Oahu` and the app references `AdamE.Oahu.Testing`. Each run packs both, maps those IDs to its own feed and restores into an empty cache. This checks that the packages supply the generator and its build settings. The consumer inherits none of the repository's warning exceptions, including those for NuGet Audit.

On Linux with the .NET 11 SDK, Clang and the zlib development headers, run the check from the repository root. Use `linux-arm64` on ARM64. The output directory must be new and outside the checkout.

```sh
bash tests/consumer/check.sh linux-x64 "$(mktemp -d)/consumer"
```

The job builds Release and checks the contract library's generated analyzer configuration for `OahuCheckContractDiscovery = true`. This catches a missing or empty props file even when the exporter still works. It then publishes and runs the app twice, once with full trimming and once with NativeAOT. Each run checks the generated exporter's name, hash and signature across assemblies. The Linux solution job also runs both publishes with project references.

The Android and iOS jobs run the same consumer on an API 28 emulator and an iOS simulator. The iOS job also publishes an unsigned NativeAOT device build. The `Run the iOS host smoke and the registration probe on a simulator` job runs when its inputs change on `main` and when the workflow is started by hand. It skips pull requests. So a change that breaks it is seen on `main` after it merges. If only the reference app's UI tests fail, the failure stays visible on the original run. Retry it manually or change a watched input. Other failures and cancellations still trigger a retry on the next push. For each simulator job and matrix leg, CI keeps a running push and at most one pending replacement. Run it locally before you open a pull request that changes the iOS host; [tests/ios/README.md](tests/ios/README.md) lists its inputs and gives the commands to run it locally.

The [same warning policy](tests/consumer/strict-dotnet.sh) applies to Release builds of the host smoke apps and to the separate apps that use the packed platform hosts and `AdamE.Oahu.Build`. It covers MSBuild, the compiler, analyzers, linker, NativeAOT and native tool output. The reference apps also compare the restored packages with the ones CI packed.

Run `bash tests/consumer/test-strict-dotnet.sh` to check that the wrapper accepts a clean publish and rejects both an MSBuild warning and a native warning hidden by the default console verbosity. The packaged Swift app and iOS reference app enable warnings as errors inside Xcode because their Swift archives write diagnostics to separate logs.

The native consumer checks also treat warnings as errors when Swift links both libraries into `OneRuntime`, Kotlin compiles the sample model against the runtime JAR, Java compiles the stand-in screen provider and R8 shrinks the runtime and Compose fixtures.

For Android, set `JAVA_HOME` to JDK 21 and `ANDROID_SERIAL` to a dedicated test emulator. The [smoke runner](tests/android/README.md#automated-emulator-check) clears the emulator's main and event logs before launching the app. Use `android-x64` for an x86-64 emulator as in CI.

```sh
work=$(mktemp -d)
package=com.adamessenmacher.oahu.registrationprobe
bash tests/consumer/check.sh android-arm64 "$work/consumer"
bash tests/android/run-smoke.sh "$work/consumer/apk/$package-Signed.apk" \
    "$package" .Main OahuRegistration 'PASS registered ItemViewModel'
```

### Swift runtime

On macOS with Xcode and Swift 6, run the Swift tests from the repository root, in a debug and a release build, as CI does.

```sh
swift test --package-path src/swift/OahuRuntime
swift test --package-path src/swift/OahuRuntime -c release -Xswiftc -warnings-as-errors
swift test --package-path src/swift/OahuSwiftUI -Xswiftc -warnings-as-errors
swift test --package-path src/swift/OahuSwiftUI -c release -Xswiftc -warnings-as-errors
swift run --package-path tests/swift/OneRuntime -Xswiftc -warnings-as-errors
swift test --package-path tests/swift/EmitterConformance -Xswiftc -warnings-as-errors
```

The [Swift runtime package](src/swift/OahuRuntime) builds without .NET or a simulator. Its tests read the [shared wire vectors](tests/conformance/wire-format/vectors.json) directly from the checkout. Run them when changing the format, its vectors or the Swift runtime. The [SwiftUI library's package](src/swift/OahuSwiftUI) depends on the runtime's by a relative path. The fifth command builds a small app that links both libraries and checks that it has one runtime.

The last command compiles the Swift emitter's output with warnings as errors and runs the [wire vectors](tests/conformance/wire-format/vectors.json) through the generated codecs, with a client of a module whose names hide the standard library's, plays generated models of hostile names on a preview port, and plays the [recorded sessions](tests/conformance/sessions) through the generated model of their contract on a test port, as their README says a player checks them. That output is checked in, under the `Generated` folders of the [conformance package](tests/swift/EmitterConformance), which the build tool owns: do not edit them. The build tool's test `SwiftConformanceSourcesTests` fails, on every system, when they are not what the emitter writes. After changing the Swift emitter, write them again from the repository root, review the change to the generated Swift, and commit it with the emitter's:

```sh
OAHU_WRITE_SWIFT_VECTORS=1 dotnet test --project tests/build/AdamE.Oahu.Build.Tests -c Release -- --filter-class AdamE.Oahu.Build.Tests.Emitters.Swift.SwiftConformanceSourcesTests
```

The test refuses to write when the `CI` environment variable is set, as it is in CI, so a run there can only check the folders. In PowerShell, set `$env:OAHU_WRITE_SWIFT_VECTORS = "1"` first and remove it afterwards.

The [recorded sessions](tests/conformance/sessions) are written the same way, by the test `SessionTests` of the generated code's tests, which drives the C# exporter of their contract. It fails when a file is not what it records. After a change to the exporter, the core or the sessions' script, write them again, review the change, and commit it with the change:

```sh
OAHU_WRITE_SESSIONS=1 dotnet test --project tests/analyzers/AdamE.Oahu.Generated.Tests -c Release -- --filter-class AdamE.Oahu.Generated.Tests.Sessions.SessionTests
```

To build the runtime and the SwiftUI library as XCFrameworks, as the iOS package ships them, restricted to the API that app extensions may use, run on a Mac with the Xcode the iOS workload asks for and the .NET SDK, which gives the version:

```sh
bash src/swift/build-xcframeworks.sh artifacts/xcframeworks
```

It checks what it built, and fails naming what is wrong: a missing or unexpected slice or architecture (each framework has device arm64 and simulator arm64 and x86_64), a binary not marked safe for app extensions, a slice without a module interface, a SwiftUI framework that does not load the runtime framework or holds a copy of it in any architecture, a file that names the checkout or a home folder, dSYMs included, or a client that does not compile against the interfaces alone. The build writes the checkout into the debug information as `/oahu`; the dSYMs still name the build's work folder, a new folder under the temporary folder, so a temporary folder inside the home folder fails the check.

A third argument of `macos` builds the pair for macOS instead, one universal slice of arm64 and x86_64 for each framework. The version, the second argument, must then be given. The second command tests the script: the arguments it refuses, and, with the folder of the macOS pair, that its checks refuse damaged copies of it. CI's `Build and check the macOS host` job runs both, and then the [macOS smoke app](tests/macos/README.md) and the test of its runner, `tests/macos/test-run-smoke.sh`, on `main` and on a pull request that is not a draft, when one of its inputs changes, which that page lists.

```sh
bash src/swift/build-xcframeworks.sh artifacts/xcframeworks-macos 0.0.0 macos
bash tests/swift/test-build-xcframeworks.sh artifacts/xcframeworks-macos
```

The SwiftUI library's tests also run on an iOS simulator, in CI's `Test the SwiftUI library on a simulator` job. The job does not run on pull requests: it runs on `main`, when `src/swift/`, the CI workflow or the script that decides, in `tests/ci/`, changed since it last passed there, after a failed or cancelled SwiftUI run, and when the workflow is started by hand. So do the text-editing UI tests in [tests/swift/TextEditing](tests/swift/TextEditing), on iOS 17 and on the oldest iOS a hosted image has, which `tests/swift/TextEditing/` and the steps that run them, in `.github/actions/text-editing/`, start as well. On the newest hosted iOS the same tests need 35 to 40 minutes, so a push does not run them there: the `Text editing on the newest iOS` workflow runs them each night, and CI runs them when it is started by hand or qualifies a candidate. On that iOS alone, when a run's only failures are tests whose app did not launch or quit in time, or whose query of the screen was not answered in time, those tests run once more, with the test that had launched an app that did not quit, and the run then carries a warning that names them all. About five macOS jobs run at once for the whole repository, and the simulator jobs on every pull request made every check wait; run them locally before you open a pull request that changes Swift. To run them locally, name an available iPhone simulator, from `xcrun simctl list devices available`, and run this command from `src/swift/OahuSwiftUI`:

```sh
xcodebuild test -scheme OahuSwiftUI -only-testing:OahuSwiftUITests LM_SKIP_METADATA_EXTRACTION=YES \
    -destination "platform=iOS Simulator,name=<iPhone>"
```

The test bundle has no App Intents. Skip metadata extraction for this test run only.

The text-editing UI tests type into a text field with the simulator's keyboard. Run them from `tests/swift/TextEditing`:

```sh
xcodebuild test -scheme TextEditing -destination "platform=iOS Simulator,name=<iPhone>"
```

The [macOS text-editing harness](tests/macos/TextEditing/README.md) types into the same controls on the Mac itself, with no simulator, and does not take the keyboard from you. CI's `Test text editing on macOS` jobs run it on each macOS a hosted image has, on `main` and on a pull request that is not a draft, when `src/swift/` or the harness changes.

```sh
bash tests/macos/TextEditing/run.sh "$(mktemp -d)"
```

The Kotlin runtime and the Compose presentation library are the two projects of one Gradle build in `src/android`, which pins their plugin and library versions in `src/android/gradle/libs.gradle.versions.toml`. The Compose library depends on the runtime. The runtime builds separately from .NET with JDK 17 or 21 and needs no Android SDK: the Android Gradle plugin looks for the SDK only when a Compose task runs. From the repository root, run the following command. On Windows use `.\src\android\gradlew.bat` in place of `./src/android/gradlew`.

```sh
./src/android/gradlew -p src/android :oahu-runtime:build
```

The wrapper downloads Gradle on the first run. The `Build and test the Kotlin runtime` CI job runs the same build on Linux with JDK 17 and without an Android SDK in the environment. The build checks the compiled runtime against the Android 9 (API 28) platform signature. CI also checks that the check is cached, and that it rejects a violation: in a copy of the tree with a class calling the covariant `ByteBuffer.flip()`, which Android 9 lacks, `animalsnifferMain` must fail and name that call. The build also runs R8 on the runtime JAR with only the keep rules the JAR ships, and checks that the JNI interfaces the managed binding resolves by name keep their names and method descriptors (see [Verify the shrunk JNI interfaces](tests/android/README.md#verify-the-shrunk-jni-interfaces)). The first build downloads the pinned R8 from Google's Maven repository. The tests use the [shared wire vectors](tests/conformance/wire-format/README.md) on the JVM without the Android SDK, an emulator or .NET.

The build also compares the runtime's public surface with the dump checked in at `src/android/oahu-runtime/api/oahu-runtime.api`, and fails on any difference. After a reviewed change to the surface, run `./src/android/gradlew -p src/android :oahu-runtime:updateKotlinAbi` and commit the new dump. The build then compiles a model written as generated code against the runtime JAR, as another module would: with its `OahuGeneratedApi` opt-in it must compile, and without it it must fail with the opt-in error alone. Then it checks the oldest Kotlin a module may use, the language version of the catalog's `kotlin-floor`: the runtime JAR's Kotlin metadata must be of that version, the standard library its POM asks for must be `kotlin-floor`'s, and `kotlin-floor`'s compiler must compile the model and the Kotlin emitter's checked-in output in `src/android/oahu-emitter-vectors` at JVM target 1.8. The Compose library's surface is not pinned, because the Kotlin Gradle plugin's ABI validation does not see the Kotlin that the Android Gradle plugin compiles.

The Kotlin emitter's conformance module, `src/android/oahu-emitter-vectors`, compiles the emitter's output on the JVM against the runtime, as an app's module does, with warnings as errors. It runs the [wire vectors](tests/conformance/wire-format/vectors.json) through the generated codecs, resolves generated names that hide what generated code refers to, drives generated models on the preview port, and compares the class files its build wrote with the emitter's prediction in `src/test/resources/class-files.txt`. The Compose library's tests do the same for generated screen providers. That output is checked in, under the `src/oahu*/kotlin` folders of the conformance module and `src/android/oahu-compose/src/oahu-screens/kotlin`, which the build tool owns: do not edit them. The build tool's test `KotlinConformanceSourcesTests` fails, on every system, when they or the class file lists are not what the emitter writes. After changing the Kotlin emitter, write them again from the repository root, review the change to the generated Kotlin, and commit it with the emitter's:

```sh
OAHU_WRITE_KOTLIN_VECTORS=1 dotnet test --project tests/build/AdamE.Oahu.Build.Tests -c Release -- --filter-class AdamE.Oahu.Build.Tests.Emitters.Kotlin.KotlinConformanceSourcesTests
./src/android/gradlew -p src/android :oahu-emitter-vectors:build
```

In PowerShell, set `$env:OAHU_WRITE_KOTLIN_VECTORS = "1"` first and remove it afterwards.

The emitter's output at the longest names it accepts is not checked in, because a source file of a 200-character stem does not check out on Windows without `core.longpaths`. The test `KotlinLongestNamesFixture` writes it to a folder that `OAHU_KOTLIN_LONGEST_NAMES_OUT` names, and the `oahu-emitter-longest` module, which the Gradle build includes only when `-PoahuLongestNames` names that folder, compiles it to loose class files and loads and uses each class. [Kotlin longest names](tests/conformance/kotlin/longest-names/README.md) gives the commands. The `Build and test the Kotlin runtime` CI job builds both modules on Linux, and the `Build Kotlin source filenames` jobs build the longest names on Windows Server 2022 and 2025.

The binding project's build runs Gradle to publish both projects (see [Check the package](tests/android/README.md#check-the-package)), so it needs what the Compose library needs. The Compose presentation library needs JDK 21 and Android SDK platform 37, found through `ANDROID_HOME` or `sdk.dir` in `src/android/local.properties`. The build no longer reads `src/android/oahu-compose/local.properties`, so move an `sdk.dir` kept there to `src/android/local.properties`. Run Debug and Release lint, build its Release AAR, check it for the oldest Kotlin as the runtime's build checks the runtime, and run the Robolectric UI tests from the repository root. With both installed, `./src/android/gradlew -p src/android build` builds and checks all the Android modules. Robolectric runs offline: Gradle resolves its Android framework jar for each SDK the tests name in `@Config`, and copies them to `oahu-compose/build/robolectric/android-all`. Their versions in the catalog must be the ones the catalog's Robolectric version names for those SDKs, so update them together; a test on an SDK whose jar is missing fails with `Unable to locate dependency` and lists the jars it found.

```sh
./src/android/gradlew -p src/android \
    :oahu-compose:lintDebug :oahu-compose:lintRelease :oahu-smoke-screens:lintRelease \
    :oahu-compose:assembleRelease :oahu-compose:kotlinFloorCheck :oahu-compose:testDebugUnitTest
```

The Gradle build asks Google's copy of Maven Central before Maven Central, which rate-limits the shared addresses of CI runners, and checks the SHA-256 of every plugin, library, POM and Gradle module file it uses, from any repository, against `src/android/gradle/verification-metadata.xml`. An artifact with another hash fails the build with `Dependency verification failed`; one the file does not list fails it the same way, with `If the artifacts are trustworthy, you will need to update the gradle/verification-metadata.xml file`. After adding or updating a plugin or library, run the following command from the repository root, which needs no Android SDK, and commit the file with the change. Review the new entries: they are the hashes of what was downloaded, so check any change to an existing hash before you commit it.

```sh
./src/android/gradlew -p src/android --refresh-dependencies --write-verification-metadata sha256 help
```

`help` resolves every configuration of the build. `--refresh-dependencies` makes Gradle read every POM and module file again: from a filled cache it skips some parent POMs and BOMs, which a build with an empty cache, such as CI's after a change to a Gradle file, still downloads and checks. The command also resolves AAPT2's jars for Linux, macOS and Windows through the `aapt2AllSystems` configuration of the Compose library, so the file covers all three systems whichever one writes it. A plugin that resolves dependencies only while a task runs needs that task added to the command. Entries for versions no longer used stay in the file until you remove them. The file trusts source and Javadoc jars without a hash, which IDEs download and the build never uses. The CI Gradle cache key does not include the file, which does not matter: a change of hashes alone downloads nothing, and a change of versions also changes the catalog or a build file.

The `Run the Android JNI smoke APK` check is required for merging into `main`. It passes only when two jobs that run beside each other both pass: `Build and run the Android smoke apps` and `Test the Android smoke runner and the Gradle runs`.

The first job packages the managed Android binding with the Kotlin runtime and test fixture. It launches the Debug build of the smoke activity on an API 28 emulator and requires a fresh `PASS` from the activity. On the same emulator it then runs the smoke app's Release build, published with the SDK's Release defaults so that the binding is trimmed, and requires a fresh `PASS` again, and then the smoke app's NativeAOT build, which reaches the port's hand-written `run` and `runAwaited` callbacks by name, and requires one more. Last it runs the fully trimmed Release build of the registration probe and requires its `PASS registered ItemViewModel`. Workload-specific Android projects build separately from `Oahu.slnx`. See the [Android smoke test](tests/android/README.md) to build the APK locally and run it on an emulator.

The second job tests `tests/android/run-smoke.sh` with a stand-in `adb`, and runs the build integration tests that need a real Gradle. It needs neither the Android workload nor an emulator.

The [Android reference app checks](tests/android/ReferenceApp/acceptance.md) run on API 28 and API 36 emulators. They run on pushes to `main` that change the source, the build settings or the suite's own files. They also run on a pull request that is not a draft when it changes `samples/ReferenceApp`, `tests/android/ReferenceApp`, `tests/release/setup-android.sh` or their workflow. They are not required for merging. To run them on another branch, start the `Android reference app` workflow by hand.

### TypeScript runtime

The TypeScript runtime in `src/web/runtime` is on the `react` branch. It needs Node 20 or later and nothing else: it has no runtime dependency, and its development tools are pinned by `package-lock.json`.

```sh
cd src/web/runtime
npm ci
npm run check
```

`npm run check` runs what the `Web runtime` workflow runs, in order: the format check, ESLint with no warning allowed, the TypeScript build of the package into `dist`, a check of the built package, and the tests. `npm run format` rewrites the TypeScript and JSON files in Prettier's style, which the format check requires. The tests read `tests/conformance/wire-format/vectors.json` and every file of `tests/conformance/sessions` in place, so they run from a checkout. [The package's README](src/web/runtime/README.md) describes each command and the layout.

The TypeScript emitter's output is held to the runtime by a second package, which needs the runtime built first:

```sh
cd tests/web/emitter-conformance
npm ci
npm run check
```

`npm run check` runs what the workflow's second job runs: the format check of the hand-written tests, a compile of the generated folders alone under `isolatedDeclarations` and `erasableSyntaxOnly`, and the tests. They run the [wire vectors](tests/conformance/wire-format/vectors.json) through the generated codecs, play the [recorded sessions](tests/conformance/sessions) through the generated model of their contract, and run generated types and models of hostile names. That output is checked in, under the package's [`generated`](tests/web/emitter-conformance/generated) folders, which the build tool owns: do not edit them. The build tool's test `TypeScriptConformanceSourcesTests` fails, on every system, when they are not what the emitter writes. After changing the TypeScript emitter, write them again from the repository root, review the change to the generated TypeScript, and commit it with the emitter's:

```sh
OAHU_WRITE_TYPESCRIPT_VECTORS=1 dotnet test --project tests/build/AdamE.Oahu.Build.Tests -c Release -- --filter-class AdamE.Oahu.Build.Tests.Emitters.TypeScript.TypeScriptConformanceSourcesTests
```

As for Swift, the test refuses to write when `CI` is set.

The React bindings in `src/web/react` take the runtime from its folder, as built, and have the same commands:

```sh
cd src/web/react
npm ci
npm run check
```

Their tests draw components in a jsdom document under Node. The web host's C# half, `src/web/AdamE.Oahu.Web`, and its tests are in `Oahu.slnx`. Two checks need Google Chrome, which they drive headless through `playwright-core`, and .NET 11, with no `wasm-tools` workload:

```sh
bash tests/web/host-conformance/run-conformance.sh
bash samples/FirstReact/run-check.sh
```

The first publishes the [host conformance app](tests/web/host-conformance) and plays the recorded sessions through the real interop. The second builds the [FirstReact sample](samples/FirstReact) and works its page. Set `OAHU_CHROME` to use another Chromium executable.

## Pull requests

A pull request must:

- Add one discrete piece of value, with its tests and documentation in the same pull request. A change to behavior carries tests that exercise it, and the tests pass. Documentation means XML documentation on public API and, for user-visible behavior, the README or the relevant page in `docs/`.
- Have a title in the imperative, such as `Add the wire format codec`. Pull requests are squash-merged, so the title becomes the commit subject on `main`. Push changes made in response to review as new commits; do not force-push. If your branch conflicts with `main`, merge `main` into it.
- Record public API changes in the project's `PublicAPI.Unshipped.txt`. The build fails with RS0016 for a public symbol that is not listed and RS0017 for a listed symbol that no longer exists; add or remove the line the diagnostic names (your IDE's code fix for RS0016 writes it for you). Do not edit `PublicAPI.Shipped.txt`; entries move there at release, and removing a shipped symbol is a breaking change to raise in an issue first.
- Have XML documentation comments on every public type and member in library projects. A missing one fails the build with CS1591.
- Build cleanly. Warnings are errors, and the code style rules in `.editorconfig` are enforced in the build. The exception is NuGet Audit (NU1900–NU1905): restore reports vulnerability advisories, and failures to get vulnerability data, as warnings and the build still passes, so check the restore output when you add or update a package.
- Keep library code trim- and AOT-compatible. Every library project sets `IsAotCompatible`, so the trim and AOT analyzers run on every build and a violation fails it.
- Add any new package version to `Directory.Packages.props`. Project files reference packages without a version.
- Keep the wire format's specification, test vectors and code in step. A change to the format changes [`docs/wire-format.md`](docs/wire-format.md), the vectors in [`tests/conformance/wire-format`](tests/conformance/wire-format/README.md) and the code together, in the same pull request.

Add new library projects to `Oahu.slnx`, except for Android, iOS and macOS projects covered by the dedicated Android, iOS and macOS builds. Their platform-free parts can still be tested in the solution, as the iOS host's are by `tests/ios/AdamE.Oahu.iOS.Tests`, which links the files it tests. For every library project, copy `IsAotCompatible`, `GenerateDocumentationFile` and the `Microsoft.CodeAnalysis.PublicApiAnalyzers` reference from `src/core/AdamE.Oahu/AdamE.Oahu.csproj`. If the library ships as a package, also copy `IsPackable` and give it its own `PackageId` and `Description`; projects are not packed unless they set `IsPackable`. Then create `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` next to the project file, each starting with the line `#nullable enable`, as in `src/core/AdamE.Oahu`. If one file is missing, the build fails with RS0048.

## License

By contributing, you agree that your contribution is licensed under the [MIT license](LICENSE) that covers this repository.
