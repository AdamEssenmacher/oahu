using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// The UI thread of a unit test: it makes the thread that creates it the loop's thread, and runs the work posted to
/// that thread only when the test asks.
/// </summary>
/// <remarks>
/// Creating one makes the calling thread the UI thread: it creates that thread's <see cref="OahuLoop"/>, with itself as
/// the loop's dispatcher, fault sink and failure sink. Work posted from any thread waits for a run, which runs it on this thread in
/// the order posted. During a run the thread's <see cref="SynchronizationContext"/> is one that posts to the test loop,
/// so the code after an <see langword="await"/> inside a run resumes in it; outside a run the thread keeps its own
/// context. A run throws what the work throws. The test loop ends if a run times out, queued work throws, or this
/// loop's first-fault diagnostic escapes a run, including from the test's own call. It drops the rest of the queue
/// and all later posts, and disposes the underlying <see cref="OahuLoop"/> on this thread before returning control to
/// the test, which frees the thread for another loop. Posting may happen on any thread. Call the other operations on
/// this thread outside a run, <see cref="Dispose"/> included: the thread that creates the test loop ends it. The one
/// exception is a <see cref="Dispose"/> of a test loop that has already ended, which returns on any thread, as an
/// <see langword="async"/> test's teardown can make after a run timed out or threw the first fault.
/// <see cref="Mount{TContract}(TContract, IDisposable)"/>, <see cref="Mount{TContract}(Func{OahuScope, TContract})"/>
/// and <see cref="RunAsNativeCall(Action)"/> may also be called inside a run. After a refusal on another thread, the
/// next test loop created on the owner thread outside this test loop's runs disposes it if the thread still records it
/// as its test loop.
/// <para>
/// A failure, a method or an edit called through an exporter that threw, or a method whose <see cref="Task"/> failed,
/// does not end a run:
/// the test loop records it, and the test takes it with <see cref="TakeFailures"/> to assert on it.
/// <see cref="Finish"/> throws if a failure was never taken.
/// </para>
/// <para>
/// A view model that composes child screens is given real mounts by
/// <see cref="Mount{TContract}(TContract, IDisposable)"/> and <see cref="Mount{TContract}(Func{OahuScope, TContract})"/>,
/// with no native screen behind them, and <see cref="RunAsNativeCall(Action)"/> calls the test's code inside a native
/// call, where a close waits for a later pass. <see cref="Finish"/> throws if such a mount is still open.
/// </para>
/// </remarks>
public sealed partial class OahuTestLoop : IDisposable
{
    private readonly Host _host;

    private const string AbandonedMessage =
        "Dispose was called on a thread other than the one that created the test loop, and the test loop has not " +
        "ended. Dispose it on its creating thread outside a run. If that thread still records this test loop, " +
        "the next test loop created there outside one of its runs will dispose it. Keep the test method synchronous, " +
        "and give its async code to Run(Func<Task>).";

    private const string ObservedMessage =
        " The inner exception carries the loop's first fault, if recorded, and any untaken failures. " +
        "Multiple exceptions are aggregated with the fault first. The refusal leaves them available to the owning thread.";

    // Given to every AggregateException built here. Its default message reads the thread's UI culture, which is the
    // test's and can throw. Every default message of the runtime's does, so each exception built here has its own
    // message, and none has a part that the runtime adds to Message from its own text as Message is read, except an
    // argument exception's parameter name and an ArgumentOutOfRangeException's "Actual value was" line.
    private const string AggregateMessage = "The test loop recorded multiple exceptions.";

    private const string AsyncNativeCallMessage =
        "RunAsNativeCall takes a synchronous Action, and this argument converts to Func<Task>: it is async, returns " +
        "a Task, never returns, or is null. Cast a synchronous lambda to Action; give async code to Run(Func<Task>) " +
        "and call RunAsNativeCall inside it.";

    // The most recent test loop created on this thread can be recovered after a refused Dispose. While its Loop is
    // registered, the host keeps the test loop alive. Directly disposing Loop frees the thread for a new loop, so
    // this record is weak and the next successful constructor replaces it.
    [ThreadStatic]
    private static WeakReference<OahuTestLoop>? t_current;

    // Guards _queue, _over, _disposedElsewhere and _abandoned, and is pulsed when work is queued. No user code runs,
    // and nothing is thrown, under it.
    private readonly object _gate = new();
    private readonly Queue<Action> _queue = new();
    private bool _over;

    // A Dispose on another thread, of a test loop that was over: Finish then finds the test loop disposed, as it would
    // after a Dispose on the test loop's thread.
    private bool _disposedElsewhere;

    // A Dispose on another thread was refused while this test loop was live.
    private bool _abandoned;

    // The test loop's thread only.
    private bool _faultThrown;
    private bool _ended;
    private bool _running;

    private TimeSpan _runTimeout = TimeSpan.FromSeconds(10);

    // The last mount ID issued, by any test loop in the process but a capture's. It starts at a random positive point,
    // far below long.MaxValue, and only grows, so an ID is positive and never issued twice, across test loops and
    // threads. A capture's test loops issue their own instead, each from the same fixed start, so theirs repeat.
    private static long s_lastMountId = Random.Shared.NextInt64(1, 1L << 62);

    // The last mount ID this test loop issued, when it issues its own from a fixed start instead, as a capture's do.
    private long? _lastOwnMountId;

    // The contract name of each mount of this test loop that is open: added when the core registers the stand-in and
    // removed when it unregisters it, at the close request. The test loop's thread only.
    private readonly Dictionary<long, string> _openMounts = [];

    // The contract name of each screen of this test loop that is open, from Open until its native close runs, by the
    // order they were opened. The test loop's thread only.
    private readonly Dictionary<long, string> _openScreens = [];
    private long _lastScreen;

    // The screens whose close was requested and waited, or was refused: those of Open, and the stand-in screen of each
    // Mount whose registration failed. The end of the test loop drops a waiting close, and closes them itself. The test
    // loop's thread only.
    private readonly List<IDisposable> _closing = [];

    // Makes the calls of RunAsNativeCall. Bound to Loop.
    private readonly NativeCaller _nativeCaller;

    /// <summary>Makes the calling thread the UI thread of a test: creates its loop.</summary>
    /// <remarks>
    /// If this thread still records a test loop whose <see cref="Dispose"/> was refused on another thread, this
    /// constructor disposes that test loop first, unless called inside one of its runs.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The calling thread already has a loop that is not disposed, other than such a test loop, or is creating one.
    /// </exception>
    public OahuTestLoop()
    {
        var previous = CurrentOnThread;
        if (previous is not null && previous.IsAbandonedHere)
            previous.End();

        _host = new Host(this);
        try
        {
            Loop = new OahuLoop(_host, _host, _host) { OnTrace = Record };
        }
        catch (InvalidOperationException alreadyHasALoop) when (CurrentOnThread is not null)
        {
            // A live wrapper can outlast a directly disposed Loop. Core knows why construction failed.
            throw new InvalidOperationException(
                alreadyHasALoop.Message + " If the existing loop belongs to an OahuTestLoop, dispose that test loop " +
                "on this thread outside a run.",
                alreadyHasALoop);
        }

        // An exporter belongs to the loop of the thread that creates it: this one, created just now.
        _nativeCaller = new NativeCaller();
        t_current = new WeakReference<OahuTestLoop>(this);
    }

    /// <summary>
    /// Makes the calling thread the UI thread, as the public constructor does, for a test loop that issues mount IDs
    /// of its own, each one more than the last, from <paramref name="lastMountId"/> plus one. They can repeat those of
    /// other test loops.
    /// </summary>
    internal OahuTestLoop(long lastMountId)
        : this() =>
        _lastOwnMountId = lastMountId;

    // The thread's test loop, if its record is alive.
    private static OahuTestLoop? CurrentOnThread =>
        t_current is not null && t_current.TryGetTarget(out var current) ? current : null;

    /// <summary>The loop of the test loop's thread, which sources on that thread bind to.</summary>
    public OahuLoop Loop { get; }

    /// <summary>How long a run may last. Ten seconds unless set.</summary>
    /// <remarks>
    /// The deadline is checked between pieces of work and while waiting. One delivery turn is one piece. At the deadline
    /// the run throws an <see cref="OahuFaultException"/> for the loop's first fault if one was recorded, or a
    /// <see cref="TimeoutException"/> otherwise. Either ends the test loop and disposes its loop on the test loop's
    /// thread.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public TimeSpan RunTimeout
    {
        get => _runTimeout;
        set
        {
            if (value <= TimeSpan.Zero)
                throw NotPositive(value);
            _runTimeout = value;
        }
    }

    /// <summary>Runs queued work, including work it queues, until the queue is empty.</summary>
    /// <exception cref="OahuFaultException">
    /// The loop faulted. The run throws the loop's first fault once it has run the work that was queued before the
    /// fault was raised, or at its deadline.
    /// </exception>
    /// <exception cref="TimeoutException">The run reached <see cref="RunTimeout"/> without a loop fault.</exception>
    /// <exception cref="InvalidOperationException">Called on another thread, or inside a run.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is over.</exception>
    public void RunPosted() => Run(() => { });

    /// <summary>Calls <paramref name="action"/> as the UI thread, then runs queued work until the queue is empty.</summary>
    /// <exception cref="OahuFaultException">
    /// The loop faulted. The run throws the loop's first fault once it has run the work that was queued before the
    /// fault was raised, or at its deadline.
    /// </exception>
    /// <exception cref="TimeoutException">The run reached <see cref="RunTimeout"/> without a loop fault.</exception>
    /// <exception cref="InvalidOperationException">Called on another thread, or inside a run.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is over.</exception>
    public void Run(Action action)
    {
        if (action is null)
            throw NullArgument(nameof(action));
        CheckRun();
        InRun(() =>
        {
            var clock = Stopwatch.StartNew();
            action();
            RunQueued(clock, until: null);
        });
    }

    /// <summary>
    /// Starts <paramref name="asyncCode"/> as the UI thread, then runs queued work, waiting for more to arrive, until the
    /// task has ended and the queue is empty. Then it throws what the task threw, as itself, or an
    /// <see cref="OperationCanceledException"/> if it was canceled.
    /// </summary>
    /// <remarks>
    /// Async code that returns a <see cref="ValueTask"/> is given as an async lambda that awaits it, such as
    /// <c>async () => await model.SaveAsync()</c>. A lambda that only calls it is taken by <see cref="Run(Action)"/>, which
    /// does not wait for it and does not see it fail. If the run ends early, it stops waiting for the task and leaves
    /// the task itself running.
    /// <para>
    /// A task canceled without an exception of its own has one made for it by the runtime, with a message that reads
    /// the UI culture. If reading the culture throws, the run throws a <see cref="TaskCanceledException"/> with what
    /// the culture threw inside. That exception's <see cref="TaskCanceledException.Task"/> is null and its token is
    /// <see cref="CancellationToken.None"/>, where the runtime's own carries the task and the token it was canceled
    /// with, which is also <see cref="CancellationToken.None"/> for a task canceled without a token. A culture that
    /// itself throws an <see cref="OperationCanceledException"/> cannot be told from the task's own cancellation: the
    /// run throws that exception as it is, and makes none of its own.
    /// </para>
    /// </remarks>
    /// <exception cref="OahuFaultException">
    /// The loop faulted. The run throws the loop's first fault once it has run the work that was queued before the
    /// fault was raised, or at its deadline.
    /// </exception>
    /// <exception cref="TimeoutException">The run reached <see cref="RunTimeout"/> without a loop fault.</exception>
    /// <exception cref="InvalidOperationException">Called on another thread, or inside a run.</exception>
    /// <exception cref="ObjectDisposedException">The test loop is over.</exception>
    public void Run(Func<Task> asyncCode)
    {
        if (asyncCode is null)
            throw NullArgument(nameof(asyncCode));
        CheckRun();
        InRun(() =>
        {
            var clock = Stopwatch.StartNew();
            var task = asyncCode() ?? throw new InvalidOperationException("The async code returned no task.");

            // When the task ends, a marker is queued behind the work already queued; the run ends once it has run and
            // the queue is empty.
            using var stopWaiting = new CancellationTokenSource();
            var markerRan = false;
            task.ContinueWith(
                _ => Enqueue(() => markerRan = true),
                stopWaiting.Token,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            try
            {
                RunQueued(clock, until: () => markerRan);
            }
            finally
            {
                // Detach the marker from a task that may never complete after a timeout, disposal or a fault.
                stopWaiting.Cancel();
            }

            // A task cancelled without an exception has one made for it as it is awaited, with the runtime's default
            // message, which reads the UI culture. If that throws, the run throws a cancellation with its own message
            // in its place, with what the culture threw inside. A culture that throws an OperationCanceledException
            // cannot be told from the task's own cancellation, and is thrown as it is: nothing public asks a cancelled
            // task whether it holds an exception of its own, and awaiting it a second time to find out rewrites the
            // stack trace of the exception it holds. Decided in the filter, so that what the task holds leaves with
            // the stack trace it has from this await alone.
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (Exception thrown) when (task.IsCanceled && thrown is not OperationCanceledException)
            {
                throw new TaskCanceledException("A task was canceled.", thrown);
            }
        });
    }

    /// <summary>
    /// Calls <paramref name="action"/> as the UI thread inside a native call, then runs queued work until the queue is
    /// empty. Inside a run it only makes the call, and that run runs the queue.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is the frame of a call the native side makes into an exporter, and not a member call through one: nothing is
    /// decoded, no failure is reported and no screen's token or edit settlement is involved. While the action runs, a
    /// screen close it requests waits for a later pass, except that a mount is removed at once. When an outermost call
    /// returns, a delivery turn has run, so observers have what the action changed before any posted work runs, and a
    /// deferred close is posted to the test loop's queue, which the run then runs. A call made inside another native
    /// call has no drain of its own: the enclosing call drains.
    /// </para>
    /// <para>
    /// Outside a run it is a run, under the rules of <see cref="Run(Action)"/>: the time of the action counts, and
    /// another run inside the action throws. What the action throws is thrown as itself once the call has returned, after
    /// its drain and before any queued work runs, and leaves the queue in place. It is not a failure for
    /// <see cref="TakeFailures"/>.
    /// </para>
    /// <para>
    /// A call made from code the core is already calling, such as a member run through an exporter outside a run, is
    /// nested in that call, and is still a run, so that the context exists. Before this returns, that run runs what was
    /// posted to the test loop: work posted to the run's context, such as an <see langword="await"/>'s continuation,
    /// and the delivery turn the loop posted for what the action changed. What the core holds for the outer call waits
    /// for that call to end, and then for a later run, such as <see cref="RunPosted"/>: a close the action requested,
    /// and work of the core's that the dispatcher reached during the call.
    /// </para>
    /// <para>
    /// A native call is synchronous: of async code, only what runs before its first incomplete
    /// <see langword="await"/> would be inside the call. So an argument that converts to a
    /// <see cref="Func{TResult}"/> of <see cref="Task"/> does not compile: an async lambda, a lambda or method group
    /// that returns a <see cref="Task"/>, such as <c>() => model.SaveAsync()</c>, a lambda that never returns, such as
    /// one that only throws, a lambda that returns <see langword="dynamic"/>, and <see langword="null"/>. Cast a
    /// synchronous lambda among them, or a null argument, to <see cref="Action"/>. For
    /// awaited work, give the async code to <see cref="Run(Func{Task})"/> and call this inside it. Some async code does
    /// compile, and still runs only up to its first incomplete <see langword="await"/> inside the call: an
    /// <see langword="async"/> <see langword="void"/> method, and a lambda that only calls a method returning a
    /// <see cref="ValueTask"/>. An action must not be either: what an <see langword="async"/> <see langword="void"/>
    /// method throws after its first incomplete <see langword="await"/> is posted to the run's context, and ends the
    /// test loop as queued work that throws does.
    /// </para>
    /// <para>
    /// If the core refuses the call, as it does from code that reads or writes a value, the action does not run and
    /// this throws the loop's first fault. Outside a run, that fault escapes this run and ends the test loop while the
    /// exporter call that ran the value code is still in progress; that call then returns on the disposed loop.
    /// </para>
    /// </remarks>
    /// <param name="action">The test's code, called as the native side's call.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is null.</exception>
    /// <exception cref="OahuFaultException">
    /// The loop faulted. The run throws the loop's first fault once it has run the work that was queued before the
    /// fault was raised, or at its deadline. It throws it at once if the core refused the call, as it does from code
    /// that reads or writes a value.
    /// </exception>
    /// <exception cref="TimeoutException">The run reached <see cref="RunTimeout"/> without a loop fault.</exception>
    /// <exception cref="InvalidOperationException">Called on another thread.</exception>
    /// <exception cref="ObjectDisposedException">
    /// The test loop is over; or its <see cref="Loop"/> was disposed directly, so it is no longer the thread's loop,
    /// whether the thread has another test loop, a loop created directly, or none.
    /// </exception>
    public void RunAsNativeCall(Action action)
    {
        if (action is null)
            throw NullArgument(nameof(action));
        CheckThread("A native call");
        CheckInForce();

        if (_running)
        {
            CallNative(action);
            return;
        }

        InRun(() =>
        {
            var clock = Stopwatch.StartNew();
            CallNative(action);
            RunQueued(clock, until: null);
        });
    }

    /// <summary>Not supported: a native call is synchronous. An argument that converts to this does not compile.</summary>
    /// <remarks>
    /// It exists so that an argument to <see cref="RunAsNativeCall(Action)"/> that converts to a
    /// <see cref="Func{TResult}"/> of <see cref="Task"/> is an error at compile time: an async lambda, a lambda or
    /// method group that returns a <see cref="Task"/>, a lambda that never returns or returns
    /// <see langword="dynamic"/>, and <see langword="null"/>. Of async code, only what runs before its first incomplete
    /// <see langword="await"/> would be inside the call. Cast a synchronous lambda to <see cref="Action"/>; give async
    /// code to <see cref="Run(Func{Task})"/> and call <see cref="RunAsNativeCall(Action)"/> inside it.
    /// </remarks>
    /// <param name="action">Not used.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
    [Obsolete(AsyncNativeCallMessage, error: true)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void RunAsNativeCall(Func<Task> action) => throw new NotSupportedException(AsyncNativeCallMessage);

    /// <summary>
    /// Gives a view model's child-screen factory a real <see cref="OahuMount"/> for <paramref name="viewModel"/>, with no
    /// native screen behind it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It takes the path a host takes: <see cref="OahuExporter.Create{TContract}"/> creates the exporter registered for
    /// the contract, <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/> creates an owned screen with
    /// <paramref name="owned"/>, and <see cref="OahuScreen{TScreen}.RegisterMount"/> registers it with the test loop's
    /// stand-in registry, which issues its <see cref="OahuMount.Id"/>. The mount is the core's, so its
    /// <see cref="OahuMount.State"/>, its close, deferred inside a native call, and the teardown order are the core's:
    /// the stand-in screen, then the exporter, then <paramref name="owned"/>.
    /// </para>
    /// <para>
    /// The stand-in screen connects no sink, subscribes to no stream and calls no member, so it receives nothing. Its
    /// contract check runs and cannot fail: it reports the exporter's own hash. Each ID is positive and is never issued
    /// again in the process, by this test loop or another, except in a capture by
    /// <see cref="OahuPreviews.Capture(System.Reflection.Assembly, Stream)"/>: there each fixture's test loop issues its
    /// IDs from the same fixed start, so they repeat. The test loop keeps the ID from registration until the close
    /// is requested, and <see cref="Finish"/> throws for a mount still open. Neither <see cref="Finish"/> nor
    /// <see cref="Dispose"/> closes a mount: after the end, disposing it on the test's thread closes it at once.
    /// </para>
    /// <para>
    /// Call it on the test loop's thread, inside or outside a run, inside a native call or a delivery. If
    /// <paramref name="viewModel"/> is null, the call is on another thread, the test loop is over, or its
    /// <see cref="Loop"/> was disposed directly, this throws and leaves <paramref name="owned"/> as it was. From then
    /// on <paramref name="owned"/> is the test loop's, as it is a host's. If the exporter or the stand-in screen is not
    /// created, the test loop disposes it before the exception leaves. Once the stand-in screen exists it owns
    /// <paramref name="owned"/>, so a registration that fails disposes it with the screen, last in teardown order. What
    /// <paramref name="owned"/> throws then is recorded as a failure for <see cref="TakeFailures"/>, and the creation's
    /// exception is the one thrown. No mount is recorded as open. Outside a native call, a stand-in screen it created
    /// is closed at once, which disposes its exporter, as when the drain that ends screen creation faults the loop.
    /// Inside a native call its close waits for a later pass, and if the test loop ends first, as a fault ends it, its
    /// end closes the screen. If the core refuses the call, as from code that reads or writes a value, the stand-in's
    /// exporter may be left undisposed; it holds the view model and nothing of a screen.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">
    /// The contract whose registered exporter the mount's screen uses. Inferred, it is the compile-time type of
    /// <paramref name="viewModel"/>: a concrete view-model class when the argument is typed as that class, and the
    /// contract interface when it is typed as the interface. The testing package brings the core's analyzer, so in a
    /// project that references it OAHU100 warns at build time of an inferred class that has no exporter registration,
    /// unless the class names a type parameter of the calling code.
    /// </typeparam>
    /// <param name="viewModel">The child view model the mount's exporter exposes.</param>
    /// <param name="owned">An optional resource for the child, disposed last when the mount closes.</param>
    /// <returns>The mount. Dispose it to close it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called on another thread; or the contract has no registered exporter or several; or the loop has faulted and
    /// refuses to create a screen. When the type argument is a class and creating its exporter throws exactly this type,
    /// it is thrown in a new one that adds, after its message, that a class may have been inferred from the view model
    /// in place of the contract interface, with the original as the inner exception.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// Called from code that reads or writes a value, where the core refuses every call into an exporter. The loop
    /// faults.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The test loop is over; or its <see cref="Loop"/> was disposed directly, so it is no longer the thread's loop,
    /// whether the thread has another test loop, a loop created directly, or none.
    /// </exception>
    public OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable? owned = null) where TContract : class
    {
        if (viewModel is null)
            throw NullArgument(nameof(viewModel));
        CheckThread(nameof(Mount));
        CheckInForce();

        return MountStandIn(viewModel, owned);
    }

    /// <summary>
    /// Gives a view model's child-screen factory a real <see cref="OahuMount"/> for the view model that
    /// <paramref name="factory"/> builds, with no native screen behind it, and a scope that closes with the mount.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It takes the path a host takes for a view model built with a scope: it creates an <see cref="OahuScopeOwner"/>,
    /// runs <paramref name="factory"/> with <see cref="OahuScopeOwner.Build{TViewModel}"/>, and mounts the view model
    /// as <see cref="Mount{TContract}(TContract, IDisposable)"/> does, with the owner as the owned resource. The scope
    /// closes last when the mount closes. It disposes the view model first, if it is <see cref="IDisposable"/>, and
    /// then each resource it holds once, newest first, those the view model adds after it is built included.
    /// </para>
    /// <para>
    /// If <paramref name="factory"/> is null, the call is on another thread, or the test loop is over, this throws and
    /// creates nothing. From then on the scope is the test loop's, and a failure closes it in one of two ways. If the
    /// factory throws or returns null, the factory ended the test loop or disposed its <see cref="Loop"/>, or the
    /// exporter or the stand-in screen is not created, the test loop closes the scope before the exception leaves. Once
    /// the stand-in screen exists it owns the scope, so a registration that fails closes the scope with the screen,
    /// last in teardown order. What the scope throws as it closes then is recorded as a failure for
    /// <see cref="TakeFailures"/>. Either way, the creation's exception is the one thrown.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">
    /// The contract whose registered exporter the mount's screen uses. Inferred, it is the return type of
    /// <paramref name="factory"/>, under the rules of <see cref="Mount{TContract}(TContract, IDisposable)"/>.
    /// </typeparam>
    /// <param name="factory">Builds the child view model, which adds what its screen holds to the scope.</param>
    /// <returns>The mount. Dispose it to close it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// As for <see cref="Mount{TContract}(TContract, IDisposable)"/>; or the factory returned null.
    /// </exception>
    /// <exception cref="OahuFaultException">
    /// As for <see cref="Mount{TContract}(TContract, IDisposable)"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// As for <see cref="Mount{TContract}(TContract, IDisposable)"/>, before the factory runs or after it returns.
    /// </exception>
    public OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory) where TContract : class
    {
        if (factory is null)
            throw NullArgument(nameof(factory));
        CheckThread(nameof(Mount));
        CheckInForce();

        var owner = new OahuScopeOwner();
        TContract viewModel;
        try
        {
            viewModel = owner.Build(factory);
            // A factory that ended the test loop, or disposed its Loop and made another, is refused here, before the
            // view model's exporter binds to the thread's other loop.
            CheckInForce();
        }
        catch
        {
            CloseAfterFailure(owner, NativeName(typeof(TContract).Name));
            throw;
        }

        return MountStandIn(viewModel, owner);
    }

    // Mounts the view model with owned, which is the test loop's from here, as it is a host's. If the exporter or the
    // stand-in screen is not created, owned is disposed before the exception leaves.
    private OahuMount MountStandIn<TContract>(TContract viewModel, IDisposable? owned) where TContract : class
    {
        OahuScreen<StandIn> screen;
        try
        {
            screen = CreateStandIn(viewModel, owned);
        }
        catch
        {
            CloseAfterFailure(owned, NativeName(typeof(TContract).Name));
            throw;
        }

        // The screen owns owned now. If registration fails, the screen's close disposes it last.
        return RegisterStandIn(screen);
    }

    // Creates the exporter registered for the contract and its stand-in screen, which owns owned. If either throws,
    // owned is untouched.
    private static OahuScreen<StandIn> CreateStandIn<TContract>(TContract viewModel, IDisposable? owned)
        where TContract : class
    {
        OahuExporter exporter;
        try
        {
            exporter = OahuExporter.Create(viewModel);
        }
        catch (InvalidOperationException notCreated)
            when (!typeof(TContract).IsInterface && notCreated.GetType() == typeof(InvalidOperationException))
        {
            // Create's own refusal cannot be told apart from what else it throws as exactly this type without reading
            // its message, so each such exception is wrapped, with a sentence true in every case. A subclass, such as an
            // ObjectDisposedException a registration throws, is left as it is.
            throw new InvalidOperationException(
                notCreated.Message + " If Mount inferred the view model's class, pass the contract interface as the " +
                "type argument, as in Mount<IContract>(viewModel).",
                notCreated);
        }

        try
        {
            return exporter.CreateOwnedScreen(
                new StandInProvider(exporter.ContractHash), static standIn => standIn.Close(), owned);
        }
        catch
        {
            exporter.Dispose();
            throw;
        }
    }

    // Registers the stand-in screen with the test loop's registry. If registration throws, the screen is closed. Inside
    // a native call its close waits for a later pass, and the test loop's end closes it if that pass never comes.
    private OahuMount RegisterStandIn(OahuScreen<StandIn> screen)
    {
        var handle = screen.Handle;
        try
        {
            return screen.RegisterMount(
                standIn =>
                {
                    var id = _lastOwnMountId is { } last
                        ? (_lastOwnMountId = checked(last + 1)).Value
                        : Interlocked.Increment(ref s_lastMountId);
                    _openMounts.Add(id, standIn.ContractName);
                    return id;
                },
                id => _openMounts.Remove(id));
        }
        catch
        {
            // Such as a loop that ended in the drain that ended screen creation: nothing is left open. A close the
            // core already ran or queued is not run again.
            screen.Dispose();
            if (!handle.IsClosed)
                _closing.Add(screen);
            throw;
        }
    }

    // An owned resource or a scope the core does not own yet is disposed here. What it throws is recorded as the core
    // records what an owned resource throws as its screen closes, with the contract asked for, as no exporter may exist
    // to name it, and the creation's exception is the one that leaves.
    private void CloseAfterFailure(IDisposable? owned, string contractName)
    {
        try
        {
            owned?.Dispose();
        }
        catch (Exception failure)
        {
            _host.ReportFailure(new OahuFailure(failure, contractName, memberName: null));
        }
    }

    // The contract's native name by the generator's rule, as the hosts give it: the interface's, without the I before a
    // capital letter.
    private static string NativeName(string interfaceName) =>
        interfaceName.Length > 1 && interfaceName[0] == 'I' && char.IsAsciiLetterUpper(interfaceName[1])
            ? interfaceName[1..]
            : interfaceName;

    /// <summary>
    /// Opens a real screen of <paramref name="viewModel"/> with a stand-in for the native side, and gives the test the
    /// model that side sees, to test what crosses the seam.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It takes the path a host takes: <see cref="OahuExporter.Create{TContract}"/> creates the exporter registered for
    /// the contract, and <see cref="OahuExporter.CreateOwnedScreen{TScreen}"/> creates an owned screen with
    /// <paramref name="owned"/>. As the screen is created, the stand-in connects its sink and subscribes every stream in
    /// order, and a state, an editable or a keyed list that sends no value then is a fault.
    /// The streams, members and values are those of the signature the registration records, read with the contract
    /// model's own reader, and each value is encoded and decoded by its C# type, as <see cref="OahuTestScreen{TContract}"/>
    /// says. The contract is read once in the process.
    /// </para>
    /// <para>
    /// Call it on the test loop's thread, inside or outside a run. The test loop keeps the screen as open until its native
    /// close runs, and <see cref="Finish"/> throws for one still open. If <paramref name="viewModel"/> is null,
    /// <typeparamref name="TContract"/> is not an interface, the call is on another thread, the test loop is over, or
    /// its <see cref="Loop"/> was disposed directly, this throws and leaves <paramref name="owned"/> as it was. From
    /// then on <paramref name="owned"/> is the test loop's, as it is a host's. If the screen is not created, the test
    /// loop disposes it before the exception leaves, and records what it throws as a failure for
    /// <see cref="TakeFailures"/>. If the loop faults as the screen is created, as for a replay the exporter cannot
    /// write, Open closes the screen, which disposes <paramref name="owned"/> last, and throws the fault: inside a
    /// native call, the screen closes as the test loop ends. If it throws, no screen is recorded as open.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface, given as the type argument.</typeparam>
    /// <param name="viewModel">The view model the screen's exporter exposes.</param>
    /// <param name="owned">An optional resource for the view model, disposed last when the screen closes.</param>
    /// <returns>The screen. Close or dispose it to close it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called on another thread; or <typeparamref name="TContract"/> is not an interface; or the contract has no
    /// registered exporter or several, its signature cannot be read, it has a kind of value this package does not
    /// support, which the message names, or its exporter's hash is not its signature's; or the loop has faulted and
    /// refuses to create a screen.
    /// </exception>
    /// <exception cref="OahuFaultException">The loop faulted as the screen was created.</exception>
    /// <exception cref="ObjectDisposedException">
    /// The test loop is over; or its <see cref="Loop"/> was disposed directly.
    /// </exception>
    [RequiresDynamicCode("Builds the codecs of a contract's values and a proxy of its interface at run time.")]
    [RequiresUnreferencedCode("Reads a contract's registration, members and types by reflection.")]
    public OahuTestScreen<TContract> Open<[OahuContractLookup] TContract>(TContract viewModel, IDisposable? owned = null)
        where TContract : class
    {
        if (viewModel is null)
            throw NullArgument(nameof(viewModel));
        if (!typeof(TContract).IsInterface)
        {
            throw new InvalidOperationException(
                $"Open takes the contract interface as its type argument, and '{typeof(TContract)}' is not an " +
                "interface. Pass it as in Open<IContract>(viewModel).");
        }

        CheckThread(nameof(Open));
        CheckInForce();

        // From here owned is the test loop's, as it is a host's. If the screen is not created, owned is disposed before
        // the exception leaves.
        long id;
        string contractName;
        TestConnection connection;
        OahuScreen<TestConnection> screen;
        try
        {
            var contract = ScreenContract.For(typeof(TContract));
            var exporter = OahuExporter.Create(viewModel);
            if (exporter.ContractHash != contract.Model.Hash)
            {
                exporter.Dispose();
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                    $"The exporter of contract '{typeof(TContract)}' has hash {exporter.ContractHash:x16}, and the " +
                    $"signature its registration records has hash {contract.Model.Hash:x16}."));
            }

            id = ++_lastScreen;
            contractName = exporter.ContractName;
            connection = new TestConnection(this, contract, () => _openScreens.Remove(id));
            try
            {
                screen = exporter.CreateOwnedScreen(connection, static connection => connection.Close(), owned);
            }
            catch
            {
                exporter.Dispose();
                throw;
            }
        }
        catch
        {
            CloseAfterFailure(owned, NativeName(typeof(TContract).Name));
            throw;
        }

        // Such as a replay the exporter could not write: the screen closes now or as the test loop ends, and disposes
        // owned last.
        if (Loop.GetFirstFault() is { } fault)
        {
            CloseScreen(screen, connection);
            throw fault;
        }

        if (!connection.IsClosed)
            _openScreens.Add(id, contractName);
        return new OahuTestScreen<TContract>(
            this, screen, connection, (TContract)connection.CreateModel(typeof(TContract)));
    }

    /// <summary>
    /// Requests the close of a screen of <see cref="Open{TContract}"/>. Inside a native call it waits for a later pass,
    /// and the test loop's end closes the screen if that pass never comes.
    /// </summary>
    internal void CloseScreen(OahuScreen<TestConnection> screen, TestConnection connection)
    {
        screen.Dispose();
        if (IsOnThread && !connection.IsClosed)
            _closing.Add(screen);
    }

    // Posts work to the test loop's queue, from any thread.
    internal void Post(Action action) => Enqueue(action);

    /// <summary>
    /// Returns the failures the loop has reported since the last call, in the order reported, and forgets them.
    /// </summary>
    /// <remarks>
    /// Each is one report to the loop's <see cref="IOahuFailureSink"/>, as
    /// <see cref="IOahuFailureSink.ReportFailure"/> was given it: the exception, and the contract and the member it
    /// came from, so that a test can assert where a failure came from as well as what was thrown. That member says
    /// which exception is reported for a
    /// method or an edit called through an exporter that threw, for a method whose <see cref="Task"/> failed or was
    /// cancelled, and for a callback on a method's token that threw as the token was cancelled. It is not always what
    /// awaiting the <see cref="Task"/> throws: a fault the loop already reported, which the method let go, is not
    /// reported, and the first other exception of the <see cref="Task"/> is; and once a method's token is cancelled, by
    /// the screen's close or, for a call run awaited, by a cancel of that call, the same holds for a cancellation from
    /// the method. Any thread, at any time.
    /// </remarks>
    /// <returns>The failures, oldest first. Empty if there are none.</returns>
    public IReadOnlyList<OahuFailure> TakeFailures() => _host.TakeFailures();

    /// <summary>
    /// Ends the test loop, as <see cref="Dispose"/> does, then throws the loop's first fault if no run threw it, or
    /// throws if a failure was never taken, if work was still queued, if a mount from
    /// <see cref="Mount{TContract}(TContract, IDisposable)"/> or <see cref="Mount{TContract}(Func{OahuScope, TContract})"/>
    /// was still open, or if a screen from <see cref="Open{TContract}"/> was. It runs no queued work and closes no mount,
    /// and no screen but one whose close was requested.
    /// </summary>
    /// <remarks>
    /// A mount whose close was requested and still waits for a later pass has that close queued, so it is reported as
    /// work that was never run.
    /// </remarks>
    /// <exception cref="OahuFaultException">The loop faulted, and no run threw its first fault.</exception>
    /// <exception cref="InvalidOperationException">
    /// A failure was recorded and <see cref="TakeFailures"/> never took it: the message names where each came from, and
    /// what was thrown is the inner exception, or an <see cref="AggregateException"/> of them if there were several. Or
    /// work was queued and never run; or a mount was still open, and the message names its contract; or a screen was,
    /// and the message names its contract; or it was called on another thread, or inside a run.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The test loop was finished or disposed.</exception>
    public void Finish()
    {
        CheckThreadAndNotRunning(nameof(Finish));
        if (_ended || DisposedElsewhere)
            throw Over();

        bool left;
        lock (_gate)
        {
            left = _queue.Count > 0;

            // Under the same lock, so that a post from another thread is either checked here or dropped as one after
            // the end.
            Drop();
        }

        End();

        if (!_faultThrown && Loop.GetFirstFault() is { } first)
            throw first;

        var failures = TakeFailures();
        if (failures.Count > 0)
        {
            var thrown = failures.Select(failure => failure.Exception).ToArray();
            throw new InvalidOperationException(
                $"The test loop finished with {failures.Count} failure(s) the test never took, from " +
                string.Join(", ", failures.Select(Where)) + ": a method or an edit called through an exporter threw, " +
                "or a method's task failed or was cancelled. The inner exception is what it threw. Fix it, or call " +
                "TakeFailures and assert on the failure the test expects.",
                thrown.Length == 1 ? thrown[0] : new AggregateException(AggregateMessage, thrown));
        }

        if (left)
        {
            throw new InvalidOperationException(
                "Work was posted to the test loop and never run. Run it with RunPosted or Run before Finish.");
        }

        if (_openMounts.Count > 0)
        {
            // In the order the mounts were registered. A count is written with no culture.
            var contracts = string.Join(", ", _openMounts.OrderBy(mount => mount.Key).Select(mount => mount.Value));
            throw new InvalidOperationException(
                "The test loop finished with " + _openMounts.Count.ToString(CultureInfo.InvariantCulture) +
                " mount(s) still open, of contract(s) " + contracts + ": nothing requested their close. A view model " +
                "closes the child mounts it holds.");
        }

        if (_openScreens.Count > 0)
        {
            var contracts = string.Join(", ", _openScreens.OrderBy(screen => screen.Key).Select(screen => screen.Value));
            throw new InvalidOperationException(
                "The test loop finished with " + _openScreens.Count.ToString(CultureInfo.InvariantCulture) +
                " screen(s) still open, of contract(s) " + contracts + ": nothing closed them. Close each screen Open " +
                "returned, or dispose it.");
        }
    }

    /// <summary>
    /// Ends the test loop without checking: drops what is queued and disposes the loop, on the test loop's thread. After
    /// <see cref="Finish"/>, after a run that ended the test loop, or a second time, it ends nothing more and returns, on
    /// any thread.
    /// </summary>
    /// <remarks>
    /// It runs none of <see cref="Finish"/>'s checks, so a test that fails and disposes the test loop as it unwinds, as a
    /// <see langword="using"/> declaration does, keeps its own exception. That holds on the thread that created the test
    /// loop. A test method that is <see langword="async"/> and awaits outside a run can resume on another thread, where
    /// this throws if the test loop has not ended, and that exception then takes the place of the test's own. Keep the
    /// test method synchronous, and run its async code inside <see cref="Run(Func{Task})"/>.
    /// After a refusal, the next test loop created on the owner thread outside this test loop's runs disposes it if
    /// the thread still records it. If you disposed <see cref="Loop"/> directly and created another test loop,
    /// dispose this instance explicitly on its creating thread outside a run.
    /// It closes no mount that <see cref="Mount{TContract}(TContract, IDisposable)"/> or
    /// <see cref="Mount{TContract}(Func{OahuScope, TContract})"/> returned, and disposes no resource or scope given
    /// with one. After the end, a mount disposed on the test loop's thread closes at once, also one whose close was
    /// still waiting for a pass. A screen from <see cref="Open{TContract}"/> whose close was still waiting is closed as
    /// the test loop ends. So is the stand-in screen of a Mount whose registration failed inside a native call, which
    /// disposes the resource or scope given to Mount last.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Called on another thread, or inside a run, on a test loop that has not ended. When refused on another thread,
    /// the exception carries the loop's first fault, if recorded, and any untaken failures. A single exception is the
    /// inner exception. Several form an <see cref="AggregateException"/> with the fault first. The refusal consumes
    /// none of them, even if a run on the owning thread is already throwing the same fault.
    /// </exception>
    public void Dispose()
    {
        // A test loop that is over had its loop disposed on its own thread: by Finish or Dispose, by a run that timed out
        // or threw the loop's first fault, or by queued work that threw. On another thread, where an async test can
        // resume after that, only the run's context is left to let go of, which is safe on any thread. On the test
        // loop's own thread the end is completed as before, and a second end changes nothing. Either way the test loop
        // counts as disposed from then on. A refusal on a live test loop marks it for recovery by its owner thread.
        if (!IsOnThread)
        {
            if (!DisposeElsewhere())
                throw Abandoned();

            _host.Detach();
            return;
        }

        CheckThreadAndNotRunning(nameof(Dispose));
        if (_ended)
            return;

        End();
    }

    private bool IsOver
    {
        get
        {
            lock (_gate)
                return _over;
        }
    }

    private bool DisposedElsewhere
    {
        get
        {
            lock (_gate)
                return _disposedElsewhere;
        }
    }

    // Records a dispose on another thread, under the lock that ends the test loop: as a dispose if the test loop is
    // over, and as a refusal that abandons it otherwise.
    private bool DisposeElsewhere()
    {
        lock (_gate)
        {
            if (!_over)
            {
                _abandoned = true;
                return false;
            }

            _disposedElsewhere = true;
            return true;
        }
    }

    // On the test loop's thread: whether a dispose on another thread abandoned this test loop, and its end is left to
    // finish here. Not inside one of its runs, which the test is still in.
    private bool IsAbandonedHere
    {
        get
        {
            if (_running)
                return false;

            lock (_gate)
                return _abandoned;
        }
    }

    // Disposes the loop on the test loop's thread, which frees the thread for another test loop.
    private void DisposeLoop()
    {
        if (ReferenceEquals(CurrentOnThread, this))
            t_current = null;
        Loop.Dispose();

        // The loop runs no more passes, so a close that waited for one is requested again, as a host does after its
        // loop ends. It changes nothing for a screen that has closed. Inside a native call that is still running it waits
        // again, for the next end of the test loop. A close can run code of the test's that closes another screen.
        for (var index = 0; index < _closing.Count; index++)
            _closing[index].Dispose();
    }

    private bool IsOnThread => _host.IsOnThread;

    private void CheckRun()
    {
        CheckThreadAndNotRunning("A run");
        if (IsOver)
            throw Over();
    }

    // The context is the test loop's for the length of the run, and the caller's again afterwards.
    private void InRun(Action body)
    {
        var callers = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_host);
        _running = true;
        try
        {
            body();
        }
        catch (OahuFaultException fault) when (Loop.IsFirstFaultDiagnostic(fault))
        {
            // The first fault reached the test, whether the host or the test itself threw the diagnostic.
            _faultThrown = true;
            Drop();
            // The run has ended even if it never reached the posted fault. Dispose the loop on its own thread, which
            // frees the thread for another loop.
            DisposeLoop();
            throw;
        }
        finally
        {
            _running = false;
            SynchronizationContext.SetSynchronizationContext(callers);
        }
    }

    private void CheckThreadAndNotRunning(string what)
    {
        CheckThread(what);
        if (_running)
            throw new InvalidOperationException(what + " cannot be called inside a run of the test loop.");
    }

    // The test loop's own check, made before anything reaches the core, so a call on another thread raises no fault.
    private void CheckThread(string what)
    {
        if (!IsOnThread)
            throw new InvalidOperationException(what + " must be called on the thread that created the test loop.");
    }

    // For Mount, Open and RunAsNativeCall, on the test loop's thread: refuses a test loop that is over, and one whose
    // Loop was disposed directly, where the core would reach the thread's other loop, or none. Only a disposed Loop lets
    // the thread have another loop or test loop, so its own state is the whole check: nothing is asked of another loop.
    private void CheckInForce()
    {
        if (IsOver)
            throw Over();
        if (Loop.IsDisposed)
            throw NotInForce();
    }

    // No object name, as for Over.
    private static ObjectDisposedException NotInForce() =>
        new(null, "The test loop's loop was disposed directly. Mount, Open and RunAsNativeCall are refused, as they " +
            "would reach the thread's other loop, if it has one.");

    // Makes one native call into the core and calls the action inside it. Then throws what the action threw, as
    // itself, or the loop's first fault if the core refused the call and the action never ran.
    private void CallNative(Action action)
    {
        var (ran, thrown) = _nativeCaller.Call(action);
        if (!ran)
        {
            throw Loop.GetFirstFault()
                ?? new InvalidOperationException("The loop refused the native call and recorded no fault.");
        }

        thrown?.Throw();
    }

    // Runs queued work until the queue is empty and, if until is given, until it returns true; waits for work to arrive
    // while it is false. The clock started before the test's own call.
    private void RunQueued(Stopwatch clock, Func<bool>? until)
    {
        while (true)
        {
            Action? next = null;
            lock (_gate)
            {
                while (true)
                {
                    // The time is checked before each piece of work is taken, also after a wait.
                    var left = RunTimeout - clock.Elapsed;
                    if (left <= TimeSpan.Zero || _queue.TryDequeue(out next))
                        break;
                    if (until is null || until())
                        return;
                    Monitor.Wait(_gate, (int)Math.Ceiling(Math.Min(left.TotalMilliseconds, int.MaxValue)));
                }
            }

            if (next is null)
            {
                if (Loop.GetFirstFault() is { } first)
                    throw first;
                throw TimedOut();
            }

            var ran = false;
            try
            {
                next();
                ran = true;
            }
            finally
            {
                // Queued work threw: the test loop is over, as the app would be, and its loop is disposed here.
                if (!ran)
                {
                    Drop();
                    DisposeLoop();
                }
            }
        }
    }

    // No object name: the exception would add it to Message in the runtime's text, which reads the UI culture, as
    // Message is read. The message says what is over.
    private static ObjectDisposedException Over() =>
        new(null, "The test loop is over. Posted work threw, a run timed out, a run threw this loop's " +
            "first-fault diagnostic, or the loop was finished or disposed.");

    // The text of the runtime's check, which reads the UI culture as it throws. A time span is written with no culture.
    private static ArgumentOutOfRangeException NotPositive(TimeSpan value) =>
        new(nameof(value), value, "value ('" + value + "') must be greater than '" + TimeSpan.Zero + "'.");

    // The text of the runtime's check, which reads the UI culture as it throws. The parameter's name is kept, as a
    // test checks it, though the exception adds it to Message in the runtime's text, which reads the UI culture, as
    // Message is read.
    private static ArgumentNullException NullArgument(string paramName) => new(paramName, "Value cannot be null.");

    // A run that timed out ends the test loop and disposes its loop here, as queued work that threw does. What the run
    // was waiting for may still post, and is dropped.
    private TimeoutException TimedOut()
    {
        Drop();
        DisposeLoop();
        return new("The test loop's run lasted longer than its RunTimeout of " + RunTimeout + ".");
    }

    private void ThrowFirstFault() => throw Loop.GetFirstFault()!;

    // Where a failure came from, as Finish names it: the contract and the member, or the contract alone.
    private static string Where(OahuFailure failure) =>
        failure.MemberName is { } member ? failure.ContractName + "." + member : failure.ContractName ?? "no contract";

    // A run on the owning thread may already be throwing the recorded fault. A refusal on another thread can
    // carry it too. Reading the fault and failures leaves them available even if nobody observes the refusal.
    private InvalidOperationException Abandoned()
    {
        var observed = new List<Exception>();
        if (Loop.GetFirstFault() is { } first)
            observed.Add(first);
        observed.AddRange(_host.PeekFailures().Select(failure => failure.Exception));

        return observed.Count switch
        {
            0 => new InvalidOperationException(AbandonedMessage),
            1 => new InvalidOperationException(AbandonedMessage + ObservedMessage, observed[0]),
            _ => new InvalidOperationException(AbandonedMessage + ObservedMessage,
                new AggregateException(AggregateMessage, observed)),
        };
    }

    private void Enqueue(Action action)
    {
        lock (_gate)
        {
            if (_over)
                return;
            _queue.Enqueue(action);
            Monitor.Pulse(_gate);
        }
    }

    private void Drop()
    {
        lock (_gate)
        {
            _over = true;
            _queue.Clear();
        }
    }

    private void End()
    {
        _ended = true;
        Drop();
        _host.Detach();
        DisposeLoop();
    }

    // The screen of a mount the test loop gives: only its contract's name, for Finish, and whether its native close has
    // run. It is never connected, subscribed or called.
    private sealed class StandIn(string contractName)
    {
        public string ContractName => contractName;

        public bool IsClosed { get; private set; }

        public void Close() => IsClosed = true;
    }

    // Creates the stand-in screen. It reports the exporter's own hash, so the core's contract check runs and passes, and
    // it touches nothing of the exporter.
    private sealed class StandInProvider(ulong contractHash) : IOahuScreenProvider<StandIn>
    {
        public ulong ContractHash => contractHash;

        StandIn IOahuScreenProvider<StandIn>.CreateScreen(OahuExporter exporter) => new(exporter.ContractName);
    }

    // The frame of a call the native side makes. Run enters the core's native call; CallMember calls the pending
    // action through Call, catching what it throws, so the exporter reports no failure and raises no fault for it.
    private sealed class NativeCaller() : OahuExporter("OahuTestNativeCall", 0)
    {
        private Action? _pending;
        private bool _ran;
        private ExceptionDispatchInfo? _thrown;

        // A call made inside the action has its own pending action, and puts the outer call's back.
        public (bool Ran, ExceptionDispatchInfo? Thrown) Call(Action action)
        {
            var outer = (_pending, _ran, _thrown);
            (_pending, _ran, _thrown) = (action, false, null);
            try
            {
                Run(0, default);
                return (_ran, _thrown);
            }
            finally
            {
                (_pending, _ran, _thrown) = outer;
            }
        }

        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            var action = _pending!;
            _pending = null;
            Call(argument, () =>
            {
                _ran = true;
                try
                {
                    action();
                }
                catch (Exception thrown)
                {
                    _thrown = ExceptionDispatchInfo.Capture(thrown);
                }
            });
        }
    }

    // The loop's dispatcher and fault sink, and the context of a run: kept out of the public surface.
    private sealed class Host(OahuTestLoop owner)
        : SynchronizationContext, IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
    {
        private readonly Thread _thread = Thread.CurrentThread;
        private readonly List<OahuFailure> _failures = [];
        private volatile OahuTestLoop? _owner = owner;

        public bool IsOnThread => ReferenceEquals(Thread.CurrentThread, _thread);

        // An incomplete await can retain this context after Finish or Dispose.
        public void Detach() => _owner = null;

        // Always true, and never throws: after the end, the work is dropped.
        public bool TryPost(Action action)
        {
            _owner?.Enqueue(action);
            return true;
        }

        // A test's process goes on after a fault. The end of the app is queued instead, behind the work already
        // queued, and the run that reaches it throws the loop's first fault to the test, from the run and never
        // through the code that raised the fault.
        public void HandleFatalFault(Exception cause)
        {
            var testLoop = _owner;
            testLoop?.Enqueue(testLoop.ThrowFirstFault);
        }

        // Recorded also after the end: a test may still take it.
        public void ReportFailure(OahuFailure failure)
        {
            lock (_failures)
                _failures.Add(failure);
        }

        // The failures nobody has taken, left in place.
        public IReadOnlyList<OahuFailure> PeekFailures()
        {
            lock (_failures)
                return _failures.Count == 0 ? [] : _failures.ToArray();
        }

        public IReadOnlyList<OahuFailure> TakeFailures()
        {
            lock (_failures)
            {
                if (_failures.Count == 0)
                    return [];

                var taken = _failures.ToArray();
                _failures.Clear();
                return taken;
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => _owner?.Enqueue(() => d(state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (!IsOnThread)
                throw new NotSupportedException("The test loop's context cannot send from another thread.");
            d(state);
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}
