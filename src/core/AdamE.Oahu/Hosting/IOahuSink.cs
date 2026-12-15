namespace AdamE.Oahu.Hosting;

/// <summary>Where an <see cref="OahuExporter"/> hands each message of its screen: the native connection.</summary>
/// <remarks>
/// A screen has one sink for all its streams. A host implements it over the platform's fixed interface. It is called
/// on the UI thread only.
/// </remarks>
public interface IOahuSink
{
    /// <summary>Receives one message of one stream.</summary>
    /// <remarks>
    /// <para>
    /// The bytes are valid only during the call: the sink hands them to the native side before it returns and keeps
    /// nothing. The native side may call the exporter back during the call, to subscribe, to unsubscribe or to run a
    /// member.
    /// </para>
    /// <para>An exception it throws is a fault.</para>
    /// </remarks>
    /// <param name="stream">The stream's number in its contract.</param>
    /// <param name="message">The message: the bytes of one value, or of one keyed-list batch.</param>
    void Receive(int stream, ReadOnlySpan<byte> message);

    /// <summary>Is told that a member the screen ran with <see cref="OahuExporter.RunAwaited"/> has completed.</summary>
    /// <remarks>
    /// <para>
    /// It is called once for a call whose <see cref="Task"/> was still running when
    /// <see cref="OahuExporter.RunAwaited"/> returned <see langword="false"/>, unless the screen's close begins or the
    /// loop ends first, and never inside the call that ran the member. It is called in the pass of the UI thread's run
    /// loop that observes the end of the <see cref="Task"/>, after what the method changed before its
    /// <see cref="Task"/> ended has reached this sink. The one exception is an event source that holds occurrences for
    /// its first observer: what it holds, and what it publishes while it waits to release them, arrive after its
    /// release, which can come after the completion, as <see cref="EventSource{T}(int)"/> says. It says only that the
    /// call has completed: whether the <see cref="Task"/> succeeded, failed or was cancelled is the host's to hear,
    /// through the loop's <see cref="IOahuFailureSink"/>.
    /// </para>
    /// <para>
    /// A call is completed through the sink the exporter had when the member ran: running a member awaited before
    /// <see cref="OahuExporter.Connect"/> is a fault, and runs nothing.
    /// </para>
    /// <para>
    /// The native side may call the exporter back during the call, as during <see cref="Receive"/>. An exception it
    /// throws is a fault.
    /// </para>
    /// </remarks>
    /// <param name="call">The call's id, as the native side gave it to <see cref="OahuExporter.RunAwaited"/>.</param>
    void Complete(long call);
}
