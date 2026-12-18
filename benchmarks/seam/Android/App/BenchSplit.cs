using System.Diagnostics;
using AdamE.Oahu.Hosting;

namespace SeamBench;

/// <summary>
/// The C# part of an Oahu call, apart from the rest: a view model and its exporter that nothing native is connected
/// to. The exporter is the one a screen's port runs, made and called as the Android host makes and calls it, and its
/// sink here takes each message and does nothing with it.
/// </summary>
/// <remarks>
/// A member's number and a stream's are their place in the contract, as the generated models have them. A member
/// that changes a stream is the one after it: member 1 changes stream 0. <see cref="Message"/> checks that.
/// </remarks>
internal sealed class BenchSplit : IOahuSink
{
    private const int Streams = 5;

    private readonly OahuExporter _exporter = OahuExporter.Create<ISeamBenchViewModel>(new BenchViewModel());
    private readonly byte[][] _replays = new byte[Streams][];
    private bool _capturing;
    private byte[]? _captured;
    private int _capturedStream;
    private long _messages;

    public BenchSplit()
    {
        _exporter.Connect(this);
        for (var stream = 0; stream < Streams; stream++)
        {
            _replays[stream] = Capture(() => _exporter.Subscribe(stream), stream, $"Subscribing to stream {stream}");
        }
    }

    /// <summary>The message the exporter sent when the stream was subscribed.</summary>
    public byte[] Replay(int stream) => _replays[stream];

    /// <summary>Runs the member once and gives the message it sent.</summary>
    public byte[] Message(int member) => Capture(() => _exporter.Run(member, []), member - 1, $"Member {member}");

    /// <summary>
    /// Runs the member <paramref name="count"/> times and gives the nanoseconds it took: the exporter's dispatch, the
    /// view model's change, and the encoding of each message, which the exporter delivers before a run returns.
    /// </summary>
    public long Time(int member, int count)
    {
        var before = _messages;
        var start = Stopwatch.GetTimestamp();
        for (var index = 0; index < count; index++)
            _exporter.Run(member, []);
        var ticks = Stopwatch.GetTimestamp() - start;
        if (member != 0 && _messages - before != count)
            throw new InvalidOperationException($"Member {member} sent {_messages - before} messages in {count} runs.");
        return (long)(ticks * (1_000_000_000.0 / Stopwatch.Frequency));
    }

    public void Receive(int stream, ReadOnlySpan<byte> message)
    {
        _messages++;
        if (!_capturing)
            return;
        _captured = message.ToArray();
        _capturedStream = stream;
    }

    public void Complete(long call)
    {
    }

    private byte[] Capture(Action act, int stream, string what)
    {
        _captured = null;
        _capturing = true;
        try
        {
            act();
        }
        finally
        {
            _capturing = false;
        }

        if (_captured is null || _capturedStream != stream)
            throw new InvalidOperationException($"{what} sent no message on stream {stream}.");
        return _captured;
    }
}
