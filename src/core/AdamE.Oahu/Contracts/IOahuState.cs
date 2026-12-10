namespace AdamE.Oahu;

/// <summary>A stream of a contract that always has a current value, such as a title or the status of a download.</summary>
/// <remarks>
/// <para>
/// The exporter and other observers rely on every implementation, including custom adapters and hand-written states,
/// to follow this state contract. Behavior specific to Oahu's built-in sources is stated where it applies.
/// </para>
/// <para>
/// <see cref="Current"/> is the value now. When the view model changes it, <see cref="Current"/> changes at once.
/// </para>
/// <para>
/// A new observer receives the current value at once, during <see cref="IObservable{T}.Subscribe"/>, before that call
/// returns. Oahu's <see cref="StateSource{T}"/> and <see cref="EditableSource{T}"/>, and a state that
/// <see cref="OahuState"/> derives, return a subscription and skip that replay permanently if the running turn on their loop has used all 1,000,000 observer deliveries or exceeded its
/// keyed-list operation limit. A new subscription after the turn replays normally.
/// Later changes reach an observer in delivery turns when the value differs from the last one it received.
/// </para>
/// <para>
/// "Differs" is C# equality: a value differs from another when <see cref="EqualityComparer{T}.Default"/> says they
/// are not equal, and an implementation compares values that way. A record compares field by field, and a list, which
/// is an <see cref="OahuList{T}"/>, compares by its items, so a value rebuilt with the same content is not delivered
/// again. A <see cref="double"/> compares as C# compares it: a NaN equals any other NaN, and 0.0 equals -0.0, so a
/// change from one to the other is not delivered, though their bytes differ. A <see cref="DateTimeOffset"/> compares
/// by instant, whatever its offset, and a string compares ordinally.
/// </para>
/// <para>
/// Observers hear of a change in a later delivery turn, never during the call that changed the value: no observer
/// runs while that call is on the stack. A turn can run before the method that made the change has finished, when
/// that method is waiting at an <see langword="await"/>.
/// So several changes before a turn can reach an observer as one value, and a change and its reversal as none.
/// </para>
/// <para>
/// Disposing a subscription stops all delivery to it at once, even later in a delivery turn that is already running,
/// and even when the observer disposes it during its own callback. Disposing it again on the UI thread does nothing.
/// </para>
/// <para>
/// A state never completes and never fails: it never calls <see cref="IObserver{T}.OnCompleted"/> or
/// <see cref="IObserver{T}.OnError"/>.
/// </para>
/// <para>
/// Observers subscribe, receive values and dispose their subscriptions on the UI thread. Read <see cref="Current"/>
/// there for a live view model. Before handoff, a worker with exclusive access may evaluate an unbound graph built
/// with <see cref="OahuState"/>. Finish accessing the graph before publishing it to the UI through synchronization.
/// Once the derived state or any built-in input binds to a loop, read the graph on its owning thread. Custom inputs
/// retain the thread rules of their own getters.
/// </para>
/// <para>
/// Once a state's source binds to a loop, changing its value on another thread is a fault. This rule applies
/// to custom implementations too. <see cref="StateSource{T}"/> binds on its first subscription or change on a
/// thread with a loop. Before binding, it accepts a change on a thread with no loop.
/// </para>
/// <para>
/// An exception thrown by an observer is a fault. <see cref="StateSource{T}"/> gives the details for Oahu's own state.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of the value: a type a contract value may have.</typeparam>
public interface IOahuState<out T> : IObservable<T>
{
    /// <summary>The value now.</summary>
    /// <remarks>It changes as soon as the view model changes the value, before any observer hears of the change.</remarks>
    T Current { get; }
}
