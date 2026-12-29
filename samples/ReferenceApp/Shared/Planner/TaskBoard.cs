using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AdamE.Oahu;

namespace ReferenceApp;

public sealed class TaskBoard
{
    private readonly string _workspace;
    private readonly Func<ITaskDetailViewModel, OahuMount> _mount;
    private readonly Action _changed;
    private readonly KeyedListSource<AgendaRow> _agenda = new();
    private readonly StateSource<int> _openMinutes = new(0);
    private readonly Entries _entries = new();
    private readonly KeyedListSource<TaskRow> _rows;
    private readonly StateSource<bool> _canUndoDelete = new(false);
    private readonly Stack<DeletedTask[]> _deletions = new();
    private sealed record DeletedTask(int Index, string Key, ProjectTask Task);

    public TaskBoard(string workspace, Func<ITaskDetailViewModel, OahuMount> mount, Action changed)
    {
        _workspace = workspace;
        _mount = mount;
        _changed = changed;
        _rows = OahuKeyedList.FromCollection(_entries, entry => entry.Row);
    }

    public IOahuState<bool> CanUndoDelete => _canUndoDelete;
    public IOahuKeyedList<TaskRow> Tasks => _rows;

    public IOahuKeyedList<AgendaRow> Appointments => _agenda;
    public IOahuState<int> OpenMinutes => _openMinutes;

    internal void Restore(PlannedTask[] tasks)
    {
        foreach (var task in tasks) Attach(task);
        RefreshAgenda();
    }

    public PlannedTask[] Snapshot() => _entries.Select(entry => entry.Task.Saved).ToArray();

    public void ToggleCompleted(string key)
    {
        int index = _rows.IndexOf(key);
        if (index >= 0) _entries[index].Task.ToggleCompleted();
    }

    private void RefreshAgenda()
    {
        var agenda = Agenda.Build(Snapshot());
        _agenda.Reconcile(agenda.Items.Select(a => new AgendaRow(a.Task.Key, a.Task.Title,
            a.Task.Start, a.Task.Minutes, a.Task.Completed, a.Conflict)));
        _openMinutes.Set(agenda.OpenMinutes);
    }

    private void Changed()
    {
        RefreshAgenda();
        _changed();
    }

    private void Attach(PlannedTask saved)
    {
        var task = new ProjectTask(saved, Changed);
        _entries.Add(new Entry(saved.Key, task, _mount(task)));
    }

    public void Add(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;

        Attach(PlannedTask.Create($"{_workspace}-{Guid.NewGuid():N}", title));
        Changed();
    }

    public void ToggleFavorite(string key)
    {
        int index = _rows.IndexOf(key);
        if (index >= 0)
            _entries[index].Task.ToggleFavorite();
    }

    public void Move(TaskMove move)
    {
        int from = _rows.IndexOf(move.Key);
        if (from >= 0 && from != move.To && move.To >= 0 && move.To < _entries.Count)
        {
            _entries.Move(from, move.To);
            File.AppendAllText(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "move.log"),
                $"{DateTime.UtcNow:HH:mm:ss.fff}Z csharp move {from} to {move.To}: {string.Join(", ", _entries.Select(e => e.Task.Saved.Title))}\n");
            _changed();
        }
    }

    public void Delete(OahuList<string> keys)
    {
        var indices = keys.Distinct(StringComparer.Ordinal)
            .Select(_rows.IndexOf)
            .Where(i => i >= 0)
            .OrderDescending()
            .ToArray();
        if (indices.Length == 0)
            return;

        var removed = indices.Select(i => _entries[i]).ToArray();
        _entries.ChangeTogether(items =>
        {
            foreach (int index in indices)
                items.RemoveAt(index);
        });
        foreach (var entry in removed)
            entry.Mount.Dispose();

        _deletions.Push(indices.Zip(removed, (i, entry) => new DeletedTask(i, entry.Key, entry.Task)).ToArray());
        _canUndoDelete.Set(true);
        Changed();
    }

    public void UndoDelete()
    {
        if (!_deletions.TryPop(out var removed))
            return;

        // Restore in ascending order. Keep domain identity but never reuse a retired mount.
        _entries.ChangeTogether(items =>
        {
            foreach (var item in removed.Reverse())
                items.Insert(item.Index, new Entry(item.Key, item.Task, _mount(item.Task)));
        });
        _canUndoDelete.Set(_deletions.Count > 0);
        Changed();
    }

    private sealed class Entry(string key, ProjectTask task, OahuMount mount)
    {
        public string Key => key;
        public ProjectTask Task => task;
        public OahuMount Mount => mount;
        public IOahuState<TaskRow> Row { get; } = OahuState.Derive(task.Title, task.IsFavorite, task.Completed,
            (title, favorite, completed) => new TaskRow(key, title, favorite, completed, mount.Id));
    }

    // Notify once per user action so the keyed list reconciles only the final order.
    private sealed class Entries : ObservableCollection<Entry>
    {
        public void ChangeTogether(Action<IList<Entry>> change)
        {
            CheckReentrancy();
            change(Items);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }
}
