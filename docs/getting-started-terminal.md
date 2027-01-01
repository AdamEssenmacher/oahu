# Show a C# counter and a task list in a terminal

Build a terminal app that starts at **41**. Press **Enter** on **Increment** to see **42** and **Alt+R** to return to **41**. Type a task, add it, and mark it done in the list below. The app is drawn by [Terminal.Gui](https://github.com/gui-cs/Terminal.Gui) 2, and its views read the C# view models directly.

The terminal host is experimental. This guide uses packages built locally from the `terminal` branch. It needs the [.NET 11 SDK](../global.json) and a terminal on Linux or macOS. The script also needs `bash` and `python3`. On Windows the host has not been checked in a console window, and this script does not run.

## Build the sample from packages

From the repository root, run

```sh
bash tests/terminal/run-guide.sh
```

The [script](../tests/terminal/run-guide.sh) prints a new folder under the temporary directory on the line beginning with `Guide results`. It packs `AdamE.Oahu` and `AdamE.Oahu.TerminalGui` in Release with the same unique local version. It copies the [five sample files](../samples/FirstTerminal) outside the checkout, pins that version for the copied project and writes a NuGet configuration beside it. Both Oahu packages come from the folder's `feed`. Other dependencies, Terminal.Gui among them, come from NuGet.org.

The script builds Debug and publishes Release with Native AOT, which needs the platform's C toolchain: `clang` and `zlib1g-dev` on Ubuntu, or the Xcode command line tools on macOS. It then [uses each app in a pseudo-terminal](../tests/terminal/drive.py): it presses the keys of the first paragraph, reads what the app draws, and checks that the app gives the terminal back as it found it. Expect two `PASS` lines. From the printed folder, run either build yourself.

```sh
./Debug/FirstTerminal
./NativeAOT/FirstTerminal
```

Press **Esc** to quit. Open `FirstTerminal/FirstTerminal.csproj` in the same folder to experiment. Keep the adjacent `feed`, `NuGet.config`, `Directory.Build.props` and `global.json` with the project. To rebuild after editing, run these commands from the printed folder.

```sh
dotnet build FirstTerminal -c Debug -o Debug -warnaserror
dotnet publish FirstTerminal -c Release -o NativeAOT -warnaserror
```

## Follow the first key

1. [Program.cs](../samples/FirstTerminal/Program.cs) creates and initializes the Terminal.Gui application, then hands its root to `OahuScreens.Run`. Run creates the Oahu loop on the UI thread and calls the factory, which mounts the two view models and builds the window. When the window's session ends, Run closes what is still mounted.
2. [Counter.cs](../samples/FirstTerminal/Counter.cs) declares an `[OahuContract]` interface and implements it with a `StateSource<int>`. [TaskList.cs](../samples/FirstTerminal/TaskList.cs) does the same with an editable string, a derived state and a keyed list. Neither file refers to Terminal.Gui. The [project](../samples/FirstTerminal/FirstTerminal.csproj) references one package, `AdamE.Oahu.TerminalGui`. It brings in the core and its source generator, which registers the contracts for mounting, and Terminal.Gui.
3. [MainWindow.cs](../samples/FirstTerminal/MainWindow.cs) resolves a lease for each mounted model, builds ordinary Terminal.Gui views, and calls the contracts' methods from their events.

```csharp
increment.Accepting += (_, e) =>
{
    counter.Increment();
    e.Handled = true;
};
```

`Increment` sets the state immediately. Before the handler returns, `Count.Current` is already 42. Oahu delivers the change in the next iteration of Terminal.Gui's main loop, and the window sets the label's text then.

```csharp
_observations = OahuObservations.Attach(
    () =>
    {
        count.Text = $"Count: {counter.Count.Current}";
        add.Enabled = tasks.CanAdd.Current;
    },
    view =>
    {
        view.Observe(counter.Count);
        view.Observe(tasks.CanAdd);
    });
```

The group refreshes once when it is attached and once for the changes of a turn, however many of its sources changed. Try changing the initial count and the reset value in the copy of `Counter.cs`, then rebuild.

## Type a task

The window leaves the text field's text to one call.

```csharp
_draft = OahuTextField.Bind(field, tasks.Draft);
```

Each key is one proposal to the view model's `Draft`, and the field shows what the view model settled on. Type two spaces and then a title: `TaskList` drops leading spaces, so the field never shows them. Type past 30 characters: the view model keeps the text it had, so the key does nothing and the cursor stays. **Add** is enabled while the draft has a title. It is a derived state, so it follows the draft without code in the view. When `Add` clears the draft, the field empties in the next iteration.

## Show a keyed list

The list view gets its rows from the view model's keyed list.

```csharp
_rows = OahuListSource<TaskRow>.Bind(list, tasks.Tasks, row => $"[{(row.Done ? 'x' : ' ')}] {row.Title}");
```

Press **Tab** to reach the list, move with the arrow keys and press **Enter** to mark a row done. Then press **Alt+C**. `ClearDone` removes several rows in one batch, and the list view changes once, to the rows that remain. The source checks a whole batch before it changes anything, so the list view never draws the rows between two operations. The selection stays with its row when rows above it go. Read a row with `_rows.Rows[index]`, as the window does to find the key of the selected row.

## Lifetime and diagnostics

- **Startup.** Call `Init` on the application before `OahuScreens.Run`, on the same thread. Mount view models inside Run, for example in the factory. A thread runs one Run at a time.
- **Threads.** During Run, the code after an `await` resumes on the UI thread, also while a dialog runs its own session. Change sources only on that thread. Terminal.Gui's main loop finds work posted from another thread at its next iteration, a few hundredths of a second later, with no input needed. Several awaits in a row do not each wait for an iteration: an iteration runs the host's queue again while it holds work, for a few milliseconds.
- **Dialogs.** Run a dialog with `app.Run` from a view's own event, from the code after an `await`, from a refresh, or from a handler given to `OahuObservations` for an event, such as one that reports an error. The dialog's views and the views behind it follow the view model while it is open. Do not run one from an observer you subscribe yourself: that observer runs inside the loop's turn, and the loop delivers nothing more until it returns.
- **Leaving a view.** Dispose the observation group, the list source and the text attachment in the view's `Dispose`, then the leases. Run disposes the root view before it closes the mounts.
- **Diagnostics.** Pass [`OahuHostOptions`](../src/terminal/AdamE.Oahu.TerminalGui/OahuHostOptions.cs) to Run. `OnFailure` runs on the UI thread. Without it, a failure goes to Terminal.Gui's log, and to standard error when that is redirected, since a line written to the terminal would be drawn over the app. Catch exceptions from direct calls in the caller and await asynchronous methods.
- **Faults.** A [fault](loop.md#faults) ends the process, as on every host. `OnFault` can run on a worker just before that. The host first stops the UI thread's drawing, leaves the alternate screen and stops mouse reports, so the report and the shell prompt are readable. It cannot restore the terminal's input mode: if typed characters do not show afterwards, run `stty sane`.

The [host's tests](../tests/terminal) run a real Terminal.Gui application without a terminal, inject keys and read its screen. Use [their harness](../tests/terminal/AdamE.Oahu.TerminalGui.Conformance/Headless.cs) as a model for testing your own views. To test a view model alone, [use the testing package](getting-started-testing.md).
