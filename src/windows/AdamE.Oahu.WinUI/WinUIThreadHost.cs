using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.WinUI;

/// <summary>The loop's dispatcher and sinks, created on the UI thread. Only tests supply an endProcess that returns.</summary>
internal sealed partial class WinUIThreadHost(
    Func<Action, bool> tryEnqueue, OahuHostOptions? options, Action<Exception> endProcess)
    : IOahuDispatcher, IOahuFailureSink, IOahuFaultSink
{
    // IsOnThread must keep working even after the queue shuts down.
    private readonly int _threadId = Environment.CurrentManagedThreadId;

    internal OahuLoop CreateLoop() => new(this, this, this) { OnTrace = options?.OnTrace };

    public bool IsOnThread => Environment.CurrentManagedThreadId == _threadId;

    // DispatcherQueue already serializes posts at normal priority and reports refusal during shutdown.
    public bool TryPost(Action action) => tryEnqueue(() => Run(action));

    // A posted loop turn can deliver several sources and several rounds of changes. Finish its
    // refreshes before the next dispatcher item, without changing the core or posting another turn.
    [ThreadStatic]
    private static List<Action>? t_refreshes;

    internal static void AfterDelivery(Action refresh)
    {
        if (t_refreshes is { } pending) pending.Add(refresh);
        else refresh();
    }

    private void Run(Action action)
    {
        var outer = t_refreshes;
        var pending = new List<Action>();
        t_refreshes = pending;
        try { action(); }
        finally { t_refreshes = outer; }

        // The loop has returned, so it can no longer report a throwing refresh for us.
        try
        {
            foreach (var refresh in pending) refresh();
        }
        catch (Exception error)
        {
            try { HandleFatalFault(error); }
            catch { OahuLoop.EndProcess(error); }
        }
    }

    public void ReportFailure(OahuFailure failure)
    {
        if (options?.OnFailure is { } report)
            report(failure);
        else
            OutputDebugString(OahuExceptionDescription.DescribeFailure(failure) + "\n");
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
        if (options?.OnFault is { } report)
            report(cause);
        else
            OutputDebugString("An Oahu fault ends the app: " + OahuExceptionDescription.Describe(cause) + "\n");

        // A worker can fault even after the UI thread has stopped taking posts.
        endProcess(cause);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "OutputDebugStringW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial void OutputDebugString(string text);
}
