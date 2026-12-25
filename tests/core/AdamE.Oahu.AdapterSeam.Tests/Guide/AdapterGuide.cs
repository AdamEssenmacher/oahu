using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace AdamE.Oahu.AdapterSeam.Tests.Guide;

// The samples of docs/adapters.md. Each code block of that page is a part of this file or of AdapterGuideTests.cs,
// character for character, which AdapterGuideTests checks: change both together.

// <view-model>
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
// </view-model>

// <contract>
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
// </contract>

// <adapter>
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
// </adapter>

// <store>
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
// </store>

// <store-adapter>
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
// </store-adapter>

// <board>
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
// </board>

// <latest-value>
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
// </latest-value>
