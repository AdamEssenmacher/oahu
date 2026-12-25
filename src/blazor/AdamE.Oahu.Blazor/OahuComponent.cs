using AdamE.Oahu.Blazor;
using Microsoft.AspNetCore.Components;

namespace AdamE.Oahu;

/// <summary>
/// The base class of a Razor component that shows a view model: it renders again after a state, an editable or a keyed
/// list it observes has changed, runs a callback for each event it observes, and stops observing when Blazor disposes
/// it.
/// </summary>
/// <remarks>
/// <para>
/// Take the view model's contract as a parameter, call <see cref="Observe{T}(IOahuState{T})"/> or
/// <see cref="Observe{T}(IOahuKeyedList{T})"/> in <see cref="ComponentBase.OnInitialized"/>, once for each source the
/// markup reads, and use the view model directly in the markup: read <see cref="IOahuState{T}.Current"/> and
/// <see cref="IOahuKeyedList{T}.Items"/>, propose an edit with <see cref="IOahuEditable{T}.Edit"/>, and call the
/// contract's methods. Nothing is copied, so a render always shows the values of that moment.
/// </para>
/// <para>
/// An event has no value to read, so <see cref="Observe{T}(IOahuEvents{T}, Action{T})"/> takes a callback, which runs
/// for each occurrence. <see cref="Observe{T}(IOahuState{T}, Action{T})"/> takes one for a state, for a component that
/// must do something when the state changes. Either callback can be <see langword="async"/>:
/// </para>
/// <code>
/// Observe(Model.Saved, async name =&gt;
/// {
///     await Model.Refresh(Closed);
///     _message = $"{name} was saved.";
/// });
/// </code>
/// <code>
/// @inherits OahuComponent
///
/// &lt;input @bind:get="Model.Title.Current" @bind:set="value =&gt; Model.Title.Edit(value!)" /&gt;
/// @foreach (var row in Model.Rows.Items)
/// {
///     &lt;p @key="row.Key"&gt;@row.Text&lt;/p&gt;
/// }
/// &lt;button @onclick="Refresh"&gt;Refresh&lt;/button&gt;
/// &lt;p&gt;@_message&lt;/p&gt;
///
/// @code {
///     private string? _message;
///
///     [Parameter, EditorRequired] public required ITasksViewModel Model { get; set; }
///
///     protected override void OnInitialized()
///     {
///         Observe(Model.Title);
///         Observe(Model.Rows);
///         Observe(Model.Saved, name =&gt; _message = $"{name} was saved.");
///         Observe(Model.Filter, filter =&gt; _message = $"Showing {filter}.");
///     }
///
///     private async Task Refresh() =&gt; await Model.Refresh(Closed);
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
/// <b>When the parent changes the model.</b> A component cannot stop observing a source, or observe another in its
/// place. It goes on observing the sources it was given first, whatever its parameters become. So a parent that can
/// replace the model must set a <c>@key</c> where it uses the component, and the key must change whenever the model
/// instance is replaced. Blazor then disposes the component and creates a new one.
/// Blazor compares keys with <see cref="object.Equals(object)"/>, so the model itself is such a key, as in
/// <c>&lt;TaskList @key="model" Model="model" /&gt;</c>, only if no two instances are equal, which holds for a class that
/// does not define its own equality. If two can be equal, as with a record or a model that compares by ID, use a key that
/// does change, such as a counter that the parent raises each time it replaces the model.
/// </para>
/// <para>
/// <b>When a route parameter changes.</b> Blazor keeps the instance of a routed page when only a route parameter
/// changes. So a page whose model depends on the parameter does not observe the model itself. It holds the model,
/// replaces it in <see cref="ComponentBase.OnParametersSet"/>, and shows it with a child component that has the
/// <c>@key</c> and observes it. Or it replaces a mount there, and gives <see cref="OahuMountView{TContract}"/> the new
/// ID. It does either only when the parameter differs from the one it last used, because Blazor calls
/// <see cref="ComponentBase.OnParametersSet"/> for other reasons too.
/// </para>
/// <para>
/// <b>When it closes.</b> Blazor disposes the component when its parent no longer renders it. The component first stops
/// observing every source, then cancels <see cref="Closed"/>, and then calls <see cref="OnClosedAsync"/>, which calls
/// <see cref="OnClosed"/>. Override one of the two to clean up, and to dispose a view model that the component created
/// itself. Do not implement <see cref="IDisposable"/> in a subclass: Blazor would never call it, so the constructor
/// throws. Do not implement <see cref="IAsyncDisposable"/> again either: that replaces this class's disposal, and
/// nothing checks for it.
/// </para>
/// <para>
/// <b>When the model is loaded.</b> Blazor can dispose the component while
/// <see cref="ComponentBase.OnInitializedAsync"/> awaits, as when the user has opened another page. The code after the
/// <see langword="await"/> still runs. A closed component observes nothing: every <c>Observe</c> then returns without
/// subscribing, and its callback never runs. A view model created that late is the component's own to dispose, because
/// <see cref="OnClosed"/> has already run. So check <see cref="Closed"/> after the <see langword="await"/> and dispose
/// a model that came too late. Do so even when the load was given <see cref="Closed"/>: a load can end just before the
/// user leaves, and the code after the <see langword="await"/> then runs once <see cref="OnClosed"/> has.
/// </para>
/// <code>
/// protected override async Task OnInitializedAsync()
/// {
///     var model = await Library.Load();
///     if (Closed.IsCancellationRequested)
///     {
///         model.Dispose();
///         return;
///     }
///
///     _model = model;
///     Observe(_model.Title);
/// }
///
/// protected override void OnClosed() =&gt; _model?.Dispose();
/// </code>
/// <para>
/// Blazor renders the component while the load waits, so the markup must allow for a missing model. It renders again
/// when the method has ended.
/// </para>
/// <para>
/// <b>What throws.</b> What the component throws as it renders, or in a callback, goes to the enclosing error boundary,
/// or to Blazor's handling of an unhandled exception if there is none, as for any component. It is not an Oahu fault,
/// and other components go on. What callbacks throw goes there before the renders that Oahu has queued for the
/// delivery. If a callback fails while those renders run, its exception goes there before the component's own render.
/// The render of any other component can come first, and can fail on the state the callback left. If the component has
/// no render of its own left then, its exception waits until Oahu next runs its queued work. A render that Blazor or
/// the app starts while an earlier exception is handled is not held back. With no error boundary, a component that
/// throws as its parent's render renders it is tried again after the same delivery if it observes a changed source
/// itself, so Blazor can report the exception twice. If the component has closed before Blazor could be told what a
/// callback threw, the exception's type is written to standard error, for which Blazor shows its error UI.
/// </para>
/// </remarks>
public abstract class OahuComponent : ComponentBase, IHandleAfterRender, IAsyncDisposable
{
    private static long s_created;

    // The place of the component's render at the end of a drain. Blazor creates a parent before its children, so an
    // ancestor's is before it.
    private readonly long _order = Interlocked.Increment(ref s_created);

    // The place of its exceptions there: before the render of every component, and in the same order among themselves. A
    // render can throw for the state that a callback left as it threw, also the render of an ancestor, which renders this
    // component too, and Blazor would then have that exception in place of the callback's.
    private long ExceptionOrder => long.MinValue + _order;

    // In the order observed. Holds a source while it is being subscribed to as well.
    private readonly List<Observation> _observations = [];

    // What the unsubscribes, the token's callbacks and the hook threw.
    private readonly List<Exception> _closeErrors = [];

    // Completes when the component has closed. Not null once its disposal has begun.
    private TaskCompletionSource? _closing;

    // How many Subscribe calls are on the stack. The hook waits for them, because their handles are still to come.
    private int _subscribing;

    // The number of the last render asked for, and of the one that is still to come, or 0.
    private long _renderRequests;
    private long _pendingRender;

    // The number of a render due at the drain's end that runs, when a later one has been asked for during that end, or 0.
    private long _dueRender;

    // What callbacks threw and sources failed with that Blazor has not been given yet, each with its number, and the
    // number of the last one. The numbers rise.
    private readonly Queue<(long Number, Exception Error)> _undispatched = new();
    private long _errors;

    // The host's Ending when the pending render was asked for.
    private long _pendingSince;
    private bool _hasRendered;

    // Of a follow-up render: whether the pending render is one, whether one is being rendered, and whether one has
    // rendered since a source last delivered or every state had the value it delivered. Of the component and not of each
    // state: a child can set another state at each render, and one of them is always as delivered then.
    private bool _followUpAsked;
    private bool _followUpRenders;
    private bool _followUpHasRun;

    // Null until Closed is first read, and never disposed: it owns no timer, and a method that is still running may
    // register on the token after the component has closed.
    private CancellationTokenSource? _closed;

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

    /// <summary>
    /// Cancelled when Blazor disposes the component. Pass it to a contract method that takes a token and whose work is
    /// only for this component.
    /// </summary>
    /// <remarks>
    /// <code>
    /// private async Task Search() =&gt; await Model.Search(_text, Closed);
    /// </code>
    /// <para>
    /// It is cancelled after the component has stopped observing every source, and before <see cref="OnClosedAsync"/>
    /// is called. What is registered on it runs then, inside the disposal. Read after the disposal, it is a cancelled
    /// token.
    /// </para>
    /// <para>
    /// It says only that this component is gone. The view model may live on, and another call of the same method does
    /// not cancel it.
    /// </para>
    /// <para>
    /// Code after an <see langword="await"/> can run during the disposal or after it. Check
    /// <see cref="CancellationToken.IsCancellationRequested"/> there before using what <see cref="OnClosed"/> releases,
    /// and before keeping a view model that the <see langword="await"/> loaded: <see cref="OnClosed"/> has run and will
    /// not dispose it. <c>Observe</c> needs no check, because it does nothing once the component has closed.
    /// An <see cref="OperationCanceledException"/> of a call cancelled this way can simply leave an
    /// <see langword="async"/> event handler that returns a <see cref="Task"/>: Blazor ignores a cancelled task. It
    /// does not ignore the exception when a handler that is not <see langword="async"/> throws it. The same holds for a
    /// callback given to <c>Observe</c>.
    /// </para>
    /// <para>
    /// The component does not wait for its running callbacks, so <see cref="OnClosedAsync"/> can run while one is still
    /// awaiting. A callback passes this token to what it awaits, or checks it afterwards.
    /// </para>
    /// </remarks>
    protected CancellationToken Closed
    {
        get
        {
            if (_closed is null)
            {
                if (_closing is not null)
                    return new CancellationToken(canceled: true);
                _closed = new CancellationTokenSource();
            }

            return _closed.Token;
        }
    }

    /// <summary>Renders the component again after each delivery of a change to a state or an editable.</summary>
    /// <remarks>
    /// Call it in <see cref="ComponentBase.OnInitialized"/>, once for each source. The value the state has then needs
    /// no render of its own, because the component's first render follows. It creates the app's loop, as
    /// <see cref="OahuScreens.Initialize()"/> does, if nothing has yet. Once the component has closed, it checks its
    /// argument and does nothing else.
    /// </remarks>
    /// <typeparam name="T">The type of the state's value.</typeparam>
    /// <param name="state">The state, or the editable, to observe.</param>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> is null.</exception>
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
        ObserveSource(state, null);
    }

    /// <summary>Renders the component again after each delivery of changes to a keyed list.</summary>
    /// <remarks>
    /// Call it in <see cref="ComponentBase.OnInitialized"/>, once for each source. The rows the list has then need no
    /// render of their own, because the component's first render follows. Set <c>@key</c> to each row's key in the
    /// markup, so that a row that moves keeps its elements. It creates the app's loop, as
    /// <see cref="OahuScreens.Initialize()"/> does, if nothing has yet. Once the component has closed, it checks its
    /// argument and does nothing else.
    /// </remarks>
    /// <typeparam name="T">The type of a row.</typeparam>
    /// <param name="list">The keyed list to observe.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> is null.</exception>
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
        ObserveSource(list, null);
    }

    /// <summary>Runs a callback for each change to a state or an editable, and renders after each delivery.</summary>
    /// <remarks>
    /// <para>
    /// Use it in place of <see cref="Observe{T}(IOahuState{T})"/> when the component must do something as the state
    /// changes, and not only show it, such as announce the value or start a timer. Call it in
    /// <see cref="ComponentBase.OnInitialized"/>, once for each source.
    /// </para>
    /// <para>
    /// The callback runs before the component renders, so an element that the change brings in does not exist yet. To
    /// focus one, set a flag in the callback and call <c>FocusAsync</c> in
    /// <see cref="ComponentBase.OnAfterRenderAsync"/>.
    /// </para>
    /// <para>
    /// The callback does not run for the value the state has when the component starts observing it: read
    /// <see cref="IOahuState{T}.Current"/> for that. It then runs for each change delivered, with the value delivered.
    /// Several changes before a delivery are one, with the last value.
    /// </para>
    /// <para>
    /// Once the component has closed, this checks its arguments and does nothing else, so the callback never runs.
    /// </para>
    /// <code>
    /// Observe(Model.Step, step =&gt; _announcement = $"Step {step}");
    /// </code>
    /// <para>
    /// The remarks on <see cref="Observe{T}(IOahuEvents{T}, Action{T})"/> say what a callback may do. An
    /// <see langword="async"/> lambda uses <see cref="Observe{T}(IOahuState{T}, Func{T, Task})"/>.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the state's value.</typeparam>
    /// <param name="state">The state, or the editable, to observe.</param>
    /// <param name="onChange">Runs for each change delivered, with the value.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="state"/> or <paramref name="onChange"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The component observes this source already; or the thread has a loop that <see cref="OahuScreens"/> did not
    /// create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    protected void Observe<T>(IOahuState<T> state, Action<T> onChange)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(onChange);
        ObserveSource(state, Returning(onChange));
    }

    /// <summary>
    /// Runs a callback that can await for each change to a state or an editable, and renders after each delivery and
    /// when the callback has ended.
    /// </summary>
    /// <remarks>
    /// The remarks on <see cref="Observe{T}(IOahuState{T}, Action{T})"/> say when it runs, and those on
    /// <see cref="Observe{T}(IOahuEvents{T}, Func{T, Task})"/> what holds for a callback that awaits. Once the component
    /// has closed, this checks its arguments and does nothing else, so the callback never runs.
    /// </remarks>
    /// <typeparam name="T">The type of the state's value.</typeparam>
    /// <param name="state">The state, or the editable, to observe.</param>
    /// <param name="onChange">Runs for each change delivered, with the value.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="state"/> or <paramref name="onChange"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The component observes this source already; or the thread has a loop that <see cref="OahuScreens"/> did not
    /// create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    protected void Observe<T>(IOahuState<T> state, Func<T, Task> onChange)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(onChange);
        ObserveSource(state, onChange);
    }

    /// <summary>Runs a callback for each occurrence of an event, and renders after each delivery.</summary>
    /// <remarks>
    /// <para>
    /// Call it in <see cref="ComponentBase.OnInitialized"/>, once for each source. The callback runs once for each
    /// occurrence, in the order they are delivered. An event published before the component observes the source is not
    /// delivered to it, unless the view model made the source hold events for its first observer, as
    /// <see cref="EventSource{T}(int)"/> says. Once the component has closed, this checks its arguments and does nothing
    /// else, so the callback never runs.
    /// </para>
    /// <code>
    /// Observe(Model.Saved, name =&gt; _message = $"{name} was saved.");
    /// </code>
    /// <para>
    /// A callback runs inside the delivery, in order with the other changes and events the loop delivers. The component
    /// renders once after the delivery, so what the callback set is shown. The callback may use the view model, observe
    /// another source, or have the parent remove the component, after which no callback of the component runs.
    /// </para>
    /// <para>
    /// What a callback throws goes to the enclosing error boundary, or to Blazor's handling of an unhandled exception,
    /// as what a render throws does. If the component is still shown, the next occurrence runs the callback again.
    /// </para>
    /// <para>
    /// An <see langword="async"/> lambda, and a method that returns a <see cref="Task"/>, use
    /// <see cref="Observe{T}(IOahuEvents{T}, Func{T, Task})"/>. Do not pass an <see langword="async"/>
    /// <see langword="void"/> method by its name. It returns no task to follow, so what it throws reaches neither an
    /// error boundary nor Blazor: it ends the app's .NET runtime. Nor does a lambda whose body is a call that returns a
    /// <see cref="ValueTask"/> give it to the component: await the call in an <see langword="async"/> lambda.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of an occurrence's value.</typeparam>
    /// <param name="events">The events to observe.</param>
    /// <param name="onEvent">Runs for each occurrence, with its value.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="events"/> or <paramref name="onEvent"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The component observes this source already; or the thread has a loop that <see cref="OahuScreens"/> did not
    /// create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    protected void Observe<T>(IOahuEvents<T> events, Action<T> onEvent)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(onEvent);
        ObserveSource(events, Returning(onEvent));
    }

    /// <summary>
    /// Runs a callback that can await for each occurrence of an event, and renders after each delivery and when the
    /// callback has ended.
    /// </summary>
    /// <remarks>
    /// <code>
    /// Observe(Model.Saved, async name =&gt;
    /// {
    ///     var number = ++_saves;
    ///     _message = $"{name} was saved.";
    ///     await Task.Delay(3000, Closed);
    ///     if (number == _saves)
    ///         _message = null;
    /// });
    /// </code>
    /// <para>
    /// The remarks on <see cref="Observe{T}(IOahuEvents{T}, Action{T})"/> hold for the part before the callback's first
    /// <see langword="await"/> that waits: it runs inside the delivery, in order with the rest.
    /// </para>
    /// <para>
    /// <b>The rest has no order.</b> The component neither waits for a callback before it runs the next, nor cancels
    /// one, so the callbacks of two occurrences can overlap, and the later one can end first. A callback that must not
    /// overlap guards itself, for example with a flag, or with a counter as above, where an earlier
    /// callback leaves the message of a later one alone.
    /// </para>
    /// <para>
    /// The component renders after the delivery, and again when the task ends. To show something in between, call
    /// <see cref="ComponentBase.StateHasChanged"/>.
    /// </para>
    /// <para>
    /// What the task fails with is handled as what a callback throws. A cancelled task is ignored, as Blazor ignores that
    /// of an event handler. An <see cref="OperationCanceledException"/> that a callback throws in place of returning a
    /// task is not ignored.
    /// </para>
    /// <para>
    /// The disposal of the component does not wait for a callback that is still running: <see cref="Closed"/> tells it.
    /// Once the component has closed, this method checks its arguments and does nothing else, so the callback never runs.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of an occurrence's value.</typeparam>
    /// <param name="events">The events to observe.</param>
    /// <param name="onEvent">Runs for each occurrence, with its value.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="events"/> or <paramref name="onEvent"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The component observes this source already; or the thread has a loop that <see cref="OahuScreens"/> did not
    /// create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    protected void Observe<T>(IOahuEvents<T> events, Func<T, Task> onEvent)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(onEvent);
        ObserveSource(events, onEvent);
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
    /// Called once when Blazor has disposed the component, after it stopped observing every source and cancelled
    /// <see cref="Closed"/>. Calls <see cref="OnClosed"/> unless overridden.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Override it in place of <see cref="OnClosed"/> when the work must be awaited. The remarks on
    /// <see cref="OnClosed"/> apply. An override that does not call the base does not run <see cref="OnClosed"/>.
    /// </para>
    /// <para>
    /// <see cref="Closed"/> is cancelled already, so do not pass it to the cleanup. Blazor does not ignore an
    /// <see cref="OperationCanceledException"/> that leaves this method: it reports it as an unhandled exception. Catch
    /// it when you await a call that <see cref="Closed"/> cancelled.
    /// </para>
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
            // As when the parent's render at the end of a drain renders the component too. Any other pending render is
            // kept: it can have been asked for after this one was built, as by a callback whose task ended in its batch.
            if (IsPendingFromBeforeTheEnd)
                _pendingRender = 0;
            _dueRender = 0;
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
    /// Stops observing every source, cancels <see cref="Closed"/>, and then calls <see cref="OnClosedAsync"/>. Blazor
    /// calls it. A later call returns the outcome of the first.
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

    // A callback that has ended when it returns.
    private static Func<TValue, Task> Returning<TValue>(Action<TValue> callback) => value =>
    {
        callback(value);
        return Task.CompletedTask;
    };

    private void ObserveSource<TValue>(IObservable<TValue> source, Func<TValue, Task>? callback)
    {
        // As StateHasChanged does nothing then. The code after an await runs also when the user has left the page
        // meanwhile, and what it throws would go to Blazor, which shows its error UI on the next page.
        if (_closing is not null)
            return;

        Initializer.Start(null);
        if (_observations.Exists(observation => ReferenceEquals(observation.Source, source)))
        {
            throw new InvalidOperationException(
                "The component observes this source already. Call Observe once for each source, with a callback or " +
                "without one, in OnInitialized. If the parent can replace the model, set a @key that changes with it " +
                "where the component is used.");
        }

        var added = new Observation<TValue>(this, source, callback);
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
            _closed?.Cancel();
        }
        catch (AggregateException exception)
        {
            // Every callback on the token ran, and this has what each of them threw.
            _closeErrors.AddRange(exception.InnerExceptions);
        }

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
        // One from before this drain's end may be dropped once the component has rendered, so it cannot stand for this.
        // It stays due beside this one, because the component may not have rendered in this end yet.
        if (_pendingRender != 0 && !IsPendingFromBeforeTheEnd)
            return;

        var request = ++_renderRequests;
        if (TryRunAfterDrain(_order, () => RenderPending(request)))
        {
            _dueRender = _pendingRender;
            _pendingRender = request;
            _pendingSince = Initializer.Host!.Ending;
        }
    }

    // Whether the end of a drain runs, and the pending render was asked for before it began. A batch of renders is built
    // and completed within that end, so one completed there was built after the request, and shows what it asked for.
    private bool IsPendingFromBeforeTheEnd =>
        Initializer.Host!.Ending is not 0 and var ending && _pendingSince != ending;

    private void RenderPending(long request)
    {
        if (!IsStillToRender(request))
            return;

        // A callback that failed during this end left its exception for the next one. This render can fail on the state
        // the callback left, so the exception goes first. An error boundary then removes the component.
        DispatchWaiting(_errors);
        if (!IsStillToRender(request))
            return;

        // This render is built now, so it also shows what a request made earlier in this end asked for.
        _pendingRender = 0;
        _dueRender = 0;

        // Only a follow-up that renders counts, not one that ShouldRender skips. The after-render call, which counts it,
        // comes inside StateHasChanged. A drain is a work item of the thread pool, so its end is in no batch and in no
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

    // Not if another render took its place, or the component is gone, as when its parent's render removed it.
    private bool IsStillToRender(long request) =>
        (_pendingRender == request || _dueRender == request) && _closing is null;

    // Never throws, and observes what the task fails with. The code after the await runs where the task ends, with no
    // SynchronizationContext to bring it back: single-threaded WebAssembly has only the loop's thread.
    private async Task FollowAsync(Task running)
    {
        try
        {
            await running;
        }
        catch (Exception exception)
        {
            if (!running.IsCanceled)
                RequestDispatch(exception);
        }

        if (_closing is null)
            RequestRender();
    }

    // For what a callback threw or its task failed with, and for a source that failed. Its caller is an observer, as
    // RequestRender's can be, or has no one to throw to.
    // Blazor shows the error by rendering an error boundary, so it is not told inside the observer's call.
    private void RequestDispatch(Exception error)
    {
        var number = ++_errors;
        _undispatched.Enqueue((number, error));
        if (!TryRunAfterDrain(ExceptionOrder, () => DispatchWaiting(number)))
            DispatchWaiting(number);
    }

    // What waits up to that number, in order, which is nothing if the component's own render has had it dispatched first.
    // A later error is left to its own action. With no error boundary, the component stays, and the app's logger, which
    // Blazor gives the error, can render it again. A state that fails after each render then fails once more. The
    // action of that error runs in the next drain, so the drain ends, and the errors do not multiply.
    private void DispatchWaiting(long last)
    {
        while (_undispatched.TryPeek(out var next) && next.Number <= last)
        {
            _undispatched.Dequeue();
            // Blazor shows an exception only for a component it still has.
            if (_closing is null)
                _ = DispatchAsync(next.Error);
            else
                WriteUnhandled("Blazor was not given an exception of an Oahu component that had closed", next.Error);
        }
    }

    // An observation exists only once Initializer has started, so there is a host.
    private bool TryRunAfterDrain(long order, Action action)
    {
        Exception refusal;
        try
        {
            if (Initializer.Host!.TryRunAfterDrain(order, action))
                return true;
            refusal = new InvalidOperationException("The .NET thread pool did not take the component's work.");
        }
        catch (Exception exception)
        {
            refusal = exception;
        }

        _ = DispatchAsync(refusal);
        return false;
    }

    // Never throws. If Blazor's own handling throws, neither an error boundary nor Blazor has shown the exception.
    private async Task DispatchAsync(Exception exception)
    {
        try
        {
            await DispatchExceptionAsync(exception);
        }
        catch (Exception failure)
        {
            WriteUnhandled(
                "Blazor could not handle an exception of an Oahu component, " +
                OahuExceptionDescription.TypeName(exception),
                failure);
        }
    }

    // To standard error, for which Blazor shows its error UI, as it does for any exception that nothing handled.
    private static void WriteUnhandled(string what, Exception exception) =>
        Console.Error.WriteLine(what + ": " + OahuExceptionDescription.TypeName(exception));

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

    private sealed class Observation<TValue>(
        OahuComponent component, IObservable<TValue> source, Func<TValue, Task>? callback)
        : Observation(source), IObserver<TValue>
    {
        private IDisposable? _handle;

        // The error of a source that failed during Subscribe.
        private Exception? _earlyError;

        // Until Subscribe has returned, what the source sends is its replay, and the component's first render follows. A
        // stream of events sends nothing then.
        private bool _isSubscribed;

        // Null for a keyed list, which delivers every operation, also one that undoes another, and for events, which are
        // never undone. Neither needs a follow-up.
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

            try
            {
                if (callback is not null)
                {
                    var running = callback(value)
                        ?? throw new InvalidOperationException("A callback given to Observe returned a null task.");
                    _ = component.FollowAsync(running);
                }
            }
            catch (Exception exception)
            {
                component.RequestDispatch(exception);
            }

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
