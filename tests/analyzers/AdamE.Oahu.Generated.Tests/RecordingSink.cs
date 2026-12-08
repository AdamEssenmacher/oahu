using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>A sink that keeps every message it receives, as a native screen's would read them.</summary>
internal sealed class RecordingSink : IOahuSink
{
    public List<(int Stream, byte[] Bytes)> Messages { get; } = [];

    /// <summary>What it throws once it has kept a message, if anything.</summary>
    public Exception? Throws { get; set; }

    public void Receive(int stream, ReadOnlySpan<byte> message)
    {
        Messages.Add((stream, message.ToArray()));
        if (Throws is { } thrown)
            throw thrown;
    }

    /// <summary>The messages of one stream, in the order they came.</summary>
    public List<byte[]> Of(int stream) =>
        [.. Messages.Where(message => message.Stream == stream).Select(message => message.Bytes)];
}
