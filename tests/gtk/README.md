# GTK on Linux

On the `gnome` branch, the experimental GTK host runs the [reference planner](#verify-the-gnome-planner)
and displays the reference app's
[C# counter](../../samples/ReferenceApp/Shared/Examples/Counter.cs) in a GTK 4
window with libadwaita. A second executable uses the [same window](Counter/window.vala)
and a [native Vala model](Counter/native.vala) without .NET.
The [Alerts preview](#preview-alerts-on-gnome) displays the reference app's C#
fixture in the same GTK window as the live app. The [editor](#open-a-child-editor)
mounts a child in the workspace window and edits a title and keyed rows.

## Verify the GTK packages

See the [first-screen guide](../../docs/getting-started-gtk.md) for the plain
[GTK counter](../../samples/GtkCounter) and its build requirements. With a Linux
display, Python 3 and the .NET SDK from `global.json`, run the following commands
from the repository root.

```sh
bash tests/gtk/pack.sh
python3 tests/release/check_packages.py artifacts/gtk/feed --gtk
bash tests/gtk/package.sh artifacts/gtk/feed 0.0.0-local
```

[pack.sh](pack.sh) accepts a feed directory and a version. The package check
requires the GTK assembly and XML docs, the transitive targets and all six
Vala sources. It checks that the core dependency lets the analyzer and build
props flow to the consumer and that the host ships no platform binaries.

With no arguments, [package.sh](package.sh) builds a fresh feed. In either
mode it copies only the starter inputs into a temporary directory containing
a space, uses an empty NuGet cache, compares the restored packages with the
feed and verifies that Meson uses the packaged runtime. It checks for GTK and
unresolved dependencies with `ldd`, rejects a libadwaita dependency, exercises
41 → 42 → 41 in Debug and Native AOT, then removes the generator reference
and checks the resulting diagnostic.

The [Linux workflow](../../.github/workflows/gtk.yml) runs on native x64 and
Arm64 GitHub runners. Each starts in Ubuntu 24.04 with a virtual X11 display
and installs the libadwaita development files only after the plain GTK check.

## Run the counter

Use a Linux desktop, the SDK selected by [global.json](../../global.json), a C compiler,
Vala, Meson, Ninja and the development files for GTK 4, libadwaita and JSON-GLib.
The integer vector test reads the JSON with JSON-GLib. Native AOT also needs the
zlib development files. On Fedora 45 with .NET installed, the tools can be installed with

```sh
sudo dnf install gcc clang vala meson ninja-build gtk4-devel libadwaita-devel json-glib-devel zlib-ng-compat-devel
```

From the repository root, try either version. **Increment** changes 41 to 42.
**Reset** restores 41. Close the window to exit.

```sh
bash tests/gtk/counter.sh Debug --run
bash tests/gtk/counter.sh Debug --native
```

Omit the last argument for the automated checks. Debug runs `OahuCheckNative` to
verify the generated model. Release publishes the .NET counter with Native AOT.
If the VM lacks graphics acceleration, set
`GSK_RENDERER=cairo`. To save the initial and incremented windows as PNGs, set
`OAHU_GTK_CAPTURE` to a directory. Each run creates `native` and `hosted` inside it.

```sh
bash tests/gtk/counter.sh Debug
bash tests/gtk/counter.sh Release
```

The [UI checks](Counter/checks.vala) activate the actual buttons and read the labels.
Two hosted windows share one C# counter. After increment and reset, the test closes
one window, waits for its model to detach and increments again. The closed model
stays at 41 and the survivor shows 42. The [host checks](Counter/Program.cs) also
verify the screen lifetimes, a stale contract hash, retry after a failed open,
repeated disposal and shutdown with a window still open.

Debug and Native AOT passed in the Fedora 45 Arm64 VM on GNOME 51 Wayland with
GTK 4.24.2, libadwaita 1.10.0, GLib 2.90.1, Vala 0.56.19, Meson 1.12.1 and
.NET SDK 11.0.101. Both configurations passed the [integer vectors](Counter/integers.vala).

## Verify the GNOME planner

Use the [counter prerequisites](#run-the-counter) with GTK 4.12 or later and
libadwaita 1.5 or later. See [Run on GNOME](../../samples/ReferenceApp/README.md#run-on-gnome)
for the interactive app. Run the following checks on a Linux desktop.

```sh
bash tests/gtk/planner.sh Debug
bash tests/gtk/planner.sh Release
```

The [script](planner.sh) packs the core, generator and GTK host with a common
version derived from their sources. The planner restores the packages through
[its own NuGet configuration](../../samples/ReferenceApp/GNOME/NuGet.config).
Release uses Native AOT. Set `GSK_RENDERER=cairo` for a VM without graphics acceleration and
`OAHU_GTK_CAPTURE` to a directory for PNGs of the live window.

Each run uses a temporary `XDG_DATA_HOME` and seven separate launches of
`OahuPlanner`. The [GTK checks](../../samples/ReferenceApp/GNOME/checks.vala)
exercise the widgets and compare their state with the generated models.

- Complete **Check the proof**, verify it moves below the two conflicting
  appointments and wait for **Changes saved**. Restart at 120 minutes,
  reopen the task through its mounted editor and restart at 180 minutes.
- Reorder and search tasks, star a task, discard a draft, rename it, delete
  it and undo. Check that the restored task has a fresh mount. Accept an
  Inbox suggestion, add a task and switch workspaces. Restart to verify the
  saved title and the Studio total of 300 minutes.
- Open a separate truncated document, cancel recovery and then confirm.
  Compare the single backup with the original bytes and reopen the recovered
  document in another process.

Both configurations passed on Fedora 45 Arm64 under GNOME 51 on Wayland
with GTK 4.24.2 and libadwaita 1.10. The six window captures matched across
builds with the Cairo renderer.

## Open a child editor

Use the counter's prerequisites with GTK 4.12 or later and libadwaita 1.4 or later
for this project. In the interactive run, choose **Open Editor**, type in the
title or a row, then swap the first two lines. C# uppercases the input and
refuses edits containing `!`. Back closes the child. Opening another starts
with a fresh plan.

```sh
bash tests/gtk/editing.sh Debug --run
bash tests/gtk/editing.sh Debug
bash tests/gtk/editing.sh Release
```

The last two commands run the checks on a Linux desktop. Set `OAHU_GTK_CAPTURE`
to a PNG file path to capture the editor. The checks passed in Debug and Native
AOT on Fedora 45 Arm64 under GNOME 51 on Wayland with GTK 4.24.2, libadwaita 1.10
and `GSK_RENDERER=cairo`.

- The [C# workspace](Editing/Program.cs) adds an `OahuScreens.Mount` to the
  parent scope before publishing the child's 64-bit ID. The [window](Editing/window.vala)
  resolves that ID on the GTK thread. The checks cover opening a child-only
  provider as a window, two mounts of one view model, a pop from the child
  callback, repeated disposal and closing the parent with a child still open.
  A pop retires the ID immediately. The exporter releases both subscriptions
  before the child view model and its scope close.
- Set `OahuGtkEditing` to `true` in the [project](Editing/Editing.csproj) to
  include [TextBinding](../../src/gtk/OahuGtk/text.vala) in `models.txt`.
  Keep one binding per `Gtk.Entry`. Call `update` initially and on model
  notifications, and send the edit from `proposed`. The binding reads committed
  input after GTK finishes the event and restores the last value if the edit
  produces no change. It maps the selection using Pango cursor boundaries.
- For a `Gtk.ListView`, keep an [EditableRows](../../src/gtk/OahuGtk/rows.vala)
  adapter for the life of the view and use its `model` as the list. Observe the
  item's `row` property while bound. Pass the row key as the second argument to
  `update` and send proposals by key. Replacing the row keeps its editor. A
  new key clears the entry's selection, undo history and pending composition.
- The [GTK checks](Editing/checks.vala) drive the entry's simple input method
  with Ctrl+Shift+U and hex digits. They cover commit, cancellation, newer
  model values during composition and a key immediately after cancellation.
  They move a focused row mid-composition, then scroll a 600-row list and
  check that edits to a recycled entry reach its new key alone.

## Preview Alerts on GNOME

Use the Linux desktop and tools described above. From the repository root, build
the app and open the native viewer.

```sh
dotnet build tests/gtk/Alerts -c Debug
preview=tests/gtk/Alerts/obj/Debug/net11.0/gtk/build/oahu-gtk-preview
"$preview" --list
"$preview"
```

The [C# fixture](../../samples/ReferenceApp/Previews/AlertPreviews.cs) turns
alerts on, selects Weekly, sets volume to 75% and chooses three repeats. The
build runs .NET to capture the initial state. The viewer needs only the native
executable and its system libraries. It uses the [same Vala window](Alerts/window.vala)
as the live app.

The [preview entry point](Alerts/preview-main.vala) gets a fresh model from
`ControlsViewModelPreviews.weekly_alerts ().model ()`. Its edits stay local
to that instance. For example, changing the slider moves the volume readout
while the summary keeps its captured value. Methods such as Reset do nothing,
awaited calls complete immediately and events stay silent. To run the real C#
logic instead, start `tests/gtk/Alerts/bin/Debug/net11.0/Alerts`.

Check the controls and save a PNG, or run the full build checks in a disposable
copy of the source tree.

```sh
mkdir -p artifacts
OAHU_GTK_CAPTURE="$PWD/artifacts/alerts.png" "$preview" --check
bash tests/gtk/build-preview.sh
```

The [build checks](build-preview.sh) cover clean and unchanged builds, a fixture
edit, a Vala window edit, contract changes, added and removed sources, disabling
and restoring previews, a custom build directory, clean and rebuild, and two
Native AOT publishes. They also run the viewer alone with no .NET executable
on the path and check the app output for fixture files and captured data.

## Build a GTK project

The [Alerts project](Alerts/Alerts.csproj), [counter](Counter/Counter.csproj),
[editor](Editing/Editing.csproj) and [conformance checks](Conformance/Conformance.csproj) all use the same
[MSBuild targets](../../src/gtk/AdamE.Oahu.Gtk/buildTransitive/AdamE.Oahu.Gtk.targets).
[RepositoryApp.targets](RepositoryApp.targets) points to the generator, fixture
runner and runtime in this checkout. Build on Linux with a matching Arm64 or x64 SDK.

1. Set `OahuGtkProject` to the folder containing `meson.build` and
   `OahuGtkNamespace` to the generated models' Vala namespace.
2. Declare the `oahu` string option in [meson.options](Alerts/meson.options).
   MSBuild passes the directory of two text files. Read them with Meson's
   `fs.read` as in [meson.build](Alerts/meson.build). Meson tracks changes to
   the lists and Ninja tracks the individual Vala files.
3. Compile `models.txt`'s sources, the screen and the live provider into
   `liboahu-gtk.so`. Build and publish copy this library beside the app.
4. For previews, reference a [fixture project](Alerts.Previews/Alerts.Previews.csproj)
   with `OahuPreview="true"` and `ReferenceOutputAssembly="false"`. When
   `previews.txt` is nonempty, compile those sources with the models, the screen
   and a native entry point into `oahu-gtk-preview`. Only Debug supplies this
   list. Neither build nor publish copies the viewer into the app.

The SDK intermediate folder contains `gtk/generated` for Vala and
`gtk/build` for Meson and Ninja. Set `OahuGtkBuildDirectory` to use a separate
build directory for a given app and configuration. `dotnet clean` asks Ninja to
clean its outputs. Use `-p:OahuPreviews=false` to skip capture and remove the
generated catalogs and viewer from that build. Release still checks the fixtures
by default and omits preview code from the compiled app.

## Run the conformance checks

Run these on Linux with the .NET SDK, Vala, Meson, Ninja, a C compiler, the GLib, GIO and
JSON-GLib development files, Bash and GNU `timeout`. Native AOT also needs the
zlib development files. No display server is required.

```sh
bash tests/gtk/conformance.sh Debug
bash tests/gtk/conformance.sh Release
```

The [script](conformance.sh) builds the [shared contract examples](../conformance/contract-model)
and the [session contract](../conformance/sessions/Contract.cs) with the repository
generator. It compiles the generated Vala with warnings treated as errors and
runs three checks.

1. The [wire tests](Conformance/vectors.vala) use JSON-GLib to interpret the
   [shared vectors](../conformance/wire-format). They compare encoded bytes,
   decoded values, floating-point bit patterns and exact error reasons.
2. The [session player](Conformance/sessions.vala) attaches a recording port to
   the generated model. It checks the contract hash, stream order, calls inside
   deliveries, arguments, state, events, rows and unsubscribe order. It also
   tests malformed batches, generated recursive codecs and bounded event delivery.
3. A [native screen](Conformance/screens.vala) runs against a [live C# exporter](Conformance/Program.cs)
   on the GLib loop. It checks edit settlement, events, a reported failure,
   synchronous and deferred completion, explicit cancellation and close during
   a pending call.

Both configurations passed on Fedora 45 Arm64 with the toolchain above. The
wire checks covered all 562 vectors. The two recordings ran 48 and 10 steps.
The refused batch produced the expected fault and left every row unchanged.

## Model generation

The [counter project](Counter/Counter.csproj) asks the generator for
`--vala-out` and `--vala-namespace OahuCounter`. Meson builds the window with
the generated `CounterViewModel.vala` and [GLib runtime](../../src/gtk/OahuGtk).
The shared targets place `liboahu-gtk.so` beside the .NET executable.

The [Vala emitter](../../src/build/AdamE.Oahu.Build/Emitters/Vala/ValaEmitter.cs)
generates one file per screen model and named value type. It maps `Count` to a
GObject property named `count` and `Increment()` to `increment ()`. Methods named
`Get` or `Set` become `call_get` or `call_set` to avoid GObject's accessors.
A command that would collide with a private property setter also gets the
`call_` prefix. For example, the planner's `End` and `SetEnd` become `end` and
`call_set_end`. For pending calls use `call_completed`, the new name for the
runtime signal previously called `completed`. This leaves `completed` available
for task state. Generated members use snake case. A namespace has dot-separated
parts starting with an uppercase ASCII letter, followed by ASCII letters, digits
or underscores. The names `GLib`, `Gtk`, `Adw` and `OahuGtk` are reserved.

| C# contract | Generated Vala API |
| --- | --- |
| State or editable | A readable GObject property. For an editable, call `edit_title (text)` and read the value the exporter settles. |
| Events | Call `notices.collect (handler)`. The first collector receives the last 64 queued events in order. Unit events pass `true`. |
| Keyed list | A stable `GLib.ListModel`. The [batch reader](../../src/gtk/OahuGtk/rows.vala) stages changes and checks keys, indexes and the end of the message before one splice. |
| Method returning `Task` | Call `load (query)` or `load_awaited (query)`. The latter returns zero on synchronous completion. For a pending call, listen for `call_completed (id)` and use `cancel_call (id)` to request cancellation. |
| Records, unions and enums | Typed classes, subclasses such as `NoticeSaved`, and Vala enums. Each named type has a reader and writer. |
| Lists and nullable values | `GLib.GenericArray<T>` with boxed scalars. A nullable scalar state uses `OahuGtk.Box<T>?` because a GObject property needs a registered type. |

The [codec](../../src/gtk/OahuGtk/wire.vala) keeps the wire units for time values.
Instants are milliseconds since the Unix epoch, days count from that epoch,
and durations and times of day use 100 ns ticks. Colors use `0xRRGGBBAA` with
straight alpha. Binary values use `GLib.Bytes`. Vala strings end at NUL, so the
reader replaces each embedded U+0000 with U+FFFD as the [wire format](../../docs/wire-format.md#strings)
specifies for C strings.

Rebuild the native library with the matching host. The expanded callback table
requires version 2 of the GTK provider ABI. A version 1 provider fails before
the host creates a model.

The [screen provider](Counter/screens.vala) supplies the generated contract hash.
The core checks it before creating the native model. Each
`OahuScreens.Open<ICounterViewModel>(model)` creates one exporter and native
model. Subscription replays the count before the window binds its label.
Closing the last GTK window requests exit. A caller disposing the owner directly
can open another window or call `OahuScreens.Exit()` on the UI thread.

## Run the headless loop checks

The [Oahu loop](../../docs/loop.md#for-hosts) runs on GLib's default main context.
These checks need no display server, GTK widgets or desktop session.

Use Linux, the .NET 11 SDK selected by [global.json](../../global.json), the GLib
runtime (`libglib-2.0.so.0`), Bash and GNU `timeout`. Native AOT also needs Clang and
the zlib development files. On Ubuntu 26.04 the additional packages are
`libglib2.0-0t64 clang zlib1g-dev`. Run from the repository root.

```sh
bash tests/gtk/loop.sh Debug
bash tests/gtk/loop.sh Release
```

Release publishes the [probe](Loop/Program.cs) as a native executable. Each mode
runs in a fresh process. GLib warnings fail the checks. The three fault probes
deliberately abort their processes. The script checks the handler's thread, the
fail-fast diagnostic and exit status 134. Their logs are under
`artifacts/gtk/Loop/<configuration>`.

Both configurations passed with .NET SDK 11.0.101 and GLib 2.88.0 in Ubuntu 26.04
Linux containers on Arm64 and on x64 under emulation.

## What the host guarantees

Call `OahuScreens.Run` once from the Linux main thread. It acquires the default
GLib context and installs the [dispatcher](../../src/gtk/AdamE.Oahu.Gtk/GlibDispatcher.cs)
as the synchronization context before invoking the startup action.

```csharp
using AdamE.Oahu;

return OahuScreens.Run(() =>
{
    SynchronizationContext.Current!.Post(_ => OahuScreens.Exit(), null);
});
```

- A single GLib idle source serves a queue shared by all producers. It runs one
  action per iteration. The test queues a higher-priority GLib source during a
  callback and checks that it runs before a nested post. It also checks deferred
  state delivery and continuations after `Task.Yield` and `Task.Delay`.
- Four workers post 4,000 callbacks. The probe checks the thread, ordering for
  each producer and exactly one execution per post.
- `Exit` queues a request on the UI thread. The first exit code wins. On exit or
  startup failure the host disposes the Oahu loop, refuses new posts, removes the
  idle source, runs the remaining accepted callbacks, restores the previous
  synchronization context and releases GLib's context. A separate probe races a
  worker against exit and counts accepted and delivered callbacks.
- Failures go to `OnFailure` on the UI thread. A fault reaches `OnFault` on its
  originating thread and ends the process, even if a worker reports it after
  shutdown.
