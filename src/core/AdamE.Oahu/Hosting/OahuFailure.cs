namespace AdamE.Oahu.Hosting;

/// <summary>
/// A failure a loop reports, with where it came from: the exception, the contract whose screen it came from, and the
/// member of that contract the screen ran, when it came from one.
/// </summary>
/// <remarks>
/// <para>
/// A failure reported in a later pass of the run loop, after a method's <see cref="Task"/> has ended, carries the
/// member that started it, not whichever member runs then. A call the native side makes from inside a method does not
/// change the name of the method it is inside.
/// </para>
/// <para>
/// The names are the native ones, as the generator gives them: the contract's, as <see cref="OahuExporter.ContractName"/>
/// is, and the member's in lower camel case, as Swift and Kotlin spell it. An edit's member is named by its editable.
/// The names hold none of the app's values, so a log may write them. The exception's message may hold the user's data.
/// </para>
/// </remarks>
public sealed class OahuFailure
{
    /// <summary>Creates a failure.</summary>
    /// <param name="exception">What was thrown, as <see cref="IOahuFailureSink.ReportFailure"/> says.</param>
    /// <param name="contractName">The native name of the contract the failure came from, or null if none is known.</param>
    /// <param name="memberName">The native name of the member the failure came from, or null if it came from no member.</param>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is null.</exception>
    public OahuFailure(Exception exception, string? contractName, string? memberName)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Exception = exception;
        ContractName = contractName;
        MemberName = memberName;
    }

    /// <summary>What was thrown, as <see cref="IOahuFailureSink.ReportFailure"/> says.</summary>
    public Exception Exception { get; }

    /// <summary>
    /// The native name of the contract whose screen the failure came from. A loop always gives it, and so do Oahu's
    /// hosts, which name the contract that was asked for when disposing what a screen would have owned throws after
    /// the screen could not be created. It is null only for a failure reported with no contract known.
    /// </summary>
    public string? ContractName { get; }

    /// <summary>
    /// The native name of the member the screen ran that failed: a method, or the editable an edit was for. For an
    /// exporter that gives no names, the member's number, as <c>4</c>. Null when the failure came from no member: a
    /// hosted screen's close, whose report also gathers what callbacks on awaited calls' tokens threw, or a callback on
    /// the screen's own token, which the methods of every member share.
    /// </summary>
    public string? MemberName { get; }
}
