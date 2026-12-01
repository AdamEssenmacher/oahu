namespace AdamE.Oahu;

/// <summary>
/// The exception for a fault: a broken rule of the seam between C# and native code, which ends the app.
/// </summary>
/// <remarks>
/// <para>
/// When code breaks a rule that Oahu checks, such as using a source off its loop's thread, Oahu reports an
/// <see cref="OahuFaultException"/> with a message and the stack trace of the call that broke the rule.
/// The code that broke the rule is thrown a second one with the same message, so the app ends even if that code
/// catches it; that second one counts as already reported, so letting it go or throwing it again reports nothing
/// more. And after any fault, the end of the app throws one on the loop's thread, in a later pass of the run loop,
/// with the fault as its <see cref="Exception.InnerException"/>.
/// </para>
/// <para>
/// The inner exception of the posted termination exception is the fault that was reported. Its stack trace is the
/// one from where the fault was raised. If the fault sink threw when the fault was reported, the inner exception is an
/// <see cref="AggregateException"/> of the fault and what the sink threw.
/// </para>
/// <para>
/// <see cref="Hosting.OahuLoop.GetFirstFault"/> returns a fresh diagnostic exception for the first fault. An observer
/// that throws this diagnostic raises a new fault. The loop recognizes only its posted termination exception as the
/// end of the app.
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
