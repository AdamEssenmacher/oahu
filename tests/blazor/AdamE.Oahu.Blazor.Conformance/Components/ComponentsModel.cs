namespace AdamE.Oahu.Blazor.Conformance.Components;

/// <summary>The view model of <see cref="ComponentsPage"/>.</summary>
public sealed class ComponentsModel : IDisposable
{
    private readonly EditableSource<string> _name = new(
        "ada", static (current, proposed) => proposed.Contains('!') ? current : proposed.Trim());

    private readonly StateSource<int> _ticks = new(0);
    private readonly KeyedListSource<Row> _rows = new();
    private readonly Timer _timer;

    internal ComponentsModel()
    {
        _rows.Reconcile([new Row("a", "A"), new Row("b", "B"), new Row("c", "C")]);
        _timer = new Timer(_ => _ticks.Set(_ticks.Current + 1), null, 100, 100);
    }

    internal StateSource<int> First { get; } = new(0);

    internal StateSource<int> Second { get; } = new(0);

    /// <summary>Two states that <see cref="TurnsChild"/> sets in turn and resets.</summary>
    internal StateSource<int>[] Turns { get; } = [new(0), new(0)];

    /// <summary>The timer adds one every 100 milliseconds.</summary>
    internal IOahuState<int> Ticks => _ticks;

    /// <summary>Trims an edit, and refuses one with an exclamation mark.</summary>
    internal IOahuEditable<string> Name => _name;

    internal IOahuKeyedList<Row> Rows => _rows;

    internal CountedState Removable { get; } = new();

    /// <summary>The component that shows it throws at 1.</summary>
    internal StateSource<int> Failing { get; } = new(0);

    internal void ChangeBoth()
    {
        First.Set(First.Current + 1);
        Second.Set(Second.Current + 1);
    }

    internal void Rename() => _name.Set("grace");

    internal void AddRow() => _rows.Apply([new ListOp<Row>.Insert(1, new Row("d", "D"))]);

    internal void MoveRow() => _rows.Apply([new ListOp<Row>.Move(_rows.IndexOf("b"), 0)]);

    internal void RemoveRow() => _rows.Apply([new ListOp<Row>.Remove(_rows.IndexOf("a"))]);

    public void Dispose() => _timer.Dispose();
}

public sealed record Row(string Key, string Text) : IOahuKeyed;

/// <summary>A state that counts its observers, and what the component that shows it did.</summary>
public sealed class CountedState : IOahuState<int>
{
    private readonly StateSource<int> _source = new(0);

    internal int Observers { get; private set; }

    internal int Renders { get; set; }

    /// <summary>How many observers there were as the component's OnClosed ran, or null before it.</summary>
    internal int? ObserversAtClose { get; set; }

    public int Current => _source.Current;

    internal void Change() => _source.Set(Current + 1);

    public IDisposable Subscribe(IObserver<int> observer)
    {
        var subscription = _source.Subscribe(observer);
        Observers++;
        return new Handle(this, subscription);
    }

    private sealed class Handle(CountedState state, IDisposable subscription) : IDisposable
    {
        public void Dispose()
        {
            subscription.Dispose();
            state.Observers--;
        }
    }
}
