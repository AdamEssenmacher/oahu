using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace AdamE.Oahu.Hosting;

/// <summary>
/// Ends the process with an end of the app, once: the first call raises <see cref="AppDomain.UnhandledException"/>
/// and fails fast, and no later call raises the event again.
/// </summary>
/// <remarks>
/// <para>
/// A handler of the event is the app's code, and it can raise a fault of its own, as a crash reporter does that
/// breaks a rule of the seam while it records the crash. Without this, that fault would raise the event again from
/// inside the handler, and so on, and the process would end with the last of them instead of the first. A fault on
/// another thread would run the handlers a second time, at the same time as the first.
/// </para>
/// <para>
/// The first caller becomes a foreground thread so normal shutdown waits for it. A dedicated thread enforces the
/// reporting deadline even when a handler blocks and no second fault occurs. A handler that reenters on the first
/// thread fails fast immediately. A second caller on another thread can also fail fast when its wait expires or is
/// interrupted. Every path uses the first caller's exception.
/// </para>
/// <para>
/// The process has one of these, in <see cref="OahuLoop.EndProcess"/>. Only the core's tests make others, with
/// stand-ins for what prepares the process for reporting, raises the event, fails fast and waits.
/// </para>
/// </remarks>
internal sealed class ProcessEnding(
    Action<OahuFaultException> prepareForReporting,
    Action<object> raiseUnhandledException,
    Action<string, Exception> failFast,
    Action<TimeSpan> wait)
{
    /// <summary>The time allowed for crash handlers to record the fault.</summary>
    internal static readonly TimeSpan ReportingTime = TimeSpan.FromSeconds(5);

    // The end of the app the process is ending with, set by the first call, and the thread that made that call.
    private OahuFaultException? _end;
    private int _thread;

    /// <summary>
    /// The implementation used by <see cref="OahuLoop.EndProcess"/>.
    /// </summary>
    public static ProcessEnding OfTheProcess { get; } = new(
        PrepareForReporting,
        ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent,
        Environment.FailFast,
        Sleep);

    /// <summary>Ends the process with <paramref name="end"/>, or with the end of the app it is already ending with.</summary>
    public void End(OahuFaultException end)
    {
        var first = Interlocked.CompareExchange(ref _end, end, null);
        if (first is null)
        {
            Volatile.Write(ref _thread, Environment.CurrentManagedThreadId);
            try
            {
                prepareForReporting(end);
                raiseUnhandledException(end);
            }
            catch (Exception)
            {
                // The process ends below all the same.
            }

            failFast(end.Message, end);
            return;
        }

        if (Volatile.Read(ref _thread) != Environment.CurrentManagedThreadId)
        {
            // Another thread is ending the process, and its handlers may still be recording its crash.
            try
            {
                wait(ReportingTime);
            }
            catch (Exception)
            {
                // Interrupted, say: the process ends below all the same.
            }
        }

        // A handler of the event raised a fault, or the other thread has not ended the process in time. The handlers do
        // not run again, and nothing more of the code that faulted runs.
        failFast(first.Message, first);
    }

    private static void PrepareForReporting(OahuFaultException end)
    {
        Thread.CurrentThread.IsBackground = false;
        var started = Stopwatch.GetTimestamp();
        var deadline = new Thread(() =>
        {
            var remaining = ReportingTime - Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero)
                Thread.Sleep(remaining);
            Environment.FailFast(end.Message, end);
        })
        {
            IsBackground = true,
            Name = "Oahu crash reporting deadline",
        };
        // Crash handling must work even if the thread pool is exhausted. Keep the app's execution context off this thread.
        deadline.UnsafeStart();
    }

    private static void Sleep(TimeSpan time) => Thread.Sleep(time);
}
