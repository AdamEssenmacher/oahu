# GTK on Linux

Milestone 48 on the `gnome` branch runs the [Oahu loop](../../docs/loop.md#for-hosts)
on GLib's default main context. It needs no display server, GTK widgets or desktop
session. The first window and Vala model are planned for
[milestone 49](../../docs/roadmap.md#gnome-on-linux).

## Run the checks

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
