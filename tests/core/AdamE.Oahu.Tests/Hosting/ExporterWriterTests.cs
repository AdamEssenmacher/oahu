using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

// The exporter keeps the writers it encodes messages with, but not one whose buffer a message grew past 1 MB. The codec
// of each stream records which writer it was given and the writer's capacity once the message is written, so the
// tests see each writer's own history and not only what the sink received. A string of n ASCII chars, n between 2^14
// and 2^21, is a message of n + 3 bytes, and a new writer grows straight to the size of a message that large.
public sealed class ExporterWriterTests
{
    private const int Text = 0;
    private const int Other = 1;

    private const int NewCapacity = 256;
    private const int Limit = 1024 * 1024;

    // The length of a string whose message grows a new writer to one byte more than the limit.
    private const int JustOver = Limit - 3 + 1;

    [Fact]
    public void The_limit_is_a_megabyte_of_capacity() => Assert.Equal(1_048_576, OahuExporter.MaxKeptWriterCapacity);

    [Fact]
    public void A_writer_that_a_message_grew_past_the_limit_is_let_go_once_the_message_is_sent()
    {
        using var host = new LoopHarness();
        var screen = new Screen("first");
        screen.Exporter.Subscribe(Text);
        var large = new string('a', JustOver);

        Send(host, screen, large, "after", "and again", large, "last");

        // The first writer carried the large message and was not kept: the next message had a new one, which was kept
        // until the second large message grew it.
        Assert.Equal(
            [(0, NewCapacity), (0, Limit + 1), (1, NewCapacity), (1, NewCapacity), (1, Limit + 1), (2, NewCapacity)],
            screen.Exporter.Used);
        Assert.Equal(["first", large, "after", "and again", large, "last"], screen.Sink.Strings(Text));
        AssertNoFault(host);

        Collect();

        // The writer still kept survives the same collection, so a writer the exporter held would be seen.
        Assert.False(screen.Exporter.Writers[0].IsAlive);
        Assert.False(screen.Exporter.Writers[1].IsAlive);
        Assert.True(screen.Exporter.Writers[2].IsAlive);
        GC.KeepAlive(screen);
    }

    // A writer kept at one byte under the limit doubles for a message of exactly the limit: what counts is the size
    // of the buffer the writer would keep, not the size of the message it carried.
    [Fact]
    public void A_writer_that_doubled_past_the_limit_for_a_message_within_it_is_let_go()
    {
        using var host = new LoopHarness();
        var screen = new Screen("first");
        screen.Exporter.Subscribe(Text);
        var under = new string('u', Limit - 3 - 1);
        var atLimit = new string('l', Limit - 3);

        Send(host, screen, under, atLimit, "after");

        Assert.Equal(
            [(0, NewCapacity), (0, Limit - 1), (0, 2 * (Limit - 1)), (1, NewCapacity)],
            screen.Exporter.Used);
        Assert.Equal(["first", under, atLimit, "after"], screen.Sink.Strings(Text));
        Assert.Equal(Limit, screen.Sink.Bytes(Text)[2].Length);
        AssertNoFault(host);

        Collect();
        Assert.False(screen.Exporter.Writers[0].IsAlive);
        Assert.True(screen.Exporter.Writers[1].IsAlive);
        GC.KeepAlive(screen);
    }

    [Theory]
    [InlineData(Limit - 3, Limit)]
    [InlineData(Limit - 3 - 1, Limit - 1)]
    public void A_writer_that_a_message_grew_to_the_limit_or_just_under_is_kept_for_the_next_message(int length, int capacity)
    {
        using var host = new LoopHarness();
        var screen = new Screen("first");
        screen.Exporter.Subscribe(Text);
        var large = new string('a', length);

        Send(host, screen, large, "after", "and again");

        // One writer for every message, which kept the size the large message gave it.
        Assert.Equal([(0, NewCapacity), (0, capacity), (0, capacity), (0, capacity)], screen.Exporter.Used);
        Assert.Equal(["first", large, "after", "and again"], screen.Sink.Strings(Text));
        AssertNoFault(host);

        Collect();
        Assert.True(screen.Exporter.Writers[0].IsAlive);
        GC.KeepAlive(screen);
    }

    // The sink subscribes to the other stream as it receives the first message, so the other stream's replay is written
    // with a second writer while the first still holds its message.
    [Theory]
    [InlineData("outer")]
    [InlineData("inner")]
    public void A_large_message_lets_go_of_its_own_writer_only_when_sends_nest(string large)
    {
        using var host = new LoopHarness();
        var text = large == "outer" ? new string('t', JustOver) : "outer";
        var other = large == "inner" ? new string('o', JustOver) : "inner";
        var screen = new Screen(text, other);
        var subscribed = false;
        screen.Sink.OnReceive = stream =>
        {
            if (stream != Text || subscribed)
                return;
            subscribed = true;
            screen.Exporter.Subscribe(Other);
        };

        screen.Exporter.Subscribe(Text);
        screen.ViewModel.Text.Set("text after");
        host.Dispatcher.RunPosted();
        screen.ViewModel.Other.Set("other after");
        host.Dispatcher.RunPosted();

        // The outer message's codec ends before the sink receives it, and so before the inner message is written.
        // Each later message is written with the writer that was kept, the one that carried the small message.
        var kept = large == "outer" ? 1 : 0;
        Assert.Equal(
            [
                (0, large == "outer" ? Limit + 1 : NewCapacity),
                (1, large == "inner" ? Limit + 1 : NewCapacity),
                (kept, NewCapacity),
                (kept, NewCapacity),
            ],
            screen.Exporter.Used);
        Assert.Equal([text, "text after"], screen.Sink.Strings(Text));
        Assert.Equal([other, "other after"], screen.Sink.Strings(Other));
        AssertNoFault(host);

        Collect();
        Assert.False(screen.Exporter.Writers[1 - kept].IsAlive);
        Assert.True(screen.Exporter.Writers[kept].IsAlive);
        GC.KeepAlive(screen);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_disposed_exporter_keeps_no_writer(bool bySinkDuringAMessage, bool largeMessage)
    {
        using var host = new LoopHarness();
        var screen = new Screen("first");
        screen.Exporter.Subscribe(Text);
        if (bySinkDuringAMessage)
            screen.Sink.OnReceive = _ => screen.Exporter.Dispose();

        screen.ViewModel.Text.Set(largeMessage ? new string('a', JustOver) : "second");
        host.Dispatcher.RunPosted();
        if (!bySinkDuringAMessage)
            screen.Exporter.Dispose();

        Assert.Equal(2, screen.Sink.Strings(Text).Count);
        AssertNoFault(host);

        Collect();
        Assert.All(screen.Exporter.Writers, writer => Assert.False(writer.IsAlive));
        GC.KeepAlive(screen);
    }

    private static void Send(LoopHarness host, Screen screen, params string[] values)
    {
        foreach (var value in values)
        {
            screen.ViewModel.Text.Set(value);
            host.Dispatcher.RunPosted();
        }
    }

    private static void AssertNoFault(LoopHarness host)
    {
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.FailFasts);
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class Screen
    {
        public Screen(string text, string other = "other")
        {
            ViewModel = new TextViewModel(text, other);
            Exporter = new TextExporter(ViewModel);
            Exporter.Connect(Sink);
        }

        public TextViewModel ViewModel { get; }

        public StringSink Sink { get; } = new();

        public TextExporter Exporter { get; }
    }

    private sealed class TextViewModel(string text, string other)
    {
        public StateSource<string> Text { get; } = new(text);

        public StateSource<string> Other { get; } = new(other);
    }

    private sealed class TextExporter(TextViewModel viewModel) : OahuExporter("TextViewModel", 0x5445585456494557UL)
    {
        /// <summary>Each writer a codec was given, once, in the order first given.</summary>
        public List<WeakReference> Writers { get; } = [];

        /// <summary>For each message, the writer it was written with and that writer's capacity once written.</summary>
        public List<(int Writer, int Capacity)> Used { get; } = [];

        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Text => Forward(stream, viewModel.Text, Write),
            Other => Forward(stream, viewModel.Other, Write),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }

        private void Write(OahuWriter writer, string value)
        {
            writer.WriteString(value);
            var index = Writers.FindIndex(seen => ReferenceEquals(seen.Target, writer));
            if (index < 0)
            {
                index = Writers.Count;
                Writers.Add(new WeakReference(writer));
            }

            Used.Add((index, writer.Capacity));
        }
    }

    private sealed class StringSink : IOahuSink
    {
        private readonly List<(int Stream, byte[] Bytes)> _messages = [];

        public Action<int>? OnReceive { get; set; }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            // The bytes are copied before the hook runs, which can send another message.
            _messages.Add((stream, message.ToArray()));
            OnReceive?.Invoke(stream);
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");

        public List<byte[]> Bytes(int stream) =>
            [.. _messages.Where(message => message.Stream == stream).Select(message => message.Bytes)];

        public List<string> Strings(int stream) => [.. Bytes(stream).Select(bytes => new OahuReader(bytes).ReadString())];
    }
}
