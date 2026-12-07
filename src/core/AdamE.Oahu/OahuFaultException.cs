using System.Diagnostics;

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
/// When <see cref="Hosting.OahuLoop.EndProcess"/> ends the process with an <see cref="OahuFaultException"/>, its
/// fail-fast message names the type and gives the message, which Oahu wrote.
/// </para>
/// <para>
/// <see cref="Hosting.OahuLoop.GetFirstFault"/> returns a fresh diagnostic exception for the first fault. An observer
/// that throws this diagnostic raises a new fault, as it does with any other exception.
/// </para>
/// <para>
/// For a fault Oahu found itself, the frames of the call that broke the rule are in the text of
/// <see cref="StackTrace"/> only. It was never thrown, so <c>new StackTrace(fault)</c> and
/// <see cref="Exception.TargetSite"/> see no frames, as for any exception that was not thrown. A crash reporter that
/// builds its frames that way gets none from it, and reads <see cref="StackTrace"/> for them.
/// </para>
/// </remarks>
public sealed class OahuFaultException : InvalidOperationException
{
    // Where the rule was broken, for a fault the loop found itself: the frames, not their text. Making the text reads
    // the thread's UI culture, which is the app's and can block or throw, so it waits until StackTrace is read: by the
    // sink or by what it hands the fault to, once the sink has it.
    private readonly StackTrace? _where;

    internal object? DiagnosticOrigin { get; init; }

    internal OahuFaultException(string message)
        : base(message)
    {
    }

    internal OahuFaultException(string message, StackTrace? where)
        : base(message)
    {
        _where = where;
    }

    internal OahuFaultException(string message, Exception fault)
        : base(message, fault)
    {
    }

    /// <summary>
    /// The stack trace: for a fault Oahu found itself, the call that broke the rule, and otherwise where this exception
    /// was thrown.
    /// </summary>
    /// <remarks>
    /// Oahu records where a rule was broken without making its text, which reads the thread's UI culture, so that a
    /// culture that blocks or throws cannot keep the fault from the sink. The text is made when this is read. An
    /// exception that was then thrown again also has the trace of that throw, after the one recorded. Where no frames
    /// were recorded, because taking them failed for want of memory, the trace is that of a later throw alone, or none.
    /// On NativeAOT without its stack trace data the frames are still recorded, and the text names each by its address
    /// in the module.
    /// </remarks>
    public override string? StackTrace
    {
        get
        {
            var thrown = base.StackTrace;
            var where = _where?.ToString().TrimEnd();
            if (string.IsNullOrEmpty(where))
                return thrown;

            return thrown is null ? where : where + Environment.NewLine + PreviousLocation + Environment.NewLine + thrown;
        }
    }

    // What the runtime writes between the trace it recorded and the trace of a later throw.
    private const string PreviousLocation = "--- End of stack trace from previous location ---";
}
