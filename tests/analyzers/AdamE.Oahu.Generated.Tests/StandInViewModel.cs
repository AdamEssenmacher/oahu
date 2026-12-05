using System.Reflection;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A view model of any contract, made for a test. An events stream is an <see cref="EventSource{T}"/> and a keyed list
/// is a <see cref="Batches{T}"/>, each made when first asked for and kept. A method records the value it was called
/// with. A state has no stand-in, because nothing here knows a first value for it.
/// </summary>
internal class StandInViewModel : DispatchProxy
{
    private readonly Dictionary<string, object> _streams = new(StringComparer.Ordinal);

    /// <summary>The methods called, in order, each with its value, or null for a method that takes none.</summary>
    public List<(string Method, object? Value)> Calls { get; } = [];

    /// <summary>Makes a view model of a contract, and gives it as its contract and as this class.</summary>
    public static (object ViewModel, StandInViewModel StandIn) Of(Type contract)
    {
        var viewModel = Create(contract, typeof(StandInViewModel));
        return (viewModel, (StandInViewModel)viewModel);
    }

    /// <summary>The source behind a stream of the contract.</summary>
    public object Stream(PropertyInfo stream)
    {
        if (_streams.TryGetValue(stream.Name, out var source))
            return source;

        var kind = stream.PropertyType.GetGenericTypeDefinition();
        var value = stream.PropertyType.GetGenericArguments()[0];
        source = kind == typeof(IOahuEvents<>) ? Activator.CreateInstance(typeof(EventSource<>).MakeGenericType(value))!
            : kind == typeof(IOahuKeyedList<>) ? Activator.CreateInstance(typeof(Batches<>).MakeGenericType(value))!
            : throw new NotSupportedException($"The stream {stream.Name} is a state, which has no stand-in.");
        _streams.Add(stream.Name, source);
        return source;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.IsSpecialName)
            return Stream(targetMethod.DeclaringType!.GetProperty(targetMethod.Name["get_".Length..])!);

        var values = (args ?? []).Where(argument => argument is not CancellationToken).ToArray();
        Calls.Add((targetMethod.Name, values.Length == 0 ? null : values[0]));
        return targetMethod.ReturnType == typeof(Task) ? Task.CompletedTask : null;
    }
}

/// <summary>A keyed list that delivers the batches a test hands it, whatever they hold.</summary>
internal sealed class Batches<T> : IOahuKeyedList<T>
    where T : IOahuKeyed
{
    private IObserver<IReadOnlyList<ListOp<T>>>? _observer;

    /// <inheritdoc />
    public IReadOnlyList<T> Items => [];

    /// <inheritdoc />
    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<T>>> observer)
    {
        _observer = observer;
        return new Subscription(this);
    }

    /// <summary>Delivers a batch to the observer.</summary>
    public void Publish(IReadOnlyList<ListOp<T>> batch) => _observer?.OnNext(batch);

    private sealed class Subscription(Batches<T> list) : IDisposable
    {
        public void Dispose() => list._observer = null;
    }
}
