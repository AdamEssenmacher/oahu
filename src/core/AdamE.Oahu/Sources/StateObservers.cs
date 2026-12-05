using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// The observers of a state, and what a state does for them: the replay at a subscribe, and a delivery that gives a
/// value to each observer whose last value differs. Shared by the state source and the derived state, so that both
/// keep the same rules. The loop's thread only.
/// </summary>
/// <param name="disposedOffThreadMessage">The fault message for a subscription disposed off the loop's thread.</param>
/// <param name="releasing">The derived state these are the observers of, or null for a source.</param>
/// <param name="takeInputsIfUnused">
/// For a derived state: called on the loop's thread after an observer is detached and <see cref="Live"/> is updated,
/// also when <see cref="Add"/> takes back a subscription because its replay threw. It returns the state's inputs to
/// release if nothing uses the state any more, and null otherwise. It runs none of the app's code. During
/// <see cref="Deliver"/>, the detached subscription stays in the list until delivery ends.
/// </param>
internal sealed class StateObservers<T>(
    string disposedOffThreadMessage,
    IOahuReleasing? releasing = null,
    Func<IDisposable?[]?>? takeInputsIfUnused = null)
{
    // In the order subscribed. A subscription disposed during a delivery stays here, marked, until the delivery ends,
    // so that the delivery's indexes hold.
    private readonly List<Subscription> _subscriptions = [];
    private bool _delivering;
    private bool _disposedWhileDelivering;

    /// <summary>The number of observers that have not disposed their subscriptions.</summary>
    public int Live { get; private set; }

    /// <summary>
    /// Subscribes <paramref name="observer"/> and replays <paramref name="value"/> to it, if the turn running has a
    /// delivery left. What the observer throws is a fault, and is not thrown. If the replay throws all the same,
    /// nothing stays subscribed.
    /// </summary>
    public IDisposable Add(OahuLoop loop, IObserver<T> observer, T value)
    {
        // Added before the replay, so that a change from inside the replay is delivered to this observer later.
        var subscription = new Subscription(this, loop, observer, value);
        _subscriptions.Add(subscription);
        Live++;
        try
        {
            SourceLoop.Deliver(loop, observer, value);
        }
        catch
        {
            // Only the fault for the turn's delivery limit can throw here, before it is raised: the loop records its
            // stack trace first, which needs memory and, on CoreCLR, reads the UI culture, which is the app's code.
            // The caller gets no subscription to dispose then, so none may stay.
            subscription.DetachAndRelease();
            throw;
        }

        return subscription;
    }

    /// <summary>Delivers <paramref name="value"/> to each observer that last received a different one.</summary>
    public void Deliver(OahuLoop loop, T value)
    {
        // Only the observers subscribed when the delivery starts: one that subscribes during it received the current
        // value during its subscribe, and must not receive an older one now.
        var count = _subscriptions.Count;
        _delivering = true;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var subscription = _subscriptions[i];
                if (subscription.Observer is not null)
                {
                    DeliverIfDifferent(loop, subscription, value);
                    if (loop.DeliveryLimitExceeded)
                        return;
                }
            }
        }
        finally
        {
            _delivering = false;
            if (_disposedWhileDelivering)
            {
                _disposedWhileDelivering = false;
                _subscriptions.RemoveAll(static subscription => subscription.Observer is null);
            }
        }
    }

    // As SourceLoop.Deliver, when the value differs from the last one the observer received. A value's Equals that
    // throws is a fault for this observer in the same way, and its last value stays as it was: it did not receive this
    // one.
    private static void DeliverIfDifferent(OahuLoop loop, Subscription subscription, T value)
    {
        try
        {
            if (EqualityComparer<T>.Default.Equals(subscription.Last, value))
                return;
        }
        catch (Exception fault)
        {
            loop.RaiseFault(fault);
            return;
        }

        // Equals runs user code and may have disposed this subscription.
        if (subscription.Observer is { } observer)
        {
            subscription.Last = value;
            SourceLoop.Deliver(loop, observer, value);
        }
    }

    // Returns the inputs of the derived state these are the observers of, if that left it unused.
    private IDisposable?[]? Remove(Subscription subscription)
    {
        Live--;
        if (_delivering)
            _disposedWhileDelivering = true;
        else
            _subscriptions.Remove(subscription);
        return takeInputsIfUnused?.Invoke();
    }

    // An IOahuWatching, as a watch is: a state that is not Oahu's own may hand this subscription on as its own, and a
    // derived state over it then releases this, and through it the state it is a subscription to.
    private sealed class Subscription(StateObservers<T> owner, OahuLoop loop, IObserver<T> observer, T last)
        : IOahuWatching
    {
        // Null once disposed, so that the state holds the observer no longer.
        public IObserver<T>? Observer { get; private set; } = observer;

        // The last value this observer received.
        public T Last { get; set; } = last;

        public void Dispose()
        {
            Release(out var next, out var nextInputs);
            if (next is not null)
                StateWatch.Release(next, nextInputs!);
        }

        public void Release(out IOahuReleasing? next, out IDisposable?[]? nextInputs)
        {
            next = null;
            nextInputs = null;
            loop.CheckThread(owner.DisposedOffThreadMessage);
            Detach(out next, out nextInputs);
        }

        // The loop's thread only. With no thread check: the caller is on the loop's thread by its own rules.
        public void DetachAndRelease()
        {
            Detach(out var next, out var nextInputs);
            if (next is not null)
                StateWatch.Release(next, nextInputs!);
        }

        private void Detach(out IOahuReleasing? next, out IDisposable?[]? nextInputs)
        {
            next = null;
            nextInputs = null;
            if (Observer is null)
                return;

            Observer = null;
            Last = default!;
            nextInputs = owner.Remove(this);
            if (nextInputs is not null)
                next = owner.Releasing;
        }
    }

    private string DisposedOffThreadMessage => disposedOffThreadMessage;

    private IOahuReleasing? Releasing => releasing;
}
