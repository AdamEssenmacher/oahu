using System.Diagnostics;
using AdamE.Oahu.Hosting;
using Terminal.Gui.App;

namespace AdamE.Oahu.TerminalGui;

/// <summary>
/// The loop's dispatcher, synchronization context and sinks for one run on a Terminal.Gui UI thread. Only tests
/// supply an endProcess that returns.
/// </summary>
/// <remarks>
/// <para>
/// Terminal.Gui's own <c>IApplication.Invoke</c> and the <c>Post</c> of the context it installs for a session run
/// the callback at once when they are called on the UI thread, so neither can be the loop's <c>TryPost</c>. This host
/// owns a first-in, first-out queue shared by every thread and runs it from the application's <c>Iteration</c>
/// event, which the main loop raises on the UI thread at the start of each iteration, before it reads input and
/// draws. That loop iterates at a fixed rate whether or not there is input, so a post from a worker thread needs no
/// wake-up: the next iteration finds it.
/// </para>
/// <para>
/// A pass runs the callbacks that were queued when it started. One queued during a pass waits for the next pass, so
/// the loop's turn never runs inside the call that posted it. An iteration goes on to another pass while the queue
/// holds work, for a few milliseconds: the code after each of several awaits in a row would otherwise wait a whole
/// iteration, and code that never stops awaiting would otherwise keep the main loop from its input and its drawing.
/// </para>
/// </remarks>
internal sealed class TerminalGuiThreadHost(OahuHostOptions? options, Action<Exception> endProcess)
    : SynchronizationContext, IOahuDispatcher, IOahuFailureSink, IOahuFaultSink
{
    [ThreadStatic]
    private static TerminalGuiThreadHost? t_active;

    // The host whose queued callback is running on this thread. A posted loop turn can deliver several sources and
    // several rounds of changes, and what a view does about them waits for the callback to return.
    [ThreadStatic]
    private static TerminalGuiThreadHost? t_delivering;

    // How long an iteration of the main loop goes on starting passes. The main loop iterates some forty times a
    // second, so this is a fraction of an iteration's time.
    private static readonly TimeSpan s_passesFor = TimeSpan.FromMilliseconds(5);

    // IsOnThread must keep working after the queue has stopped.
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Queue<Action> _pending = new();

    // What runs when a queued callback has returned: the handlers of the events it delivered, then the refreshes it
    // asked for. They are the host's, not one callback's: a handler that runs a dialog leaves the rest to the passes
    // the dialog's session runs. UI thread only.
    private readonly Queue<Action> _handlers = new();
    private readonly Queue<Action> _refreshes = new();

    // A fault on another thread stops this one before it gives the terminal back, as StopDrawing says.
    private readonly object _parking = new();
    private bool _running;
    private bool _parked;
    private bool _faultedElsewhere;
    private SynchronizationContext? _previous;
    private OahuLoop? _loop;
    private IApplication? _app;
    private bool _stopped;

    /// <summary>The host running on the calling thread, or null outside a run.</summary>
    internal static TerminalGuiThreadHost? Active => t_active;

    internal MountRegistry Mounts => field ??= new MountRegistry(this);

    internal IReadOnlyList<OahuOpenScreen> OpenScreens => _loop?.OpenScreens ?? [];

    public bool IsOnThread => Environment.CurrentManagedThreadId == _thread;

    public override SynchronizationContext CreateCopy() => this;

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        // A continuation posted after the run has ended has no thread left to run on.
        TryPost(() => d(state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (!IsOnThread)
            throw new NotSupportedException("Use Post to dispatch work to the Terminal.Gui thread.");
        d(state);
    }

    public bool TryPost(Action action)
    {
        lock (_pending)
        {
            if (_stopped)
                return false;
            _pending.Enqueue(action);
            return true;
        }
    }

    /// <summary>Makes this the thread's context and creates its loop. Call on the UI thread, once.</summary>
    internal OahuLoop Start()
    {
        if (t_active is not null)
            throw new InvalidOperationException("This thread is already inside OahuScreens.Run.");
        _previous = Current;
        SetSynchronizationContext(this);
        try
        {
            _loop = new OahuLoop(this, this, this) { OnTrace = options?.OnTrace };
        }
        catch
        {
            SetSynchronizationContext(_previous);
            throw;
        }
        t_active = this;
        return _loop;
    }

    /// <summary>Runs the root the factory builds until its session ends, then takes the host down.</summary>
    internal void Run(IApplication app, Func<IRunnable> createRoot)
    {
        EventHandler<EventArgs<IApplication?>> iterate = (_, _) =>
        {
            ParkAfterFault();
            Iterate(s_passesFor);
        };
        // Each session begins by installing Terminal.Gui's context, whose Post runs inline on this thread.
        EventHandler<SessionTokenEventArgs> begun = (_, _) => KeepContext();
        Start();
        Volatile.Write(ref _app, app);
        lock (_parking)
            _running = true;
        try
        {
            app.Iteration += iterate;
            app.SessionBegun += begun;
            try
            {
                var root = createRoot()
                    ?? throw new InvalidOperationException("The factory given to OahuScreens.Run returned no runnable.");
                try
                {
                    app.Run(root);
                }
                finally
                {
                    ParkAfterFault();

                    // The views release their subscriptions and leases while the loop is still the thread's.
                    (root as IDisposable)?.Dispose();
                }
            }
            finally
            {
                app.SessionBegun -= begun;
                app.Iteration -= iterate;
            }
        }
        finally
        {
            try
            {
                End();
            }
            finally
            {
                // From here on nothing stops for a fault on another thread, and so none waits for it. A fault that
                // was raised before this does not find the process ended by the return from Main first.
                lock (_parking)
                {
                    if (_faultedElsewhere)
                        Park();
                    _running = false;
                }

                Volatile.Write(ref _app, null);
            }
        }
    }

    private void KeepContext()
    {
        if (IsOnThread && !_stopped)
            SetSynchronizationContext(this);
    }

    /// <summary>
    /// What an iteration of the main loop runs: a pass, and further passes while the queue holds work and the time
    /// given for them lasts.
    /// </summary>
    internal void Iterate(TimeSpan passesFor)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            Pump();
            lock (_pending)
            {
                if (_pending.Count == 0)
                    return;
            }

            if (Stopwatch.GetElapsedTime(started) >= passesFor)
                return;
        }
    }

    /// <summary>One pass of the queue: the callbacks queued when it starts, in order.</summary>
    internal void Pump()
    {
        // A handler that began a session, as one that shows a dialog does, is still running, and this pass is one
        // of that session's. What waited behind the handler runs now, not when the dialog closes.
        if (_handlers.Count > 0 || _refreshes.Count > 0)
            Execute(null);

        int count;
        lock (_pending)
            count = _pending.Count;

        while (count-- > 0)
        {
            Action? action;
            // A session run inside a callback pumps too, and may have taken what this pass counted.
            lock (_pending)
            {
                if (!_pending.TryDequeue(out action))
                    return;
            }
            Execute(action);
        }
    }

    /// <summary>
    /// Runs the refresh when the callback delivering on this thread has returned, after the handlers of the events
    /// it delivered, or at once outside one.
    /// </summary>
    internal static void AfterDelivery(Action refresh)
    {
        if (t_delivering is { } host)
            host._refreshes.Enqueue(refresh);
        else
            refresh();
    }

    /// <summary>
    /// Runs an event's handler when the callback delivering on this thread has returned, before the refreshes it
    /// asked for, or at once outside one. The loop has ended its turn by then, so the handler can begin a session.
    /// </summary>
    internal static void HandleAfterDelivery(Action handler)
    {
        if (t_delivering is { } host)
            host._handlers.Enqueue(handler);
        else
            handler();
    }

    private void Execute(Action? action)
    {
        try
        {
            if (action is not null)
            {
                var outer = t_delivering;
                t_delivering = this;
                try
                {
                    action();
                }
                finally
                {
                    t_delivering = outer;
                }
            }

            // The loop has returned, so it can no longer report a throwing handler or refresh for us.
            while (_handlers.TryDequeue(out var next) || _refreshes.TryDequeue(out next))
                next();
        }
        catch (Exception error)
        {
            // A continuation, a handler or a refresh that throws would otherwise end Terminal.Gui's session from
            // inside it.
            try
            {
                HandleFatalFault(error);
            }
            catch
            {
                OahuLoop.EndProcess(error);
            }
        }
    }

    /// <summary>
    /// Closes what is still mounted, disposes the loop, stops taking posts and runs those already taken.
    /// </summary>
    internal void End()
    {
        try
        {
            Mounts.CloseAll();
        }
        finally
        {
            try
            {
                // Before the queue stops: a dispatcher that refuses work stops a loop that is not disposed.
                _loop?.Dispose();
            }
            finally
            {
                lock (_pending)
                    _stopped = true;
                try
                {
                    // A close requested inside a native call waited for a pass that will not come.
                    Mounts.CloseAll();

                    // Keep the promise to run every accepted callback exactly once, including a continuation
                    // that raced the end of the session.
                    while (true)
                    {
                        Action? action;
                        lock (_pending)
                        {
                            if (!_pending.TryDequeue(out action))
                                break;
                        }
                        Execute(action);
                    }
                }
                finally
                {
                    SetSynchronizationContext(_previous);
                    t_active = null;
                }
            }
        }
    }

    public void ReportFailure(OahuFailure failure)
    {
        if (options?.OnFailure is { } report)
        {
            report(failure);
            return;
        }

        // Terminal.Gui owns the screen, so a line written to a terminal would be drawn over the app.
        var text = OahuExceptionDescription.DescribeFailure(failure);
        Logging.Error(text, "Oahu", "");
        if (Console.IsErrorRedirected)
            Console.Error.WriteLine(text);
    }

    // A factory failure or the last outgoing view can release resources outside the core's close.
    internal void ReportCleanupFailure(OahuFailure failure)
    {
        try
        {
            ReportFailure(failure);
        }
        catch (Exception fault)
        {
            HandleFatalFault(fault);
        }
    }

    public void HandleFatalFault(Exception cause)
    {
        try
        {
            StopDrawing();
            RestoreTerminal();
            if (options?.OnFault is { } report)
                report(cause);
            else
                Console.Error.WriteLine("An Oahu fault ends the app: " + OahuExceptionDescription.Describe(cause));
        }
        finally
        {
            // A worker can fault even after the UI thread has stopped taking posts.
            endProcess(cause);
        }
    }

    // The UI thread draws in every iteration of the main loop. A frame it wrote after the terminal was given back
    // would go to the shell's screen, over the report of the fault, and hide the cursor again. So a fault on another
    // thread first asks the UI thread to stop, and waits until it has: at the start of its next iteration, where it
    // is inside nothing of the library's, or as its session ends. The wait is for two seconds at most, because the
    // UI thread may be blocked in the app's code, and then it is not drawing either. A fault on the UI thread, or
    // outside a run, waits for nothing.
    private void StopDrawing()
    {
        if (IsOnThread)
            return;

        lock (_parking)
        {
            _faultedElsewhere = true;
            if (_running && !_parked)
                Monitor.Wait(_parking, TimeSpan.FromSeconds(2));
        }
    }

    private void ParkAfterFault()
    {
        lock (_parking)
        {
            if (_faultedElsewhere)
                Park();
        }
    }

    // The process is ending on the thread that faulted, and this thread does nothing more until it has. Call with
    // the lock held: the wait gives it up, and nothing that wakes the thread lets it leave.
    private void Park()
    {
        _parked = true;
        Monitor.PulseAll(_parking);
        while (true)
            Monitor.Wait(_parking);
    }

    // The end of the process runs no cleanup, and Terminal.Gui has the terminal on the alternate screen, with the
    // cursor hidden and the mouse reported. Left so, the shell the app was started from shows no report of the fault
    // and prints a sequence for every move of the mouse. Disposing the driver's output writes what the end of a
    // session writes to give those back. It is the library's code, not the app's, and it gets two seconds on a
    // thread of its own: the fault can be on any thread, and the UI thread may hold what the output waits for. The
    // terminal's raw input mode is the input's to restore, which the library offers no way to ask for from here.
    private void RestoreTerminal()
    {
        if (Volatile.Read(ref _app)?.Driver is not { } driver)
            return;

        var restore = new Thread(() =>
        {
            try
            {
                driver.GetOutput().Dispose();
            }
            catch
            {
                // The process is ending for the fault. A terminal that could not be restored does not replace it.
            }
        })
        {
            IsBackground = true,
            Name = "Oahu terminal restore",
        };
        restore.Start();
        restore.Join(TimeSpan.FromSeconds(2));
    }
}
