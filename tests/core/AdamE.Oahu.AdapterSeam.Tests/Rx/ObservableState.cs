namespace AdamE.Oahu.AdapterSeam.Tests.Rx;

/// <summary>
/// An Rx-style state adapter, as a package of its own would write it: a behavior subject seen as a state. The subject
/// tells of a change, and the state reads the value from it, so the adapter is a state made with
/// <see cref="OahuState.FromNotification{T}"/>, forwarded through <see cref="IOahuStateAdapter{T}"/> so that a derived
/// state over the adapter uses it directly.
/// </summary>
public sealed class ObservableState<T> : IOahuStateAdapter<T>
{
    public ObservableState(BehaviorSubject<T> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        BackingState = OahuState.FromNotification(
            () => subject.Value,
            signal => subject.Subscribe(new Signaller(signal)));
    }

    public IOahuState<T> BackingState { get; }

    public T Current => BackingState.Current;

    public IDisposable Subscribe(IObserver<T> observer) => BackingState.Subscribe(observer);

    // The value each notification carries is not used: the state reads it when it delivers.
    private sealed class Signaller(Action signal) : IObserver<T>
    {
        public void OnNext(T value) => signal();

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}
