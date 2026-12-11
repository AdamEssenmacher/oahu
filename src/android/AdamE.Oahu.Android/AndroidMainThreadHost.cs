using System.Collections.Concurrent;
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
    /// <remarks>Only a test passes calls that return.</remarks>
    internal AndroidMainThreadHost(OahuHostOptions? options, Action<Exception> endProcess, Action<string> failFast)
    {
        _threadId = System.Environment.CurrentManagedThreadId;
        _handler = new Handler(Looper.MainLooper!);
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
    /// reference, as <c>Handler.Post(Action)</c> would, and the actions run in the order they were queued. The main
    /// looper never quits, so <c>Handler.post</c> does not refuse in practice; if it did, the action would stay queued
    /// with no run to take it.
    /// </remarks>
    public bool TryPost(Action action)
    {
        Interlocked.Increment(ref _posts);
        _runner.Enqueue(action);
        return _handler.Post(_runner);
    }

    // What the handler throws is a fault, as the core says.
    public void ReportFailure(Exception exception) => _onFailure(exception);

    // If the handler throws, the loop ends the process itself, naming what it threw.
    public void HandleFatalFault(Exception cause)
    {
        _onFault(cause);
        _endProcess(cause);
    }

    // The defaults read nothing of the exception that is the app's code: not its Message or ToString, which could
    // throw, block or raise another fault inside the failure or fault path. They write its type and stack trace.
    internal static void LogFailure(Exception exception) =>
        Log.Error(LogTag, "An Oahu method failed: " + Describe(exception));

    internal static void LogFault(Exception cause) =>
        Log.Error(LogTag, "An Oahu fault ends the app: " + Describe(cause));

    /// <summary>
    /// The exception's type, the message of an exception of Oahu's own, which Oahu wrote, and the stack trace, each
    /// read under a guard.
    /// </summary>
    internal static string Describe(Exception exception)
    {
        var text = TypeName(exception);
        if (exception is OahuFaultException or Wire.OahuFormatException)
            text += ": " + Guarded(() => exception.Message);

        var stackTrace = Guarded(() => exception.StackTrace);
        return string.IsNullOrEmpty(stackTrace) ? text : text + "\n" + stackTrace;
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
        private readonly ConcurrentQueue<Action> _actions = new();

        internal void Enqueue(Action action) => _actions.Enqueue(action);

        public void Run()
        {
            try
            {
                if (_actions.TryDequeue(out var action))
                    action();
            }
            catch (Exception fault)
            {
                host.EndAfterThrow(fault);
            }
        }
    }
}
