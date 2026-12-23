namespace AdamE.Oahu.Blazor.Tests;

/// <summary>
/// A hand-written state that a test makes misbehave. By default it replays 0 inside <c>Subscribe</c>, and delivers when
/// the test says so, outside the loop.
/// </summary>
internal sealed class StubState : IOahuState<int>
{
    /// <summary>Runs inside <c>Subscribe</c>, after the replay.</summary>
    internal Action<IObserver<int>>? OnSubscribe { get; init; }

    /// <summary>Runs when the handle is disposed.</summary>
    internal Action? OnUnsubscribe { get; init; }

    /// <summary>The last observer, kept even after it unsubscribed.</summary>
    internal IObserver<int>? Observer { get; private set; }

    internal int Unsubscribed { get; private set; }

    public int Current => 0;

    public IDisposable Subscribe(IObserver<int> observer)
    {
        Observer = observer;
        observer.OnNext(0);
        OnSubscribe?.Invoke(observer);
        return new Handle(this);
    }

    private sealed class Handle(StubState state) : IDisposable
    {
        public void Dispose()
        {
            state.Unsubscribed++;
            state.OnUnsubscribe?.Invoke();
        }
    }
}
