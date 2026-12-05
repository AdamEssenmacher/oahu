namespace AdamE.Oahu;

/// <summary>
/// The exception for a fault: a broken rule of the seam between C# and native code, which ends the app.
/// </summary>
/// <remarks>
/// <para>
/// A fault is reported once, through the loop. Whether the code that broke the rule is also thrown an exception
/// depends on where the rule is checked.
/// </para>
/// <para>
/// When a call into a source or the loop breaks a rule that Oahu checks there, such as using a source off its loop's
/// thread, Oahu reports an <see cref="OahuFaultException"/> with a message and the stack trace of the call that broke
/// the rule. Where that does not end the process, as in a test, the caller is then thrown a second one with the same
/// message. That second one counts as already reported, so letting it go or throwing it again reports nothing more.
/// Any other exception counts as reported only once the loop has reported it: none is taken to be reported because
/// of its type.
/// </para>
/// <para>
/// An exporter throws no fault to the code that calls <c>Connect</c>, <c>Subscribe</c>, <c>Unsubscribe</c>,
/// <c>Run</c> or <c>Dispose</c>, or to a stream that delivers it a value: the native side and a stream have no use
/// for one. A rule broken there is reported once, and the call goes no further.
/// </para>
/// <para>
/// A codec that meets a value the wire format has no bytes for refuses it with <see cref="Wire.OahuWriter.NotNull{T}"/>,
/// <see cref="Wire.OahuWriter.ThrowUndeclaredEnumValue{TEnum}"/> or <see cref="Wire.OahuWriter.ThrowNotACase"/>,
/// which throw an <see cref="OahuFaultException"/> that nothing has reported yet. When an exporter ran the codec to
/// send a stream's value, the exporter reports it, once, as it reports anything a codec lets go, and nothing is sent
/// for the value. Thrown anywhere else it is an exception like any other until something reports it: code that calls
/// a codec itself is thrown it, and one that leaves a method of a contract is that method's failure, not a fault.
/// </para>
/// <para>
/// When <see cref="Hosting.OahuLoop.EndProcess"/> ends the process with an <see cref="OahuFaultException"/>, its
/// fail-fast message names the type and gives the message, which Oahu wrote.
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
