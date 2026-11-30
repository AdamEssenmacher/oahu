namespace AdamE.Oahu;

/// <summary>A stream of a contract that carries occurrences with no current value, such as a message to show once.</summary>
/// <remarks>
/// <para>
/// These rules are requirements on every implementation. Oahu's own sources keep them, except that
/// <c>EventSource&lt;T&gt;</c> will hold occurrences for its first observer, as below; it cannot yet, and that
/// arrives in a later change. An implementation of your own, such as an adapter, must keep them all, because the
/// exporter and other observers rely on them.
/// </para>
/// <para>
/// Nothing is replayed: a new observer receives only occurrences published after it subscribed. Each occurrence is
/// delivered once to each observer it is for, if that observer is still subscribed when it is delivered. An
/// occurrence is for each observer that was subscribed when it was published. This is the rule for every
/// implementation of your own.
/// </para>
/// <para>
/// The one exception is <c>EventSource&lt;T&gt;</c>, the event source Oahu provides for a view model to publish to,
/// which the view model can make to hold the occurrences published before its first observer, the first subscription
/// that succeeds: the newest, up to its capacity. A held occurrence is for that observer only. It is delivered once,
/// in the order published, only after the source's release, which runs in a later pass of the UI thread's run loop:
/// never during <see cref="IObservable{T}.Subscribe(IObserver{T})"/>, and never in the delivery turn the exporter
/// runs before a native call returns, if that call comes before the release.
/// From the first observer's subscription until the release has run, what the source publishes waits too, for every
/// observer, and is delivered after the held occurrences. A source that holds nothing when the first observer
/// subscribes has no release and no waiting: its next occurrence is delivered as any other source's is. If the source's
/// loop stops, faults or is disposed before the release, the source drops what it holds and whatever is published to it
/// afterwards, as every source on such a loop drops its work. The option and the capacity are specified with the
/// sources.
/// </para>
/// <para>
/// Events are never merged. Two occurrences are two deliveries, even when their values are equal.
/// </para>
/// <para>
/// Observers hear of an occurrence in a later delivery turn, never during the call that published it: no observer
/// runs while that call is on the stack. A turn can run before the method that published it has finished, when that
/// method is waiting at an <see langword="await"/>.
/// </para>
/// <para>
/// Disposing a subscription stops all delivery to it at once, even later in a delivery turn that is already running,
/// and even when the observer disposes it during its own callback. Disposing it again on the UI thread does nothing.
/// </para>
/// <para>
/// A stream of events never completes and never fails: it never calls <see cref="IObserver{T}.OnCompleted"/> or
/// <see cref="IObserver{T}.OnError"/>.
/// </para>
/// <para>
/// A stream of events is used only on the UI thread: observers subscribe and dispose their subscriptions there, and
/// occurrences are delivered there. Publishing an occurrence on
/// another thread is a fault once its source is bound to a loop. Subscribing or disposing a subscription on another thread is a mistake too; whether
/// Oahu reports it as a fault is specified with the sources, so an implementation must not rely on it being allowed.
/// <see cref="EventSource{T}"/> says what Oahu's own event source does.
/// </para>
/// <para>
/// An exception thrown by an observer is a fault. <see cref="EventSource{T}"/> gives the details for Oahu's own
/// event source.
/// </para>
/// </remarks>
/// <typeparam name="T">The type of each occurrence's value: a type a contract value may have.</typeparam>
public interface IOahuEvents<out T> : IObservable<T>;
