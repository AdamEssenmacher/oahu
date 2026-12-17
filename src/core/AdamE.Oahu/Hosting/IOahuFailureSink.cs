namespace AdamE.Oahu.Hosting;

/// <summary>
/// Where an <see cref="OahuLoop"/> reports a failure: a method or an edit the screen called that threw, a method whose
/// <see cref="Task"/> failed or was cancelled, or a callback on a method's token that threw as the token was cancelled,
/// by the screen's close or, for a call run awaited, by a cancel of that call. A failure does not end the app. A hosted
/// screen also reports failures from closing its resources, together.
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
    /// when the method or the edit threw, or the method's <see cref="Task"/> had already ended when it returned, and
    /// otherwise in a later pass of the run loop, after the <see cref="Task"/> has ended. For a callback on a method's
    /// token, it is inside <see cref="OahuExporter.Dispose()"/> for a standalone exporter, or inside
    /// <see cref="OahuExporter.Cancel"/> for the token of a call run awaited. When an
    /// <see cref="OahuScreen{TScreen}"/> owns teardown, its cleanup failures arrive in one
    /// <see cref="AggregateException"/> after all cleanup steps have been attempted.
    /// </para>
    /// <para>
    /// It must not throw. A sink that throws breaks a rule of the seam: what it threw is a fault, and ends the app.
    /// </para>
    /// </remarks>
    /// <param name="failure">
    /// The failure, with the contract and the member it came from, as <see cref="OahuFailure"/> says. Its
    /// <see cref="OahuFailure.Exception"/> is what the method or the edit threw, or what awaiting the method's <see cref="Task"/> throws: for a
    /// <see cref="Task"/> that failed with several exceptions, the first of them. A fault the loop has already
    /// reported, which the method let go, is not a failure, so the first exception that is not one is reported instead,
    /// if there is one. Once the method's token is cancelled, for a method that takes one, by the screen's close or,
    /// for a call run awaited, by a cancel of that call, the same holds for an
    /// <see cref="OperationCanceledException"/>. For a <see cref="Task"/> cancelled without an exception of its own,
    /// the runtime makes one as it is awaited, with a message that reads the UI culture: if that throws, a
    /// <see cref="TaskCanceledException"/> with what the culture threw inside, which carries neither the task nor its
    /// token: its <see cref="TaskCanceledException.Task"/> is null and its
    /// <see cref="OperationCanceledException.CancellationToken"/> is <see cref="CancellationToken.None"/>, as no public
    /// API gives a cancelled task's token, so a host that tells its own cancellation by its token cannot rely on it
    /// there. A culture that itself throws an
    /// <see cref="OperationCanceledException"/> cannot be told from the task's own cancellation, and is reported as it
    /// is. Or what a callback registered on a method's token threw as the token was cancelled, each failure on its own:
    /// when the exporter was disposed, as <see cref="OahuExporter.Dispose()"/> says, or, for the token of a call run
    /// awaited, inside <see cref="OahuExporter.Cancel"/>, under the same rules.
    /// </param>
    void ReportFailure(OahuFailure failure);
}
