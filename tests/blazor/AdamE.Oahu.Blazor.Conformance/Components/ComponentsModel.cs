namespace AdamE.Oahu.Blazor.Conformance.Components;

/// <summary>The view model of <see cref="ComponentsPage"/>.</summary>
public sealed class ComponentsModel : IDisposable
{
    private readonly EditableSource<string> _name = new(
        "ada", static (current, proposed) => proposed.Contains('!') ? current : proposed.Trim());

    private readonly StateSource<int> _ticks = new(0);
    private readonly EventSource<string> _notices = new();
    private readonly StateSource<string> _search = new("not started");
    private readonly KeyedListSource<Row> _rows = new();
    private readonly TaskCompletionSource<CountedState> _load = new();
    private readonly Timer _timer;

    internal ComponentsModel()
    {
        _rows.Reconcile([new Row("a", "A"), new Row("b", "B"), new Row("c", "C")]);
        _timer = new Timer(_ => Tick(), null, 100, 100);
    }

    internal StateSource<int> First { get; } = new(0);

    internal StateSource<int> Second { get; } = new(0);

    /// <summary>Two states that <see cref="TurnsChild"/> sets in turn and resets.</summary>
    internal StateSource<int>[] Turns { get; } = [new(0), new(0)];

    /// <summary>The timer adds one every 100 milliseconds.</summary>
    internal IOahuState<int> Ticks => _ticks;

    /// <summary>The timer publishes one with each tick.</summary>
    internal IOahuEvents<string> Notices => _notices;

    internal StateSource<int> Step { get; } = new(1);

    /// <summary>The callback of the component that observes it throws at 1.</summary>
    internal EventSource<int> FailingEvents { get; } = new();

    /// <summary>The callback of the component that observes it awaits, and then throws at 1.</summary>
    internal EventSource<int> AwaitedEvents { get; } = new();

    /// <summary>What became of the call of <see cref="Search"/>.</summary>
    internal IOahuState<string> SearchStatus => _search;

    /// <summary>Trims an edit, and refuses one with an exclamation mark.</summary>
    internal IOahuEditable<string> Name => _name;

    internal IOahuKeyedList<Row> Rows => _rows;

    internal CountedState Removable { get; } = new();

    /// <summary>The component that shows it throws at 1.</summary>
    internal StateSource<int> Failing { get; } = new(0);

    /// <summary>What <see cref="LoadAsync"/> gives.</summary>
    internal CountedState Loaded { get; } = new();

    /// <summary>What the component that loads did after its load.</summary>
    internal List<string> LoadLog { get; } = [];

    /// <summary>Ends when the driver says so, and takes no token, so it also ends for a component that has left.</summary>
    internal Task<CountedState> LoadAsync() => _load.Task;

    internal void EndLoad() => _load.TrySetResult(Loaded);

    internal void ChangeBoth()
    {
        First.Set(First.Current + 1);
        Second.Set(Second.Current + 1);
    }

    internal void Rename() => _name.Set("grace");

    internal void AddRow() => _rows.Apply([new ListOp<Row>.Insert(1, new Row("d", "D"))]);

    internal void MoveRow() => _rows.Apply([new ListOp<Row>.Move(_rows.IndexOf("b"), 0)]);

    internal void RemoveRow() => _rows.Apply([new ListOp<Row>.Remove(_rows.IndexOf("a"))]);

    /// <summary>Ends only when it is cancelled.</summary>
    internal async Task Search(CancellationToken cancellation)
    {
        _search.Set("running");
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }
        catch (OperationCanceledException)
        {
            _search.Set("cancelled");
            throw;
        }
    }

    /// <summary>The component's handler, which called <see cref="Search"/>, is about to end.</summary>
    internal void SearchHandlerEnds(string how) => _search.Set(_search.Current + ", " + how);

    public void Dispose() => _timer.Dispose();

    private void Tick()
    {
        _ticks.Set(_ticks.Current + 1);
        _notices.Publish("notice " + _ticks.Current);
    }
}

public sealed record Row(string Key, string Text) : IOahuKeyed;

/// <summary>A state that counts its observers, and what the component that shows it did.</summary>
public sealed class CountedState : IOahuState<int>
{
    private readonly StateSource<int> _source = new(0);

    internal int Observers { get; private set; }

    /// <summary>How often it was subscribed to, also by an observer that has left.</summary>
    internal int Subscriptions { get; private set; }

    internal int Renders { get; set; }

    /// <summary>How many observers there were as the component's OnClosed ran, or null before it.</summary>
    internal int? ObserversAtClose { get; set; }

    public int Current => _source.Current;

    internal void Change() => _source.Set(Current + 1);

    public IDisposable Subscribe(IObserver<int> observer)
    {
        var subscription = _source.Subscribe(observer);
        Observers++;
        Subscriptions++;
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
