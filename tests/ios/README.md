# iOS simulator checks

## Registration probe

The [registration probe](../analyzers/RegistrationProbe) checks that exporter lookup survives the iOS linker. Its iOS variant is a fully trimmed Release app that runs the same check as the Linux and Android variants, prints `PASS registered ItemViewModel` or a line starting with `FAIL`, and exits without showing a window.

CI runs it in the `Run the registration probe on an iOS simulator` job. On a pull request the job runs only when the pull request changes the iOS host, the Swift runtime, their tests, the core, the probe or a project or vector it builds from, the SDK or build settings, or the CI workflow; on `main` it always runs. Otherwise its check reports that it was skipped. The job installs the iOS workload, selects the Xcode whose version the workload recommends, and fails if the runner has none. It builds the probe for `iossimulator-arm64`, runs it with `run-probe.sh`, and then compiles the device build with NativeAOT, without signing or an IPA. A device build cannot run on the runner, so that step checks only that it compiles.

`run-probe.sh` takes the app bundle, its bundle ID and the exact line that means success. It creates a simulator of its own on the iOS runtime that matches the selected Xcode's simulator SDK, with the newest iPhone that runtime supports, and fails if that runtime is not installed. It boots the simulator, installs the app and launches it with `xcrun simctl launch --console-pty`, which returns the app's own output for that launch and ends when the app exits. The script removes the prefix that .NET for iOS adds to each console line through NSLog, then fails at a line starting with `FAIL`, and passes only on the exact success line. It also fails if the app exits without either line or does not exit within 300 seconds, and if `simctl` reports a failure after the success line. Last, it shuts the simulator down and deletes it, also after a failure, so nothing from one run is seen by the next.

To run it locally, use Apple silicon with the .NET 11 SDK, the iOS workload, the Xcode it recommends and that Xcode's iOS simulator runtime. From the repository root:

```sh
probe=tests/analyzers/RegistrationProbe
dotnet build "$probe" -c Release -p:ProbePlatform=-ios -r iossimulator-arm64
bash tests/ios/run-probe.sh "$probe/bin/Release/net11.0-ios/iossimulator-arm64/RegistrationProbe.app" \
    com.adamessenmacher.oahu.registrationprobe 'PASS registered ItemViewModel'
```

The script leaves your own simulators alone. To compile the NativeAOT device build as CI does:

```sh
dotnet publish tests/analyzers/RegistrationProbe -c Release -p:ProbePlatform=-ios -r ios-arm64 -p:ProbeAot=true -p:EnableCodeSigning=false -p:BuildIpa=false
```
