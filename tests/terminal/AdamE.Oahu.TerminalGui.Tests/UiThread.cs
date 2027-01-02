using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.TerminalGui.Tests;

/// <summary>
/// Runs a test's body on a thread of its own, which stands in for the UI thread. The host makes itself the thread's
/// synchronization context and keeps state for the thread, and a test runner's thread has to keep its own.
/// </summary>
internal static class UiThread
{
    internal static void Run(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("The test's UI thread did not finish within 30 seconds.");
        failure?.Throw();
    }
}

/// <summary>A started host whose passes the test runs by hand, and what reached its sinks.</summary>
internal sealed class ManualHost : IDisposable
{
    internal readonly List<OahuFailure> Failures = [];
    internal readonly List<Exception> Faults = [];
    internal readonly List<(Exception Cause, int Thread)> Ended = [];
    internal readonly List<OahuTraceEvent> Events = [];
    private bool _ended;

    internal ManualHost(bool handlers = true)
    {
        var options = handlers
            ? new OahuHostOptions { OnFailure = Failures.Add, OnFault = Faults.Add, OnTrace = Events.Add }
            : null;
        Host = new TerminalGuiThreadHost(options, cause =>
        {
            lock (Ended)
                Ended.Add((cause, Environment.CurrentManagedThreadId));
        });
        Loop = Host.Start();
    }

    internal TerminalGuiThreadHost Host { get; }

    internal OahuLoop Loop { get; }

    internal MountRegistry Mounts => Host.Mounts;

    internal void Pump() => Host.Pump();

    internal void End()
    {
        if (_ended)
            return;
        _ended = true;
        Host.End();
    }

    public void Dispose() => End();
}

internal sealed class Observer<T>(Action<T> receive) : IObserver<T>
{
    public void OnNext(T value) => receive(value);
    public void OnCompleted() { }
    public void OnError(Exception error) => throw error;
}
