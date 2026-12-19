namespace AdamE.Oahu;

/// <summary>What the iOS host does with the failures and faults its loop reports.</summary>
/// <remarks>
/// <para>
/// Pass it to <see cref="OahuScreens.Initialize(OahuHostOptions)"/>. A handler left <see langword="null"/> keeps its
/// default, which writes to the unified log at error level under the subsystem <c>com.adamessenmacher.oahu</c> and the
/// category <c>host</c> the exception's type, the types of its inner exceptions, and the message of an exception of
/// Oahu's own, in text whose description is at most 3,000 bytes and says how many inner exceptions it leaves out. For
/// a failure the text starts with the contract and the member it came from, as
/// <c>TasksViewModel.save failed: System.IO.IOException</c>; the exception's message stays out, as it can hold the
/// user's data, and <see cref="OnFailure"/> has it. The unified log cuts an entry at about 1 KB, so longer text is
/// written as entries of at most 1,000 bytes, each starting with its number and the count, such as <c>1/3</c>, and
/// split at the end of a line where one fits. The defaults call
/// no virtual member of an exception, such as its <see cref="Exception.Message"/>, <see cref="Exception.StackTrace"/> or
/// <see cref="Exception.ToString"/>, because those can be the app's code and can throw or block, and format no stack
/// trace, whose text reads the UI culture. To log more, such as stack traces, supply a handler.
/// </para>
/// <para>
/// A failure is the view model's own code going wrong, and the app goes on. A fault is a broken rule of the seam, and
/// the app ends. The core's <see cref="Hosting.IOahuFailureSink"/> and <see cref="Hosting.IOahuFaultSink"/> say which
/// is which.
/// </para>
/// </remarks>
public sealed class OahuHostOptions
{
    /// <summary>Receives each failure the loop reports. <see langword="null"/> writes it to the unified log.</summary>
    /// <remarks>
    /// <para>
    /// It runs on the main thread, once for each failure: a method or an edit the screen called that threw, a method
    /// whose <see cref="Task"/> failed or was cancelled, or a callback on a method's token that threw as the token was
    /// cancelled, by the screen's close or, for a call awaited in Swift, by the cancel of the task that awaits it. It
    /// is given the failure as <see cref="Hosting.IOahuFailureSink.ReportFailure"/> describes it, with the contract and
    /// the member it came from. At a cancel, what each callback threw arrives as a failure of its own, naming the
    /// member. At the close, it is one of the screen's cleanup failures, which arrive together in one
    /// <see cref="AggregateException"/> that names the contract and no member.
    /// </para>
    /// <para>
    /// It must not throw. What it throws is a fault, and ends the app through <see cref="OnFault"/>.
    /// </para>
    /// </remarks>
    public Action<Hosting.OahuFailure>? OnFailure { get; init; }

    /// <summary>Receives a fault just before the process ends. <see langword="null"/> writes it to the unified log.</summary>
    /// <remarks>
    /// <para>
    /// It runs on the thread where the fault was raised, which is usually the main thread and can be another, once for
    /// each fault. When it returns, the host ends the process with <see cref="Hosting.OahuLoop.EndProcess"/>, on the
    /// same thread. Use it to record the fault, for example for crash reporting; it cannot keep the app running.
    /// </para>
    /// <para>
    /// It must not wait for other threads, and what it reads of the fault, such as its
    /// <see cref="Exception.Message"/>, can be the app's own code. If it throws, the loop ends the process itself,
    /// with a message that names the fault's type and what the handler threw.
    /// </para>
    /// </remarks>
    public Action<Exception>? OnFault { get; init; }

    /// <summary>
    /// Receives each point in the life of a screen: opening, opened or failed, close requested, closed.
    /// <see langword="null"/>, the default, reads no clock and builds no event.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It runs on the main thread, as <see cref="Hosting.OahuLoop.OnTrace"/> describes, for every screen this host
    /// opens. An event carries the contract's native name, the screen's number, its mount ID once it has one, and the
    /// time since the event before it; no value of the view model's. <see cref="OahuScreens.OpenScreens"/> lists the
    /// screens whose close has not finished, whether or not this is set.
    /// </para>
    /// <para>
    /// It must not throw. What it throws is a fault, and ends the app through <see cref="OnFault"/>.
    /// </para>
    /// </remarks>
    public Action<Hosting.OahuTraceEvent>? OnTrace { get; init; }
}
