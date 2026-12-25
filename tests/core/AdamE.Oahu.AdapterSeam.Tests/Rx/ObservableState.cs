namespace AdamE.Oahu.AdapterSeam.Tests.Rx;

/// <summary>
/// An Rx-style state adapter, as a package of its own would write it: a behavior subject seen as a state. The subject
/// tells of a change, and the state reads the value from it, so the adapter is a state made with
/// <see cref="OahuState.FromNotification{T}"/>, forwarded through <see cref="IOahuStateAdapter{T}"/> so that a derived
/// state over the adapter uses it directly. An error that ends the subject is a fault of the state's loop.
/// </summary>
public sealed class ObservableState<T> : IOahuStateAdapter<T>
{
    public ObservableState(BehaviorSubject<T> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        BackingState = OahuState.FromNotification(
            () => subject.Value,
            (signal, reportFault) => subject.Subscribe(new Signaller(signal, reportFault)));
    }

    public IOahuState<T> BackingState { get; }

    public T Current => BackingState.Current;

    public IDisposable Subscribe(IObserver<T> observer) => BackingState.Subscribe(observer);

    // The value each notification carries is not used: the state reads it when it delivers.
    private sealed class Signaller(Action signal, Action<Exception> reportFault) : IObserver<T>
    {
        public void OnNext(T value) => signal();

        public void OnCompleted()
        {
        }

        // The subject tells of no more changes, and the state would keep its value for good. On any thread.
        public void OnError(Exception error) => reportFault(error);
    }
}
