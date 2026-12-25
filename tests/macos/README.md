# macOS host checks

The [text-editing harness](TextEditing/README.md), which types into SwiftUI's text controls, has a page and a CI job of its own. This page is about the host.

CI runs these checks in the `Build and check the macOS host` job, on `main` and on a pull request that is not a draft, when one of its inputs changed: the macOS host, the source it shares with the iOS host in `src/hosts`, the core, the generator, the Swift packages and the script that builds them with its test, the smoke app and its runner in this folder, the files of the iOS smoke app that this one uses, the SDK, the package sources and versions, the build settings or code style, the CI workflow, the script that selects Xcode and the registration probe's project, from which it reads the version, or the scripts in `tests/ci/`. It also runs when the workflow is started by hand. The job installs the macOS workload, selects the Xcode the workload recommends, builds and checks the [macOS XCFrameworks](../../CONTRIBUTING.md#swift-runtime), then builds the smoke app for Apple silicon and for Intel and verifies the signature of each. It runs the checks and the two launches that must end the process with each app, the Intel one under Rosetta. Before them it runs the [runner's test](#the-runner).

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

## The runner

The text-editing harness uses the same runner. `run-smoke.sh` takes the app bundle and the exact line that means success, and passes any further arguments to the app. It runs the bundle's executable itself, not through `open`, so it reads the app's own output and exit status. It passes `-ApplePersistenceIgnoreState YES`, because after a crash AppKit can ask whether to reopen the app's windows, and wait. It passes only if the app exits with 0, prints the line exactly once and prints no line starting with `FAIL`. With `--ends-the-process` first, a signal must have ended the app instead, as the abort of a fail-fast does. It kills an app that has not ended within 300 seconds, or the number that `SMOKE_TIMEOUT_SECONDS` gives, and fails. That must be a whole number from 1 to 999999; the runner refuses any other value before it runs the app, and an empty one is the default. Each run that ends the process leaves a crash report in `~/Library/Logs/DiagnosticReports`.

`test-run-smoke.sh` tests the runner with a stand-in app, a bundle whose executable is a shell script, so it builds nothing. It checks that the runner accepts and refuses each of these ends, kills an app that does not end, and refuses wrong arguments. Run it after changing the runner:

```sh
bash tests/macos/test-run-smoke.sh
```
