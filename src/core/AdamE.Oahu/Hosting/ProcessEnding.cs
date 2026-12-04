using System.Runtime.ExceptionServices;

namespace AdamE.Oahu.Hosting;

/// <summary>
/// Ends the process after a fault, once: the first call raises <see cref="AppDomain.UnhandledException"/> and fails
/// fast, and no later call raises the event again.
/// </summary>
/// <remarks>
/// <para>
/// The first call records its cause, keeps the process alive and starts a deadline before it runs any code that is
/// not Oahu's. Only then does it write the fault out, which runs the fault's own text, and raise the event, whose
/// handlers are the app's code. So the process ends with the first cause, and ends within <see cref="ReportingTime"/>,
/// whatever that code does: it can block, throw, or raise a fault of its own.
/// </para>
/// <para>
/// No call fails fast with an exception. Failing fast with one writes it out on the calling thread, which runs the
/// fault's own text, and on NativeAOT it does so while it holds the lock that every later fail-fast waits for. Raising
/// the event on NativeAOT also reads the fault's text under that lock, before any handler runs. Text that blocked or
/// raised a fault there would keep the deadline from ending the process. So the first call writes the fault out itself
/// before it raises the event, where nothing but the deadline bounds it, and fails fast with what it wrote.
/// </para>
/// <para>
/// A call on the first call's thread, from a handler or from the fault's own text, fails fast at once. A call on another
/// thread waits for good: the first call or its deadline ends the process.
/// </para>
/// <para>
/// The process has one of these, in <see cref="OahuLoop.EndProcess"/>. Only the core's tests make others, with
/// stand-ins for what keeps the process alive and starts the deadline, raises the event, fails fast and waits.
/// </para>
/// </remarks>
internal sealed class ProcessEnding(
    Action<string> prepareForReporting,
    Action<object> raiseUnhandledException,
    Action<string> failFast,
    Action waitForTheEnd)
{
    /// <summary>The time the app's crash handlers have to record the fault before the process ends anyway.</summary>
    internal static readonly TimeSpan ReportingTime = TimeSpan.FromSeconds(5);

    // The cause the process is ending with, set by the first call, and the thread that made that call.
    private Exception? _cause;
    private int _thread;

    /// <summary>The implementation used by <see cref="OahuLoop.EndProcess"/>.</summary>
    public static ProcessEnding OfTheProcess { get; } = new(
        PrepareForReporting,
        ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent,
        Environment.FailFast,
        WaitForTheEnd);

    /// <summary>
    /// The message of the end of the app for <paramref name="cause"/>. It names the cause's type, and runs no code of
    /// the app's: it reads the message only of an <see cref="OahuFaultException"/>, a sealed type whose message Oahu
    /// wrote.
    /// </summary>
    internal static string EndMessage(Exception cause) =>
        "An Oahu fault ended the app: " + TypeName(cause) +
        (cause is OahuFaultException ours ? ": " + ours.Message : ".");

    /// <summary>The full name of the exception's type. It runs no code of the app's.</summary>
    internal static string TypeName(Exception exception)
    {
        var type = exception.GetType();
        return type.FullName ?? type.Name;
    }

    /// <summary>Ends the process with <paramref name="cause"/>, or with the cause it is already ending with.</summary>
    public void End(Exception cause)
    {
        var first = Interlocked.CompareExchange(ref _cause, cause, null);
        if (first is null)
        {
            Volatile.Write(ref _thread, Environment.CurrentManagedThreadId);
            EndFirst(cause);
            return;
        }

        if (Volatile.Read(ref _thread) == Environment.CurrentManagedThreadId)
        {
            // The app's code raised a fault while this thread was ending the process: a handler of the event, or the
            // first fault's own text. The handlers do not run again, and nothing more of that code runs.
            failFast(EndMessage(first) + " Another fault was raised while the process was ending.");
            return;
        }

        // Another thread is ending the process, and its handlers may still be recording its crash. It ends the
        // process, or its deadline does. Nothing more of the code that faulted here runs.
        waitForTheEnd();
    }

    private void EndFirst(Exception cause)
    {
        var end = new OahuFaultException(EndMessage(cause), cause);
        try
        {
            prepareForReporting(
                end.Message + " The app's crash handlers did not return within " + ReportingTime.TotalSeconds +
                " seconds.");
        }
        catch (Exception)
        {
            // Without a deadline the app's code does not run: nothing would bound it.
            failFast(end.Message);
            return;
        }

        // The fault's own text is the app's code. It is read here, where the deadline bounds it and the runtime holds no
        // lock: on NativeAOT, raising the event reads it again, under the lock that failing fast waits for.
        string lastWords;
        try
        {
            lastWords = end.Message + Environment.NewLine + cause;
        }
        catch (Exception)
        {
            lastWords = end.Message;
        }

        try
        {
            raiseUnhandledException(end);
        }
        catch (Exception)
        {
            // A handler threw: the process ends below all the same.
        }

        failFast(lastWords);
    }

    // Keeps the process alive through normal shutdown, and starts the deadline, which fails fast with deadlineWords.
    private static void PrepareForReporting(string deadlineWords)
    {
        Thread.CurrentThread.IsBackground = false;
        var deadline = new Thread(() =>
        {
            Thread.Sleep(ReportingTime);
            Environment.FailFast(deadlineWords);
        })
        {
            IsBackground = true,
            Name = "Oahu crash reporting deadline",
        };

        // Crash handling must work even if the thread pool is exhausted. Keep the app's execution context off this thread.
        deadline.UnsafeStart();
    }

    // Never returns: the thread ending the process ends this one with it. An interruption does not end the wait.
    private static void WaitForTheEnd()
    {
        while (true)
        {
            try
            {
                Thread.Sleep(Timeout.Infinite);
            }
            catch (ThreadInterruptedException)
            {
            }
        }
    }
}
