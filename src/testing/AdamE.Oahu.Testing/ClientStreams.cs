using System.Collections.Immutable;
using System.Globalization;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A stream as the native side holds it: what crossed, decoded, in order. It takes no observers, is no source of the
/// core's and binds to no loop.
/// </summary>
internal abstract class ClientStream(TestConnection connection, StreamBinding binding)
{
    public TestConnection Connection => connection;

    protected StreamBinding Binding => binding;

    /// <summary>
    /// Decodes a message as it arrives and applies it, or returns why it is refused, and then applies nothing.
    /// <paramref name="first"/> is whether it is the stream's first message, its replay.
    /// </summary>
    public abstract string? Receive(ReadOnlySpan<byte> message, bool first);

    protected NotSupportedException NoObservers() => new(
        $"A test screen's stream {Binding.Model.Name} takes no observers. Read what crossed with " +
        $"screen.Received(model => model.{Binding.Model.Name}), or subscribe to the view model's own stream for a callback.");
}

/// <summary>What crossed on a stream, in order.</summary>
internal interface IReceived<out T>
{
    IReadOnlyList<T> Received();
}

/// <summary>A stream whose messages are values of <typeparamref name="T"/>, each kept as it crossed.</summary>
internal abstract class ClientStream<T>(TestConnection connection, StreamBinding binding)
    : ClientStream(connection, binding), IReceived<T>
{
    private readonly List<T> _received = [];

    public IReadOnlyList<T> Received() => [.. _received];

    public IDisposable Subscribe(IObserver<T> observer) => throw NoObservers();

    protected void Add(T value) => _received.Add(value);
}

/// <summary>A state: every value that crossed, and the last as <see cref="Current"/>.</summary>
internal class ClientState<T>(TestConnection connection, StreamBinding binding)
    : ClientStream<T>(connection, binding), IOahuState<T>
{
    public T Current { get; private set; } = default!;

    public override string? Receive(ReadOnlySpan<byte> message, bool first)
    {
        Current = (T)Binding.Codec.ReadMessage(message)!;
        Add(Current);
        return null;
    }
}

/// <summary>An editable: a state whose edit runs the edit member, which returns once the settled value has crossed.</summary>
internal sealed class ClientEditable<T>(TestConnection connection, StreamBinding binding)
    : ClientState<T>(connection, binding), IOahuEditable<T>
{
    public void Edit(T value) => Connection.Call(Binding.EditMember!.Value, value, default);
}

/// <summary>Events: each occurrence that crossed. Nothing is replayed.</summary>
internal sealed class ClientEvents<T>(TestConnection connection, StreamBinding binding)
    : ClientStream<T>(connection, binding), IOahuEvents<T>
{
    public override string? Receive(ReadOnlySpan<byte> message, bool first)
    {
        Add((T)Binding.Codec.ReadMessage(message)!);
        return null;
    }
}

/// <summary>
/// A keyed list: every batch that crossed, and the rows after the last. A batch is checked against the rows as it
/// arrives, and refused whole if one of its operations breaks a rule.
/// </summary>
internal sealed class ClientKeyedList<T>(TestConnection connection, StreamBinding binding)
    : ClientStream<IReadOnlyList<ListOp<T>>>(connection, binding), IOahuKeyedList<T>
    where T : IOahuKeyed
{
    private ImmutableList<T> _rows = [];
    private ImmutableHashSet<string> _keys = ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    public IReadOnlyList<T> Items => _rows;

    public override string? Receive(ReadOnlySpan<byte> message, bool first)
    {
        var batch = (IReadOnlyList<ListOp<T>>)Binding.Codec.ReadMessage(message)!;
        var rows = _rows.ToBuilder();
        var keys = _keys.ToBuilder();
        for (var position = 0; position < batch.Count; position++)
        {
            var operation = batch[position];
            var why = first ? ReplayFault(operation, position) : null;
            why ??= KeyedListBatchRules.Apply(operation, rows, keys);
            if (why is not null)
            {
                return string.Create(CultureInfo.InvariantCulture,
                    $"Stream {Binding.Model.Number}, {Binding.Model.Name}: the batch is not valid at the operation at " +
                    $"position {position}, where the list has {rows.Count} rows: {why}. None of it is applied.");
            }
        }

        _rows = rows.ToImmutable();
        _keys = keys.ToImmutable();
        Add(batch);
        return null;
    }

    // A replay is a clear, then an insert at each next index.
    private static string? ReplayFault(ListOp<T> operation, int position) =>
        position == 0
            ? operation is ListOp<T>.Clear ? null : "a replay starts with a clear"
            : operation is ListOp<T>.Insert insert && insert.Index == position - 1
                ? null
                : "a replay is a clear, then an insert of each row at the end";
}
