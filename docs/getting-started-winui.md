# Show a C# counter in WinUI 3

Build an unpackaged Windows desktop app that starts at **41**. Choose **Increment** to see **42** and **Reset** to return to **41**. The same pattern drives the [WinUI planner](../samples/ReferenceApp/README.md#run-on-windows).

The Windows host is experimental. This guide uses packages built locally from the `windows` branch. It needs Windows 11 24H2 or later, the [.NET 11 SDK](../global.json), Visual Studio with WinUI application development and Desktop development with C++, the MSVC tools for the target architecture, and the Windows 11 SDK. Use a native SDK for your machine. See the [tested versions and architecture checks](../tests/windows/README.md#qualify-a-windows-build).

## Build the sample from packages

From the repository root in Windows PowerShell on an unlocked desktop, run

```powershell
.\tests\windows\run-guide.ps1
```

The [script](../tests/windows/run-guide.ps1) prints a new folder under `%TEMP%` on the line beginning with `Guide results`. It packs `AdamE.Oahu` and `AdamE.Oahu.WinUI` in Release with the same unique local version. It copies the [six sample files](../samples/FirstWinUI) outside the checkout, pins that version in the copied project and creates a local feed and NuGet configuration. Both Oahu packages come from this feed. Other dependencies come from NuGet.org.

The script builds Debug, publishes Release with Native AOT and uses Windows UI Automation to click both buttons in each app. Expect two `PASS` lines. From the printed folder, open either build yourself.

```powershell
.\Debug\FirstWinUI.exe
.\NativeAOT\FirstWinUI.exe
```

Open `FirstWinUI\FirstWinUI.csproj` in the same folder to experiment. Keep the adjacent `feed`, `NuGet.config` and `global.json` with the project. To rebuild after editing, close the windows and run these commands from the printed folder on the native machine.

```powershell
dotnet build .\FirstWinUI -c Debug -o .\Debug -warnaserror
dotnet publish .\FirstWinUI -c Release -o .\NativeAOT -warnaserror
```

## Follow the first click

1. [App.xaml](../samples/FirstWinUI/App.xaml) loads the WinUI control resources. [App.xaml.cs](../samples/FirstWinUI/App.xaml.cs) starts Oahu on the UI thread in `OnLaunched`, before constructing the counter, and keeps a reference to the window.
2. [Counter.cs](../samples/FirstWinUI/Counter.cs) declares an `[OahuContract]` interface and implements it with a `StateSource<int>`. A window can use an existing C# view model directly. The [project](../samples/FirstWinUI/FirstWinUI.csproj) references only one Oahu package, `AdamE.Oahu.WinUI`. It brings in the core and its source generator, which registers the contract for mounting.
3. [MainWindow.xaml.cs](../samples/FirstWinUI/MainWindow.xaml.cs) mounts the model under its interface and resolves a lease for the window. This demonstrates how a second view could open the same model by ID. For one window that already owns its model, you can also assign the model directly and omit the mount and lease.
4. [MainWindow.xaml](../samples/FirstWinUI/MainWindow.xaml) uses ordinary compiled WinUI bindings. The button calls the contract method and the text reads its current value.

```xml
<TextBlock Text="{x:Bind Model.Count.Current}" />
<Button Content="Increment" Click="{x:Bind Model.Increment}" />
```

`Increment` sets the state immediately. Before the handler returns, `Count.Current` is already 42. Oahu delivers the change on a later dispatcher turn. The window implements `IObserver<int>` and subscribes after `InitializeComponent()` so that the initial replay can also refresh the compiled bindings.

```csharp
void IObserver<int>.OnNext(int value) => Bindings.Update();
```

Try changing the initial count and reset value in the copy of `Counter.cs`, then rebuild. The window reads both values through the same binding.

## Adopt a helper in one view

Keep the counter as it is for a single value. If you already have an Oahu app, start with the same
compiled bindings and direct calls against your existing contracts. Both helpers below come from
`AdamE.Oahu.WinUI` in the `AdamE.Oahu` namespace. Each can be used independently.

### Group the values that refresh together

To try this in the copy of `MainWindow.xaml.cs`, replace `var subscription = Model.Count.Subscribe(this);`
with the following attachment after `InitializeComponent()`.

```csharp
var subscription = OahuObservations.Attach(Bindings.Update, view =>
{
    view.Observe(Model.Count);
});
```

Remove `, IObserver<int>` from the class declaration and the three explicit observer methods.
Keep the XAML and the entire `Closed` handler, including `subscription.Dispose()`. Rebuild and
repeat **Increment** and **Reset**. You should see the same 41 → 42 → 41.

This saves refresh work when a view reads several related values. Add one `view.Observe(...)`
per source inside the callback. The group refreshes once before `Attach` returns, then once at
the end of a host turn with changes. The [planner window](../samples/ReferenceApp/WinUI/PlannerWindow.xaml.cs)
passes its own `Refresh` method so it can join the current task and agenda snapshots before
`Bindings.Update()`. It skips the join when only the storage label changes.

For events, register a handler with `view.Observe(events, handler)`. It runs once per occurrence. For a list where selection depends on
the order of moves and removals, keep a [direct batch subscription](../tests/windows/README.md#keyed-list-presentation).

### Attach one editable title

In the [task editor](../samples/ReferenceApp/WinUI/TaskEditor.xaml.cs), leave the WinUI
`TextBox.Text` property unbound. Once the controls and draft are ready, give one attachment
ownership of the text. Declare `private readonly OahuTextBox _title;` in the dialog and remove
any previous handlers that submit edits or copy model text back.

```csharp
_title = OahuTextBox.Bind(Draft, Model.DraftTitle);
_title.CompositionChanged += (_, _) => UpdateSave();
```

Keep the dialog's own Save rule. Call it when composition changes and when the model refreshes.

```csharp
private void UpdateSave() => IsPrimaryButtonEnabled = Model.CanSave.Current && !_title.IsComposing;
```

The attachment reads the settled value after each edit, even when refusal produces no notification.
It preserves selection on correction and leaves composition to the input method. The dialog still
observes `DraftTitle` for its validation message. Its `NumberBox`, discard confirmation and retry
behavior stay in the view.

Dispose the text attachment and the observation group on the UI thread before discarding the draft
and releasing its lease. For a recycled field, detach before giving the control another model.
See the [comparison with direct subscriptions](../tests/windows/README.md#compare-planner-refreshes).

## Close the window and diagnose problems

- **Lifetime.** Each UI thread has one loop. Closing a window disposes its subscription, then its lease and finally its mount. Other windows on the thread continue running. Closing a mount prevents new lookups immediately. Its owned resources live until the last lease is released. A plain model passed to `Mount(model)` stays caller-owned. See [child screens](../tests/windows/README.md#child-screens).
- **Startup.** WinUI must have installed its dispatcher and synchronization context. If initialization fails, check the calling thread and move initialization to `OnLaunched`. Repeated parameterless calls are harmless. Supply `OahuHostOptions` on the first call only.
- **Diagnostics.** Inspect `OahuScreens.OpenScreens` on the UI thread or set `OnTrace` to follow screen lifetimes. By default the host sends failures and faults to the Windows debugger and omits application exception messages. `OnFailure` runs on the UI thread. `OnFault` can run on a worker just before process termination. Never block waiting for the UI there. Catch exceptions from direct calls in the caller and await asynchronous methods. See [the host options](../src/windows/AdamE.Oahu.WinUI/OahuHostOptions.cs).
- **Publishing.** Run the executable from the publish folder with its neighboring files. The sample includes a target to keep the two compiled XAML files and the resource index in the unpackaged Native AOT output. The title reports the running architecture and runtime. A regular Release build can still use CoreCLR.
