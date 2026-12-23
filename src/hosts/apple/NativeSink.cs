using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Apple;

/// <summary>
/// The exporter's view of the Swift connection, the screen's sink. It holds the connection by a raw retain, released
/// by <see cref="Dispose"/>, so no managed wrapper keeps it alive until a collection.
/// </summary>
/// <remarks>Created and used on the main thread, as the exporter calls its sink only there.</remarks>
internal sealed class NativeSink : IOahuSink, IDisposable
{
    private static readonly IntPtr ReceiveSelector = ObjectiveC.Selector("receiveStream:bytes:length:");
    private static readonly IntPtr CompleteSelector = ObjectiveC.Selector("completeCall:");

    private IntPtr _sink;

    /// <summary>Retains the sink.</summary>
    internal NativeSink(IntPtr sink) => _sink = ObjectiveC.Retain(sink);

    /// <summary>Whether the sink is still retained. For tests.</summary>
    internal bool IsRetained => _sink != IntPtr.Zero;

    /// <remarks>
    /// The bytes are pinned for the call, and Swift copies them before it returns. An empty message is a null pointer
    /// and a length of 0, as the sink's contract allows.
    /// </remarks>
    public unsafe void Receive(int stream, ReadOnlySpan<byte> message)
    {
        // A message to nil would be dropped without a word, so a released sink is the exporter's fault to report.
        ObjectDisposedException.ThrowIf(_sink == IntPtr.Zero, this);
        fixed (byte* bytes = message)
            ObjectiveC.SendIntPointerLength(_sink, ReceiveSelector, stream, (IntPtr)bytes, message.Length);
    }

    /// <remarks>Sends <c>completeCall:</c> with the id Swift gave the call, a 64-bit integer.</remarks>
    public void Complete(long call)
    {
        // As for a message: one to nil would be dropped without a word.
        ObjectDisposedException.ThrowIf(_sink == IntPtr.Zero, this);
        ObjectiveC.SendInt64(_sink, CompleteSelector, call);
    }

    /// <summary>Releases the sink. A second call does nothing.</summary>
    public void Dispose()
    {
        var sink = _sink;
        _sink = IntPtr.Zero;
        if (sink != IntPtr.Zero)
            ObjectiveC.Release(sink);
    }
}
