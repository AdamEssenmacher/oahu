using AdamE.Oahu;

namespace FirstTerminal;

public sealed record TaskRow(string Key, string Title, bool Done) : IOahuKeyed;

[OahuContract]
public interface ITaskListViewModel
{
    /// <summary>The title being typed. Leading spaces are dropped, and it holds at most 30 characters.</summary>
    IOahuEditable<string> Draft { get; }

    IOahuState<bool> CanAdd { get; }

    IOahuKeyedList<TaskRow> Tasks { get; }

    void Add();
    void Toggle(string key);
    void ClearDone();
}

public sealed class TaskList : ITaskListViewModel
{
    private readonly EditableSource<string> _draft = new("", Accept);
    private readonly KeyedListSource<TaskRow> _tasks = new();
    private readonly List<TaskRow> _rows = [new("1", "Read the guide", true), new("2", "Press Tab", false)];
    private int _next = 3;

    public TaskList()
    {
        CanAdd = OahuState.Derive(_draft, draft => draft.Trim().Length > 0);
        _tasks.Reconcile(_rows);
    }

    public IOahuEditable<string> Draft => _draft;

    public IOahuState<bool> CanAdd { get; }

    public IOahuKeyedList<TaskRow> Tasks => _tasks;

    public void Add()
    {
        if (!CanAdd.Current)
            return;

        _rows.Add(new TaskRow($"{_next++}", _draft.Current.Trim(), false));
        _draft.Set("");
        _tasks.Reconcile(_rows);
    }

    public void Toggle(string key)
    {
        var index = _rows.FindIndex(row => row.Key == key);
        if (index < 0)
            return;

        _rows[index] = _rows[index] with { Done = !_rows[index].Done };
        _tasks.Reconcile(_rows);
    }

    public void ClearDone()
    {
        _rows.RemoveAll(row => row.Done);
        _tasks.Reconcile(_rows);
    }

    // What an edit settles on: the text without leading spaces, or the text as it was when it would be too long.
    private static string Accept(string current, string proposed)
    {
        var text = proposed.TrimStart();
        return text.Length <= 30 ? text : current;
    }
}
