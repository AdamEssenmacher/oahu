namespace AdamE.Oahu.Hosting;

/// <summary>
/// Where an <see cref="OahuLoop"/> reports a failure: a method or an edit the screen called that threw, or a method
/// whose <see cref="Task"/> failed or was cancelled. A failure does not end the app.
/// </summary>
/// <remarks>
/// <para>
/// A host implements it to pass each failure on, for example to the platform's log or to an event of its own that
/// the app can handle. Nothing about a failure goes back to the screen.
/// </para>
/// <para>
/// A failure is not a fault. A fault is a broken rule of the seam and ends the app, through the
/// <see cref="IOahuFaultSink"/>. A failure is the view model's own code going wrong in a way it did not expect, and
/// the app goes on. What the user should see about it, the view model catches in the method and publishes through a
/// stream.
/// </para>
/// </remarks>
public interface IOahuFailureSink
{
    /// <summary>Passes a failure on.</summary>
    /// <remarks>
    /// <para>
    /// The loop calls it on its own thread, the UI thread, once for each failure: inside the call from the native side
    /// when the method threw or its <see cref="Task"/> had already ended when it returned, and otherwise in a later
    /// pass of the run loop, after the <see cref="Task"/> has ended.
    /// </para>
    /// <para>
    /// It must not throw. A sink that throws breaks a rule of the seam: what it threw is a fault, and ends the app.
    /// </para>
    /// </remarks>
    /// <param name="exception">
    /// What the method threw, or what awaiting its <see cref="Task"/> throws: for a <see cref="Task"/> that failed with
    /// several exceptions, the first of them. Once the screen's token is cancelled, for a method that takes it, the
    /// cancellations among them are not failures, and the first exception that is not an
    /// <see cref="OperationCanceledException"/> is reported, if there is one.
    /// </param>
    void ReportFailure(Exception exception);
}
