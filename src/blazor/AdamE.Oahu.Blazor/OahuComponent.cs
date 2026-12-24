using AdamE.Oahu.Blazor;
using Microsoft.AspNetCore.Components;

namespace AdamE.Oahu;

/// <summary>
/// The base class of a Razor component that shows a view model: it renders again after a state, an editable or a keyed
/// list it observes has changed, and stops observing when Blazor disposes it.
/// </summary>
/// <remarks>
/// <para>
/// Take the view model's contract as a parameter, call <see cref="Observe{T}(IOahuState{T})"/> or
/// <see cref="Observe{T}(IOahuKeyedList{T})"/> in <see cref="ComponentBase.OnInitialized"/>, once for each source the
/// markup reads, and use the view model directly in the markup: read <see cref="IOahuState{T}.Current"/> and
/// <see cref="IOahuKeyedList{T}.Items"/>, propose an edit with <see cref="IOahuEditable{T}.Edit"/>, and call the
/// contract's methods. Nothing is copied, so a render always shows the values of that moment.
/// </para>
/// <code>
/// @inherits OahuComponent
///
/// &lt;input @bind:get="Model.Title.Current" @bind:set="value =&gt; Model.Title.Edit(value!)" /&gt;
/// @foreach (var row in Model.Rows.Items)
/// {
///     &lt;p @key="row.Key"&gt;@row.Text&lt;/p&gt;
/// }
///
/// @code {
///     [Parameter, EditorRequired] public required ITasksViewModel Model { get; set; }
///
///     protected override void OnInitialized()
///     {
///         Observe(Model.Title);
///         Observe(Model.Rows);
///     }
/// }
/// </code>
/// <para>
/// <b>When it renders.</b> Sources that change together are delivered together, and the component then renders once,
/// after the delivery, however many of them it observes. Components that change together render in the order they were
/// created, so a parent renders before its children, and a child that the parent then leaves out does not render.
/// Blazor also renders it as it renders any component, such as after one of its own event handlers. Such a render can
/// show a value that is not delivered yet. If the value is then changed back, nothing is delivered, so the component
/// renders once more when the loop has run the work it has waiting. <see cref="ComponentBase.ShouldRender"/> applies as
/// usual.
/// </para>
/// <para>
/// <b>When the parent changes the model.</b> The component goes on observing the sources it was given first, whatever
/// its parameters become. So a parent that can replace the model must set a <c>@key</c> where it uses the component, and
/// the key must change whenever the model instance is replaced. Blazor then disposes the component and creates a new one.
/// Blazor compares keys with <see cref="object.Equals(object)"/>, so the model itself is such a key, as in
/// <c>&lt;TaskList @key="model" Model="model" /&gt;</c>, only if no two instances are equal, which holds for a class that
/// does not define its own equality. If two can be equal, as with a record or a model that compares by ID, use a key that
/// does change, such as a counter that the parent raises each time it replaces the model.
/// </para>
/// <para>
/// <b>When it closes.</b> Blazor disposes the component when its parent no longer renders it. The component first stops
/// observing every source, and then calls <see cref="OnClosedAsync"/>, which calls <see cref="OnClosed"/>. Override one
/// of the two to clean up, and to dispose a view model that the component created itself. Do not implement
/// <see cref="IDisposable"/> in a subclass: Blazor would never call it, so the constructor throws. Do not implement
/// <see cref="IAsyncDisposable"/> again either: that replaces this class's disposal, and nothing checks for it.
/// </para>
/// <para>
/// <b>What throws.</b> What the component throws as it renders goes to the enclosing error boundary, or to Blazor's
/// handling of an unhandled exception if there is none, as for any component. It is not an Oahu fault, and other
/// components go on.
/// </para>
/// </remarks>
public abstract class OahuComponent : ComponentBase, IHandleAfterRender, IAsyncDisposable
{
    private static long s_created;

    // The place of the component's render among those at the end of a drain. Blazor creates a parent before its children.
    private readonly long _order = Interlocked.Increment(ref s_created);

    // In the order observed. Holds a source while it is being subscribed to as well.
    private readonly List<Observation> _observations = [];

    // What the unsubscribes and the hook threw.
    private readonly List<Exception> _closeErrors = [];

    // Completes when the component has closed. Not null once its disposal has begun.
    private TaskCompletionSource? _closing;

    // How many Subscribe calls are on the stack. The hook waits for them, because their handles are still to come.
    private int _subscribing;

    // The number of the last render asked for, and of the one that is still to come, or 0.
    private long _renderRequests;
    private long _pendingRender;
    private bool _hasRendered;

    // Of a follow-up render: whether the pending render is one, whether one is being rendered, and whether one has
    // rendered since a source last delivered or every state had the value it delivered. Of the component and not of each
    // state: a child can set another state at each render, and one of them is always as delivered then.
    private bool _followUpAsked;
    private bool _followUpRenders;
    private bool _followUpHasRun;

    /// <summary>Creates the component. Blazor calls it.</summary>
    /// <exception cref="InvalidOperationException">
    /// The subclass implements <see cref="IDisposable"/>, whose <see cref="IDisposable.Dispose"/> Blazor would never
    /// call.
    /// </exception>
    protected OahuComponent()
    {
        if (this is IDisposable)
        {
            throw new InvalidOperationException(
                GetType() + " derives from OahuComponent and implements IDisposable. Blazor calls only DisposeAsync " +
                "on a component that has both, so its Dispose would never run. Override OnClosed instead.");
        }
    }

    /// <summary>The app's initializer. Only a test gives a component another one, before it observes anything.</summary>
    internal LoopInitializer Initializer { get; set; } = OahuScreens.Initializer;

    /// <summary>Renders the component again after each delivery of a change to a state or an editable.</summary>
    /// <remarks>
    /// Call it in <see cref="ComponentBase.OnInitialized"/>, once for each source. The value the state has then needs
    /// no render of its own, because the component's first render follows. It creates the app's loop, as
    /// <see cref="OahuScreens.Initialize()"/> does, if nothing has yet.
    /// </remarks>
    /// <typeparam name="T">The type of the state's value.</typeparam>
    /// <param name="state">The state, or the editable, to observe.</param>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The component has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The component observes this source already; or the thread has a loop that <see cref="OahuScreens"/> did not
    /// create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    protected void Observe<T>(IOahuState<T> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ObserveSource(state);
    }

    /// <summary>Renders the component again after each delivery of changes to a keyed list.</summary>
    /// <remarks>
    /// Call it in <see cref="ComponentBase.OnInitialized"/>, once for each source. The rows the list has then need no
    /// render of their own, because the component's first render follows. Set <c>@key</c> to each row's key in the
    /// markup, so that a row that moves keeps its elements. It creates the app's loop, as
    /// <see cref="OahuScreens.Initialize()"/> does, if nothing has yet.
    /// </remarks>
    /// <typeparam name="T">The type of a row.</typeparam>
    /// <param name="list">The keyed list to observe.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The component has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The component observes this source already; or the thread has a loop that <see cref="OahuScreens"/> did not
    /// create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    protected void Observe<T>(IOahuKeyedList<T> list)
        where T : IOahuKeyed
    {
        ArgumentNullException.ThrowIfNull(list);
        ObserveSource(list);
    }

    /// <summary>Called once when Blazor has disposed the component, after it stopped observing every source.</summary>
    /// <remarks>
    /// <para>
    /// Override it to clean up, and to dispose a view model that the component created. A view model that the parent
    /// passed in belongs to the parent. If the work must be awaited, override <see cref="OnClosedAsync"/> instead.
    /// </para>
    /// <para>
    /// It also runs when <see cref="ComponentBase.OnInitialized"/> threw, so what that method creates can be missing. It
    /// does not run when the user closes or reloads the page. What it throws goes to Blazor.
    /// </para>
    /// </remarks>
    protected virtual void OnClosed()
    {
    }

    /// <summary>
    /// Called once when Blazor has disposed the component, after it stopped observing every source. Calls
    /// <see cref="OnClosed"/> unless overridden.
    /// </summary>
    /// <remarks>
    /// Override it in place of <see cref="OnClosed"/> when the work must be awaited. The remarks on
    /// <see cref="OnClosed"/> apply. An override that does not call the base does not run <see cref="OnClosed"/>.
    /// </remarks>
    /// <returns>A task that ends when the work has.</returns>
    protected virtual ValueTask OnClosedAsync()
    {
        OnClosed();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Asks for a follow-up render if a state the component observes has a value it has not delivered, and then does what
    /// <see cref="ComponentBase"/> does. Blazor calls it after every render, whatever caused it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implemented here, and not as an override of <see cref="ComponentBase.OnAfterRender"/>, which a subclass can
    /// override without calling the base. The request comes first, so that a method that throws does not lose it.
    /// </para>
    /// <para>
    /// Only the values now and those delivered are known, and not what the render read. So a value that was rendered and
    /// changed back before this call, as by another component's lifecycle method in the same batch, asks for nothing.
    /// Nor does a value set again by the time the follow-up has rendered, which that render shows. If it is then changed
    /// back undelivered, as the first is, the component shows it until its next render.
    /// </para>
    /// <para>
    /// One follow-up renders, and no other until a source delivers or every state has the value it delivered, so that
    /// follow-ups cannot go on for good. One that <see cref="ComponentBase.ShouldRender"/> skips does not count. While
    /// one state never compares equal to what it delivered, the component thus gets no further follow-up for its other
    /// states until a delivery.
    /// </para>
    /// </remarks>
    Task IHandleAfterRender.OnAfterRenderAsync()
    {
        if (_closing is null && _observations.Count > 0)
        {
            // This render read the values of now, so one asked for earlier has nothing more to show, as when the
            // parent's render at the end of a drain renders the component too. What can still change asks anew.
            _pendingRender = 0;
            if (NeedsFollowUp())
                RequestRender();
        }

        var firstRender = !_hasRendered;
        _hasRendered = true;
        OnAfterRender(firstRender);
        return OnAfterRenderAsync(firstRender);
    }

    // An exception of a state's Current, or of its value's Equals, goes to Blazor as a source's OnError does. That state
    // asks for nothing, and is not known to have the value it delivered.
    private bool NeedsFollowUp()
    {
        _followUpHasRun |= _followUpRenders;
        var undelivered = false;
        var failed = false;
        for (var i = 0; i < _observations.Count; i++)
        {
            try
            {
                undelivered |= _observations[i].HasUndeliveredValue();
            }
            catch (Exception exception)
            {
                failed = true;
                RequestDispatch(exception);
            }
        }

        if (!undelivered && !failed)
            _followUpHasRun = false;
        _followUpAsked = undelivered && !_followUpHasRun;
        return _followUpAsked;
    }

    /// <summary>
    /// Stops observing every source, and then calls <see cref="OnClosedAsync"/>. Blazor calls it. A later call returns
    /// the outcome of the first.
    /// </summary>
    ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (_closing is null)
        {
            _closing = new TaskCompletionSource();
            foreach (var observation in _observations)
                Stop(observation);
            CloseIfUnsubscribed();
        }

        return new ValueTask(_closing.Task);
    }

    private void ObserveSource<TValue>(IObservable<TValue> source)
    {
        ObjectDisposedException.ThrowIf(_closing is not null, this);
        Initializer.Start(null);
        if (_observations.Exists(observation => ReferenceEquals(observation.Source, source)))
        {
            throw new InvalidOperationException(
                "The component observes this source already. Call Observe once for each source, in OnInitialized. If " +
                "the parent can replace the model, set a @key that changes with it where the component is used.");
        }

        var added = new Observation<TValue>(this, source);
        _observations.Add(added);
        _subscribing++;
        try
        {
            added.Subscribe();
            // The component was disposed during the call, before there was a handle to dispose.
            if (_closing is not null)
                Stop(added);
        }
        catch
        {
            added.IsStopped = true;
            _observations.Remove(added);
            throw;
        }
        finally
        {
            _subscribing--;
            CloseIfUnsubscribed();
        }
    }

    private void Stop(Observation observation)
    {
        try
        {
            observation.Stop();
        }
        catch (Exception exception)
        {
            _closeErrors.Add(exception);
        }
    }

    private void CloseIfUnsubscribed()
    {
        if (_closing is { } closing && _subscribing == 0)
            _ = CloseAsync(closing);
    }

    // Never throws: what it catches is the outcome of the disposal.
    private async Task CloseAsync(TaskCompletionSource closing)
    {
        try
        {
            await OnClosedAsync();
        }
        catch (Exception exception)
        {
            _closeErrors.Add(exception);
        }

        if (_closeErrors.Count == 0)
            closing.SetResult();
        else
            closing.SetException(_closeErrors.Count == 1 ? _closeErrors[0] : new AggregateException(_closeErrors));
    }

    // An observer calls it, where an exception is an Oahu fault, so neither this nor what it calls may throw.
    private void RequestRender()
    {
        if (_pendingRender != 0)
            return;

        var request = ++_renderRequests;
        if (TryRunAfterDrain(() => RenderPending(request)))
            _pendingRender = request;
    }

    private void RenderPending(long request)
    {
        // Another render took its place, or the component is gone, as when its parent's render removed it.
        if (_pendingRender != request || _closing is not null)
            return;

        _pendingRender = 0;

        // Only a follow-up that renders counts, not one that ShouldRender skips. The after-render call, which counts it,
        // comes inside StateHasChanged. The end of a drain is a browser task of its own, so it is in no batch and in no
        // call that Blazor's WebAssemblyCallQueue runs, and the queue then runs the batch before it returns. If the
        // batch itself queues a call from JavaScript, Blazor puts its after-render calls behind that one, but still in
        // the queue.
        _followUpRenders = _followUpAsked;
        _followUpAsked = false;
        try
        {
            StateHasChanged();
        }
        catch (Exception exception)
        {
            _ = DispatchAsync(exception);
        }
        finally
        {
            _followUpRenders = false;
        }
    }

    // Blazor shows the error by rendering an error boundary, so it is not told inside the observer's call.
    private void RequestDispatch(Exception error)
    {
        if (!TryRunAfterDrain(Dispatch))
            Dispatch();

        void Dispatch()
        {
            if (_closing is null)
                _ = DispatchAsync(error);
        }
    }

    // An observation exists only once Initializer has started, so there is a host.
    private bool TryRunAfterDrain(Action action)
    {
        Exception refusal;
        try
        {
            if (Initializer.Host!.TryRunAfterDrain(_order, action))
                return true;
            refusal = new InvalidOperationException("The .NET thread pool did not take the component's render.");
        }
        catch (Exception exception)
        {
            refusal = exception;
        }

        _ = DispatchAsync(refusal);
        return false;
    }

    // Never throws. If Blazor's own handling throws, neither an error boundary nor Blazor has shown the exception. So it
    // goes to standard error, for which Blazor shows its error UI, as it does for any exception that nothing handled.
    private async Task DispatchAsync(Exception exception)
    {
        try
        {
            await DispatchExceptionAsync(exception);
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(
                "Blazor could not handle an exception of an Oahu component, " +
                OahuExceptionDescription.TypeName(exception) + ": " + OahuExceptionDescription.TypeName(failure));
        }
    }

    // One source, from just before its Subscribe call.
    private abstract class Observation(object source)
    {
        public object Source => source;

        /// <summary>Whether the source is to be heard no longer, even if it goes on calling the observer.</summary>
        public bool IsStopped { get; set; }

        /// <summary>
        /// Stops hearing the source and disposes the handle, if <c>Subscribe</c> has returned it. Throws what the handle
        /// throws.
        /// </summary>
        public abstract void Stop();

        /// <summary>
        /// Whether the source has a value it has not delivered. Throws what reading or comparing the value throws.
        /// </summary>
        public abstract bool HasUndeliveredValue();
    }

    private sealed class Observation<TValue>(OahuComponent component, IObservable<TValue> source)
        : Observation(source), IObserver<TValue>
    {
        private IDisposable? _handle;

        // The error of a source that failed during Subscribe.
        private Exception? _earlyError;

        // Until Subscribe has returned, what the source sends is its replay, and the component's first render follows.
        private bool _isSubscribed;

        // Null for a keyed list. It delivers every operation, also one that undoes another, so it needs no follow-up.
        private readonly IOahuState<TValue>? _state = source as IOahuState<TValue>;

        // What the state replayed or delivered last. The state delivers nothing if its value goes back to it. Any other
        // source leaves it unset, so that what the source sent is not kept in memory.
        private TValue _delivered = default!;

        public void Subscribe()
        {
            _handle = source.Subscribe(this);
            _isSubscribed = true;
            if (_earlyError is { } error)
                OnError(error);
        }

        public override void Stop()
        {
            IsStopped = true;
            var handle = _handle;
            _handle = null;
            handle?.Dispose();
        }

        // As an Oahu source compares the value with the one an observer received last.
        public override bool HasUndeliveredValue() =>
            _state is not null && !EqualityComparer<TValue>.Default.Equals(_delivered, _state.Current);

        public void OnNext(TValue value)
        {
            if (_state is not null)
                _delivered = value;
            if (!_isSubscribed || IsStopped)
                return;

            component._followUpAsked = false;
            component._followUpHasRun = false;
            component.RequestRender();
        }

        // A stream of a contract never fails, so this is a broken source. Blazor shows it as the component's error.
        public void OnError(Exception error)
        {
            if (!_isSubscribed)
                _earlyError = error;
            else if (!IsStopped)
                component.RequestDispatch(error);
        }

        public void OnCompleted()
        {
        }
    }
}
