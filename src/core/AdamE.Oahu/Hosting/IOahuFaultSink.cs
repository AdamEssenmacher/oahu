namespace AdamE.Oahu.Hosting;

/// <summary>
/// What ends the app after an <see cref="OahuLoop"/> faults: a fault is a broken rule of the seam.
/// </summary>
/// <remarks>
/// <para>
/// A host implements it. For each fault the loop calls <see cref="HandleFatalFault"/> once, on the thread where the
/// fault was raised. In an app that call does not return: the process ends inside it. So a fault is never an exception
/// on its way through the loop, the app's code or the native code that called in, and nothing has to be posted to the
/// loop's thread for the app to end. That thread is a foreground thread during the call, whatever it was before, so
/// the process does not end as if the app had ended well when the app's main thread returns meanwhile.
/// </para>
/// <para>
/// From the moment a fault is raised the loop takes no more work. That matters only where
/// <see cref="HandleFatalFault"/> returns, as a test's does. A turn that faults at any delivery limit drops its
/// remaining entries. For other faults, the running turn continues with the entries already queued. If a delivery would
/// exceed the observer limit after disposal or dispatcher refusal has stopped the loop, the observer is skipped without
/// a delivery-limit fault. The loop runs no further turns.
/// </para>
/// <para>
/// It may be called on any thread, and on several at the same time, so an implementation must be thread-safe.
/// </para>
/// </remarks>
public interface IOahuFaultSink
{
    /// <summary>Ends the app after a fault. In an app it does not return.</summary>
    /// <remarks>
    /// <para>
    /// Unless a sink implements it, it calls <see cref="OahuLoop.EndProcess"/>, which fails fast with a message that
    /// names the fault's type, and runs no handlers: <see cref="AppDomain.UnhandledException"/> is not raised. A host
    /// that records the fault first, for example in the platform's log, calls <see cref="OahuLoop.EndProcess"/> last,
    /// with the same cause. Nothing bounds what it does before then, so it must not wait for other threads, and what it
    /// reads of the fault, such as its <see cref="Exception.Message"/>, is the app's code, which can block or raise
    /// another fault. A host whose platform has a better way to end the process for its crash reporting implements it
    /// with that. It must be a call that ends the process there, not an exception thrown or posted: an exception would
    /// travel through the code that happened to be running, and that code is Oahu's and the app's.
    /// </para>
    /// <para>
    /// The host of a unit test implements it to record the fault and return, so that the test can fail with it. The
    /// loop is faulted then: it takes no more work and starts no new turn. A turn that is running when the sink
    /// returns still goes on with the entries already queued, so observers later in it receive their values, unless
    /// the fault was one of the turn's delivery limits, which drops them.
    /// </para>
    /// <para>
    /// It must not throw. If it throws, the loop ends the process itself, with a fail-fast whose message names the
    /// fault's type and the type of what the sink threw.
    /// </para>
    /// </remarks>
    /// <param name="cause">
    /// The fault: an <see cref="OahuFaultException"/> for a rule the loop checks, or the exception that broke a rule,
    /// such as one thrown by an observer, with the stack trace from where it was raised.
    /// </param>
    void HandleFatalFault(Exception cause) => OahuLoop.EndProcess(cause);
}
