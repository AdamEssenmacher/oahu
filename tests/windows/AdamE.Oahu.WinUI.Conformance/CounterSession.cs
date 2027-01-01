using ReferenceApp;
using Change = AdamE.Oahu.ListOp<AdamE.Oahu.WinUI.Conformance.SavedCount>;

namespace AdamE.Oahu.WinUI.Conformance;

public sealed record SavedCount(string Key, int Value) : IOahuKeyed;

// A screen for the conformance app. The reference counter has no knowledge of its history.
internal sealed class CounterSession
{
    private readonly KeyedListSource<SavedCount> _rows = new();
    private readonly EventSource<int> _saved = new();

    internal CounterSession()
    {
        Locked = new EditableSource<bool>(false, (_, proposed) => proposed && _rows.Items.Count > 0);
    }

    public ICounterViewModel Counter { get; } = new Counter();
    public IOahuEditable<bool> Locked { get; }
    public IOahuKeyedList<SavedCount> Rows => _rows;
    public IOahuEvents<int> Saved => _saved;

    public async Task SaveAsync(CancellationToken cancellation)
    {
        int value = Counter.Count.Current;
        // Give the view a deterministic point to detach while a save is pending.
        await Task.Yield();
        cancellation.ThrowIfCancellationRequested();
        if (Locked.Current) return;
        var row = new SavedCount(Guid.NewGuid().ToString("N"), value);
        _rows.Apply((Change[])[new Change.Insert(_rows.Items.Count, row)]);
        _saved.Publish(value);
    }

    public void MoveToTop(string key)
    {
        int index = _rows.IndexOf(key);
        if (!Locked.Current && index > 0)
            _rows.Apply((Change[])[new Change.Move(index, 0)]);
    }

    public void Update(string key)
    {
        if (!Locked.Current)
            _rows.Update(key, row => row with { Value = Counter.Count.Current });
    }

    public void Remove(string key)
    {
        int index = _rows.IndexOf(key);
        if (!Locked.Current && index >= 0)
            _rows.Apply((Change[])[new Change.Remove(index)]);
    }

    public void Clear()
    {
        if (!Locked.Current)
            _rows.Apply((Change[])[new Change.Clear()]);
    }
}
