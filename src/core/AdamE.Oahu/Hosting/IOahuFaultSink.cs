namespace AdamE.Oahu.Hosting;

/// <summary>
/// Where an <see cref="OahuLoop"/> reports a fault, a broken rule of the seam, and what ends the app after one.
/// </summary>
/// <remarks>
/// <para>
/// A host implements it. For each fault the loop calls <see cref="ReportFault"/>, and then <see cref="EndApp"/>, on
/// the thread where the fault was raised. In an app the second call does not return: the process ends inside it.
/// So a fault is never an exception on its way through the loop, the app's code or the native code that called in,
/// and nothing has to be posted to the loop's thread for the app to end.
/// </para>
/// <para>
/// From the moment a fault is raised the loop takes no more work. That matters only where <see cref="EndApp"/>
/// returns, as a test's does. A turn that faults at any delivery limit drops its remaining entries. For other
/// faults, the running turn continues with the entries already queued. If a delivery would exceed the observer limit
/// after disposal or dispatcher refusal has stopped the loop, the observer is skipped without reporting a
/// delivery-limit fault to the sink. The loop runs no further turns.
/// </para>
/// <para>
/// Both members may be called on any thread, and on several at the same time, so an implementation must be
/// thread-safe.
/// </para>
/// </remarks>
public interface IOahuFaultSink
{
    /// <summary>Reports a fault.</summary>
    /// <remarks>
    /// <para>
    /// The loop calls it once for each fault, on the thread where the fault was raised, which may be a thread other
    /// than the loop's. The sink records the fault, for example in the platform's log, and returns: the loop calls
    /// <see cref="EndApp"/> next. It must not throw. If it throws, the loop still has the app ended: the end of the
    /// app then has an <see cref="AggregateException"/> of the fault and what the sink threw as its inner exception.
    /// </para>
    /// </remarks>
    /// <param name="exception">The fault: an <see cref="OahuFaultException"/> for a rule the loop checks, or the exception
    /// that broke a rule, such as one thrown by an observer.</param>
    void ReportFault(Exception exception);

    /// <summary>Ends the app after a fault. In an app it does not return.</summary>
    /// <remarks>
    /// <para>
    /// The loop calls it right after <see cref="ReportFault"/>, on the same thread. Unless a sink implements it, it
    /// calls <see cref="OahuLoop.EndProcess"/>: the app's crash reporting sees
    /// <see cref="AppDomain.UnhandledException"/> raised with <paramref name="end"/>, and the process fails fast. A
    /// host whose platform has a better way to end the process for its crash reporting implements it with that. It
    /// must be a call that ends the process there, not an exception thrown or posted: an exception would travel
    /// through the code that happened to be running, and that code is Oahu's and the app's.
    /// </para>
    /// <para>
    /// The host of a unit test implements it to record the fault and return, so that the test can fail with it. The
    /// loop is faulted then, and delivers nothing more.
    /// </para>
    /// <para>
    /// It must not throw. If it throws, the loop ends the process itself, with <see cref="OahuLoop.EndProcess"/>.
    /// </para>
    /// </remarks>
    /// <param name="end">
    /// The end of the app: its message names the fault, and its <see cref="Exception.InnerException"/> is the fault,
    /// with the stack trace from where it was raised.
    /// </param>
    void EndApp(OahuFaultException end) => OahuLoop.EndProcess(end);
}
