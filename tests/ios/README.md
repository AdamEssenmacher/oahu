# iOS simulator checks

CI runs these checks in the `Run the iOS host smoke and the registration probe on a simulator` job. The job does not run on pull requests, so run these checks locally before you open one that changes the iOS host. It runs on `main` when one of these changed since its latest attempt: the iOS host, the source it shares with the Android host in `src/hosts`, the Swift runtime, the build tool and its targets in `src/build`, their tests, the reference app, the core, the probe or a project or vector it builds from, the SDK or build settings, the CI workflow, or the script in `tests/ci/` that decides this. It also runs when the workflow is started by hand. Otherwise its check reports that it was skipped. If only the reference app's UI tests fail, the failure stays visible on the original run. Retry it manually or change a watched input. Other failures and cancellations still trigger a retry on the next push. For each simulator job and matrix leg, CI keeps a running push and at most one pending replacement. The job installs the iOS workload, selects the Xcode whose version the workload recommends, and fails if the runner has none. Each app is built for `iossimulator-arm64` with full trimming and run with `run-probe.sh`, and its device build is compiled with NativeAOT, without signing or an IPA. A device build cannot run on the runner, so that step checks only that it compiles. A failed step for one app does not skip the other's.
After building the registration probe and before starting the simulator, the job builds the Swift runtime and SwiftUI library as XCFrameworks with [build-xcframeworks.sh](../../src/swift/build-xcframeworks.sh), which checks them, and main keeps them as the `xcframeworks` artifact. It builds the [host smoke app](#host-smoke-app) against them, packs the `AdamE.Oahu.iOS` package with them, and `AdamE.Oahu` and `AdamE.Oahu.Build` beside it at its version, and checks the iOS package with [check_package.py](package/check_package.py), then builds and checks the [Swift package app](#swift-package-app) with them, and builds it last from those three packages, which is the build the simulator runs. The [reference app](#reference-app) uses those three and `AdamE.Oahu.Testing`, which the job packs beside them at the same version, and runs its UI tests with XCUITest.

To run them locally, use Apple silicon with the .NET 11 SDK, the iOS workload, the Xcode it recommends and that Xcode's iOS simulator runtime, and run the commands below from the repository root. The runner leaves your own simulators alone.

## Reference app

[The reference app](../../samples/ReferenceApp/README.md) runs as a separate consumer. Run `bash tests/ios/ReferenceApp/check.sh` to build local packages or supply a flat directory of the four candidate packages (`AdamE.Oahu`, `AdamE.Oahu.Testing`, `AdamE.Oahu.Build` and `AdamE.Oahu.iOS`) and their normalized version, for example `bash tests/ios/ReferenceApp/check.sh /tmp/candidates 1.2.0-preview.1`. The script uses an isolated copy and fresh package cache, compares the restored packages byte for byte, and checks the four embedded frameworks and the share extension on simulator and device. XCUITest launches the installed simulator app by bundle ID and taps the real controls. The device publish checks compilation only.

See the [reference app acceptance checks](ReferenceApp/acceptance.md) for the guide-to-test map, manual checks and candidate record.

## Host smoke app

The [smoke app](AdamE.Oahu.iOS.Smoke) checks the iOS host's port and sink, its main-thread loop, its containers and its mounts, the counterparts of the Android smoke app's checks.

The port checks run first, against a test-only Swift fixture in [Fixture](AdamE.Oahu.iOS.Smoke/Fixture). The app runs against the Swift runtime and Oahu's SwiftUI library as the `AdamE.Oahu.iOS` package ships them, the XCFrameworks [build-xcframeworks.sh](../../src/swift/build-xcframeworks.sh) builds, from the folder `OahuSwiftRuntimeFolder` names, as the job gives it; without the property, the build makes them under `obj/fixture/runtime`.
The fixture with its screen providers is a framework of its own, which [build-fixture.sh](AdamE.Oahu.iOS.Smoke/Fixture/build-fixture.sh) compiles with `swiftc` from the frameworks' module interfaces and links against their binaries; it reaches the runtime's stream opener and a fault stop it can log through the runtime's `OahuTesting` SPI, which a client sees only when it imports the group.
Each is an XCFramework for the simulator and for devices, embedded as a native reference.
The build makes the runtime's again when a source or the `Package.swift` of either package or their script changes, and the fixture when its sources, its script, the runtime's files or the runtime's folder change, and when a source is added, removed or renamed, which sorted lists of the inputs under `obj/fixture` record.
No public API creates a port yet, so each check builds, through the library's internals, what a host will: a main-thread host whose fault and end calls only record, a loop over it, an exporter with int, string, event and empty states, a keyed list and six members, one of them a `Task` that waits until the check releases it and one a `Task` that waits until its token is cancelled, an `IosExporterPort` for that exporter, and an `OAHUSmokeFixture` over the port, which creates an `OahuConnection` on it, directly or through a port that forwards every call and logs each cancel, and logs what it decodes, applies and runs. The checks are that Swift sees the port adopt `OAHUPort`, and a plain `NSObject` not; that a replay arrives inside `subscribe` and a member runs during it; that an event arrives in a later turn; that a member runs with bytes and with none; that unsubscribe stops delivery; that an empty message arrives as null bytes and a length of 0; that a negative length, a length past `int.MaxValue`, and null bytes with a length are faults and run nothing; that a throwing member is the method's failure and does not reach Swift; that `reportFault` reaches `OnFault` with the managed stack, on the main thread and off it; that Swift's weak port is nil once the host disposes the port; that disposing the port releases the connection, which the fixture's log shows; and that a keyed-list batch whose second operation breaks a rule reaches `OnFault` on the main thread as one fault that names the operation's position and the list's size, with a stack through the port's `reportFault` and the sink's delivery to the drain of the member's run, without the code that changed the list, while the screen keeps the rows it had and Swift's stop runs once; that an awaited run through the port's `runMember:call:bytes:length:` answers true for a member that completed and false for the waiting `Task`, whose completion alone reaches the sink's `completeCall:`, on the main thread, with the same id past 32 bits, once the `Task` ends, and answers true for a refused argument, which is a fault; and that an awaited run through the connection, started from a new task, returns after the change of a member that completed at once has been applied, and for the waiting `Task` only after the change it made before it ended has been applied; and that cancelling the task of an awaited run through the connection sends one `cancelCall:` in a later turn, not inside the task's cancel, which cancels the C# method's own token, and that the call returns only after the method has ended, after the change it made as it stopped has been applied, with no fault and no failure, though the method ends with the cancellation; and that then a cancel of that task, which has returned, sends nothing, and a `cancelCall:` straight to the port with that call's id or with an id never given is ignored.

The loop checks then check that `OahuScreens.Initialize` refuses a worker thread, before and after initialization, and refuses a main thread that already has a loop of its own, without leaving a handle that roots the host it made, and that there the overloads that take a factory throw `Initialize`'s exception without running the factory; that a failure handler that throws is a fault; that the unified log defaults read no virtual member of an exception and end the process once; that they write a description longer than the unified log keeps in one entry as numbered entries, none of them cut, that together give the whole description, read back from the app's own log store; that a fault raised on a worker runs `OnFault` and the end call on that worker, once, posting nothing; that a posted action that throws is a fault, and a fault handler that then throws fails fast naming both types; that only the call that creates the loop takes options, a later parameterless call does nothing, and null options throw; that a post never runs inside `TryPost` and posts run on the main thread in order; and that a method's failure reaches `OnFailure` on the main thread, as does the code after an `await` that a worker released.

The container checks, last, use the process's loop and test contracts whose Swift providers are in [SmokeScreens.swift](AdamE.Oahu.iOS.Smoke/Fixture/SmokeScreens.swift), with the hashes of the Android smoke app's providers of the same contracts.
They check that `OahuScreens.CreateContainer` refuses a null argument and a worker thread and leaves `owned` untouched.
They check that a container's view controller is the provider's `UIHostingController`, that the model gets the view model's state and its later change through the exporter's port, that a member call reaches the view model, and that the host created one provider for the screen and let go of it once the screen was created.
They check that disposing the container closes the native screen once, releases the port and the screen's handle, ends the subscriptions and the running call, and then disposes `owned`, and that a second dispose does nothing.
The running call is run awaited, and the close, not a completion, returns it, once.
The running call's cancellation sets a last state, which reaches neither the closed screen nor a failure handler.
They check that a provider whose class adopts `OAHUScreenProvider` through its base class is accepted, and its screen created and released.
They check that a contract with no provider class, a class of the provider's name that does not adopt `OAHUScreenProvider`, and a provider with another contract's hash each throw their message, which for the mismatch is checked up to the two hashes it starts with, ask no provider for a screen, keep no provider, and dispose `owned` once.
Last, they check that what `owned` throws as the host disposes it after a failure reaches `OnFailure` on the main thread, and the caller gets the creation's exception.
They also check the overload that takes a factory: a null factory and a worker thread throw and the factory does not run; a parent the factory builds, which is not `IDisposable`, adds a child mount and a plain resource to its scope, and disposing the container closes them after the parent's own teardown, newest first; a parent that is `IDisposable` is disposed once, after its screen closes and before what it added; and a contract with no provider closes the scope after the factory ran.

The mount checks follow, with the same contracts.
They check that `OahuScreens.Mount` refuses a null argument and a worker thread and leaves `owned` untouched, and that `OahuScreens.Mount<ISmokeGreeting>` converts to the delegate a parent view model would hold.
They check that a mount gets a positive ID that the registry resolves, and that `OahuMountView(id:)`, placed by the fixture in a window of its own on the app's scene, draws the screen's greeting and its later change; that a member call reaches the view model; and that the host let go of the provider.
They check that disposing the mount unregisters the ID, closes the native screen once, releases the port and the handle, and then disposes `owned`, that a new placement of the ID then draws nothing, and that a second dispose does nothing.
They check that two mounts, one made through the delegate, get distinct IDs that each draw their own screen.
They check that a missing provider, a class that is not a provider and a hash mismatch each throw, dispose `owned` once, keep no provider and register nothing, as the next mount's ID, one past the last, shows; and that what `owned` throws after a failed mount reaches `OnFailure`.
They check that in an app without `OAHUMounts`, which the host's internal registry class name stands in for, a mount throws the host's message after closing the created screen once, releasing the port and the handle and disposing `owned`, keeps no provider, and that a mount works once the name is restored.
They check that a child mount disposed inside its parent's member call is unregistered at once and reads `Closing` with its screen still open, and closes once, disposing `owned`, on a later pass.
Last, they check the overload that takes a factory.
A null factory and a worker thread throw and the factory does not run.
A parent the factory builds, which is not `IDisposable`, adds two child mounts and a plain resource to its scope, and disposing its mount closes them after the parent's own teardown, newest first.
A parent that is `IDisposable`, and adds a resource after `Mount` has returned, is disposed once as its mount closes, after its screen and before that later resource, and then the plain resource and the child mount it added while it was built, newest first.
A parent that its factory adds to its scope, and one that adds itself, are each disposed once and first, before a resource added after it.
A factory that throws after adding a child mount and a plain resource leaves with its own exception, the child closed and the resource disposed once; one that returns null throws the host's exception and closes the scope; and a contract with no provider closes the scope after the factory ran, disposing first the `IDisposable` view model the factory returned.
A parent the factory builds that mounts a child built by a factory of its own, with a grandchild mount and a plain resource in the child's scope, closes its own screen and resource, then the child's screen, then the child's resource and the grandchild.
If the parent's factory throws after mounting the child, the child closes the same way before the exception leaves, and nothing reaches `OnFailure`.
What a scope resource throws as the scope closes after the factory failed reaches `OnFailure` on the main thread, and the caller gets the factory's exception.
Inside a parent's member call, a factory that throws leaves its child mount `Closing`, and the child closes once on a later pass.
The registry's broken rules end the process, so no check breaks one; the launch with `swift-stop`, below, does.

The app prints a line starting with `PASS` or `FAIL` for each check, then `PASS iOS host smoke` only if all passed, and exits. Launched with the argument `disposed-port`, it instead keeps a port strongly in the fixture, as a native screen must not, disposes it and calls it, which must end the process with the port's fixed message; the runner's `--ends-the-process` option requires that message in place of a PASS line.
Launched with `rejected-batch`, it has the keyed list send that batch to a connection that stops as in an app, under a host with the default handlers, which must end the process with the loop's message carrying Swift's report, before Swift's own stop.
Launched with `swift-stop`, it registers a plain `NSObject` with the mount registry, a rule that only Swift checks and no host handler hears of, which must end the process with [Swift's own stop](../../docs/architecture.md#how-a-swift-stop-ends-the-process) and its message, on the console and in the unified log, which the runner's `--logs-its-stop` option reads back. A stop that trapped instead would print the message and then hang, and the runner would fail at its time limit.
The app adopts the scene life cycle, without which an app built with the iOS 27 SDK does not launch, and shows nothing except the mount checks' placements, each in a key, visible window of its own on the app's scene, which is why those checks wait for the scene to connect.

```sh
smoke=tests/ios/AdamE.Oahu.iOS.Smoke
app="$smoke/bin/Release/net11.0-ios/iossimulator-arm64/AdamE.Oahu.iOS.Smoke.app"
bash tests/consumer/strict-dotnet.sh build "$smoke" -c Release -r iossimulator-arm64
bash tests/ios/run-probe.sh "$app" com.adamessenmacher.oahu.iossmoke 'PASS iOS host smoke'
bash tests/ios/run-probe.sh --ends-the-process "$app" com.adamessenmacher.oahu.iossmoke \
    'The iOS port was called after its host disposed it. The host owns the port until the native screen closes.' disposed-port
bash tests/ios/run-probe.sh --ends-the-process "$app" com.adamessenmacher.oahu.iossmoke \
    'An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: Stream 4 refused a message: Batch operation at position 1 failed with list size 2. Remove index 2 is out of range.' rejected-batch
bash tests/ios/run-probe.sh --logs-its-stop "$app" com.adamessenmacher.oahu.iossmoke \
    'Fatal error: The screen handle is not an OahuScreen, so it has no SwiftUI content to mount.' swift-stop
bash tests/consumer/strict-dotnet.sh publish "$smoke" -c Release -r ios-arm64 -p:SmokeAot=true -p:EnableCodeSigning=false -p:BuildIpa=false
```

## Swift package app

The [Swift package app](SwiftPackageApp) is an app with its own Swift package, `App/Screens`, built by `AdamE.Oahu.Build`'s targets from this checkout, with the generator its build makes. Its contract is in a library of its own, and its Swift screen calls the view model's `Appeared` as it appears, which prints `PASS the Swift package's screen appeared` and exits. The screen also awaits the `Task` method `Refresh` when it is pulled to refresh, so the build compiles a call to a method's `async` form; the run never pulls it. And it awaits `Load`, a `Task` method that takes a cancellation token, in its view's `.task`, so the build compiles the awaited call of a method with a token. The run does not cancel it: the app exits as the screen appears, before `Load` ends and before any view goes away. The cancel itself is checked by the [host smoke](#host-smoke-app)'s awaited checks and by the SwiftUI library's `AwaitedCancelTests`. The package has resources, three of which the screen loads through `Bundle.module` and prints before it calls `Appeared`: an image of an asset catalog, a localized string and a plain file; the app stops if one is missing. Its string catalog is for `check-build.sh` alone, and the screen does not load it. The app has an asset catalog of its own, `App/Assets.xcassets`, with one image, for `check-build.sh` too. [check-build.sh](SwiftPackageApp/check-build.sh) builds it for the simulator and first checks, with nothing built, that the iOS SDK's default items hold no file of the package's folder. It then checks the Swift build's steps, each on the build before it: a cold build that embeds and links the package's framework and the runtime's two, with the package's resource bundle in its framework, the package's image in that bundle's compiled catalog alone and the app's image alone in the app's own, an incremental build that skips the archive and leaves the framework, a resource changed that the app then holds and one removed that it no longer holds, a runtime framework's slice changed in place that archives again, a renamed contract whose framework has the new provider class and not the old, a generation error that runs no xcodebuild and leaves the framework, a Swift error that is the build's error at its file and line, and a build for both of the simulator's architectures at once, cold and again with only the C# changed, in which the generator runs once, each architecture's app embeds the frameworks of its own architecture and the resource bundle, the merged app has both of each and holds the package's string catalog as binary property lists, which the merge takes only when both apps' bytes are the same, and the second build archives nothing. It builds and edits a copy of the app in the folder it is given, which must not exist, with the checkout's build settings and a copy of the runtime, so it writes nothing of the checkout but the build output of the checkout's projects the app references; each step's log is in the copy's `logs` folder, and a failed step prints its log. It last builds the copy as it is checked in. Only that build uses ReadyToRun, as an app's own Release build does: the steps before it turn it off, because it compiles .NET to native code again whenever the C# changes, which took most of their time, and nothing they check depends on it.
Given a third folder, which holds `AdamE.Oahu`, `AdamE.Oahu.Build` and `AdamE.Oahu.iOS` packed at one version, that last build is instead a cold one from the packages, as an app that installs them is built: the projects' one switch, `OahuPackageVersion`, makes them reference the packages of that version in place of the checkout's projects and build targets, and the script gives the copy a `NuGet.config` that takes Oahu's packages from that folder alone and a packages folder of the copy's own, so no other NuGet cache serves a package of that version. It checks that the three packages were restored there, that the build used none of the checkout's sources, and that the packed generator wrote the Swift.
The job runs it after packing, with the XCFrameworks, which are the app's runtime, and the packages, and then runs the app on the simulator.

```sh
xcframeworks=$(mktemp -d)
bash src/swift/build-xcframeworks.sh "$xcframeworks"
copy=$(mktemp -d)/swift-package-app
bash tests/ios/SwiftPackageApp/check-build.sh "$xcframeworks" "$copy"
# Or, to build the app last from the packages, as the job does: pack the three as the iOS package's section shows, and
#   bash tests/ios/SwiftPackageApp/check-build.sh "$xcframeworks" "$copy" "$package"
bash tests/ios/run-probe.sh "$copy/SwiftPackageApp/App/bin/Release/net11.0-ios/iossimulator-arm64/SwiftPackageApp.app" \
    com.adamessenmacher.oahu.swiftpackageapp "PASS the Swift package's screen appeared"
```

## iOS package

Packing `AdamE.Oahu.iOS` needs the XCFrameworks, stamped with the package's version, in the folder `OahuXCFrameworksFolder` names.
[test-pack-rules.sh](package/test-pack-rules.sh) runs the pack's check of them alone on stand-in XCFrameworks, with no xcodebuild: whole frameworks of the package's version, with or without a prerelease label and build metadata, are accepted, and so are frameworks at 1.2.0 for the version 1.2 and at 1.0.0 for 1, as NuGet writes those versions; a version with a fourth number or a leading zero is refused; a missing folder, any one framework's or slice's `Info.plist` or binary left out, and a `PackageVersion` or `Version`, a `CFBundleShortVersionString` or a `CFBundleVersion` that differs are each refused, naming what is wrong.
[check_package.py](package/check_package.py) then reads the package: the host's assembly and documentation, the dependency on `AdamE.Oahu` at the same version without build metadata, both XCFrameworks with a device slice of arm64 and a simulator slice of arm64 and x86_64, each framework's binary, module interfaces, dSYM, bundle identifier and version, the Swift sources of both packages without their tests or what tools leave in their folders, and nothing else.
It reads the package alone, so it runs on any system with Python 3; with `dotnet` on the path it also extracts the package and has MSBuild evaluate its props, which must give `OahuSwiftRuntimeFolder` as the package's `xcframeworks` folder.
The [Swift package app](#swift-package-app) is then built from it, with `AdamE.Oahu` and `AdamE.Oahu.Build` packed at its version.
`cd -P .` moves to the checkout's physical path: packed through a symbolic link, such as `/tmp` on macOS, a package loses its dependency on `AdamE.Oahu` without a warning.

```sh
cd -P .
xcframeworks=$(mktemp -d)
version=$(dotnet msbuild src/ios/AdamE.Oahu.iOS -getProperty:Version)
bash src/swift/build-xcframeworks.sh "$xcframeworks" "$version"
package=$(mktemp -d)
dotnet pack src/ios/AdamE.Oahu.iOS -c Release "-p:OahuXCFrameworksFolder=$xcframeworks" -o "$package"
dotnet pack src/core/AdamE.Oahu -c Release -o "$package"
dotnet pack src/build/AdamE.Oahu.Build -c Release -o "$package"
python3 tests/ios/package/check_package.py "$package"/AdamE.Oahu.iOS.*.nupkg
bash tests/ios/package/test-pack-rules.sh
```

## Registration probe

The [registration probe](../analyzers/RegistrationProbe) checks that exporter lookup survives the iOS linker. CI builds it from the [local NuGet packages](../../CONTRIBUTING.md#packed-consumer-with-warnings-as-errors) with warnings as errors. Changes under `tests/consumer/` trigger this job on `main`. The fully trimmed simulator app prints `PASS registered ItemViewModel` or a line starting with `FAIL`, then exits without showing a window.

To run the probe:

```sh
work=$(mktemp -d)
bash tests/consumer/check.sh iossimulator-arm64 "$work/sim"
probe="$work/sim/tests/analyzers/RegistrationProbe"
bash tests/ios/run-probe.sh "$probe/bin/Release/net11.0-ios/iossimulator-arm64/RegistrationProbe.app" \
    com.adamessenmacher.oahu.registrationprobe 'PASS registered ItemViewModel'
```

To compile its NativeAOT device build as CI does:

```sh
bash tests/consumer/check.sh ios-arm64 "$(mktemp -d)/device"
```

## The runner

`run-probe.sh` takes the app bundle, its bundle ID and the exact line that means success, and passes any further arguments to the app. It creates a simulator of its own on the iOS runtime of the selected Xcode's simulator SDK's version, with the newest iPhone that runtime supports. Without that runtime it takes the newest older one of the same major version and says so, as CI's image can have a new Xcode before its simulator runtime; without one of those it fails. It boots the simulator, installs the app and launches it with `xcrun simctl launch --console-pty`, which returns the app's own output for that launch and ends when the app exits. It prints how long the boot, the removal of an earlier copy of the app from a shared simulator and the install took. The script removes the prefix that .NET for iOS adds to each console line through NSLog, and the source file and line that Swift puts before `Fatal error:`, then fails at a line starting with `FAIL`, and passes only on the exact success line. It also fails if the app exits without either line or does not exit within 300 seconds, or the number that `PROBE_TIMEOUT_SECONDS` gives, and if `simctl` reports a failure after the success line. With `--ends-the-process` first, the line is one the app prints as it ends the process on purpose, so `simctl`'s status is not read, though the app must still end within the time limit. `--logs-its-stop` does the same for a stop of Oahu's Swift, and then reads the simulator's unified log, where an entry of that launch's process must hold the line, under the subsystem `com.adamessenmacher.oahu` and the category `stop`. An entry can reach the log a moment after the app has ended, so the script repeats a read that does not find it, until one that started 30 seconds or more after the first has not found it either. Last, it shuts the simulator down and deletes it, also after a failure, so nothing from one run is seen by the next. `PROBE_TIMEOUT_SECONDS` must be a whole number from 1 to 999999, without leading zeros; the script refuses any other value, an empty one included, before it touches a simulator. `bash tests/ios/test-run-probe.sh` checks that, and the reads of the unified log, without a simulator.

A fresh simulator's first boot takes several minutes on a hosted runner, so the CI job shares one simulator among its launches.
`run-probe.sh --start-simulator` creates a simulator, starts its boot without waiting, and prints its ID.
The job builds every app first, because a build beside a simulator, booting or booted, took four to five times as long there; then it starts the simulator, and the first launch waits for its boot.
With that ID in `PROBE_SIMULATOR`, the script runs the app there: it waits for the boot, removes any app with the same bundle ID, with its data, then installs and launches as above, and leaves the simulator as it is.
The console still carries that launch's output only.
`run-probe.sh --delete-simulator ID` shuts the simulator down and deletes it, which the job does last, also after a failure.
`run-probe.sh --find-simulator` prints the ID of an iPhone simulator the machine already has for the selected Xcode's runtime; the job uses that one when there is one, and creates and deletes one only when there is none. Do not use it on your own machine: a launch removes the app with the same bundle ID from the simulator it runs on.
