using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.AdapterSeam.Tests.Rx;

public sealed class ObservableStateExportTests
{
    [Fact]
    public void A_screen_receives_the_adapter_and_what_the_subject_sends()
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<int>(1);
        var exporter = new CountExporter(new ObservableState<int>(subject));
        var sink = new IntSink();

        test.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });
        Assert.Equal([1], sink.Values);
        Assert.Equal(1, subject.ObserverCount);

        test.Run(() => subject.OnNext(2));
        Assert.Equal([1, 2], sink.Values);

        test.Run(exporter.Dispose);
        Assert.Equal(0, subject.ObserverCount);
        test.Finish();
    }

    private sealed class CountExporter(IOahuState<int> count) : OahuExporter("CountViewModel", 0x434F554E54564D31UL)
    {
        protected override IDisposable? OpenStream(int stream) =>
            stream == 0 ? Forward(stream, count, static (writer, value) => writer.WriteInt(value)) : null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
        }
    }

    private sealed class IntSink : IOahuSink
    {
        public List<int> Values { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message) => Values.Add(new OahuReader(message).ReadInt());

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}
