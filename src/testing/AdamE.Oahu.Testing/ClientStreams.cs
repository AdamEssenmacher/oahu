using System.Collections.Immutable;
using System.Globalization;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A stream as the native side holds it: what crossed, decoded, and the test's observers of it. It is no source of the
/// core's and binds to no loop.
/// </summary>
internal abstract class ClientStream(TestConnection connection, StreamBinding binding)
{
    protected TestConnection Connection => connection;

    protected StreamBinding Binding => binding;

    /// <summary>
    /// Decodes a message as it arrives, and returns how to apply it, or why it is refused. <paramref name="first"/> is
    /// whether it is the stream's first message, its replay.
    /// </summary>
    public abstract (Action? Apply, string? Refused) Decode(ReadOnlySpan<byte> message, bool first);

    /// <summary>Ends every observer, as the screen closes.</summary>
    public abstract void End();
}

/// <summary>The observers of a stream, called in the order they subscribed.</summary>
internal sealed class Observers<T>
{
    private readonly List<IObserver<T>> _observers = [];

    public bool Ended { get; private set; }

    public IDisposable Add(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        if (Ended)
        {
            observer.OnCompleted();
            return Unsubscriber.None;
        }

        _observers.Add(observer);
        return new Unsubscriber(() => _observers.Remove(observer));
    }

    // A snapshot: an observer may subscribe or unsubscribe as it is called.
    public void Next(T value)
    {
        foreach (var observer in _observers.ToArray())
            observer.OnNext(value);
    }

    public void End()
    {
        Ended = true;
        var ended = _observers.ToArray();
        _observers.Clear();
        foreach (var observer in ended)
            observer.OnCompleted();
    }

    private sealed class Unsubscriber(Action? unsubscribe) : IDisposable
    {
        public static Unsubscriber None { get; } = new(null);

        public void Dispose()
        {
            unsubscribe?.Invoke();
            unsubscribe = null;
        }
    }
}

/// <summary>A state: the value that crossed last, given to each new observer first.</summary>
internal class ClientState<T>(TestConnection connection, StreamBinding binding)
    : ClientStream(connection, binding), IOahuState<T>
{
    private readonly Observers<T> _observers = new();

    public T Current { get; private set; } = default!;

    public IDisposable Subscribe(IObserver<T> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        observer.OnNext(Current);
        return _observers.Add(observer);
    }

    public override (Action?, string?) Decode(ReadOnlySpan<byte> message, bool first)
    {
        var value = (T)Binding.Codec.ReadMessage(message)!;
        return (() =>
        {
            Current = value;
            _observers.Next(value);
        }, null);
    }

    public override void End() => _observers.End();
}

/// <summary>An editable: a state whose edit runs the edit member, which returns once the settled value has crossed.</summary>
internal sealed class ClientEditable<T>(TestConnection connection, StreamBinding binding)
    : ClientState<T>(connection, binding), IOahuEditable<T>
{
    public void Edit(T value) => Connection.Call(Binding.EditMember!.Value, value, default);
}

/// <summary>Events: each occurrence that crosses goes to the observers subscribed then. Nothing is replayed.</summary>
internal sealed class ClientEvents<T>(TestConnection connection, StreamBinding binding)
    : ClientStream(connection, binding), IOahuEvents<T>
{
    private readonly Observers<T> _observers = new();

    public IDisposable Subscribe(IObserver<T> observer) => _observers.Add(observer);

    public override (Action?, string?) Decode(ReadOnlySpan<byte> message, bool first)
    {
        var value = (T)Binding.Codec.ReadMessage(message)!;
        return (() => _observers.Next(value), null);
    }

    public override void End() => _observers.End();
}

/// <summary>
/// A keyed list: the rows after each whole batch. A batch is checked as it arrives, against the rows the batches before
/// it leave, and refused whole if one of its operations breaks a rule.
/// </summary>
internal sealed class ClientKeyedList<T>(TestConnection connection, StreamBinding binding)
    : ClientStream(connection, binding), IOahuKeyedList<T>
    where T : IOahuKeyed
{
    private readonly Observers<IReadOnlyList<ListOp<T>>> _observers = new();

    // The rows once every batch that has arrived is applied, which the next batch is checked against.
    private ImmutableList<T> _arrived = [];
    private ImmutableHashSet<string> _arrivedKeys = ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    private ImmutableList<T> _rows = [];

    public IReadOnlyList<T> Items => _rows;

    // A new observer is given the rows as a replay is: a clear, then an insert of each row at the end.
    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<T>>> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        observer.OnNext([new ListOp<T>.Clear(), .. _rows.Select((row, index) => new ListOp<T>.Insert(index, row))]);
        return _observers.Add(observer);
    }

    public override (Action?, string?) Decode(ReadOnlySpan<byte> message, bool first)
    {
        var batch = (IReadOnlyList<ListOp<T>>)Binding.Codec.ReadMessage(message)!;
        var rows = _arrived.ToBuilder();
        var keys = _arrivedKeys.ToBuilder();
        for (var position = 0; position < batch.Count; position++)
        {
            var operation = batch[position];
            var why = first ? ReplayFault(operation, position) : null;
            why ??= KeyedListBatchRules.Apply(operation, rows, keys);
            if (why is not null)
            {
                return (null, string.Create(CultureInfo.InvariantCulture,
                    $"Stream {Binding.Model.Number}, {Binding.Model.Name}: the batch is not valid at the operation at " +
                    $"position {position}, where the list has {rows.Count} rows: {why}. None of it is applied."));
            }
        }

        var after = rows.ToImmutable();
        _arrived = after;
        _arrivedKeys = keys.ToImmutable();
        return (() =>
        {
            _rows = after;
            _observers.Next(batch);
        }, null);
    }

    public override void End() => _observers.End();

    // A replay is a clear, then an insert at each next index.
    private static string? ReplayFault(ListOp<T> operation, int position) =>
        position == 0
            ? operation is ListOp<T>.Clear ? null : "a replay starts with a clear"
            : operation is ListOp<T>.Insert insert && insert.Index == position - 1
                ? null
                : "a replay is a clear, then an insert of each row at the end";
}
