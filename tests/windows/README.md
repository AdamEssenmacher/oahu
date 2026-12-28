# Check the WinUI loop host

The experimental [WinUI 3 host](../../src/windows/AdamE.Oahu.WinUI) targets .NET 11 and Windows 11 24H2
(build 26100) or later. It builds in `Oahu.slnx` on every platform. Use a project reference while the
[Windows milestones](../../docs/roadmap.md#windows) are in progress.

Call `OahuScreens.Initialize()` in `App.OnLaunched` before creating view models. Each UI thread has one
loop. Windows on that thread share it. Close a window's subscriptions when it closes and leave the loop
running for other windows. The host uses WinUI's dispatch queue and requires its
`DispatcherQueueSynchronizationContext`, which the standard WinUI startup code installs.

A call with `OahuHostOptions` must be the first call on that thread. A later parameterless call is harmless.
The loop reports failures and fatal faults to the Windows debugger by default. A fatal fault ends the
process on the thread that raised it, including during shutdown. A view that calls a contract directly
handles its own exceptions and awaits its tasks.

## On any development machine

Run the real Oahu loop with a queue that the tests can advance or close by hand.

```sh
dotnet test --project tests/windows/AdamE.Oahu.WinUI.Tests -c Release
```

The tests cover ordered UI and worker posts, deferred delivery, failure reporting, an observer that throws
and a worker reporting a fault after the dispatcher refuses a post.

## On Windows

From the repository root on the Windows machine, including a Windows 11 Arm64 guest in UTM, run

```powershell
dotnet run --project tests/windows/AdamE.Oahu.WinUI.DispatcherProbe -c Release
```

The [probe](AdamE.Oahu.WinUI.DispatcherProbe/Program.cs) runs its own Windows App SDK event loop on the
calling thread. It needs no window or interactive desktop. It checks initialization, a change delivered
after the caller returns, resumption on the same thread after an await and a change during shutdown.
Expect a line beginning with `PASS WinUI` and exit code zero. A hung probe fails after 30 seconds.
The Windows build job runs this separately from the portable tests.

## Repeating the check in UTM

The Windows 11 Arm64 test guest used UTM 5.0.9 with four virtual CPUs, 8 GiB of memory, the hypervisor
enabled and the default QEMU machine properties. The Release probe passed on five consecutive cold
starts. With eight virtual CPUs this guest repeatedly stalled at Windows Boot Manager. If that happens,
stop the guest and try four cores under **System → CPU Cores**.

Check `dotnet --version` from the checkout so that the SDK is selected against [global.json](../../global.json).
After the first successful Release run, shut Windows down fully, start the guest again and repeat the
probe with the same build.

```powershell
dotnet run --project tests/windows/AdamE.Oahu.WinUI.DispatcherProbe -c Release --no-build
```

Count a cold start as successful only when the guest boots and the probe prints its pass line and exits
with code zero. UTM can report a running VM while the firmware is still on the boot screen.

## Run the WinUI conformance app

Use a signed-in Windows desktop. The [unpackaged app](AdamE.Oahu.WinUI.Conformance) compiles the
reference app's [counter](../../samples/ReferenceApp/Shared/Examples/Counter.cs) and
[contract](../../samples/ReferenceApp/Contracts/Counter.cs) directly. The XAML compiler and Native AOT
linker run on Windows, so this project builds separately from `Oahu.slnx`.

On the Arm64 guest, use the Arm64 .NET SDK selected by [global.json](../../global.json), Visual Studio
with WinUI application development and Desktop development with C++, the Arm64 MSVC tools and the
Windows 11 SDK. Run the following from the repository root in PowerShell.

```powershell
.\tests\windows\run-conformance.ps1
```

The [runner](run-conformance.ps1) builds Debug and publishes Release with Native AOT. Each run gets
a new directory under `artifacts/winui`, printed at startup. A missing compiled XAML file or resource
index fails the publish check. Each process has 45 seconds to exit and must write its own result.
The runner checks the exit code and the exact result for both scenarios in each build.

- **Counter.** A WinUI automation peer invokes **Increment**. Inside the click handler, the model has
  reached 42 while the label still shows 41. The observer then updates the label to 42.
- **History.** The check toggles the lock on an empty list and a populated list, then unlocks it from
  the model. Saving 42 twice must produce two events and two distinct rows. The check selects the
  second, moves it, replaces its value, removes the other row and reads the rendered label before clearing.
- **Lifetime.** The check replaces the model during a save, removes the control from the visual tree
  and adds it back. It verifies replay, event counts and the target of **Reset**. It closes one of two
  windows during another save. Only the remaining window receives the next count and save.
- **Child screens.** The [library check](AdamE.Oahu.WinUI.Conformance/ChildScreenCheck.cs) opens three
  books and shows the last in two windows. It checks the contract, open screens, trace events, a pop of
  two books, **Back**, reopening a book with a fresh ID and closing the library with a book still open.
- **Fault.** A count observer throws in a separate process. The fault handler writes the expected
  result only if it receives that same exception instance. The runner requires both that result and a
  nonzero exit code. An unrelated crash or a timeout fails the check.

Expect the final line `PASS WinUI conformance in Debug and Native AOT`. The two `FAULT` lines are
expected. In CI, launch the script in an interactive Windows session and collect the four result files
from the printed directory. An SSH session alone cannot display the windows.

To try either build by hand, run `AdamE.Oahu.WinUI.Conformance.exe` from its `Debug` or `NativeAOT`
folder without arguments. The title identifies the build. **Increment** advances the count and **Reset**
returns it to 41.

**Save count** adds a row. Select it to move it to the top, replace it with the current count or
remove it. **Lock list** prevents changes. The model refuses to lock an empty list.

## What ordinary WinUI bindings cover

[CounterView.xaml](AdamE.Oahu.WinUI.Conformance/CounterView.xaml) uses compiled `x:Bind` for the count,
the lock, button availability, **Reset**, **Clear**, the list and its typed row template. The
[code-behind](AdamE.Oahu.WinUI.Conformance/CounterView.xaml.cs) owns four subscriptions. Neither the
reference counter nor the WinUI host needs a binding API.

- **Values.** The XAML compiler rejected `Mode=OneWay` on the path to `Count.Current` with WMC1506.
  Oahu states notify an `IObserver<T>`. WinUI cannot infer a property change from that subscription.
  The view uses the default one-time binding and calls `Bindings.Update()` on delivery. This rereads
  all bound values on this small control. It does not subscribe to each property automatically.
- **Edits.** The checkbox proposes a value with `Edit` on click, then refreshes from `Current` even
  if the model refused the proposal. Setting the checkbox from the model does not send another click.
- **Rows.** An `ObservableCollection<SavedCount>` receives insert, move, replace, remove and clear
  operations in order. In the Arm64 test, moving the selected row without restoring selection failed
  the selection check. The view remembers the selected key across a batch and restores it afterwards.
  Removing the selected row or clearing the list ends that selection.
- **Events and lifetime.** Each save notification updates the notice once. Each attachment gets a
  new cancellation token. On model replacement, unload or window close, the view unsubscribes before
  cancelling pending work. Reloading replays the current state and rows. Past events stay in the past.

The [app project](AdamE.Oahu.WinUI.Conformance/AdamE.Oahu.WinUI.Conformance.csproj) enables
`AllowUnsafeBlocks` for C#/WinRT's generated collection code. Without it, the same collection worked
in Debug but the published Arm64 app failed to set `ItemsSource` with `0x80070057`. The view needs
no handwritten unsafe code or custom collection type.

## Child screens

Choose **Open library** in the counter window. Open **Emma**, then **Persuasion**. **Back** should
show *Emma* again with one book open. **Back to library** clears the stack and disables both buttons.
Each library window has its own stack.

The app compiles [the same library and book](../analyzers/AdamE.Oahu.Generated.Tests/Library.cs) as
the [child screen example](../../docs/child-screens.md). On the initialized UI thread, pass the
contract interface explicitly when mounting a model. The Oahu generator registers the contracts for
the host's screen tracking and tracing. WinUI reads the C# models directly.

```csharp
var root = OahuScreens.Mount<ILibraryViewModel>(scope =>
    new Library(scope, title => OahuScreens.Mount<IBookViewModel>(new Book(title))));
```

The factory gives the library a scope that owns the remaining book mounts. The single-model overload
leaves ownership with the caller. Pass a second `IDisposable` argument to give the mount responsibility
for that resource.

[LibraryWindow](AdamE.Oahu.WinUI.Conformance/LibraryWindow.xaml.cs) observes the path and calls
`OahuScreens.Resolve<IBookViewModel>(id)` for the top book. An unknown or closed ID, a different
contract or a different UI thread returns `null`. On success the window passes the lease to a
[BookView](AdamE.Oahu.WinUI.Conformance/BookView.xaml.cs) in a `ContentControl`. Compiled `x:Bind`
reads the title, depth and button availability. The observers call `Bindings.Update()` on delivery.

Each view holds its own lease. Dispose the subscription first, then the lease on the UI thread.
Release child views before the parent. Closing a mount withdraws the ID immediately. The screen can
leave `OahuScreens.OpenScreens` and report `ScreenClosed` while an outgoing view still displays it.
The scope or owned resource stays alive until that last view releases its lease. The two-window check
verifies this order by recording when the final title observer unsubscribes and when the scope closes.
