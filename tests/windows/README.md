# Check the WinUI loop host

The experimental [WinUI 3 host](../../src/windows/AdamE.Oahu.WinUI) targets .NET 11 and Windows 11 24H2
(build 26100) or later. It builds in `Oahu.slnx` on every platform. Pack it on Windows, where the
Windows SDK can generate the package resource index. The [first-screen guide](../../docs/getting-started-winui.md)
uses a local feed.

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

On x64, the Windows CI job also runs the dispatcher in Debug and Native AOT and builds the
packaged first screen with `run-guide.ps1 -Runtime win-x64 -BuildOnly`. This verifies the packages,
executable architecture and XAML resources without opening windows. The full release check below
requires an interactive desktop.

Pushes to the `windows` branch also run the [WinUI workflow](../../.github/workflows/winui.yml).
It runs the portable tests in Debug and Release, then calls the full native x64 command below on
`windows-2025`. The job prints the session, OS, host and target. It must open the windows, drive
the controls and check the results in both builds to pass.

## Qualify a Windows build

Use a clean checkout and a signed-in, unlocked Windows desktop. Install the [WinUI and C++ tools](#run-the-winui-conformance-app)
for the target and use Windows PowerShell. Run the appropriate command from the repository root on
**each** host. Leave the test windows in the foreground during the run.

```powershell
# On Arm64 Windows
.\tests\windows\run-release.ps1 -Runtime win-arm64 -RequireNative

# On x64 Windows
.\tests\windows\run-release.ps1 -Runtime win-x64 -RequireNative
```

The [runner](run-release.ps1) records the host CPU, OS build and SDK, checks the requested architecture
and runs the following with warnings as errors in Debug and published Native AOT.

| Check | What it exercises |
| --- | --- |
| [Dispatcher](run-dispatcher.ps1) | Startup, deferred delivery, thread affinity across an await and queue shutdown |
| [First screen](run-guide.ps1) | Host package contents and symbols, transitive core dependency, contract registration and a real button click in an external app |
| [Conformance](#run-the-winui-conformance-app) | Bindings, lists, lifetime, child screens, text input and deliberate process faults |
| [Reference app](#run-the-winui-reference-app) | Planner persistence across restarts, mounted editors and save retry |

Keep the output with the revision under test. Check for the final `PASS WinUI` line with matching
host and target and `(native)`. Each runner reads the PE machine type of its executable. The first
screen also reports its process architecture and runtime in its title. Its test reads the label
through Windows UI Automation, invokes Increment and Reset, verifies 41, 42 and 41, and closes
the window. The copied sample, packages and build outputs remain in the printed temporary directory.
The other runners write to separate folders under `artifacts`.

For additional x64 coverage on Windows on Arm, install the MSVC x64 cross tools and run
`.\tests\windows\run-release.ps1 -Runtime win-x64` without `-RequireNative`. This uses
the Arm64 SDK, sets up the x64 linker with `vcvarsall.bat arm64_amd64` and runs the x64 processes
under Windows emulation. The runner labels this result `(emulated)`. A native x64 release check
still requires x64 Windows. The individual runners also accept `-Runtime win-arm64` or `-Runtime win-x64`.

### Tested configurations

The Windows 11 Arm64 guest in UTM used Windows 11 IoT Enterprise LTSC 24H2 (26100.10251),
.NET SDK 11.0.101, Visual Studio Community 2026 18.12.1, MSVC 14.52.37025 and Windows SDK
10.0.26100.0. The apps reference Windows App SDK 2.7.0 and Microsoft.Windows.SDK.BuildTools
10.0.26100.9457.

The [native x64 run](https://github.com/AdamEssenmacher/oahu/actions/runs/52333823463) used
Windows Server 2025 Datacenter 24H2 (26100.34034), runner image `windows-2025-vs2026`
version 20261213.340.1, .NET SDK 11.0.101 and Visual Studio 2026 18.13.0. The runner had an
interactive desktop. Both builds passed the same checks as the Arm64 guest, including the
counter buttons, text composition and planner restart. This is x64 coverage on Windows Server.
The Windows 11 guest runs on Arm64.

The [roadmap](../../docs/roadmap.md#windows) tracks the remaining release gates.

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

Keep the desktop unlocked and let the test windows keep keyboard focus. The runner uses the Visual
Studio C++ tools to build a [test input DLL](TextInput.cpp) in its output directory. It sends text
through Windows Text Services to the focused WinUI control and starts and ends compositions there.
It requires no additional keyboard layout. The interactive app runs without the DLL.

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
- **Text editing.** The [editing check](AdamE.Oahu.WinUI.Conformance/EditingCheck.cs) types into a
  title and a recycled draft field. It checks the actual text, model value, caret, selection and
  proposal count. It also checks a composition across a model update and a move before delivery.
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

## Keyed list presentation

**Keep the ordinary WinUI code.** Of the three views we tried, only history gets simpler with a
direct adapter. [KeyedRows](AdamE.Oahu.WinUI.Conformance/KeyedRows.cs) stays in the conformance
app. Revisit a package helper when a second view needs the same mapping and selection rules.

- **History** displays every source row in source order. The [comparison](AdamE.Oahu.WinUI.Conformance/KeyedRowsCheck.cs)
  feeds one source to two single-selection lists with the same compiled template. The adapter replaces
  the view's operation switch and selection restoration. Each list owns its selection. Track the key
  through moves and replacements, using ordinal equality. A remove or clear ends selection even if
  the same key returns in that batch. Looking only at the final snapshot would miss that distinction.
- **Drafts** already own their editor models. [The recycling check](AdamE.Oahu.WinUI.Conformance/EditingCheck.cs)
  runs both ways. To use the adapter we had to introduce a keyed source and a lookup back to the live
  drafts. We still had to remove and reinsert the same draft so the repeater prepares its editor
  again. The view's existing remove and add does this directly.
- **Planner** joins tasks and agenda entries by key. A section chooses the ordering and search can
  hide a task without removing it from either source. Mirroring both lists would still leave that work
  in the view. [The planner check](PlannerCheck.cs) hides a favorite, restores it with the same task
  mount and opens its editor. Keep the grouped refresh over the two snapshots.

Run `run-conformance.ps1` for history and drafts and `run-reference.ps1` for the planner, or run
`run-release.ps1` for both apps in Debug and Native AOT.

## Group observations for a view

The [planner](../../samples/ReferenceApp/WinUI/PlannerWindow.xaml.cs) uses one group for its window
and the [task editor](../../samples/ReferenceApp/WinUI/TaskEditor.xaml.cs) owns another. A view
with ordinary compiled bindings can pass the generated update method directly. In a window, after
`InitializeComponent()`, for example, observe the sources read by the XAML.

```csharp
var observations = OahuObservations.Attach(Bindings.Update, view =>
{
    view.Observe(Model.Project);
    view.Observe(Model.OpenMinutes);
    view.Observe(Model.Storage);
});
Closed += (_, _) => observations.Dispose();
```

Register sources synchronously inside the second argument. State, editable and keyed list replays
share one initial refresh before `Attach` returns. For later changes the WinUI host runs each pending
refresh once after the posted loop action returns, before the next dispatcher item. Read `Current`
or `Items` in the refresh. A custom source delivering outside a host turn refreshes immediately.
For a list where every operation matters, keep an ordinary batch subscription as in the history view.

For an event, use `view.Observe(Model.Saved, value => ShowNotice(value))`. Each occurrence runs
its callback in order, even for equal values. Events alone never request another refresh. Keep
callbacks synchronous. A failure in setup or the first refresh unwinds the subscriptions and reaches
the caller. An exception in an event handler or a later host refresh is fatal.

Dispose on the UI thread before releasing a lease. Disposal stops observations and suppresses an
outstanding refresh. For a reusable control, dispose on unload or model replacement and make a
fresh attachment on reload. Cancellation of the view's operations stays with the view.

The [dispatcher probe](AdamE.Oahu.WinUI.DispatcherProbe/Program.cs) checks grouped changes, equal
events and disposal during delivery. The [planner check](PlannerCheck.cs) verifies that the dialog
refreshes once for its seven initial subscriptions, once for both draft edits together, and never
again after disposal.

## Compare planner refreshes

The [milestone 36 planner](https://github.com/AdamEssenmacher/oahu/tree/ecd6353a752d6e0f62d6154b82eb9951c49038df/samples/ReferenceApp/WinUI)
called `Refresh` from each observer. The [current planner](../../samples/ReferenceApp/WinUI)
keeps its compiled bindings and contract calls. Each view groups the sources that invalidate its
display. To reproduce the comparison, run [the reference app check](#run-the-winui-reference-app).

| Action | Direct callbacks in the milestone 36 pattern | Grouped view refreshes |
| --- | ---: | ---: |
| Attach the planner to five values and four lists | 9 | 1 |
| Open a task editor with seven observed values | 7 | 1 |
| Change the title and minutes together, changing `CanSave` and `HasChanges` too | 4 | 1 |

[PlannerCheck.cs](PlannerCheck.cs) subscribes ordinary counting observers to the same live sources
and counts completed calls to each view's `Refresh`. The direct column measures the callbacks that
would have refreshed the old view. The check runs one UI, with no historical binaries. These counts
exclude XAML initialization, layout, text synchronization and individual event callbacks.
This comparison counts refreshes without measuring elapsed time. The counters and observers compile only into the check build.

Two other decisions belong to the window. With an empty search, switching from Studio to Home
needs one refresh for the selection and its derived values. WinUI search and section changes can
still request their own refresh. Completing **Check the proof** through **Changes saved** requires
one new join of the task and agenda rows. The window compares the immutable snapshots and filter
inputs before joining. Grouping alone would still allow a later storage change to repeat the join.

The [public API](../../src/windows/AdamE.Oahu.WinUI/PublicAPI.Unshipped.txt) adds two disposable
types over milestone 36. `OahuObservations` groups subscriptions for a single view attachment.
`OahuTextBox` owns the edit and correction cycle for one string field. The old editor submitted the
control text at composition end. The [composition check](PlannerCheck.cs) now requires a concurrent
model change to win and Save to remain disabled until the input method finishes. The dialog owns
that Save rule, numeric input and draft lifetime. The [keyed list experiment](#keyed-list-presentation)
remains internal.

Close the editor while its task is still mounted. Changes to the draft must leave the old control
and refresh count untouched, and changing the detached control must leave the draft untouched.
The window disposes its own group before cancelling pending work and releasing its lease and mount.
The [ordinary first screen](../../samples/FirstWinUI/MainWindow.xaml.cs) and
[conformance counter](AdamE.Oahu.WinUI.Conformance/CounterView.xaml.cs) still use direct subscriptions.
Try [one helper at a time](../../docs/getting-started-winui.md#adopt-a-helper-in-one-view).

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

## Text editing

The [task editor](../../samples/ReferenceApp/WinUI/TaskEditor.xaml.cs) and the
[conformance window](AdamE.Oahu.WinUI.Conformance/EditingWindow.xaml.cs) share
[OahuTextBox](../../src/windows/AdamE.Oahu.WinUI/OahuTextBox.cs). Leave the text box's
`Text` property unbound in XAML. After initializing the controls, attach the editable on the UI thread.

```csharp
var title = OahuTextBox.Bind(Draft, Model.DraftTitle);
void UpdateSave() => IsPrimaryButtonEnabled = Model.CanSave.Current && !title.IsComposing;
title.CompositionChanged += (_, _) => UpdateSave();
var save = OahuObservations.Attach(UpdateSave, view => view.Observe(Model.CanSave));
```

The two notifications cover different changes. Starting composition disables Save even if the model
has a valid draft. Ending composition reports the settled value before the dialog evaluates Save.
The model can also change whether saving is allowed independently of text input.

Dispose both attachments on the UI thread before discarding the draft or releasing its lease.
Only one Oahu attachment can own a text box at a time. For a repeater, bind in `ElementPrepared`
and dispose in `ElementClearing`, including when the next row would use the same text.

### Try the editing checks

Choose **Edit text**. The title and drafts use the reference app's [editing contract](../../samples/ReferenceApp/Contracts/Editing.cs)
and [model](../../samples/ReferenceApp/Shared/Examples/Editing.cs). The policy applies to every field.

1. Under **Accept**, type `Mary`. Switch to **Uppercase**, select `ar` and type `i`. The title becomes
   `MIY` with the caret after the I. The model line follows on the next delivery.
2. Under **Refuse**, replace a selection. Under **Letters only**, insert a digit between letters.
   The previous text and selection should return even when the model sends no notification.
3. Choose **Replace from model**. The title changes to `From C#` under any policy.
4. Scroll down, edit a draft, scroll back up and choose **Move first to end**. Each title should
   stay with its draft number.

[EditingWindow.xaml](AdamE.Oahu.WinUI.Conformance/EditingWindow.xaml) uses compiled `x:Bind` for the
model command, row source and labels. The helper handles `TextChanging` synchronously. After `Edit`, it reads `Current` immediately. Accepted text stays
in place. For a correction the helper writes the settled text under a guard and restores the selection.

Each realized editor subscribes to its own title. When `ItemsRepeater` clears an element, the window
removes that subscription and the event handlers. The next draft gets a new subscription on the same
control. On Arm64, `ObservableCollection.Move` left the wrong text in the editor at the original
index. The window removes the draft and appends the same object. The check makes the move before
the uppercase edit is delivered, then types into the field at the old index and checks both models.

Between `TextCompositionStarted` and `TextCompositionEnded`, the input method owns the text.
Intermediate values stay in the control. The window submits the committed text once. If the model
changed during composition, the window shows that newer value at the end and discards the stale edit.
The test drives the real composition events through Windows Text Services. It does not exercise a
particular language's candidate window or keyboard layout.

## Run the WinUI reference app

Use the [same Windows desktop and tools](#run-the-winui-conformance-app) and run the following
from the repository root.

```powershell
.\tests\windows\run-reference.ps1
```

The [runner](run-reference.ps1) packs the core and WinUI host from this checkout with a unique
local version. It builds the [planner](../../samples/ReferenceApp/WinUI) against those packages
and the existing Contracts and Shared projects. Each run prints its directory under
`artifacts/planner`. The directory contains the local feed, the Debug build, the NativeAOT
publish and the result and planner file from each process.

For each build, the [check](PlannerCheck.cs) starts two processes sharing one fresh test file.

1. In **Studio → Agenda**, toggle **Check the proof** through the checkbox automation peer.
   Check the rendered order, the check marks and the change from 180 to 120 minutes. Wait for
   **Changes saved** before closing.
2. Restart and check the 120-minute agenda. Open the task through its title button, confirm the
   editor uses the existing mount and reopen the task. Check that 180 minutes returns. Close
   the dialog, edit the still-mounted draft and verify the closed editor receives no updates.
   Switch to **Home**, search for a task and star it. Open it from **Favorites**, edit the title
   and duration, then compose a title through Windows Text Services. Save stays disabled while
   composing. A concurrent model change wins at commit. Compose a second title, commit it, simulate
   a failed save and retry. The Home total should change from 120 to 135
   minutes only after the retry succeeds. Studio should still show 180 minutes.

Closing the planner must leave no open screens in either process.

Launch `Debug\ReferenceApp.WinUI.exe` or `NativeAOT\ReferenceApp.WinUI.exe` without arguments to
use the app. Both normally use `%LOCALAPPDATA%\Oahu\Planner\planner.json`. Run one at a time
when sharing that file. For a separate planner, set `$env:OAHU_PLANNER = [guid]::NewGuid().ToString('N')`
before launching and keep that value for the restart. The automated checks set this only for
their child processes and remove their test file after success.
