# Oahu for Terminal.Gui

Experimental host for terminal apps built with [Terminal.Gui](https://github.com/gui-cs/Terminal.Gui) 2 on .NET 11.
This package brings in the Oahu core, its contract analyzer and Terminal.Gui.

Create and initialize the application as Terminal.Gui documents, then run the root through Oahu:

```csharp
using var app = Application.Create();
app.Init();
OahuScreens.Run(app, () => new MainWindow(new Counter()));
```

`OahuScreens.Run` creates the Oahu loop on the UI thread, runs the window until its session ends, and then closes
what is still mounted. While it runs, the code after an `await` resumes on the UI thread, and a change a view model
makes reaches its observers in a later pass of the host's queue, at the latest in the next iteration of
Terminal.Gui's main loop.

A view reads the C# contract directly. Group the states it shows, and set the views' texts when they change:

```csharp
_observations = OahuObservations.Attach(
    () => _count.Text = $"Count: {Model.Count.Current}",
    view => view.Observe(Model.Count));
```

The group refreshes once when it is attached and once for the related changes of each turn. Dispose it on the UI
thread when the view is disposed. A handler given to the group for an event runs when the loop has ended its turn,
so it can show a dialog with `app.Run`, and the dialog's views follow the view model while it is open.

For a keyed list, `OahuListSource<T>.Bind(listView, Model.Tasks, row => row.Title)` makes the list view's source.
It applies each batch as a whole, so the list view never draws the rows between two operations of a batch, and the
selection and the marks stay with their rows. For an editable string, leave the field's text alone and call
`OahuTextField.Bind(field, Model.Draft)`: the field proposes each change and shows what the view model settled on.
Keep what each returns, and dispose it with the view.

To show one view model in several views, mount it with `OahuScreens.Mount` and give each view a lease from
`OahuScreens.Resolve`.

Pass `OahuHostOptions` to `Run` to receive failures, faults and the trace. By default a failure goes to
Terminal.Gui's log, and to standard error when that is redirected. A loop fault ends the process: the host first
stops the UI thread's drawing and leaves the alternate screen so that the report is readable. Handle exceptions from direct calls to your view model
in the calling code.

[Build your first terminal screen](https://github.com/AdamEssenmacher/oahu/blob/terminal/docs/getting-started-terminal.md).
