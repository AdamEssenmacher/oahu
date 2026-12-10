using System.Diagnostics.CodeAnalysis;

namespace AdamE.Oahu;

/// <summary>A state that exposes the state it forwards to for use in derived graphs.</summary>
/// <remarks>
/// Implement this interface when reading or subscribing to the backing state directly is equivalent to reading or
/// subscribing to the adapter. A derived graph uses the backing state for its value, change notifications, version
/// and depth when a single observable view is compatible with the input type. If several views are compatible,
/// the graph reads and subscribes through the supplied state interface as it would for an ordinary custom input.
/// An adapter that transforms a value can expose a derived state that performs the transformation.
/// </remarks>
/// <typeparam name="T">The type of the state's value.</typeparam>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)]
public interface IOahuStateAdapter<out T> : IOahuState<T>
{
    /// <summary>The state that supplies this adapter's value and changes.</summary>
    /// <remarks>
    /// Return the same instance throughout the adapter's lifetime. When constructing a derived state, Oahu follows
    /// up to 256 adapters for each input. If a backing state it follows is missing, forms a cycle, or requires
    /// following another adapter beyond that limit, construction throws <see cref="InvalidOperationException"/>.
    /// </remarks>
    IOahuState<T> BackingState { get; }

    // A nonvirtual helper keeps the adapter interface implementable by generated proxies.
    internal sealed IStateBacking<T> CaptureBacking() => new StateBacking<T>(
        BackingState ?? throw new InvalidOperationException("A state adapter must have a backing state."));
}
