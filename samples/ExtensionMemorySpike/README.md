# Share extension memory spike (#878)

**This is a throwaway measurement spike for #878. It must not be merged.** It has no tests and no docs beyond this file.

It answers one question: how much memory does a share extension use when it shows one Oahu screen? The containing app has one button, **Share text**, that opens the share sheet. The share extension, **Oahu Memory**, shows three values from the system once a second and writes them to the device log:

- **Footprint**: `phys_footprint` from `task_info(TASK_VM_INFO)`, the number the system's memory limit is checked against.
- **Peak footprint**: `ledger_phys_footprint_peak` from the same call.
- **Available**: `os_proc_available_memory()`, what is left before the extension is ended for memory.

The app references no Oahu package. The extension's Swift module is `MemoryScreens`. Its frameworks and the Oahu runtime's two are placed in the app's `Frameworks` folder by the SDK.

## Build

Run everything from the repository root on an Apple silicon Mac with the .NET 11 SDK, its iOS workload and the matching Xcode.

Pack Oahu once into the local feed that [NuGet.config](NuGet.config) reads:

```sh
w=$PWD/artifacts/spike
bash src/swift/build-xcframeworks.sh "$w/xc" 0.0.0-local
for p in core/AdamE.Oahu build/AdamE.Oahu.Build ios/AdamE.Oahu.iOS; do
    dotnet pack "src/$p" -c Release -o "$w/feed" -p:Version=0.0.0-local "-p:OahuXCFrameworksFolder=$w/xc"
done
```

Build the signed Release app for a phone, with Native AOT as the reference app's device build uses:

```sh
cd samples/ExtensionMemorySpike
NUGET_PACKAGES=$PWD/../../artifacts/spike/packages dotnet publish App -c Release -r ios-arm64 -p:BuildIpa=false
```

The SDK picks the signing identity and a provisioning profile that covers both bundle identifiers, `com.adamessenmacher.oahu.extensionspike` and `com.adamessenmacher.oahu.extensionspike.share`. A wildcard development profile is enough. To choose them, add `-p:CodesignKey=...` and `-p:CodesignProvision=...`.

## Install and open

Find the phone's identifier with `xcrun devicectl list devices`, then:

```sh
xcrun devicectl device install app --device <PHONE> App/bin/Release/net11.0-ios/ios-arm64/ExtensionMemorySpike.app
```

On the phone:

1. Open **Oahu Spike**.
2. Tap **Share text**.
3. In the share sheet, tap **Oahu Memory**. If it is not in the row of apps, tap **More** and turn it on.
4. Read the three values. They refresh once a second.
5. Tap **Done** to close the extension.

## Read the numbers

On the screen: **Footprint**, **Peak footprint** and **Available**, in MB (1 MB = 1,048,576 bytes).

From the device log: every second the extension logs one line that starts with `OAHU-SPIKE-878`, for example (illustrative values):

```
OAHU-SPIKE-878 footprint=21.4 MB peak=24.0 MB available=98.6 MB
```

To see the lines without looking at the phone, open Console on the Mac, select the phone, start streaming and search for `OAHU-SPIKE-878`. The process is named `Extension`. Or collect the log afterwards:

```sh
sudo log collect --device-udid <PHONE> --last 5m --output spike.logarchive
log show spike.logarchive --predicate 'eventMessage CONTAINS "OAHU-SPIKE-878"'
```
