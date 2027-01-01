using AdamE.Oahu.TerminalGui;

namespace AdamE.Oahu;

/// <summary>Observes a fixed set of sources for one attachment of a Terminal.Gui view.</summary>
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
    /// <param name="refresh">
    /// Reads the current state and rows and sets them on the views, such as a label's <c>Text</c>. A view whose
    /// property changes asks Terminal.Gui to draw it again.
    /// </param>
    /// <param name="observe">Calls Observe synchronously for each source the view uses.</param>
    /// <remarks>
    /// <para>
    /// Synchronous replays during setup share one initial refresh. Subsequent changes delivered by one callback of
    /// the host's queue, such as one turn of the loop, share a refresh when it returns. A source delivering outside
    /// the host's queue refreshes immediately. Use synchronous callbacks. If setup or the initial refresh throws, the
    /// group unsubscribes and the caller gets the exception. A throw during delivery, in an event's handler or in a
    /// refresh is a fault, which ends the process.
    /// </para>
    /// <para>
    /// An event's handler runs once for each occurrence, in order, and requests no refresh. It runs when the
    /// callback that delivered the occurrence has returned, before the refreshes of that callback, so the loop is
    /// outside its turn: the handler can show a dialog with <c>app.Run</c>, and the dialog's views and the views
    /// behind it follow the view model while it is open. A state the handler changes is delivered in the next pass.
    /// </para>
    /// <para>
    /// An observer the app subscribes itself, without a group, runs inside the loop's turn. The loop delivers
    /// nothing more until that observer returns, so do not run a dialog from one: its views would show no change
    /// until it closed. The same holds for the handlers of a list view's or a text field's own events that are
    /// raised as <see cref="OahuListSource{T}"/> applies a batch or <see cref="OahuTextField"/> shows a value.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">Either callback is null.</exception>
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
            try
            {
                group.Dispose();
            }
            catch (AggregateException cleanup)
            {
                throw new AggregateException(failure, cleanup);
            }
            throw;
        }
    }

    /// <summary>Refresh when a state or editable changes. Call during attachment.</summary>
    public void Observe<T>(IOahuState<T> state) => Subscribe(state, _ => Changed());

    /// <summary>Refresh from the current rows when a batch arrives. Call during attachment.</summary>
    public void Observe<T>(IOahuKeyedList<T> list) where T : IOahuKeyed => Subscribe(list, _ => Changed());

    /// <summary>
    /// Run a synchronous handler for every occurrence in delivery order, when the delivery has returned. Call during
    /// attachment.
    /// </summary>
    public void Observe<T>(IOahuEvents<T> events, Action<T> onEvent)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        Subscribe(events, occurrence => TerminalGuiThreadHost.HandleAfterDelivery(() =>
        {
            // The group can be disposed between the delivery and its end, by an earlier occurrence's handler.
            if (_refresh != null)
                onEvent(occurrence);
        }));
    }

    private void Subscribe<T>(IObservable<T> source, Action<T> receive)
    {
        CheckThread();
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_refresh == null, this);
        if (!_attaching)
            throw new InvalidOperationException("Observe sources inside the Attach callback.");
        var subscription = source.Subscribe(new Observer<T>(receive));
        // A custom source may close the view during Subscribe.
        if (_refresh == null)
            subscription.Dispose();
        else
            _subscriptions.Add(subscription);
    }

    private void Changed()
    {
        if (_attaching || _pending || _refresh == null)
            return;
        _pending = true;
        TerminalGuiThreadHost.AfterDelivery(Refresh);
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

    /// <summary>Stop observing immediately, including a refresh waiting for the end of this delivery.</summary>
    /// <exception cref="InvalidOperationException">The call is not on the thread that attached the group.</exception>
    /// <exception cref="AggregateException">One or more subscriptions threw as they were disposed.</exception>
    public void Dispose()
    {
        CheckThread();
        if (_refresh == null)
            return;
        _refresh = null;
        List<Exception>? errors = null;
        foreach (var subscription in _subscriptions)
        {
            try
            {
                subscription.Dispose();
            }
            catch (Exception error)
            {
                (errors ??= []).Add(error);
            }
        }
        _subscriptions.Clear();
        if (errors != null)
            throw new AggregateException(errors);
    }

    private sealed class Observer<T>(Action<T> receive) : IObserver<T>
    {
        public void OnNext(T value) => receive(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}
