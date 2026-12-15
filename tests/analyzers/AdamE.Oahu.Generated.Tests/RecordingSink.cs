using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>A sink that keeps every message it receives, as a native screen's would read them.</summary>
internal sealed class RecordingSink(Action<int>? onReceive = null) : IOahuSink
{
    public List<(int Stream, byte[] Bytes)> Messages { get; } = [];

    public void Receive(int stream, ReadOnlySpan<byte> message)
    {
        Messages.Add((stream, message.ToArray()));
        onReceive?.Invoke(stream);
    }

    public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");

    /// <summary>The messages of one stream, in the order they came.</summary>
    public List<byte[]> Of(int stream) =>
        [.. Messages.Where(message => message.Stream == stream).Select(message => message.Bytes)];
}
