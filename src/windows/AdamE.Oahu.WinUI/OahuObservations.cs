using AdamE.Oahu.WinUI;

namespace AdamE.Oahu;

/// <summary>Observes a fixed set of sources for one attachment of a WinUI view.</summary>
/// <remarks>
/// Attach and dispose on the UI thread. Dispose before releasing the view's lease or attaching a
/// replacement model. A group owns only its subscriptions. A view can have several independent groups.
/// </remarks>
public sealed class OahuObservations : IDisposable
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly List<IDisposable> _subscriptions = [];
    private Action? _refresh;
    private bool _attaching = true;
    private bool _pending;

    private OahuObservations(Action refresh) => _refresh = refresh;

    /// <summary>Subscribes, then refreshes the view once before returning.</summary>
    /// <param name="refresh">Reads the current state and rows, for example with <c>Bindings.Update</c>.</param>
    /// <param name="observe">Calls Observe synchronously for each source the view uses.</param>
    /// <remarks>
    /// Synchronous replays during setup share one initial refresh. Subsequent changes delivered in the
    /// same WinUI host turn share a refresh at its end. A source delivering outside a host turn refreshes
    /// immediately. Events invoke their own callbacks and do not request a refresh. Use synchronous
    /// callbacks. If setup or the initial refresh throws, the group unsubscribes and the caller gets the
    /// exception. A throw during delivery or its final refresh is fatal to the Windows host.
    /// </remarks>
    public static OahuObservations Attach(Action refresh, Action<OahuObservations> observe)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(observe);
        var group = new OahuObservations(refresh);
        try
        {
            observe(group);
            group._attaching = false;
            group._refresh?.Invoke();
            return group;
        }
        catch (Exception failure)
        {
            try { group.Dispose(); }
            catch (AggregateException cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    /// <summary>Refresh when a state or editable changes. Call during attachment.</summary>
    public void Observe<T>(IOahuState<T> state) => Subscribe(state, _ => Changed());

    /// <summary>Refresh from the current rows when a batch arrives. Call during attachment.</summary>
    public void Observe<T>(IOahuKeyedList<T> list) where T : IOahuKeyed => Subscribe(list, _ => Changed());

    /// <summary>Run a synchronous handler for every occurrence in delivery order. Call during attachment.</summary>
    public void Observe<T>(IOahuEvents<T> events, Action<T> onEvent)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        Subscribe(events, onEvent);
    }

    private void Subscribe<T>(IObservable<T> source, Action<T> receive)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_refresh == null, this);
        if (!_attaching) throw new InvalidOperationException("Observe sources inside the Attach callback.");
        var subscription = source.Subscribe(new Observer<T>(receive));
        // A custom source may close the view during Subscribe.
        if (_refresh == null) subscription.Dispose();
        else _subscriptions.Add(subscription);
    }

    private void Changed()
    {
        if (_attaching || _pending || _refresh == null) return;
        _pending = true;
        WinUIThreadHost.AfterDelivery(Refresh);
    }

    private void Refresh()
    {
        _pending = false;
        _refresh?.Invoke();
    }

    private void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("Use observations on the UI thread that attached them.");
    }

    /// <summary>Stop observing immediately, including a refresh waiting for the end of this turn.</summary>
    public void Dispose()
    {
        CheckThread();
        if (_refresh == null) return;
        _refresh = null;
        List<Exception>? errors = null;
        foreach (var subscription in _subscriptions)
        {
            try { subscription.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        _subscriptions.Clear();
        if (errors != null) throw new AggregateException(errors);
    }

    private sealed class Observer<T>(Action<T> receive) : IObserver<T>
    {
        public void OnNext(T value) => receive(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}
