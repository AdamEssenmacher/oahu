# GTK on Linux

On the `gnome` branch, the experimental GTK host displays the reference app's
[C# counter](../../samples/ReferenceApp/Shared/Examples/Counter.cs) in a GTK 4
window with libadwaita. A second executable uses the [same window](Counter/window.vala)
and a [native Vala model](Counter/native.vala) without .NET.

## Run the counter

Use a Linux desktop, the SDK selected by [global.json](../../global.json), a C compiler,
Vala, Meson, Ninja and the development files for GTK 4, libadwaita and JSON-GLib.
The integer vector test reads the JSON with JSON-GLib. Native AOT also needs the
zlib development files. On Fedora 45 with .NET installed, the tools can be installed with

```sh
sudo dnf install gcc vala meson ninja-build gtk4-devel libadwaita-devel json-glib-devel zlib-ng-compat-devel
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

## Run the conformance checks

Run these on Linux with the .NET SDK, Vala, a C compiler, the GLib, GIO and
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
The sample places `liboahu-gtk.so` beside the .NET executable. Its Meson targets
are local to this project until [milestone 51](../../docs/roadmap.md#gnome-on-linux).

The [Vala emitter](../../src/build/AdamE.Oahu.Build/Emitters/Vala/ValaEmitter.cs)
generates one file per screen model and named value type. It maps `Count` to a
GObject property named `count` and `Increment()` to `increment ()`. Methods named
`Get` or `Set` become `call_get` or `call_set` to avoid GObject's accessors.
Generated members use snake case. A namespace has dot-separated
parts starting with an uppercase ASCII letter, followed by ASCII letters, digits
or underscores. The names `GLib`, `Gtk`, `Adw` and `OahuGtk` are reserved.

| C# contract | Generated Vala API |
| --- | --- |
| State or editable | A readable GObject property. For an editable, call `edit_title (text)` and read the value the exporter settles. |
| Events | Call `notices.collect (handler)`. The first collector receives the last 64 queued events in order. Unit events pass `true`. |
| Keyed list | A stable `GLib.ListModel`. The [batch reader](../../src/gtk/OahuGtk/rows.vala) stages changes and checks keys, indexes and the end of the message before one splice. |
| Method returning `Task` | Call `load (query)` or `load_awaited (query)`. The latter returns zero on synchronous completion. For a pending call, listen for `completed (id)` and use `cancel_call (id)` to request cancellation. |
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
