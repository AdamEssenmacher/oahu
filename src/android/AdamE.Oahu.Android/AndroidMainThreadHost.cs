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

    internal AndroidMainThreadHost(OahuHostOptions? options)
        : this(options, OahuLoop.EndProcess)
    {
    }

    /// <summary>Creates the host on the main thread, with the call that ends the process after a fault.</summary>
    /// <remarks>Only a test passes an <paramref name="endProcess"/> that returns.</remarks>
    internal AndroidMainThreadHost(OahuHostOptions? options, Action<Exception> endProcess)
    {
        _threadId = System.Environment.CurrentManagedThreadId;
        _handler = new Handler(Looper.MainLooper!);
        _runner = new Runner(this);
        _onFailure = options?.OnFailure ?? LogFailure;
        _onFault = options?.OnFault ?? LogFault;
        _endProcess = endProcess;
    }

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

    private static void LogFailure(Exception exception) =>
        Log.Error(LogTag, "An Oahu method failed: " + exception);

    private static void LogFault(Exception cause) =>
        Log.Error(LogTag, "An Oahu fault ends the app: " + cause);

    // Ends the process after a posted action threw. The loop's actions throw nothing, so this is a broken rule of the
    // seam: a fault, and nothing of it may reach the JVM. The handler runs first, as for any fault; what it throws is
    // dropped, since the process ends next.
    private void EndAfterThrow(Exception fault)
    {
        try
        {
            _onFault(fault);
        }
        catch (Exception)
        {
            // The process ends next either way.
        }

        _endProcess(fault);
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
