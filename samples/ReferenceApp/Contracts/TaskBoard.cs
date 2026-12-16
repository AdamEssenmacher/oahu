using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AdamE.Oahu;

namespace ReferenceApp;

public sealed record TaskRow(string Key, string Title, bool IsFavorite, long MountId) : IOahuKeyed;
public sealed record TaskMove(string Key, int To);

public sealed class TaskBoard : IDisposable
{
    private readonly string _workspace;
    private readonly Func<ITaskDetailViewModel, OahuMount> _mount;
    private readonly Entries _entries = new();
    private readonly KeyedListSource<TaskRow> _rows;
    private readonly StateSource<bool> _canUndoDelete = new(false);
    private readonly Stack<DeletedTask[]> _deletions = new();
    private sealed record DeletedTask(int Index, string Key, ProjectTask Task);

    public TaskBoard(string workspace, Func<ITaskDetailViewModel, OahuMount> mount)
    {
        _workspace = workspace;
        _mount = mount;
        _rows = OahuKeyedList.FromCollection(_entries, entry => entry.Row);
    }

    public IOahuState<bool> CanUndoDelete => _canUndoDelete;
    public IOahuKeyedList<TaskRow> Tasks => _rows;

    public void Add(string title) => Add(title, Guid.NewGuid().ToString("N"));

    public void Add(string title, string id)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;

        var key = $"{_workspace}-{id}";
        if (_rows.IndexOf(key) >= 0)
            throw new ArgumentException("Duplicate task key.", nameof(id));
        var task = new ProjectTask(title.Trim());
        _entries.Add(new Entry(key, task, _mount(task)));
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
            _entries.Move(from, move.To);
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
    }

    public void Dispose()
    {
        foreach (var entry in _entries)
            entry.Mount.Dispose();
        _entries.Clear();
        _deletions.Clear();
    }

    private sealed class Entry(string key, ProjectTask task, OahuMount mount)
    {
        public string Key => key;
        public ProjectTask Task => task;
        public OahuMount Mount => mount;
        public IOahuState<TaskRow> Row { get; } = OahuState.Derive(task.Title, task.IsFavorite,
            (title, favorite) => new TaskRow(key, title, favorite, mount.Id));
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
