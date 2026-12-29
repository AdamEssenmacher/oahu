# Qt on Linux

On the `kde` branch, the experimental Linux host runs a Qt Quick window backed by the reference
app's [counter](../../samples/ReferenceApp/Shared/Examples/Counter.cs). The [QML](Counter/Main.qml)
is identical in the .NET app and a [native C++ comparison](Counter/native.h). The counter
and the [reference planner](#try-the-kde-planner) use Kirigami and KDE's desktop style.
The [host](../../src/qt/AdamE.Oahu.Qt) and its
[native library](../../src/qt/OahuQt) use Qt.

## Try the local packages

Start with the [first Qt Quick screen](../../docs/getting-started-qt.md) for an
independent app without KDE. From the repository root on Linux, run
`bash tests/qt/package.sh` to pack and test it in Debug and Native AOT.
To test an existing feed, run `bash tests/qt/package.sh /path/to/feed 0.0.0-local`
with the matching version. The check uses a fresh cache, compares the three restored
packages with the originals and runs the published app with only its own bridge.
It also checks that omitting the generator gives a build error.

## Try the KDE counter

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

## Try the KDE planner

With the same tools and the Breeze icons installed, run the
[reference app](../../samples/ReferenceApp/README.md#run-on-kde) from the repository root.

```sh
bash tests/qt/planner.sh Debug --run
```

Omit `--run` to run QML lint and [drive the UI](../../samples/ReferenceApp/KDE/checks.cpp)
against disposable planner files. Use `Release` for Native AOT. The checks default to
offscreen software rendering. Set `QT_QPA_PLATFORM=wayland` in a Plasma session to see
the windows. Set `OAHU_QT_CAPTURE` to an existing directory to save the initial Agenda,
the completed task and its editor as PNGs.

For a full X11 session, install the Debian 13 packages listed in the
[Plasma job](../../.github/workflows/qt.yml) and run `bash tests/qt/plasma.sh`.
It starts Plasma Shell and KWin on a private Xvfb display with a temporary home
and session bus. It runs both configurations, then opens the published app,
activates its window and closes it through KWin. Screenshots go to
`artifacts/qt/Plasma`. This check uses software rendering.

The [board](../../samples/ReferenceApp/KDE/Board.qml) binds directly to the C# agenda.
The agenda has its own sort order. To open a task, the
[list model](../../samples/ReferenceApp/KDE/tasks.h) resolves its key in the full workspace
and passes the mount ID to the editor. A search filter or a row move cannot change which
task opens.

## Preview the Alerts screen

The [Alerts app](Alerts/Alerts.csproj) uses Qt Quick Controls and the reference app's
[contract](../../samples/ReferenceApp/Contracts/Controls.cs),
[view model](../../samples/ReferenceApp/Shared/Examples/Controls.cs) and
[WeeklyAlerts fixture](../../samples/ReferenceApp/Previews/AlertPreviews.cs).
It needs the Qt tools listed above. Kirigami is optional.

From the repository root on Linux, build once and open the native preview.

```sh
dotnet build tests/qt/Alerts -c Debug
preview=tests/qt/Alerts/obj/Debug/net11.0/qt/build/oahu-qt-preview
"$preview" --list
"$preview"
```

The window starts at **Weekly · 75% · 3x**. Try the volume slider. The preview accepts
the proposed volume locally. The summary stays at its captured value because there is no
view model running to recompute it. Reset has no effect. Reopening the preview restores
the captured values. Run `dotnet run --project tests/qt/Alerts` for the same
[QML screen](Alerts/Alerts.qml) backed by the live C# model, which starts with alerts off.

The build uses .NET to run the fixture. The preview itself needs only the native executable,
the adjacent `liboahu-qt.so` and system Qt. To check it offscreen or save a screenshot, run

```sh
QT_QPA_PLATFORM=offscreen QT_QUICK_BACKEND=software \
    OAHU_QT_CAPTURE="$PWD/alerts.png" "$preview" --check
```

### Add a preview to a Qt app

1. Reference a [fixture project](Alerts.Previews/Alerts.Previews.csproj) with
   `OahuPreview="true" ReferenceOutputAssembly="false"` as in [Previews](../../docs/previews.md).
2. After adding the Qt runtime and the `oahu-qt` library, call
   `oahu_add_preview(preview.cpp)` in [CMake](Alerts/CMakeLists.txt).
3. In the [native entry point](Alerts/preview.cpp), use the catalog header generated
   beside the model header. Each entry exposes `id`, `title` and `model()`.
   `ControlsViewModelPreviews::entries()` lists the entries in ordinal ID order.

```cpp
#include "ControlsViewModelPreviews.h"
#include <QApplication>

int main(int argc, char **argv)
{
    QApplication app(argc, argv);
    auto model = OahuGenerated::ControlsViewModelPreviews::weeklyAlerts.model();
    if (!model->openWindow(model->moduleUri, "Alerts", {{"alerts", QVariant::fromValue(model.get())}}))
        return 1;
    return app.exec();
}
```

The app and preview share the registered Qt types and QML resources. Each preview model
has its own [native port](../../src/qt/OahuQt/preview.h). It replays the captured state,
editable values and keyed lists. Events stay silent and awaited calls finish immediately.

### Build, publish and clean

Set `OahuQtProject` to the directory containing the app's `CMakeLists.txt` and
`OahuQtModule` to the QML module URI. The generator owns `qt/generated` under the
SDK intermediate directory. The build passes its absolute path to CMake as `GENERATED`
and the directory of the runtime sources as `OAHU_QT_RUNTIME`. Use
`add_subdirectory("${OAHU_QT_RUNTIME}" runtime)` in the top-level CMake project.
The Ninja tree defaults to `qt/build` alongside it. If you set `OahuQtBuildDirectory`,
use a separate directory for each project, configuration and runtime identifier.

`dotnet build` and `dotnet publish` capture the fixtures, generate the headers, run
CMake and copy the native library beside the app. The generator rewrites changed headers
only. Ninja tracks changes to C++, QML and CMake inputs. `dotnet clean` cleans the
configured Ninja tree and the SDK's recorded outputs. Use
`dotnet msbuild tests/qt/Alerts/Alerts.csproj -t:OahuCheckNative` to check the headers.

Only Debug with captures builds the separate preview target. Release generates the catalog
but compiles no preview code. `-p:OahuPreviews=false` skips the fixture project, removes the
generated catalog and retires the preview executable. The preview executable, fixtures
and testing library stay out of the app's output and publish folders.

Run `bash tests/qt/build-preview.sh` to check clean and unchanged builds and publishes,
fixture, QML and contract changes, disabling and restoring previews, and `dotnet clean`.
The script uses a temporary copy of the sources and needs the Native AOT prerequisites.

## Mounted children and text input

Run the [editor](Editing/Program.cs) on a Linux desktop with the same Qt and build tools
as the counter. The editor uses Qt Quick Controls and Qt Test. It works without Kirigami.

```sh
dotnet run --project tests/qt/Editing
```

Choose **Open editor**. Type in the title and a row. C# converts letters to uppercase
and rejects edits containing `!`. Move the first row down, scroll through the list, then
choose **Done**. Opening the editor again creates a new child with its own state.

### Place a child in QML

Use the factory overload of `OahuScreens.Open` for the window. The parent adds the
child mount to its scope and publishes `OahuMount.Id` in a state, as in the
[editor's workspace](Editing/Program.cs). The factory overload owns the view model and the resources it
adds to that scope. For an existing instance, the host takes ownership of a resource
only when you pass it explicitly as the second argument.

In the [provider](Editing/screens.cpp), use `Oahu::provider<EditorViewModel>()` for a
child-only model. A provider with a window function can also serve a mount. The host
skips the window function for mounts. Rebuild the native library with the host when
upgrading from the earlier Qt provider table. Version 2 adds mounting to the bridge.

In [Workspace.qml](Editing/Workspace.qml), `OahuMount` looks up the model. Keep the ID
as a string throughout QML. Assigning it to a JavaScript number can lose precision.

```qml
OahuMount {
    id: placement
    mountId: window.workspace.editorId
}
Loader {
    active: placement.model !== null
    sourceComponent: Editor { editor: placement.model as EditorViewModel }
}
```

The placement borrows the model. Disposing a mount inside a callback removes the ID
immediately. The existing model stays alive until the callback returns and the Qt loop
runs the deferred close. The host detaches the model, ends subscriptions and disposes
the exporter before closing the child's scope. See [Child screens](../../docs/child-screens.md).

### Bind a text field

Add `DEPENDENCIES QtQml.Models QtQuick` to the [QML module](Editing/CMakeLists.txt)
for keyed lists and the field type. Let `OahuTextBinding` manage the text of a Qt Quick
`TextInput` or Controls `TextField`. Bind `value` to the model and forward proposals.
Leave the field's own `text` property unbound.

```qml
TextField {
    id: titleField
    OahuTextBinding {
        field: titleField
        value: page.editor.title
        onProposed: (text) => page.editor.editTitle(text)
    }
}
```

The binding reads the settled value after each edit, including refusals that emit no
change. It maps the selection around a replacement at grapheme boundaries. During input
method composition, the field keeps its preedit text. If C# replaces the value during
composition, that value wins when composition ends.

In a [reusable delegate](Editing/Editor.qml), set `identity: row.key` and send that same
key with the proposal. A move keeps the editor with its row. When Qt gives the delegate
a different key, the binding resets the selection, composition and undo history.

### Check the editor

```sh
bash tests/qt/editing.sh
bash tests/qt/editing.sh Release
QT_QPA_PLATFORM=wayland bash tests/qt/editing.sh
```

The first two commands run offscreen in Debug and Native AOT by default. The third runs in a
Wayland desktop session. The [checks](Editing/checks.cpp) use Qt key events and
`QInputMethodEvent` to exercise composition, commit, cancellation, a move during
composition and an actual `ListView.onReused` callback. They check a failed open,
a pop inside the child's own call and a parent close with a second child still open.
Set `OAHU_QT_CAPTURE` to an absolute PNG path to capture the reopened editor.

## Run the counter checks

```sh
bash tests/qt/run.sh Debug
bash tests/qt/run.sh Release
```

Release publishes a Native AOT executable and places the Qt library beside it. Add
`--run` to either command to open the interactive app instead of running the checks.
To run without a desktop, prefix the command with
`QT_QPA_PLATFORM=offscreen QT_QUICK_BACKEND=software`. This also needs the installed KDE QML modules.
Set `OAHU_QT_CAPTURE` to an absolute PNG filename to save the surviving window after its last click.

- Both builds check the shared [wire vectors](../conformance/wire-format), run `qmllint`
  on both forms of the screen and use Qt Test to click the visible controls.
- The [dispatcher probe](Counter/Program.cs) checks ordered posts from the UI thread and a
  worker, deferred state delivery, continuation on the UI thread and refusal after shutdown.
- A provider with the wrong contract hash must fail before its factory runs. A second probe
  changes state during creation and fails to show the window. It checks cleanup, retry and
  repeated disposal.
- Two windows share one C# model. Changes reach both, including after hiding and showing a
  window. Closing one destroys its bindings. The surviving window takes another click. The
  host checks one complete series of lifetime events for each window. QML assignment
  errors and binding loops fail the two-window check even if the clicks succeed.
- Two child processes deliberately report a fault on a worker, once while Qt is running and
  once after shutdown. The runner checks the handler, the fail-fast diagnostic and exit status
  134. The resulting aborts are expected. Logs are in `artifacts/qt/<configuration>`.

## Headless conformance

Run these from the repository root on Linux. They use Qt Quick, Widgets and Qt Test with
the offscreen platform plugin and the software renderer. The [Linux job](../../.github/workflows/qt.yml)
lists the Fedora packages. These tests work without Kirigami or a desktop session.

```sh
bash tests/qt/conformance.sh
bash tests/qt/conformance.sh Release
```

The default build uses Debug. Release publishes Native AOT and needs Clang and the zlib
development files. To exercise the same screen on a Wayland desktop, set
`QT_QPA_PLATFORM=wayland`.

- The [vector runner](Conformance/vectors.cpp) reads the shared declarations and checks
  the [C++ codec](../../src/qt/OahuQt/wire.cpp) against every vector. It checks exact bytes,
  floating-point bits and the cause of each refusal or malformed input.
- The [session player](Conformance/sessions.cpp) uses the header generated from the
  [recorded contract](../conformance/sessions/Contract.cs). Its port checks the contract
  hash, ordered subscriptions, replay, calls made during delivery, settled edits,
  event collection, list snapshots, fault reporting and close. Additional checks cover
  out-of-order completions, repeated cancellation, malformed messages and persistent indexes.
- The [live screen](Conformance/Probe.qml) runs against a [C# implementation](Conformance/Program.cs)
  of that same interface. It exercises QML bindings, a list delegate, signed 64-bit extremes,
  a failed method, synchronous and pending calls, explicit cancellation and cancellation on
  close. The build compiles the generated model and runs `qmllint` on its use in QML.
  A lint warning fails the check.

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
Simultaneous windows share a QML engine so Kirigami sees the same page types in both.
Each screen owns its own root window. The last screen to close releases the engine.

## Generated model API

Oahu emits one uncreatable QObject type per contract. Its header includes the declarations
that the codec uses to read and write records in field order, enums in declaration order
and unions in case order. Add `DEPENDENCIES QtQml.Models` to the QML module for keyed
lists, as in the [conformance project](Conformance/CMakeLists.txt).

| Contract member | Use from QML |
| --- | --- |
| `IOahuState<Reading> Level` | Bind to `session.level`. Field names use lower camel case, such as `session.level.total`. |
| `IOahuEditable<string> Title` | Propose `session.editTitle(text)` and read the settled `session.title`. Only a delivery from C# changes the property. |
| `IOahuEvents<Notice> Notices` | Attach `onNotices(value)` in `Connections`, then call `session.collectNotices()`. Unit signals take no argument. |
| `IOahuKeyedList<Entry> Entries` | Bind a `ListView`'s `model` to `session.entries`. Delegates receive `key` and `item` roles. |
| `void Choose(Shade? shade)` | Call `session.choose("Dark")` or `session.choose(null)`. |
| `Task Load(Query query, CancellationToken cancellation)` | Call `session.load({text: "milk", limit: 3})` or keep the string returned by `session.awaitLoad(...)`. |

Before collection starts, the model holds the newest 64 occurrences per events stream.
The first collect call drains them in order. Later events go directly to connected handlers.
Repeating the collect call has no effect.

An awaited call returns the empty string when it finishes synchronously. Otherwise, match
the returned ID against `onCompleted(id)`. If a contract already defines `Completed`,
the completion handler is `onCallCompleted(id)` so the contract keeps its name.
Call `session.cancelCall(id)` to ask for cancellation. Completion still waits for the task
to end. The host reports method failures separately. Close cancels outstanding calls
and ends completion delivery.

| Value | Qt representation |
| --- | --- |
| Boolean, integer, double, string, color, bytes | `bool`, `int`, `double`, `QString`, `QColor`, `QByteArray` |
| Long, instant, duration, time of day | Canonical decimal strings for signed 64-bit integers, Unix milliseconds, duration ticks and ticks since midnight. Keep IDs as strings through QML. |
| Day | Integer days since 1970-01-01 |
| Nullable | `QVariant` with an invalid variant for absence |
| List | `QVariantList` |
| Record or union | `QVariantMap` with lower camel case fields. A union also carries the case name in `$case`. |
| Enum | Declared member name as a string |

The list model validates each whole batch against a temporary snapshot. A rejected batch
reports the failing operation's zero-based index and the list size there. It sends no Qt
model notifications. A move uses Qt's row move API. Multiple moves in one permutation
remap persistent indexes by key. A compound change of membership uses one model reset,
so views see only the final rows. A reset invalidates persistent indexes.

## Current limits

Records and union fields are checked by the codec at runtime. The QML tools check
the generated properties, signals and method signatures up to the map boundary.
A module name such as `App.Screens` has dot-separated parts, each beginning with an uppercase
ASCII letter followed by ASCII letters, digits or underscores. Name collisions fail generation.
The Qt package is a local preview candidate. See the
[KDE roadmap](../../docs/roadmap.md#kde-on-linux).

The desktop checks have run on Fedora KDE 45 Arm64 in UTM under Wayland with Qt 6.11.2,
Kirigami 6.31, .NET SDK 11.0.101, CMake 4.3, Ninja 1.13 and Clang 23. The Alerts preview,
live screen, mounted editor, counter and planner passed under Wayland with Qt 6.12.1.
The offscreen conformance suite and planner checks ran in clean Fedora 45 Arm64
containers with Qt 6.12.1. The [packaged counter and planner](../../docs/getting-started-qt.md#tested-configurations)
also ran offscreen on Ubuntu 26.04 x64 under emulation with Qt 6.10.2.
The [native CI matrix](https://github.com/AdamEssenmacher/oahu/actions/runs/52591175610)
passed on x64 and Arm64 with Fedora 45. Debian 13 supplies Qt 6.8.2 for coverage
of the minimum series, including the packaged counter and the Plasma X11 planner.
