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
    public bool TryPost(Action action) => tryEnqueue(action);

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
