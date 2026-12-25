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

    // An adapter may report the error and then throw it on to the code that sent it, here a method the screen called.
    [Fact]
    public void An_error_reported_and_then_thrown_out_of_a_method_is_one_fault_and_no_failure()
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<int>(1);
        var error = new FormatException("The subject failed.");
        var exporter = new CountExporter(new ObservableState<int>(subject), () =>
        {
            subject.OnError(error);
            throw error;
        });

        var fault = Assert.Throws<OahuFaultException>(() => test.RunAsNativeCall(() =>
        {
            exporter.Connect(new IntSink());
            exporter.Subscribe(0);
            exporter.Run(0, []);
        }));

        Assert.Same(error, fault.InnerException);
        Assert.Empty(test.TakeFailures());
        test.Finish();
    }

    private sealed class CountExporter(IOahuState<int> count, Action? member = null) : OahuExporter("CountViewModel", 0x434F554E54564D31UL)
    {
        protected override IDisposable? OpenStream(int stream) =>
            stream == 0 ? Forward(stream, count, static (writer, value) => writer.WriteInt(value)) : null;

        protected override void CallMember(int number, ReadOnlySpan<byte> argument) => member?.Invoke();
    }

    private sealed class IntSink : IOahuSink
    {
        public List<int> Values { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message) => Values.Add(new OahuReader(message).ReadInt());

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}
