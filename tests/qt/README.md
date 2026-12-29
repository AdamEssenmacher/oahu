# Run the KDE counter

On the `kde` branch, the experimental Linux host runs a Qt Quick window backed by the reference
app's [counter](../../samples/ReferenceApp/Shared/Examples/Counter.cs). The [QML](Counter/Main.qml)
is identical in the .NET app and a [native C++ comparison](Counter/native.h). Kirigami and KDE's
desktop style belong to this example. The [host](../../src/qt/AdamE.Oahu.Qt) and its
[native library](../../src/qt/OahuQt) use Qt.

## Try it

From a terminal on a Linux desktop, use the matching Linux Arm64 or x64 .NET 11 SDK
(11.0.101 or later), CMake 3.24 or later, Ninja, a C++20 compiler and shared Qt 6.8 or
later. Install the Qt Widgets, Qt Quick, Quick Controls, QML and Qt Test development files,
the QML tools, the Qt platform plugin for your session, Kirigami 6 and the
`org.kde.desktop` controls style. Native AOT also needs Clang and the zlib development files.

From the repository root, run the app.

```sh
dotnet run --project tests/qt/Counter
```

Click **Increment** to change 41 to 42. **Reset** restores 41. Close the window to exit.
If the VM has no usable graphics acceleration, set `QT_QUICK_BACKEND=software` for that command.

## Run the checks

```sh
bash tests/qt/run.sh Debug
bash tests/qt/run.sh Release
```

Release publishes a Native AOT executable and places the Qt library beside it. Add
`--run` to either command to open the interactive app instead of running the checks.
To run without a desktop, prefix the command with
`QT_QPA_PLATFORM=offscreen QT_QUICK_BACKEND=software`. This also needs the installed KDE QML modules.
Set `OAHU_QT_CAPTURE` to an absolute PNG filename to save the surviving window after its last click.

- Both builds check the shared [integer vectors](../conformance/wire-format), run `qmllint`
  on both forms of the screen and use Qt Test to click the visible controls.
- The [dispatcher probe](Counter/Program.cs) checks ordered posts from the UI thread and a
  worker, deferred state delivery, continuation on the UI thread and refusal after shutdown.
- A provider with the wrong contract hash must fail before its factory runs. A second probe
  changes state during creation and fails to show the window. It checks cleanup, retry and
  repeated disposal.
- Two windows share one C# model. Changes reach both, including after hiding and showing a
  window. Closing one destroys its bindings. The surviving window takes another click. The
  host checks one complete series of lifetime events for each window.
- Two child processes deliberately report a fault on a worker, once while Qt is running and
  once after shutdown. The runner checks the handler, the fail-fast diagnostic and exit status
  134. The resulting aborts are expected. Logs are in `artifacts/qt/<configuration>`.

## How the screen connects

[Counter.Shared](Counter.Shared/Counter.Shared.csproj) compiles the unchanged C# contract and
view model. The [app project](Counter/Counter.csproj) references that assembly, the generator
and the host from the checkout. The regular native generation target runs with `--qt-module`
and `--qt-out`. The [Qt targets](../../src/qt/AdamE.Oahu.Qt/buildTransitive/AdamE.Oahu.Qt.targets)
build the CMake target `oahu-qt` and copy `liboahu-qt.so` to the build or publish directory.
An unchanged build lets Ninja reuse the library.

[Main.qml](Counter/Main.qml) takes a typed `CounterViewModel` property. In the native application
the [C++ class](Counter/native.h) implements it directly. In the .NET application the
[emitter](../../src/build/AdamE.Oahu.Build/Emitters/Qt/QtEmitter.cs) generates a C++ header
under the project's intermediate directory. The [screen provider](Counter/screens.cpp) connects
that type to the window. C# checks the provider's contract hash before it hands over the port.
The model receives the initial value before QML loads. Each button invokes a generated method
that calls the same C# exporter used by the other native hosts.

Call `OahuScreens.Run` once on the process main thread. Inside it, call
`OahuScreens.Open<ICounterViewModel>(model)` once per window. The host keeps the screen alive
until the window closes, its owner is disposed on the Qt thread, or the event loop ends.

## Current limits

The emitter accepts non-null `IOahuState<int>` properties and parameterless `void` methods.
A module name such as `App.Screens` has dot-separated parts, each beginning with an uppercase
ASCII letter followed by ASCII letters, digits or underscores. Unsupported contracts and
preview fixtures fail generation. The host has no published package. See the
[remaining KDE milestones](../../docs/roadmap.md#kde-on-linux).

The desktop checks have run on Fedora KDE 45 Arm64 in UTM under Wayland with Qt 6.11.2,
Kirigami 6.31, .NET SDK 11.0.101, CMake 4.3, Ninja 1.13 and Clang 23. Linux x64 and the
minimum Qt version still need verification.
