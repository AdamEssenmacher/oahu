namespace AdamE.Oahu;

/// <summary>What the web host does with the failures and faults its loop reports.</summary>
/// <remarks>
/// <para>
/// Pass it to <see cref="OahuScreens.Initialize(OahuHostOptions)"/>. The host writes each fault to standard error and,
/// when <see cref="OnFailure"/> is <see langword="null"/>, each failure to standard output. A browser shows both in its
/// console. The text has the exception's type, the types of its inner exceptions, and the message of an exception of
/// Oahu's own, and its description is at most 3,000 bytes and says how many inner exceptions it leaves out. For a
/// failure the text starts with where it came from, as <c>TasksViewModel.save failed: System.IO.IOException</c>; the
/// exception's message stays out, as it can hold the user's data, and <see cref="OnFailure"/> has it. These logs call
/// no virtual member of an exception, such as its <see cref="Exception.Message"/>, <see cref="Exception.StackTrace"/>
/// or <see cref="Exception.ToString"/>, because those can be the app's code and can throw or block, and format no
/// stack trace, whose text reads the UI culture. To log more, such as stack traces, supply a handler.
/// </para>
/// <para>
/// A failure is the view model's own code going wrong, and the app goes on. A fault is a broken rule of the seam, and
/// the app ends. The core's <see cref="Hosting.IOahuFailureSink"/> and <see cref="Hosting.IOahuFaultSink"/> say which
/// is which.
/// </para>
/// </remarks>
public sealed class OahuHostOptions
{
    /// <summary>
    /// Receives each failure the loop reports. <see langword="null"/> writes it to standard output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It runs on the browser's thread, once for each failure, and is given the failure as
    /// <see cref="Hosting.IOahuFailureSink.ReportFailure"/> describes it, with the contract and the member it came
    /// from.
    /// </para>
    /// <para>
    /// It must not throw. What it throws is a fault, and ends the app through <see cref="OnFault"/>.
    /// </para>
    /// </remarks>
    public Action<Hosting.OahuFailure>? OnFailure { get; init; }

    /// <summary>
    /// Receives a fault just before the process ends, after the host has written it to standard error and told the
    /// page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The host writes the fault to standard error whether or not this is set, because the page stays after the runtime
    /// ends. So this adds to the log, where <see cref="OnFailure"/> replaces its own. The host then tells the page's
    /// side, whose <c>OahuWebHost.ended</c> turns true, before this runs, so the page is told also when this throws.
    /// </para>
    /// <para>
    /// It runs where the fault was raised, once for each fault. When it returns, the host ends the process with
    /// <see cref="Hosting.OahuLoop.EndProcess"/>. In a browser the process is the page's .NET runtime, not the browser's
    /// tab: the page stays, its screens are closed and show what they last received, and the calls they make do
    /// nothing. A function the app exports to the page itself throws from then on. Use it to record the fault, for
    /// example for crash reporting; it cannot keep the app running. The page says that the app has ended from
    /// <c>OahuWebHost.ended</c>.
    /// </para>
    /// <para>
    /// What it reads of the fault, such as its <see cref="Exception.Message"/>, can be the app's own code. Work it
    /// starts and does not finish before it returns, such as a request, may never finish. If it throws, the loop ends
    /// the process itself, with a message that names the fault's type and what the handler threw.
    /// </para>
    /// </remarks>
    public Action<Exception>? OnFault { get; init; }

    /// <summary>
    /// Receives each point in the life of a screen: opening, opened or failed, close requested, closed.
    /// <see langword="null"/>, the default, reads no clock and builds no event.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It runs on the browser's thread, as <see cref="Hosting.OahuLoop.OnTrace"/> describes. An event carries the
    /// contract's native name, the screen's number, its mount ID once it has one, and the time since the event before
    /// it; no value of the view model's. <see cref="OahuScreens.OpenScreens"/> lists the screens whose close has not
    /// finished, whether or not this is set.
    /// </para>
    /// <para>
    /// It must not throw. What it throws is a fault, and ends the app through <see cref="OnFault"/>.
    /// </para>
    /// </remarks>
    public Action<Hosting.OahuTraceEvent>? OnTrace { get; init; }
}
