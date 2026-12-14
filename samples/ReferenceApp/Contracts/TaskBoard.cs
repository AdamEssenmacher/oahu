using AdamE.Oahu;
using Op = AdamE.Oahu.ListOp<ReferenceApp.TaskRow>;

namespace ReferenceApp;

public sealed record TaskRow(string Key, string Title, bool IsFavorite, long MountId) : IOahuKeyed;
public sealed record TaskMove(string Key, int To);

public sealed class TaskBoard(string workspace, Func<ITaskDetailViewModel, OahuMount> mount) : IDisposable
{
    private readonly KeyedListSource<TaskRow> _rows = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private readonly StateSource<bool> _canUndoDelete = new(false);
    private readonly Stack<DeletedTask[]> _deletions = new();
    private sealed record DeletedTask(int Index, string Key, ProjectTask Task);

    public IOahuState<bool> CanUndoDelete => _canUndoDelete;
    public IOahuKeyedList<TaskRow> Tasks => _rows;

    public void Add(string title) => Add(title, Guid.NewGuid().ToString("N"));

    public void Add(string title, string id)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;

        var key = $"{workspace}-{id}";
        var task = new ProjectTask(title.Trim(), () => Refresh(key));
        var entry = new Entry(task, mount(task));
        _entries.Add(key, entry);
        _rows.Apply([new Op.Insert(_rows.Items.Count, entry.Row(key))]);
    }

    private void Refresh(string key)
    {
        int index = _rows.IndexOf(key);
        if (index < 0)
            return;

        var row = _entries[key].Row(key);
        if (row != _rows.Items[index])
            _rows.Apply([new Op.Replace(index, row)]);
    }

    public void ToggleFavorite(string key)
    {
        if (_entries.TryGetValue(key, out var entry))
            entry.Task.ToggleFavorite();
    }

    public void Move(TaskMove move)
    {
        int from = _rows.IndexOf(move.Key);
        if (from >= 0 && from != move.To && move.To >= 0 && move.To < _rows.Items.Count)
            _rows.Apply([new Op.Move(from, move.To)]);
    }

    public void Delete(OahuList<string> keys)
    {
        // Each index is relative to the result of the preceding removal.
        var indices = keys.Distinct(StringComparer.Ordinal)
            .Select(_rows.IndexOf)
            .Where(i => i >= 0)
            .OrderDescending()
            .ToArray();
        if (indices.Length == 0)
            return;

        var removed = indices.Select(i =>
        {
            var key = _rows.Items[i].Key;
            return new DeletedTask(i, key, _entries[key].Task);
        }).ToArray();
        _rows.Apply(indices.Select(i => new Op.Remove(i)).ToArray());
        foreach (var item in removed)
            if (_entries.Remove(item.Key, out var entry))
                entry.Mount.Dispose();

        _deletions.Push(removed);
        _canUndoDelete.Set(true);
    }

    public void UndoDelete()
    {
        if (!_deletions.TryPop(out var removed))
            return;

        // Restore in ascending order. Keep domain identity but never reuse a retired mount.
        var inserts = new List<Op>();
        foreach (var item in removed.Reverse())
        {
            var entry = new Entry(item.Task, mount(item.Task));
            _entries.Add(item.Key, entry);
            inserts.Add(new Op.Insert(item.Index, entry.Row(item.Key)));
        }
        _rows.Apply(inserts);
        _canUndoDelete.Set(_deletions.Count > 0);
    }

    public void Dispose()
    {
        foreach (var entry in _entries.Values)
            entry.Mount.Dispose();
        _entries.Clear();
        _deletions.Clear();
    }

    private sealed record Entry(ProjectTask Task, OahuMount Mount)
    {
        public TaskRow Row(string key) => new(key, Task.Title.Current, Task.IsFavorite.Current, Mount.Id);
    }
}
