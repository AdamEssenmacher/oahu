namespace AdamE.Oahu.AdapterSeam.Tests.Rx;

/// <summary>
/// A stand-in for an Rx behavior subject: it holds a value, gives it to each new observer as it subscribes, and gives
/// each later value, or the error that ends it, to every observer, on the thread that sends it. No package is needed
/// for the shape of the seam.
/// </summary>
public sealed class BehaviorSubject<T>(T value) : IObservable<T>
{
    private readonly Lock _gate = new();
    private readonly List<IObserver<T>> _observers = [];

    public T Value { get; private set; } = value;

    /// <summary>How many observers are subscribed now.</summary>
    public int ObserverCount
    {
        get
        {
            lock (_gate)
                return _observers.Count;
        }
    }

    public void OnNext(T value)
    {
        IObserver<T>[] observers;
        lock (_gate)
        {
            Value = value;
            observers = [.. _observers];
        }

        foreach (var observer in observers)
            observer.OnNext(value);
    }

    /// <summary>Ends the subject with an error, which each observer receives as its last call.</summary>
    public void OnError(Exception error)
    {
        IObserver<T>[] observers;
        lock (_gate)
        {
            observers = [.. _observers];
            _observers.Clear();
        }

        foreach (var observer in observers)
            observer.OnError(error);
    }

    public IDisposable Subscribe(IObserver<T> observer)
    {
        lock (_gate)
            _observers.Add(observer);
        observer.OnNext(Value);
        return new Unsubscriber(this, observer);
    }

    private sealed class Unsubscriber(BehaviorSubject<T> subject, IObserver<T> observer) : IDisposable
    {
        public void Dispose()
        {
            lock (subject._gate)
                subject._observers.Remove(observer);
        }
    }
}
