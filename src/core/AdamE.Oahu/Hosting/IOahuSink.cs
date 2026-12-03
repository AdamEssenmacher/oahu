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
}
