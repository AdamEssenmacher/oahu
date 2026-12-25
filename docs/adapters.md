# Adapters

An adapter shows a view model that was not written for Oahu on a native screen. It maps the view model's properties, commands and collections to the streams and methods of a contract. This page builds one adapter from start to end and tests it, then shows two other kinds of list. The rules each source follows, what it reads, when it listens and what it does with a failure, are in [Writing an adapter](loop.md#writing-an-adapter); this page links to them rather than repeating them.

To run an adapter before you write one, see [How do I reuse an existing view model?](../samples/ReferenceApp/Guides/adapters.md) in the reference app.

## Choose a source

| What you have | What to use | Shown in |
| --- | --- | --- |
| A property that raises `PropertyChanged` | `OahuState.FromProperty` | [Adapt a view model](#adapt-a-view-model) |
| A property the screen edits | `OahuEditable.FromProperty` | [Adapt a view model](#adapt-a-view-model) |
| A command that takes no parameter | `OahuState.FromCanExecute` for whether it can run, and a contract method that calls `Execute` | [Adapt a view model](#adapt-a-view-model) |
| An `ObservableCollection<T>` | `OahuKeyedList.FromCollection(collection, row)` | [Adapt a view model](#adapt-a-view-model) |
| A collection property replaced whole | `OahuKeyedList.FromCollection(owner, propertyName, read, row)` | [Adapt a view model](#adapt-a-view-model) |
| A store that tells of each change in its own way | `KeyedListSource<T>.FromConnection` | [Follow a store of your own](#follow-a-store-of-your-own) |
| An `ObservableCollection<T>` whose items hold their values in Oahu's states | `OahuKeyedList.FromCollection(collection, row)` with a `row` that returns a state | [Build rows from models that hold Oahu's states](#build-rows-from-models-that-hold-oahus-states) |
| An Rx or DynamicData view model | No adapter of Oahu's: `OahuState.FromNotification` and `KeyedListSource<T>.FromConnection` are what one is built on | [Rx and DynamicData](#rx-and-dynamicdata) |

## Adapt a view model

The view model of this example has a heading, a draft that the user types, a command that adds the draft as an item, a collection of items that change one by one, and a list of archived items that it replaces whole. Its code is [at the end of this section](#the-view-model-of-this-example).

Start with the contract. It is what the screen sees: two states, an editable, two keyed lists and two methods. A row carries what the screen shows of an item, with the item's ID as its key.

```csharp
[OahuContract]
public interface ITodoListViewModel
{
    IOahuState<string> Heading { get; }

    IOahuEditable<string> Draft { get; }

    IOahuState<bool> CanAdd { get; }

    IOahuKeyedList<TodoRow> Items { get; }

    IOahuKeyedList<TodoRow> Archived { get; }

    void Add();

    void ArchiveDone();
}

public sealed record TodoRow(string Key, string Title, bool Done) : IOahuKeyed;
```

The adapter implements the contract over the view model. It keeps no state of its own: each member is a source over a part of the view model, or a method that calls it.

```csharp
public sealed class TodoListAdapter(TodoListViewModel model) : ITodoListViewModel
{
    public IOahuState<string> Heading { get; } =
        OahuState.FromProperty(model, nameof(TodoListViewModel.Heading), () => model.Heading);

    public IOahuEditable<string> Draft { get; } =
        OahuEditable.FromProperty(model, nameof(TodoListViewModel.Draft), () => model.Draft, value => model.Draft = value);

    public IOahuState<bool> CanAdd { get; } = OahuState.FromCanExecute(model.AddCommand);

    public IOahuKeyedList<TodoRow> Items { get; } = OahuKeyedList.FromCollection(model.Items, ToRow);

    public IOahuKeyedList<TodoRow> Archived { get; } =
        OahuKeyedList.FromCollection(model, nameof(TodoListViewModel.Archived), () => model.Archived, ToRow);

    public void Add() => model.AddCommand.Execute(null);

    public void ArchiveDone() => model.ArchiveDone();

    private static TodoRow ToRow(TodoItem item) => new(item.Id, item.Title, item.Done);
}
```

- **A property is a state.** `OahuState.FromProperty` reads the property, and listens to `PropertyChanged` for that property's name. The state has the property's value whenever it is read.
- **A property the screen edits is an editable.** `OahuEditable.FromProperty` sets the property through its setter, then reads it back. The edit settles on what the property holds when the setter returns: here, the text as typed.
- **Whether a command can run is a state.** `OahuState.FromCanExecute` reads `CanExecute(null)` and listens to `CanExecuteChanged`. The command itself is a contract method that calls `Execute`: the contract has no command type, and a method returns nothing to the screen, as [Methods](contracts.md#methods) says.
- **A collection is a keyed list.** `OahuKeyedList.FromCollection(collection, row)` follows an `ObservableCollection<T>`: each `CollectionChanged` is a batch, and each item's `PropertyChanged` maps that item's row again, so marking an item done replaces its row.
- **A collection property replaced whole is a keyed list too.** `OahuKeyedList.FromCollection(owner, propertyName, read, row)` reads the property again at each `PropertyChanged` for it, and reconciles the rows to the new collection, so the rows whose keys stay keep their identity on the screen.

Each source listens to the view model only while something observes it, such as a screen or a derived state, so a view model that outlives the screen is not left holding the adapter's handlers.

### The view model of this example

The view model is written as CommunityToolkit.Mvvm would generate it, by hand, so that the sample needs no package.

```csharp
public sealed class TodoListViewModel : ObservableObject
{
    private string _heading = "Today";
    private string _draft = "";
    private IReadOnlyList<TodoItem> _archived = [];
    private int _next;

    public TodoListViewModel() => AddCommand = new RelayCommand(Add, () => Draft.Trim().Length > 0);

    public string Heading
    {
        get => _heading;
        set => SetProperty(ref _heading, value);
    }

    public string Draft
    {
        get => _draft;
        set
        {
            if (SetProperty(ref _draft, value))
                AddCommand.NotifyCanExecuteChanged();
        }
    }

    public ObservableCollection<TodoItem> Items { get; } = [];

    // Replaced whole, never changed in place.
    public IReadOnlyList<TodoItem> Archived
    {
        get => _archived;
        private set => SetProperty(ref _archived, value);
    }

    public RelayCommand AddCommand { get; }

    public void ArchiveDone()
    {
        var done = Items.Where(item => item.Done).ToList();
        foreach (var item in done)
            Items.Remove(item);
        Archived = [.. Archived, .. done];
    }

    private void Add()
    {
        Items.Add(new TodoItem("t" + _next++, Draft.Trim()));
        Draft = "";
    }
}
```

Its base class, its command and its item are written the same way:

```csharp
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}

public sealed class RelayCommand(Action execute, Func<bool> canExecute) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute();

    public void Execute(object? parameter)
    {
        if (canExecute())
            execute();
    }

    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class TodoItem(string id, string title) : ObservableObject
{
    private bool _done;

    public string Id { get; } = id;

    public string Title { get; } = title;

    public bool Done
    {
        get => _done;
        set => SetProperty(ref _done, value);
    }
}
```

## Test the adapter

A test drives the view model through the adapter on the test loop, and checks each keyed list with `OahuKeyedListCheck<T>`, as [Checking a keyed list](loop.md#checking-a-keyed-list) says:

```csharp
[Fact]
public void Adding_an_item_delivers_a_valid_batch_and_clears_the_draft()
{
    using var test = new OahuTestLoop();
    var screen = new TodoListAdapter(new TodoListViewModel());
    using var check = OahuKeyedListCheck<TodoRow>.Attach(screen.Items);

    test.Run(() =>
    {
        screen.Draft.Edit("Milk");
        screen.Add();
    });

    check.VerifyMatchesItems();
    Assert.Equal([new TodoRow("t0", "Milk", false)], check.Rows);
    Assert.Equal("", screen.Draft.Current);
    Assert.False(screen.CanAdd.Current);
    test.Finish();
}
```

The check fails the test at the first operation of a batch that breaks a rule, and `VerifyMatchesItems()` checks that the list's rows are the ones it delivered. An adapter's own list, such as the one over [a store of your own](#follow-a-store-of-your-own), is checked the same way.

An editable is checked through its exporter. With this in the test project, a delivery that leaves the screen a value other than the editable's `Current`, once every delivery round of the turn has finished, is a fault, as [Editable values](contracts.md#editable-values) says:

```xml
<ItemGroup>
    <RuntimeHostConfigurationOption Include="AdamE.Oahu.VerifyEditSettlement" Value="true" />
</ItemGroup>
```

## Follow a store of your own

A store that is not a view model, one that holds rows and tells of each change, is followed with `KeyedListSource<T>.FromConnection`. You give it two functions:

- **`read`** gives the rows as they are.
- **`connect`** is given a `KeyedListSource<T>.Connection`, gives it the store's rows at each change, and returns what stops that.

```csharp
public sealed record Note(string Id, string Text);

public abstract record NoteChange
{
    public sealed record Added(int Index, Note Note) : NoteChange;

    public sealed record Removed(int Index) : NoteChange;
}

// A store of one's own: it holds the notes, and tells of each change, on the UI thread, as it makes it.
public sealed class NoteStore
{
    private readonly List<Note> _notes = [];

    public event Action<NoteChange>? Changed;

    public IReadOnlyList<Note> Notes => _notes;

    public void Add(Note note)
    {
        _notes.Add(note);
        Changed?.Invoke(new NoteChange.Added(_notes.Count - 1, note));
    }

    public void RemoveAt(int index)
    {
        _notes.RemoveAt(index);
        Changed?.Invoke(new NoteChange.Removed(index));
    }
}
```

```csharp
public sealed record NoteRow(string Key, string Text) : IOahuKeyed;

public static class NoteRows
{
    public static KeyedListSource<NoteRow> From(NoteStore store) => KeyedListSource<NoteRow>.FromConnection(
        () => store.Notes.Select(ToRow),
        connection =>
        {
            // Each notice reconciles the rows to the store's notes as they are now, whatever the notice says.
            void OnChanged(NoteChange change) => connection.Reconcile(store.Notes.Select(ToRow));
            store.Changed += OnChanged;
            return new Unsubscriber(() => store.Changed -= OnChanged);
        });

    private static NoteRow ToRow(Note note) => new(note.Id, note.Text);

    private sealed class Unsubscriber(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }
}
```

- **When it connects.** The source reads the store and connects at its first subscription, and disconnects at the last one's disposal. While it is not connected, its `Items` reads the store afresh.
- **How long a connection lives.** A connection is live from the call to `connect` until the source disconnects. After that, its `Apply` and `Reconcile` change nothing, so a change on its way as the screen closed does not reach a later connection.
- **What each notice does.** Each notice reconciles the rows to the store's notes as they are then, as [`Reconcile`](loop.md#writing-an-adapter) does: the rows whose keys stay keep their identity, and the source works out the operations. That stays right whatever the notices say and in whatever order they arrive, as when a listener the store calls first changes the store again from inside a notice.
- **A reconcile the source refuses.** It changes nothing and throws to the code that changed the store, and the next notice reconciles again. One over two notes with the same `Id` is refused.

`Apply` with the store's own operations saves comparing the whole list at each change, which is worth it for a long list that changes often. It then requires three things:

- Each notice reaches the source in the order the changes were made.
- Nothing changes the store between a change and its notice.
- There is a way back after a batch the source refuses, such as a reconcile to the store's rows, as the rows are then one change behind the store.

[Writing an adapter](loop.md#writing-an-adapter) gives every rule, and what to do for a store changed on another thread.

## Build rows from models that hold Oahu's states

A list often shows rows of models the view model holds already, as a board of tasks where each task is also the view model of its own detail screen. A model that holds its values in `StateSource<T>`s raises no `PropertyChanged`, so the list over a collection above cannot hear that a row's inputs changed. Each item then gives its row as a state, usually one made with `OahuState.Derive` over the item's own states. `OahuKeyedList.FromCollection(collection, row)` with a `row` that returns that state follows it.

```csharp
public sealed record TaskRow(string Key, string Title, bool Starred) : IOahuKeyed;

// A task of the board, which is also the view model of its own detail screen. It holds its values in state sources.
public sealed class TaskEntry
{
    public TaskEntry(string id, string title)
    {
        Id = id;
        Title = new StateSource<string>(title);
        Starred = new StateSource<bool>(false);
        Row = OahuState.Derive(Title, Starred, (text, starred) => new TaskRow(id, text, starred));
    }

    public string Id { get; }

    public StateSource<string> Title { get; }

    public StateSource<bool> Starred { get; }

    // What the board shows of the task: a state over the task's own states, made once.
    public IOahuState<TaskRow> Row { get; }

    // The detail screen's own change: it calls nothing on the board.
    public void Rename(string title) => Title.Set(title.Trim());
}

public sealed class BoardViewModel
{
    private readonly ObservableCollection<TaskEntry> _entries = [];
    private int _next;

    public BoardViewModel() => Tasks = OahuKeyedList.FromCollection(_entries, entry => entry.Row);

    public IOahuKeyedList<TaskRow> Tasks { get; }

    public TaskEntry Add(string title)
    {
        var entry = new TaskEntry("t" + _next++, title);
        _entries.Add(entry);
        return entry;
    }

    public void Remove(TaskEntry entry) => _entries.Remove(entry);

    public void MoveToTop(TaskEntry entry)
    {
        var index = _entries.IndexOf(entry);
        if (index > 0)
            _entries.Move(index, 0);
    }
}
```

- **Membership and order are the collection's.** The board adds, removes and moves tasks in its `ObservableCollection<T>`, and each `CollectionChanged` is a batch, as for the list over a collection above.
- **A task's change is its row's change.** While the list is observed, it watches each task's row state, so a rename on the task's own screen replaces the task's row on the board. The board's `Items` has the new row at the next read on the UI thread, also inside the call that renamed it, and the list's delivery keeps its place in the order, ahead of an event the screen publishes after the change. A task removed from the collection is no longer watched, and its changes change nothing.
- **Nothing calls back into the board.** Without this form, the task calls back into the board after each change a row shows, and the board finds the row's index, builds the row again, compares it and applies a `Replace`. A change that forgets the call leaves a correct detail screen and a stale row, and nothing fails. The list now does all of that, and a change that leaves the row equal, as one of an input the row does not show, delivers nothing.
- **`Row` is made once.** The list keeps the state it gets for a task as it starts to follow it, and reads the row from that state until it lets the task go, so `row` gives the same state for a task each time: a property set in the constructor, not a new state at each call.

Use this form for an item that holds its values in Oahu's states, and the list over a collection above for one that raises `PropertyChanged`. An item that does both is followed only through its state, so what its row shows of a property that raises `PropertyChanged` comes into the state through `OahuState.FromProperty`. The rules are in [Writing an adapter](loop.md#writing-an-adapter).

## Raise events on the UI thread

A view model's events reach the adapter on the thread that raises them, and the adapter does not move them. So a view model whose work finishes on another thread sets its properties on the UI thread, as it already does for a XAML binding.

An event that changes what a screen shows, raised on another thread than the loop's, is a [fault](loop.md#faults), thrown to the code that raised it:

- a `PropertyChanged` for a property a state or an editable follows, or with a null or empty name;
- a `CanExecuteChanged` of a command a state follows;
- a `CollectionChanged` of a followed collection, and a `PropertyChanged` of one of its items;
- a `PropertyChanged` for a collection property a keyed list follows;
- a delivery of an item's row state that is not Oahu's own, in a list that follows its items' row states;
- an `Apply` or `Reconcile` of a connection, live or dead, once the source is bound.

An item's row state of Oahu's own is changed through its sources, and a set of a source a list watches, on another thread, is a fault as for any source. A read of such a list's `Items` on another thread gives the rows as they are, which can be stale: a row whose state changed is read on the UI thread. An edit from a screen of another loop is a fault too, before the setter runs.

## What is not followed or caught

### Properties and commands

- **Another property's event.** A state over a property hears only events for that property's name, or with a null or empty name. A property computed from others, and not raised by name when they change, is not followed: raise it, or derive a state with `OahuState.Derive`.
- **A setter that applies the value late.** An editable reads the property back at its delivery. A setter that applies the value after an `await`, a timer or a posted callback leaves the old value delivered, and the settlement check passes it, as [Writing an adapter](loop.md#writing-an-adapter) says.
- **A typed command asked with null.** `FromCanExecute` asks `CanExecute(null)`. CommunityToolkit's `RelayCommand<T>` over a non-nullable value type answers false to null, so a state over one is always false. Whether a row's command can run belongs in the row.

### Collections and rows

- **A plain list changed in place.** A collection property that holds a `List<T>`, or any collection that does not raise `CollectionChanged`, is followed through a copy of its items. A change made in place is seen only when the collection is mapped again, as when the property is raised.
- **A row function that does more than read.** The row function maps an item to its row. One that changes the view model, raises an event or replaces the collection runs inside the list's handling of a change; the list then gives way to what that change caused, but the function must still only read.
- **An item that is a value.** A struct that implements `INotifyPropertyChanged`, as one that forwards the event to the model it wraps, is mapped but not followed, also in a collection of an interface or of `object`: each event gives a new box of it, by which no handler could be found again to remove. Its row changes only as the collection changes or is mapped again.
- **How often an accessor is called when it ends the subscription.** An item's, the collection's or the owner's `add` or `remove` accessor whose own code disposes the list's last subscription leaves no handler on anything once the calls under way have returned, if an `add` had stored the handler before it did so. The list may still add the handlers of a collection it was switching to and remove them straight after, and may call that `remove` a second time. An `add` that disposes the subscription first and stores the handler after is left with that one handler, which does nothing.

### Lists over row states

- **An item's own event, in a list over row states.** A list that follows its items' row states does not listen to their `PropertyChanged`. A value the row shows comes into the row's state, as through `OahuState.FromProperty`.
- **A new state at each call of `row`.** A list over row states keeps the state it got as it started to follow an item, reads the row from it until it lets the item go, and does not call `row` for that item again meanwhile. So `row` gives the same state for an item each time, made once, as the board's `Row` is.
- **A row state that changes what it reads.** A state's function only reads, as for any [derived state](loop.md#derived-state). One that sets its own input as it is read is read again at the next read of the list, not in the same one, so it holds neither the read nor the delivery, and the rows show its value one read late.
- **A collection property over row states.** The list over a collection property replaced whole has no form that follows row states: a view model whose items give their rows as states keeps one collection, and changes it in place.

## Rx and DynamicData

Oahu provides no adapter for Rx or DynamicData view models; the [roadmap](roadmap.md#not-scheduled) lists them as packages of their own. The [adapter-seam test project](../tests/core/AdamE.Oahu.AdapterSeam.Tests) is the pattern for one. It builds an Rx-style state adapter on `OahuState.FromNotification` and a change-set keyed-list adapter on `KeyedListSource<T>.FromConnection`, with Oahu's public API alone, and the samples of this page are compiled and tested there.

A stream can fail: its `OnError` is its last call. A contract's stream never fails, so an adapter that ignores the error leaves the screen with a value that nothing will change, and no sign of it. The adapter reports the error as a [fault](loop.md#faults) instead. One that sets a source it holds calls the source's `ReportFault`:

```csharp
// The last value an observable sent, as a state. The app subscribes it to the observable.
public sealed class LatestValue<T>(T initial) : IObserver<T>
{
    private readonly StateSource<T> _state = new(initial);

    public IOahuState<T> State => _state;

    public void OnNext(T value) => _state.Set(value);

    // The host is given the error itself, and the app ends.
    public void OnError(Exception error) => _state.ReportFault(error);

    public void OnCompleted()
    {
    }
}
```

`OnError` may arrive on any thread once the source is bound, though each `OnNext` must arrive on the UI thread. An adapter over `OahuState.FromNotification` passes the error to the second action its `listen` is given, and one over `KeyedListSource<T>.FromConnection` calls `ReportFault` of the source it made. An adapter that also throws the error on to the code that caused it reports it once. The rules are in [Reporting a fault through a source](loop.md#reporting-a-fault-through-a-source). An error the screen should show is not a fault: the view model catches it and sets a state.
