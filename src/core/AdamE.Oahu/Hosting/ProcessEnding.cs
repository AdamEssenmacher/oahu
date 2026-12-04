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
/// So the first thread to end the process is the one that does. It is made a foreground thread first, so that the
/// process cannot exit, with the code a normal exit gives, while the handlers run: a fault on a background thread as
/// the app's main method returns still ends the process with the fault. A call it makes again, from a handler, fails
/// fast at once with the end of the app the process is already ending with. A call on any other thread waits for the
/// process to end, so that the handlers can finish recording the first crash, but for <see cref="ReportingTime"/> at
/// most: a handler that waits for that thread, by joining it say, would otherwise wait for ever. Then that thread
/// fails fast itself, with the first end of the app. It does the same at once if it is interrupted while it waits.
/// </para>
/// <para>
/// The process has one of these, in <see cref="OahuLoop.EndProcess"/>. Only the core's tests make others, with
/// stand-ins for what keeps the process alive, raises the event, fails fast and waits.
/// </para>
/// </remarks>
internal sealed class ProcessEnding(
    Action keepProcessAlive,
    Action<object> raiseUnhandledException,
    Action<string, Exception> failFast,
    Action<TimeSpan> wait)
{
    /// <summary>How long a thread that faults while another is ending the process waits for it.</summary>
    internal static readonly TimeSpan ReportingTime = TimeSpan.FromSeconds(5);

    // The end of the app the process is ending with, set by the first call, and the thread that made that call.
    private OahuFaultException? _end;
    private int _thread;

    /// <summary>
    /// The process's own: it makes the thread a foreground thread, raises the event, fails fast, and waits by sleeping.
    /// </summary>
    public static ProcessEnding OfTheProcess { get; } = new(
        KeepProcessAlive,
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
                keepProcessAlive();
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

    // A foreground thread keeps the process alive after the app's main method has returned.
    private static void KeepProcessAlive() => Thread.CurrentThread.IsBackground = false;

    private static void Sleep(TimeSpan time) => Thread.Sleep(time);
}
