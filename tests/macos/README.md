# macOS host checks

CI runs these checks in the `Build and check the macOS host` job, on `main` and on a pull request that is not a draft, when one of its inputs changed: the macOS host, the source it shares with the iOS host in `src/hosts`, the core, the generator, the build targets in `src/build`, the Swift packages and the script that builds them with its test, this folder, the files of the iOS smoke app and of the iOS Swift package app that the ones here use, the SDK, the package sources and versions, the build settings or code style, the CI workflow, the script that selects Xcode and the registration probe's project, from which it reads the version, or the scripts in `tests/ci/`. It also runs when the workflow is started by hand. The job installs the macOS workload, selects the Xcode the workload recommends, builds and checks the [macOS XCFrameworks](../../CONTRIBUTING.md#swift-runtime), packs and checks the [macOS package](#macos-package), then builds the smoke app for Apple silicon and for Intel and verifies the signature of each. It runs the checks and the two launches that must end the process with each app, the Intel one under Rosetta. Before them it runs the [runner's test](#the-runner). Last it checks the build of the [Swift package app](#swift-package-app) and runs it, for Apple silicon, then for Intel, under Rosetta too, and then for both in one universal app, which it runs as each.

## Host smoke app

The [smoke app](AdamE.Oahu.macOS.Smoke) runs the checks of the [iOS host smoke app](../ios/README.md#host-smoke-app), which describes them: the port and the sink, the main thread's loop, containers and mounts. There is one copy of each check, in the iOS smoke app's folder, whose files this project links. A file here stands in for each part that differs:

- `Main.cs` is the app: an AppKit delegate that runs the checks in `DidFinishLaunching`. The app has no Dock icon and never takes the focus. Its windows appear on the screen for a moment.
- `PlatformChecks.cs` replaces the iOS app's file of that name. It names the class of a container's view controller and has the checks that only macOS has.
- `Fixture/MacScreens.swift` replaces the iOS fixture's `PlacementWindow.swift`, the window a mount is placed in, and lets the checks see whether a screen's model is still alive.
- `Fixture/build-fixture.sh` compiles that file and the iOS fixture's other two into `OahuSmokeFixture.xcframework`, one slice of arm64 and x86_64, as a versioned bundle.

The checks of its own make an `NSWindow` from a container's view controller, as an app does, and run between the shared container checks and the mount checks.
They check that the window keeps the content size the app sets, draws the screen's greeting and draws its later change.
They check that disposing the container closes the native screen once, releases the port and the handle, ends the subscription and the running call and disposes `owned` last, all before `Dispose` returns, and that the Swift model is released soon after, though the app still holds the container and the window: once for a dispose in the handler of the window's will-close notification, once after the window has closed, and once while it is open, which leaves the window open.

The app prints a line starting with `PASS` or `FAIL` for each check, then `PASS macOS host smoke` only if all passed, and exits with 0 only then. Launched with the argument `disposed-port` or `rejected-batch`, it must instead end the process with the message the iOS app ends with, which names macOS where that one names iOS.

`OahuSwiftRuntimeFolder` names the folder of the macOS XCFrameworks, which the build requires and does not make. The build makes the fixture each time. A Release build trims every assembly, with `LinkMode`, which .NET for macOS has in place of `PublishTrimmed`. The three frameworks are in the app's `Contents/Frameworks`, each a versioned bundle with its links, holding the app's architecture alone, and the build signs them and the app ad hoc.

Run the checks from the repository root, on Apple silicon, with the .NET 11 SDK, the macOS workload and the Xcode it recommends. For the Intel app, use `osx-x64` in place of `osx-arm64`; it runs under Rosetta, which `softwareupdate --install-rosetta` installs.

```sh
xcframeworks=$(mktemp -d)
bash src/swift/build-xcframeworks.sh "$xcframeworks" 0.0.0 macos
smoke=tests/macos/AdamE.Oahu.macOS.Smoke
app="$smoke/bin/Release/net11.0-macos/osx-arm64/AdamE.Oahu.macOS.Smoke.app"
dotnet build "$smoke" -c Release -r osx-arm64 "-p:OahuSwiftRuntimeFolder=$xcframeworks"
codesign --verify --deep --strict "$app"
bash tests/macos/run-smoke.sh "$app" 'PASS macOS host smoke'
bash tests/macos/run-smoke.sh --ends-the-process "$app" \
    'The macOS port was called after its host disposed it. The host owns the port until the native screen closes.' disposed-port
bash tests/macos/run-smoke.sh --ends-the-process "$app" \
    'An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: Stream 4 refused a message: Batch operation at position 1 failed with list size 2. Remove index 2 is out of range.' rejected-batch
```

## Swift package app

The [Swift package app](SwiftPackageApp) is the macOS counterpart of the [iOS one](../ios/README.md#swift-package-app): an AppKit app with its own Swift package, `App/Screens`, built by `AdamE.Oahu.Build`'s targets from this checkout, with the generator its build makes. It shows the package's screen in a window of its own. The screen calls the view model's `Appeared` as it appears, which prints `PASS the Swift package's screen appeared, Arm64`, or `X64` as the process's architecture is, and exits. Before that the screen loads three of the package's resources through `Bundle.module` and prints them: an image of an asset catalog, a localized string and a plain file. The app prints a line starting with `FAIL` and ends if one is missing. Like the smoke app, it has no Dock icon and never takes the focus.

There is one copy of what does not differ from the iOS app. The contracts' library is that app's project, and the package's `Resources` is a symbolic link to that app's folder, so a clone without symbolic links cannot build this one. The app, its `Package.swift` and its screen are this platform's own.

[check-build.sh](SwiftPackageApp/check-build.sh) builds the app and checks the Swift build's steps, each on the build before it. Its third argument says for what: one runtime identifier, `osx-arm64` or `osx-x64`, or `universal`, for both architectures in one app. For one runtime identifier the steps are:

- a cold build;
- an incremental build with only the C# changed, which skips the archive and leaves the app's copy of the framework;
- a linked Swift file added, edited behind its link, left unchanged and removed;
- a resource changed, which the app then holds, and one removed, which it no longer holds, also after a build that failed between the archive and the copy;
- a runtime framework's slice changed in place, with the binary behind the framework's links replaced by one of the same date, which archives again and puts the new binary in the app;
- a renamed contract, whose framework has the new provider class and not the old;
- a generation error, which runs no xcodebuild and leaves the framework;
- a Swift error, which is the build's error at its file and line.

With `universal` the build names no runtime identifier, so the SDK's default for a Release build applies: it builds the app once for each architecture and merges the two apps. The steps are:

- a cold build, in which the generator runs once and the Swift archive once for each architecture;
- an incremental build with only the C# changed, in which neither architecture archives and the merged app keeps its copy of the package's framework;
- a resource removed, which neither architecture's app nor the merged app then holds.

After each build that succeeds, it checks the app's `Contents/Frameworks`: the package's framework and the runtime's two are versioned bundles with their links, each holds the app's architectures alone, both of them in the merged app, and the app links all three. `codesign --verify --deep --strict` must accept the app. After the cold build, the build with only the C# changed, the last one and, for one runtime identifier, the build with a changed resource, it also checks the package's resource bundle: it must be in the app once, in `Versions/A/Resources` of the package's framework, with its compiled asset catalog, its strings and its plain file. Among the strings are the two files Xcode compiles the package's string catalog to. For macOS Xcode writes them as UTF-16 text, and not as the binary property lists of an iOS build. With `universal` the app is the merged one. After the cold build, the build with only the C# changed and the last one, the script also checks the frameworks and the resource bundle of the two apps it is merged from, each for its own architecture. It does not check their signature, as the SDK signs only the merged app.

It builds and edits a copy of the app in the folder it is given, which must not exist, so it writes nothing of the checkout but the build output of the projects the app references. Each step's log is in the copy's `logs` folder, and a failed step prints its log. It last builds the copy as it is checked in, which is the app to run. It is a separate copy of the iOS app's script, without that script's build from the packed packages. Give each run a folder of its own: after a build for each runtime identifier alone, the SDK cannot make a universal app in the same `bin` and `obj`, as [the architecture](../../docs/architecture.md#in-an-apps-build) says.

With the frameworks built as [above](#host-smoke-app), for Intel use `osx-x64` in place of `osx-arm64`, and `X64` in place of `Arm64`:

```sh
copy=$(mktemp -d)/swift-package-app
bash tests/macos/SwiftPackageApp/check-build.sh "$xcframeworks" "$copy" osx-arm64
bash tests/macos/run-smoke.sh "$copy/tests/macos/SwiftPackageApp/App/bin/Release/net11.0-macos/osx-arm64/SwiftPackageApp.app" \
    "PASS the Swift package's screen appeared, Arm64"
```

The universal app, as the Mac's own architecture and as Intel under Rosetta:

```sh
copy=$(mktemp -d)/swift-package-app
app="$copy/tests/macos/SwiftPackageApp/App/bin/Release/net11.0-macos/SwiftPackageApp.app"
bash tests/macos/SwiftPackageApp/check-build.sh "$xcframeworks" "$copy" universal
bash tests/macos/run-smoke.sh "$app" "PASS the Swift package's screen appeared, Arm64"
bash tests/macos/run-smoke.sh --architecture x86_64 "$app" "PASS the Swift package's screen appeared, X64"
```

## macOS package

Packing `AdamE.Oahu.macOS` needs the macOS XCFrameworks, stamped with the package's version, in the folder `OahuXCFrameworksFolder` names, and a Mac.
[test-pack-rules.sh](package/test-pack-rules.sh) runs the pack's check of them alone on stand-in XCFrameworks, with no xcodebuild. It accepts and refuses the versions and folders that the [iOS package's](../ios/README.md#ios-package) does, as both projects import the file that holds the check, and refuses a pack that is told it is not on a Mac. It then checks the archives the pack made: each extracts to the XCFramework it was made of, with its links, and holds no file of extended attributes.
[check_package.py](package/check_package.py) reads the package: the host's assembly and documentation, the dependency on `AdamE.Oahu` at the same version without build metadata, the Swift sources of both packages without their tests or what tools leave in their folders, the build files, and the two archives, and nothing else. It reads each archive without extracting it: the XCFramework is its one root folder, with one slice of arm64 and x86_64 for macOS; the framework's four links are stored as links and lead where a versioned bundle's do; the slice's folder holds the framework and its debug symbols alone; no path has an empty part, `.` or `..`, which an extraction could put elsewhere; there is no file of extended attributes; the binary's header names arm64 and x86_64 and no other architecture; and the binary, both module interfaces, the dSYM, the bundle identifier, the versions and the minimum system version, macOS 14.0, are there.
It judges what the pack made, and is no defence against an archive made to read one way for the check and to extract another way with `ditto`, which no pack makes.
It calls no macOS tool, so it runs on any system with Python 3. With `dotnet` on the path it also extracts the package and has MSBuild evaluate its props and targets, which must name the archives' folder, leave `OahuSwiftRuntimeFolder` empty and have `AdamE.Oahu.Build` run the target that extracts them. [test_check_package.py](package/test_check_package.py) tests the check with stand-in packages, each with one thing wrong; CI runs it on Linux, in the `Format and pack` job.
That an app's build extracts the archives, once, and again when their contents change, is tested in the build integration tests, by `SwiftMacRuntimeArchiveTests`.

```sh
cd -P .
xcframeworks=$(mktemp -d)
version=$(dotnet msbuild src/macos/AdamE.Oahu.macOS -getProperty:Version)
bash src/swift/build-xcframeworks.sh "$xcframeworks" "$version" macos
package=$(mktemp -d)
dotnet pack src/macos/AdamE.Oahu.macOS -c Release "-p:OahuXCFrameworksFolder=$xcframeworks" -o "$package"
python3 tests/macos/package/check_package.py "$package"/AdamE.Oahu.macOS.*.nupkg
bash tests/macos/package/test-pack-rules.sh
python3 -B -m unittest discover -s tests/macos/package -v
```

## The runner

`run-smoke.sh` takes the app bundle and the exact line that means success, and passes any further arguments to the app. It runs the bundle's executable itself, not through `open`, so it reads the app's own output and exit status. It passes `-ApplePersistenceIgnoreState YES`, because after a crash AppKit can ask whether to reopen the app's windows, and wait. It passes only if the app exits with 0, prints the line exactly once and prints no line starting with `FAIL`. With `--ends-the-process` first, a signal must have ended the app instead, as the abort of a fail-fast does. With `--architecture arm64` or `--architecture x86_64`, after that option and before the app, it runs the app as that architecture; a universal app runs as the Mac's own without it. It kills an app that has not ended within 300 seconds, or the number that `SMOKE_TIMEOUT_SECONDS` gives, and fails. That must be a whole number from 1 to 999999; the runner refuses any other value before it runs the app, and an empty one is the default. Each run that ends the process leaves a crash report in `~/Library/Logs/DiagnosticReports`.

`test-run-smoke.sh` tests the runner with a stand-in app, a bundle whose executable is a shell script, so it builds nothing. It checks that the runner accepts and refuses each of these ends, runs the app as the architecture it is given, kills an app that does not end, and refuses wrong arguments. On Apple silicon it needs Rosetta. Run it after changing the runner:

```sh
bash tests/macos/test-run-smoke.sh
```
