using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Testing;

/// <summary>
/// The values of a fixed model, given inside the closure of <see cref="OahuPreviews.Fixed{TContract}"/>: a value for a
/// state or an editable with <see cref="Set{T}"/>, and the rows of a keyed list with <see cref="Rows{T}"/>.
/// </summary>
/// <remarks>
/// Each stream is selected from the model, as in <c>model =&gt; model.Title</c>, and is given once. It is used only
/// inside the closure: once <see cref="OahuPreviews.Fixed{TContract}"/> has returned the model, both methods throw.
/// </remarks>
/// <typeparam name="TContract">The contract interface.</typeparam>
public sealed class OahuFixedValues<TContract>
    where TContract : class
{
    private readonly TContract _model;
    private readonly FixedStream[] _streams;
    private bool _returned;

    internal OahuFixedValues(TContract model, FixedStream[] streams)
    {
        _model = model;
        _streams = streams;
    }

    /// <summary>Gives a state or an editable its value.</summary>
    /// <typeparam name="T">The stream's value.</typeparam>
    /// <param name="stream">Selects the state or the editable from the model, as in <c>model =&gt; model.Title</c>.</param>
    /// <param name="value">The value the stream has.</param>
    /// <returns>These values, to give the next.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="stream"/> is null; or <paramref name="value"/> is null and the stream's value is not nullable.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The selector returns something other than a state or an editable of the model it is given; or the stream was
    /// already given its value; or <paramref name="value"/> is not of the stream's type, as when
    /// <typeparamref name="T"/> is written as a type the stream's values convert to.
    /// </exception>
    /// <exception cref="InvalidOperationException">The model has been returned.</exception>
    public OahuFixedValues<TContract> Set<T>(Func<TContract, IOahuState<T>> stream, T value)
    {
        CheckNotReturned();
        ArgumentNullException.ThrowIfNull(stream);
        var found = Find(stream(_model), nameof(stream), "a state or an editable", "Title");
        if (value is null && !found.Model.Type.IsNullable)
            throw new ArgumentNullException(nameof(value), $"Stream {found.Model.Name}'s value is not nullable.");
        if (!found.Takes(value))
        {
            throw new ArgumentException(
                $"Stream {found.Model.Name}'s value is a '{found.Value}', and the value given is a '{value!.GetType()}'.",
                nameof(value));
        }

        found.Give(value);
        found.Given = true;
        return this;
    }

    /// <summary>Gives a keyed list its rows.</summary>
    /// <typeparam name="T">The list's row.</typeparam>
    /// <param name="list">Selects the keyed list from the model, as in <c>model =&gt; model.Tasks</c>.</param>
    /// <param name="rows">
    /// The rows the list has, in order. They are read once, here. While they are read the list counts as given, so
    /// code they run that gives it again is refused, and if reading them throws, the list can still be given.
    /// </param>
    /// <returns>These values, to give the next.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> or <paramref name="rows"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The selector returns something other than a keyed list of the model it is given; or the list was already given
    /// its rows; or a row is not valid, as <see cref="KeyedListSource{T}.Reconcile"/> says: a row is null, a row's key
    /// is null or holds U+0000 or a lone surrogate, or two rows have one key.
    /// </exception>
    /// <exception cref="InvalidOperationException">The model has been returned.</exception>
    public OahuFixedValues<TContract> Rows<T>(Func<TContract, IOahuKeyedList<T>> list, IEnumerable<T> rows)
        where T : IOahuKeyed
    {
        CheckNotReturned();
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(rows);
        var found = Find(list(_model), nameof(list), "a keyed list", "Tasks");

        // Given from here, before the rows are read: reading them runs the caller's code, and a call from it that gave
        // this list would otherwise be replaced by this one without a word.
        found.Given = true;
        try
        {
            ((FixedRows<T>)found).Give(rows);
        }
        catch
        {
            found.Given = false;
            throw;
        }

        return this;
    }

    /// <summary>Ends the giving: from here both methods throw. Returns the streams that still need a value.</summary>
    internal IEnumerable<FixedStream> Return()
    {
        _returned = true;
        return _streams.Where(stream => stream.NeedsValue && !stream.Given);
    }

    private void CheckNotReturned()
    {
        if (_returned)
        {
            throw new InvalidOperationException(
                "The fixed model has been returned, and its values are given only inside the closure of Fixed.");
        }
    }

    private FixedStream Find(object? selected, string parameter, string kind, string example)
    {
        var found = selected is null ? null : Array.Find(_streams, stream => ReferenceEquals(stream.Source, selected));
        if (found is null)
        {
            throw new ArgumentException(
                $"The selector must return {kind} of the model it is given, as in model => model.{example}.", parameter);
        }

        if (found.Given)
            throw new ArgumentException($"Stream {found.Model.Name} was already given.", parameter);

        return found;
    }
}

/// <summary>
/// A stream of a fixed model, with the source the model's property returns. A source is made with what the stream is
/// given, and never changed, so it is bound to no loop until a screen subscribes to it, and holds the value as given: a
/// source's Set leaves out a value equal to the one it has, as negative zero is to zero, and binds the source to the
/// loop of the thread that calls it.
/// </summary>
internal abstract class FixedStream(StreamModel model)
{
    public StreamModel Model { get; } = model;

    /// <summary>
    /// The source: what the contract's property returns, and what a selector selects. Until the stream is given a
    /// value it is a source of the default, and then another, made with the value.
    /// </summary>
    public abstract object Source { get; }

    /// <summary>The type of the stream's value, or of a keyed list's row.</summary>
    public abstract Type Value { get; }

    public bool Given { get; set; }

    /// <summary>
    /// Whether the stream has no value until it is given one: a state or an editable whose value is neither nullable
    /// nor a list, which are the values a generated Swift model's preview takes without a default.
    /// </summary>
    public bool NeedsValue =>
        Model.Kind is StreamKind.State or StreamKind.Editable && !Model.Type.IsNullable && Model.Type.Kind != ValueKind.List;

    /// <summary>Whether a value is one the stream holds. Null is, for a type that has it.</summary>
    public virtual bool Takes(object? value) => false;

    /// <summary>Gives a state or an editable a value it <see cref="Takes"/>.</summary>
    public virtual void Give(object? value) => throw new NotSupportedException();

    /// <summary>The stream of a contract's property, with no value given yet.</summary>
    [RequiresDynamicCode("Creates a source of a generic type made at run time.")]
    public static FixedStream Create(StreamModel model, Type value)
    {
        var stream = model.Kind switch
        {
            StreamKind.State => typeof(FixedState<>),
            StreamKind.Editable => typeof(FixedEditable<>),
            StreamKind.Events => typeof(FixedEvents<>),
            _ => typeof(FixedRows<>),
        };
        return (FixedStream)Activator.CreateInstance(stream.MakeGenericType(value), model)!;
    }
}

/// <summary>A state. Until it is given a value it holds the default: null, or the empty list.</summary>
internal sealed class FixedState<T>(StreamModel model) : FixedStream(model)
{
    private StateSource<T> _source = new(default!);

    public override object Source => _source;

    public override Type Value => typeof(T);

    public override bool Takes(object? value) => value is T || (value is null && default(T) is null);

    public override void Give(object? value) => _source = new StateSource<T>((T)value!);
}

/// <summary>An editable, which accepts each edit as proposed. Until it is given a value it holds the default.</summary>
internal sealed class FixedEditable<T>(StreamModel model) : FixedStream(model)
{
    private EditableSource<T> _source = new(default!);

    public override object Source => _source;

    public override Type Value => typeof(T);

    public override bool Takes(object? value) => value is T || (value is null && default(T) is null);

    public override void Give(object? value) => _source = new EditableSource<T>((T)value!);
}

/// <summary>Events, which never occur.</summary>
internal sealed class FixedEvents<T>(StreamModel model) : FixedStream(model)
{
    public override object Source { get; } = new EventSource<T>();

    public override Type Value => typeof(T);
}

/// <summary>A keyed list, of no rows until it is given some.</summary>
internal sealed class FixedRows<T>(StreamModel model) : FixedStream(model)
    where T : IOahuKeyed
{
    private KeyedListSource<T> _source = new();

    public override object Source => _source;

    public override Type Value => typeof(T);

    /// <summary>
    /// Gives the list its rows, read once, here. The source is one over rows that another system holds, which here
    /// never change: it reads them at each first subscription, and binds only then.
    /// </summary>
    /// <exception cref="ArgumentException">A row is not valid, as <see cref="KeyedListSource{T}.Reconcile"/> says.</exception>
    public void Give(IEnumerable<T> rows)
    {
        T[] kept = [.. rows];
        var source = KeyedListSource<T>.FromConnection(() => kept, static _ => NoChanges.Instance);

        // A source with no subscription reads its rows for Items, and checks them as Reconcile does.
        _ = source.Items;
        _source = source;
    }

    private sealed class NoChanges : IDisposable
    {
        public static readonly NoChanges Instance = new();

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// A fixed model: each stream's getter returns its source, a method does nothing, and a method that returns a
/// <see cref="Task"/> returns one already complete.
/// </summary>
[RequiresDynamicCode("Is created as a proxy of a contract interface at run time.")]
[RequiresUnreferencedCode("Is created as a proxy of a contract interface by reflection.")]
internal class FixedModelProxy : DispatchProxy
{
    internal Dictionary<MethodInfo, FixedStream> Streams { get; set; } = null!;

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        Streams.TryGetValue(targetMethod!, out var stream) ? stream.Source
        : targetMethod!.ReturnType == typeof(Task) ? Task.CompletedTask
        : null;
}
