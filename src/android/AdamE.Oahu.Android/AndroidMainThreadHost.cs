using AdamE.Oahu.Hosting;
using Android.OS;
using Android.Util;

namespace AdamE.Oahu.Android;

/// <summary>
/// The dispatcher, failure sink and fault sink of the main thread's loop. Created on the main thread, by
/// <see cref="OahuScreens"/>, and kept for the life of the process.
/// </summary>
internal sealed class AndroidMainThreadHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
{
    internal const string LogTag = "Oahu";

    // The main thread, by its managed ID, so that IsOnThread makes no JNI call and is safe on any thread.
    private readonly int _threadId;
    private readonly Handler _handler;
    private readonly Runner _runner;
    private readonly Action<Exception> _onFailure;
    private readonly Action<Exception> _onFault;
    private readonly Action<Exception> _endProcess;
    private readonly Action<string> _failFast;
    private readonly Func<Java.Lang.IRunnable, bool> _post;

    // How many actions TryPost has taken. For tests.
    private int _posts;

    internal AndroidMainThreadHost(OahuHostOptions? options)
        : this(options, OahuLoop.EndProcess, System.Environment.FailFast)
    {
    }

    /// <summary>
    /// Creates the host on the main thread, with the call that ends the process after a fault, and the fail-fast that
    /// ends it when a fault handler throws.
    /// </summary>
    /// <remarks>
    /// Only a test passes calls that return, or a <paramref name="post"/> in place of the main looper's
    /// <c>Handler.post</c>.
    /// </remarks>
    internal AndroidMainThreadHost(
        OahuHostOptions? options,
        Action<Exception> endProcess,
        Action<string> failFast,
        Func<Java.Lang.IRunnable, bool>? post = null)
    {
        _threadId = System.Environment.CurrentManagedThreadId;
        _handler = new Handler(Looper.MainLooper!);
        _post = post ?? _handler.Post;
        _runner = new Runner(this);
        _onFailure = options?.OnFailure ?? LogFailure;
        _onFault = options?.OnFault ?? LogFault;
        _endProcess = endProcess;
        _failFast = failFast;
    }

    /// <summary>How many actions <see cref="TryPost"/> has taken. Any thread. For tests.</summary>
    internal int Posts => Volatile.Read(ref _posts);

    public bool IsOnThread => System.Environment.CurrentManagedThreadId == _threadId;

    /// <remarks>
    /// The action waits in a queue of the runner's, and the runner, one Java object for the life of the host, is posted
    /// once for each action: each run takes the oldest action. So a post allocates no Java object and no global
    /// reference, as <c>Handler.Post(Action)</c> would, and the actions run in the order they were queued. The queue's
    /// lock is held across <c>Handler.post</c>, so a run cannot take the action before the post is decided: a refused
    /// or throwing post takes this action back off the tail, and it never runs, while each accepted post leaves
    /// exactly one action for exactly one run.
    /// </remarks>
    public bool TryPost(Action action)
    {
        Interlocked.Increment(ref _posts);
        return _runner.Post(action);
    }

    // What the handler throws is a fault, as the core says.
    public void ReportFailure(Exception exception) => _onFailure(exception);

    // If the handler throws, the loop ends the process itself, naming what it threw.
    public void HandleFatalFault(Exception cause)
    {
        _onFault(cause);
        _endProcess(cause);
    }

    // The defaults call no virtual member of the exception, which can be the app's code and could throw, block, or
    // raise another fault inside the failure or fault path, and format no stack trace, whose text reads the UI culture.
    // They write the types of the exception and of its inner exceptions, and the message of an exception of Oahu's
    // own, which Oahu wrote. The fault default leaves the stack out: the process ends at once after it.
    internal static void LogFailure(Exception exception) =>
        Log.Error(LogTag, "An Oahu method failed: " + Describe(exception));

    internal static void LogFault(Exception cause) =>
        Log.Error(LogTag, "An Oahu fault ends the app: " + Describe(cause));

    private const int MaxInnerDepth = 4;
    private const int MaxInnerCount = 16;

    /// <summary>
    /// The exception's type, the message of an exception of Oahu's own, and the same for its inner exceptions, as far
    /// as <see cref="MaxInnerDepth"/> levels and <see cref="MaxInnerCount"/> at each. Reads no virtual member of an
    /// exception.
    /// </summary>
    internal static string Describe(Exception exception)
    {
        var text = new System.Text.StringBuilder();
        Describe(exception, text, 0);
        return text.ToString();
    }

    private static void Describe(Exception exception, System.Text.StringBuilder text, int depth)
    {
        text.Append(TypeName(exception));
        // Sealed types that only Oahu creates, with a message Oahu wrote.
        if (exception is OahuFaultException or Wire.OahuFormatException)
            text.Append(": ").Append(Guarded(() => exception.Message));

        if (depth == MaxInnerDepth)
            return;

        // InnerExceptions and InnerException are not virtual.
        IReadOnlyList<Exception>? inner = null;
        try
        {
            inner = exception is AggregateException aggregate
                ? aggregate.InnerExceptions
                : exception.InnerException is { } single ? [single] : null;
        }
        catch (Exception unexpected)
        {
            text.Append(" (reading its inner exceptions threw ").Append(TypeName(unexpected)).Append(')');
        }

        if (inner is null)
            return;

        for (var index = 0; index < inner.Count; index++)
        {
            if (index == MaxInnerCount)
            {
                text.Append('\n').Append(' ', 2 * (depth + 1)).Append("and ").Append(inner.Count - index).Append(" more");
                break;
            }

            text.Append('\n').Append(' ', 2 * (depth + 1)).Append("inner: ");
            Describe(inner[index], text, depth + 1);
        }
    }

    private static string TypeName(Exception exception)
    {
        var type = exception.GetType();
        return type.FullName ?? type.Name;
    }

    private static string? Guarded(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception unexpected)
        {
            return "(reading it threw " + TypeName(unexpected) + ")";
        }
    }

    // A backstop for a posted action that throws. The loop's actions catch what the code they run throws and raise it
    // as a fault, so this is reached only through a defect of the core's. It is kept because on .NET Android an
    // exception that leaves a Java callback goes on into the JVM as a Java exception, which the host must not let
    // happen. It does what the loop does with a fault: the fault sink has it, and if the sink throws, the process
    // ends with a fail-fast that names the fault's type and what the sink threw. In an app the sink ends the process,
    // so a fault the loop has already handed over never gets here a second time.
    private void EndAfterThrow(Exception fault)
    {
        try
        {
            HandleFatalFault(fault);
        }
        catch (Exception sinkFailure)
        {
            _failFast(
                "An Oahu fault ended the app: " + TypeName(fault) + ". The fault sink threw " + TypeName(sinkFailure) +
                " as it handled it.");
        }
    }

    /// <summary>The one Java runnable the host posts, once for each queued action.</summary>
    internal sealed class Runner(AndroidMainThreadHost host) : Java.Lang.Object, Java.Lang.IRunnable
    {
        // A ring of the queued actions, oldest at _head. Under _lock.
        private readonly Lock _lock = new();
        private Action?[] _actions = new Action?[16];
        private int _head;
        private int _count;

        /// <summary>Queues the action and posts this runnable for it; takes the action back if the post fails.</summary>
        internal bool Post(Action action)
        {
            lock (_lock)
            {
                if (_count == _actions.Length)
                    Grow();
                _actions[(_head + _count) % _actions.Length] = action;
                _count++;

                var accepted = false;
                try
                {
                    accepted = host._post(this);
                }
                finally
                {
                    // Still the tail: no run can take an action while the lock is held.
                    if (!accepted)
                        _actions[(_head + --_count) % _actions.Length] = null;
                }

                return accepted;
            }
        }

        public void Run()
        {
            try
            {
                Action? action;
                lock (_lock)
                {
                    if (_count == 0)
                        return;
                    action = _actions[_head];
                    _actions[_head] = null;
                    _head = (_head + 1) % _actions.Length;
                    _count--;
                }

                action!();
            }
            catch (Exception fault)
            {
                host.EndAfterThrow(fault);
            }
        }

        private void Grow()
        {
            var larger = new Action?[_actions.Length * 2];
            for (var index = 0; index < _count; index++)
                larger[index] = _actions[(_head + index) % _actions.Length];
            _actions = larger;
            _head = 0;
        }
    }
}
