namespace AdamE.Oahu.AdapterSeam.Tests.Rx;

/// <summary>
/// A stand-in for an Rx behavior subject: it holds a value, gives it to each new observer as it subscribes, and gives
/// each later value, or the error that ends it, to every observer, on the thread that sends it. Once it has ended, it
/// takes no more values, and gives the error to each new observer in place of the value. No package is needed for the
/// shape of the seam.
/// </summary>
public sealed class BehaviorSubject<T>(T value) : IObservable<T>
{
    private readonly Lock _gate = new();
    private readonly List<IObserver<T>> _observers = [];

    // The error that ended the subject, or null while it has not ended.
    private Exception? _error;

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
            if (_error is not null)
                return;

            Value = value;
            observers = [.. _observers];
        }

        foreach (var observer in observers)
            observer.OnNext(value);
    }

    /// <summary>
    /// Ends the subject with an error, which each observer receives as its last call, and each later observer as its
    /// only call. Once ended, it does nothing.
    /// </summary>
    public void OnError(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        IObserver<T>[] observers;
        lock (_gate)
        {
            if (_error is not null)
                return;

            _error = error;
            observers = [.. _observers];
            _observers.Clear();
        }

        foreach (var observer in observers)
            observer.OnError(error);
    }

    public IDisposable Subscribe(IObserver<T> observer)
    {
        Exception? error;
        T value;
        lock (_gate)
        {
            error = _error;
            value = Value;
            if (error is null)
                _observers.Add(observer);
        }

        // An observer of a subject that has ended is not kept: disposing what it is given removes nothing.
        if (error is null)
            observer.OnNext(value);
        else
            observer.OnError(error);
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
