using System.Diagnostics;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.iOS;

/// <summary>
/// The exporter's view of the Swift connection, the screen's sink. It holds the connection by a raw retain, released
/// by <see cref="Dispose"/>, so no managed wrapper keeps it alive until a collection.
/// </summary>
/// <remarks>Created and used on the main thread, as the exporter calls its sink only there.</remarks>
internal sealed class NativeSink : IOahuSink, IDisposable
{
    private static readonly IntPtr ReceiveSelector = ObjectiveC.Selector("receiveStream:bytes:length:");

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

    /// <remarks>
    /// The port runs every member with <see cref="OahuExporter.Run"/>, never with
    /// <see cref="OahuExporter.RunAwaited"/>, so the exporter has no completion to send: a call here is a broken seam,
    /// and what it throws the exporter reports as a fault. The next step of the awaited call replaces this with a
    /// message to the Swift connection, when the port gains its awaited run.
    /// </remarks>
    public void Complete(long call) =>
        throw new UnreachableException(
            "The exporter sent the iOS sink a completion, but the iOS port runs no member awaited.");

    /// <summary>Releases the sink. A second call does nothing.</summary>
    public void Dispose()
    {
        var sink = _sink;
        _sink = IntPtr.Zero;
        if (sink != IntPtr.Zero)
            ObjectiveC.Release(sink);
    }
}
