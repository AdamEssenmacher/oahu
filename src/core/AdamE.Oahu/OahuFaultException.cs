namespace AdamE.Oahu;

/// <summary>
/// The exception for a fault: a broken rule of the seam between C# and native code, which ends the app.
/// </summary>
/// <remarks>
/// <para>
/// When code breaks a rule that Oahu checks, such as using a source off its loop's thread, Oahu reports an
/// <see cref="OahuFaultException"/> with a message and the stack trace of the call that broke the rule. Where
/// that does not end the process, as in a test, the code that broke the rule is then thrown a second one with the
/// same message. That second one counts as already reported, so letting it go or throwing it again reports nothing
/// more.
/// </para>
/// <para>
/// For every fault the loop also makes the end of the app: an <see cref="OahuFaultException"/> whose message names
/// the fault and whose <see cref="Exception.InnerException"/> is the fault, with the stack trace from where it was
/// raised. The loop gives it to <see cref="Hosting.IOahuFaultSink.EndApp"/>, and never throws it. If the fault sink
/// threw when the fault was reported, the inner exception is an <see cref="AggregateException"/> of the fault and
/// what the sink threw.
/// </para>
/// <para>
/// <see cref="Hosting.OahuLoop.GetFirstFault"/> returns a fresh diagnostic exception for the first fault. An observer
/// that throws this diagnostic raises a new fault, as it does with any other exception.
/// </para>
/// </remarks>
public sealed class OahuFaultException : InvalidOperationException
{
    internal object? DiagnosticOrigin { get; init; }

    internal OahuFaultException(string message)
        : base(message)
    {
    }

    internal OahuFaultException(string message, Exception fault)
        : base(message, fault)
    {
    }
}
