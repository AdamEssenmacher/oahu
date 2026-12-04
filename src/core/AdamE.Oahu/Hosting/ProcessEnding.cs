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
/// So the first thread to end the process is the one that does. A call it makes again, from a handler, fails fast at
/// once with the end of the app the process is already ending with. A call on any other thread waits for the process
/// to end, so that the handlers finish recording the first crash. It is what the runtime does when a fatal error
/// arrives while another is being handled.
/// </para>
/// <para>
/// The process has one of these, in <see cref="OahuLoop.EndProcess"/>. Only the core's tests make others, with
/// stand-ins for what raises the event, fails fast and waits.
/// </para>
/// </remarks>
internal sealed class ProcessEnding(
    Action<object> raiseUnhandledException, Action<string, Exception> failFast, Action waitForTheEnd)
{
    // The end of the app the process is ending with, set by the first call, and the thread that made that call.
    private OahuFaultException? _end;
    private int _thread;

    /// <summary>The process's own: it raises the event, fails fast, and waits for ever.</summary>
    public static ProcessEnding OfTheProcess { get; } = new(
        ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent,
        Environment.FailFast,
        static () => Thread.Sleep(Timeout.Infinite));

    /// <summary>Ends the process with <paramref name="end"/>, or with the end of the app it is already ending with.</summary>
    public void End(OahuFaultException end)
    {
        var first = Interlocked.CompareExchange(ref _end, end, null);
        if (first is null)
        {
            Volatile.Write(ref _thread, Environment.CurrentManagedThreadId);
            try
            {
                raiseUnhandledException(end);
            }
            catch (Exception)
            {
                // The process ends below all the same.
            }

            failFast(end.Message, end);
            return;
        }

        if (Volatile.Read(ref _thread) == Environment.CurrentManagedThreadId)
        {
            // A handler of the event raised a fault. The handlers do not run again, and nothing more of the handler
            // that faulted runs either.
            failFast(first.Message, first);
            return;
        }

        // Another thread is ending the process, and the handlers may still be recording its crash.
        waitForTheEnd();
    }
}
