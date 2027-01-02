using AdamE.Oahu;

namespace Probes;

/// <summary>
/// The screen the page's probes work: a state a method changes, a method whose task ends later, and a child screen
/// whose mount ID is a value of this one.
/// </summary>
[OahuContract]
public interface IProbeViewModel
{
    IOahuState<int> Count { get; }

    /// <summary>The mount ID of the child screen, or 0 while there is none.</summary>
    IOahuState<long> Child { get; }

    void Increment();

    /// <summary>Waits, then adds to the count. Cancelled, it ends without adding.</summary>
    Task Work(int milliseconds, CancellationToken cancellation);

    void OpenChild();

    void CloseChild();

    /// <summary>Raises a fault inside the call: an observer throws in the delivery the call ends with.</summary>
    void Break();
}

/// <summary>A contract the page has a model of that was generated from another version: its hash is another.</summary>
[OahuContract]
public interface IStaleViewModel
{
    IOahuState<int> Value { get; }
}

/// <summary>A contract the page has no model of.</summary>
[OahuContract]
public interface IAbsentViewModel
{
    IOahuState<int> Value { get; }
}
