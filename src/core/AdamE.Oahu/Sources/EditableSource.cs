namespace AdamE.Oahu;

/// <summary>
/// A state a view model owns that the screen can also change: the source behind an <see cref="IOahuEditable{T}"/> of
/// a contract, such as the text of a field.
/// </summary>
/// <remarks>
/// <para>
/// It is a state source with one more way in. <see cref="Current"/>, <see cref="Set"/>, <see cref="ReportFault"/> and
/// <see cref="Subscribe"/> follow every rule of <see cref="StateSource{T}"/>: how it binds to a loop, what it delivers
/// and when, which thread it is used on, and how it follows its loop.
/// </para>
/// <para>
/// An edit is a set of what the accept function returns. <see cref="Edit"/> calls it with the current value and the
/// proposed one, and sets the value it returns: the proposal, another value, such as trimmed text, or the current value
/// to refuse the edit. Without an accept function, every edit is accepted as proposed. <see cref="Set"/> is the view
/// model's own way in and does not call it.
/// </para>
/// <para>
/// An edit binds the source to the calling thread's loop first, as a subscribe does, so the accept function always
/// runs on the loop's thread. That is where <see cref="Edit"/> differs from <see cref="Set"/>: an edit that is refused
/// still binds, and an edit on a thread with no loop, before the source is bound, throws.
/// </para>
/// </remarks>
/// <typeparam name="T">
/// The type of the value: a type a contract value may have, except <see cref="OahuUnit"/>.
/// </typeparam>
public sealed class EditableSource<T> : IOahuEditable<T>, IOahuWatchedState, IOahuExporterSource<T>, IOahuBuiltInEditable
{
    private const string NoLoopMessage =
        "An editable source was edited on a thread that has no Oahu loop. An edit binds the source to the loop of the " +
        "thread it is made on: edit on the UI thread.";

    private const string EditedOffThreadMessage =
        "An editable source was edited off its loop's thread. A source is changed only on the thread of the loop it " +
        "is bound to: the UI thread.";

    private readonly StateSource<T> _state;
    private readonly Func<T, T, T>? _accept;

    /// <summary>Creates an editable whose value is <paramref name="initial"/>.</summary>
    /// <param name="initial">The value <see cref="Current"/> starts with.</param>
    /// <param name="accept">
    /// Given the current value and the proposed one, returns the value an edit sets. It runs inside
    /// <see cref="Edit"/> and only decides the value: it must not change or subscribe to this source, or run a nested
    /// run loop, as a modal dialog does. When it is null, an edit sets the proposed value.
    /// </param>
    public EditableSource(T initial, Func<T, T, T>? accept = null)
    {
        _state = new StateSource<T>(initial);
        _accept = accept;
    }

    /// <summary>The value now. As <see cref="StateSource{T}.Current"/>.</summary>
    public T Current => _state.Current;

    /// <summary>Sets the value, without calling the accept function. As <see cref="StateSource{T}.Set"/>.</summary>
    /// <param name="value">The new value.</param>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread. The fault is reported too, and the value does
    /// not change.
    /// </exception>
    public void Set(T value) => _state.Set(value);

    /// <summary>Proposes a value: sets what the accept function returns for it, as <see cref="Set"/> would.</summary>
    /// <remarks>
    /// The source is bound, and the thread checked, before the accept function runs. An exception the accept function
    /// throws goes to the caller, and its result is not set.
    /// </remarks>
    /// <param name="value">The proposed value.</param>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop. The accept function is not called.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread, even when the edit would be refused. The fault
    /// is reported too, and the accept function is not called.
    /// </exception>
    public void Edit(T value)
    {
        BindForEdit().CheckThread(EditedOffThreadMessage);
        _state.Set(_accept is null ? value : _accept(_state.Current, value));
    }

    /// <summary>
    /// Reports <paramref name="cause"/> as a fault of the source's loop: what sets the source has failed for good. In an
    /// app it does not return. Any thread. As <see cref="StateSource{T}.ReportFault"/>.
    /// </summary>
    /// <param name="cause">What failed. It is passed on as it is.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cause"/> is null. Nothing is reported.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop, so there is no host to report to. Nothing is
    /// reported or bound.
    /// </exception>
    public void ReportFault(Exception cause) => _state.ReportFault(cause);

    internal Hosting.OahuLoop BindForEdit() => _state.Bind(NoLoopMessage);

    Hosting.OahuLoop IOahuBuiltInEditable.BindForEdit() => BindForEdit();

    string IOahuBuiltInEditable.Kind => "an editable source";

    /// <summary>
    /// Subscribes <paramref name="observer"/> to the current value and later changes, with the same synchronous
    /// replay and delivery-limit rules as <see cref="StateSource{T}.Subscribe"/>.
    /// </summary>
    /// <param name="observer">The observer.</param>
    /// <returns>The subscription. Disposing it stops delivery to the observer at once.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="observer"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The source is not bound and the calling thread has no loop. Nothing is subscribed.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// The source is bound and the caller is not on its loop's thread. The fault is reported too, and nothing is
    /// subscribed.
    /// </exception>
    public IDisposable Subscribe(IObserver<T> observer) => _state.Subscribe(observer);

    IDisposable IOahuExporterSource<T>.SubscribeToExporter(IObserver<T> observer, ExporterStream stream) =>
        _state.SubscribeCore(observer, stream);

    void IOahuWatchedState.CheckReadThread(long readToken) =>
        ((IOahuWatchedState)_state).CheckReadThread(readToken);

    int IOahuWatchedState.Depth => 0;

    bool IOahuWatchedState.IsVersioned => true;

    bool IOahuWatchedState.VersionedOnlyWhileWatched => false;

    long IOahuWatchedState.CurrentVersion() => ((IOahuWatchedState)_state).CurrentVersion();

    Exception? IOahuWatchedState.TryWatch(IOahuStateWatcher watcher, out IDisposable? watch) =>
        ((IOahuWatchedState)_state).TryWatch(watcher, out watch);

    void IOahuWatchedState.CheckWatchThread(HashSet<IOahuWatchedState> checkedInputs, ExporterStream? stream) =>
        ((IOahuWatchedState)_state).CheckWatchThread(checkedInputs, stream);
}
