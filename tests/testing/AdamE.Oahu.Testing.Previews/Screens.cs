namespace AdamE.Oahu.Testing.Previews;

/// <summary>A screen that takes a value of every kind and shows it back, for the test screen's tests.</summary>
[OahuContract]
public interface IValuesViewModel
{
    IOahuState<Values?> Last { get; }
    IOahuEvents<OahuUnit> Sent { get; }

    void Send(Values values);
}

/// <summary>Every kind of value, nullable values and lists of lists among them.</summary>
public sealed record Values(
    bool Flag,
    int Count,
    long Big,
    double Ratio,
    string Text,
    DateTimeOffset At,
    TimeSpan For,
    OahuColor Tint,
    Level Level,
    Shape Shape,
    Point? Where,
    int? Maybe,
    string? Note,
    OahuList<string?> Names,
    OahuList<OahuList<int>> Grid,
    Node Tree,
    DateOnly Day,
    TimeOnly Time,
    DateOnly? MaybeDay,
    TimeOnly? MaybeTime,
    OahuList<DateOnly> Days,
    OahuList<TimeOnly> Times,
    OahuBytes Content,
    OahuBytes? MaybeContent,
    OahuList<OahuBytes> Contents);

/// <summary>An enum whose numbers are not its members' order.</summary>
public enum Level
{
    High = 7,
    Low = 2,
}

/// <summary>A union with a case of no fields and one of fields.</summary>
public abstract record Shape
{
    public sealed record Dot() : Shape;

    public sealed record Circle(Point Center, double Radius) : Shape;
}

/// <summary>A record struct.</summary>
public readonly record struct Point(int X, int Y);

/// <summary>A record that holds itself through a list.</summary>
public sealed record Node(string Name, OahuList<Node> Children);

/// <summary>The view model of <see cref="IValuesViewModel"/>: it keeps what it was sent, and shows it.</summary>
public sealed class ValuesViewModel : IValuesViewModel
{
    public StateSource<Values?> Last { get; } = new(null);
    public EventSource<OahuUnit> Sent { get; } = new();
    public Values? Received { get; private set; }

    IOahuState<Values?> IValuesViewModel.Last => Last;
    IOahuEvents<OahuUnit> IValuesViewModel.Sent => Sent;

    public void Send(Values values)
    {
        Received = values;
        Last.Set(values);
        Sent.Publish(OahuUnit.Value);
    }
}

/// <summary>A board of cards: one stream of each kind, and methods that return, fail, await and watch their token.</summary>
[OahuContract]
public interface IBoardViewModel
{
    IOahuState<int> Count { get; }
    IOahuEditable<string> Title { get; }
    IOahuEvents<string> Messages { get; }
    IOahuKeyedList<CardRow> Cards { get; }

    void Add(string title);
    void Increment();
    void Fail();
    Task Save();
    Task Break();
    Task Reject();
    Task Load(CancellationToken cancellation);
    Task Rename(string title);
}

/// <summary>A card.</summary>
public sealed record CardRow(string Key, string Title) : IOahuKeyed;

/// <summary>The view model of <see cref="IBoardViewModel"/>.</summary>
public sealed class BoardViewModel(IOahuKeyedList<CardRow>? cards = null) : IBoardViewModel
{
    private readonly KeyedListSource<CardRow> _cards = new();

    public StateSource<int> Count { get; } = new(0);

    // An edit is trimmed, and "refuse" is refused.
    public EditableSource<string> Title { get; } =
        new("", static (current, proposed) => proposed == "refuse" ? current : proposed.Trim());

    public EventSource<string> Messages { get; } = new();
    public KeyedListSource<CardRow> CardSource => _cards;
    public CancellationToken LoadToken { get; private set; }
    public bool LoadCancelled { get; private set; }

    // Whether Load looks for its cancel in each pass, and so always has work queued, and does not wait to be told of it.
    public bool LoadPolls { get; init; }

    IOahuState<int> IBoardViewModel.Count => Count;
    IOahuEditable<string> IBoardViewModel.Title => Title;
    IOahuEvents<string> IBoardViewModel.Messages => Messages;
    IOahuKeyedList<CardRow> IBoardViewModel.Cards => cards ?? _cards;

    public void Add(string title)
    {
        _cards.Apply([new ListOp<CardRow>.Insert(_cards.Items.Count, new CardRow("c" + _cards.Items.Count, title))]);
        Messages.Publish("Added " + title);
    }

    public void Increment() => Count.Set(Count.Current + 1);

    public void Fail() => throw new InvalidOperationException("The board broke.");

    // A change before the await and one after it: an awaited call returns after both have crossed.
    public async Task Save()
    {
        Count.Set(100);
        await Task.Yield();
        Count.Set(101);
    }

    public async Task Break()
    {
        await Task.Yield();
        throw new InvalidOperationException("The save broke.");
    }

    // Throws before it returns a task.
    public Task Reject() => throw new InvalidOperationException("The board refused.");

    public Task Rename(string title)
    {
        Title.Set(title);
        return Task.CompletedTask;
    }

    public async Task Load(CancellationToken cancellation)
    {
        LoadToken = cancellation;
        try
        {
            while (LoadPolls)
            {
                await Task.Yield();
                cancellation.ThrowIfCancellationRequested();
            }

            await Task.Delay(Timeout.Infinite, cancellation);
        }
        catch (OperationCanceledException)
        {
            LoadCancelled = true;
            throw;
        }
    }
}

/// <summary>A keyed list that is not Oahu's own: it delivers what the test gives it, at once.</summary>
public sealed class ScriptedCards(bool replays = true) : IOahuKeyedList<CardRow>
{
    private IObserver<IReadOnlyList<ListOp<CardRow>>>? _observer;

    public IReadOnlyList<CardRow> Items { get; private set; } = [];

    public bool IsSubscribed => _observer is not null;

    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<CardRow>>> observer)
    {
        _observer = observer;
        if (replays)
            observer.OnNext([new ListOp<CardRow>.Clear()]);
        return new Unsubscribe(() => _observer = null);
    }

    public void Deliver(IReadOnlyList<ListOp<CardRow>> batch) => _observer?.OnNext(batch);

    private sealed class Unsubscribe(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }
}

/// <summary>An internal contract.</summary>
[OahuContract]
internal interface IHiddenViewModel
{
    IOahuState<int> Count { get; }

    void Increment();
}

/// <summary>The view model of <see cref="IHiddenViewModel"/>.</summary>
internal sealed class HiddenViewModel : IHiddenViewModel
{
    private readonly StateSource<int> _count = new(0);

    public IOahuState<int> Count => _count;

    public void Increment() => _count.Set(_count.Current + 1);
}

/// <summary>An internal class with a contract nested in it.</summary>
internal static class HiddenPanels
{
    [OahuContract]
    internal interface IPanelViewModel
    {
        IOahuState<string> Name { get; }
    }

    internal sealed class PanelViewModel : IPanelViewModel
    {
        public IOahuState<string> Name { get; } = new StateSource<string>("panel");
    }
}

/// <summary>A screen whose record and union case each have a second constructor of the same parameter names.</summary>
[OahuContract]
public interface IAmountsViewModel
{
    IOahuState<Amount> Total { get; }
    IOahuState<Change> Last { get; }
}

/// <summary>A record with a constructor, declared before its own, that takes its field as text.</summary>
public sealed partial record Amount
{
    public Amount(string Value)
        : this(int.Parse(Value, System.Globalization.CultureInfo.InvariantCulture))
    {
    }
}

/// <summary>The record's own declaration.</summary>
public sealed partial record Amount(int Value);

/// <summary>A union whose case has a second constructor that takes its field as text.</summary>
public abstract record Change
{
    public sealed record By(int Steps) : Change
    {
        public By(string Steps)
            : this(int.Parse(Steps, System.Globalization.CultureInfo.InvariantCulture))
        {
        }
    }
}

/// <summary>The view model of <see cref="IAmountsViewModel"/>.</summary>
public sealed class AmountsViewModel : IAmountsViewModel
{
    public IOahuState<Amount> Total { get; } = new StateSource<Amount>(new Amount("12"));
    public IOahuState<Change> Last { get; } = new StateSource<Change>(new Change.By("3"));
}
