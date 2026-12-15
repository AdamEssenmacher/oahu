using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// Where a codec's refusal of a value goes: a fault when an exporter ran the codec to send a stream's value, the
/// failure of a contract's method when it leaves one, and a fault like any other exception when it leaves a turn.
/// </summary>
public sealed class ExporterRefusalTests
{
    private const int Name = 0;
    private const int Level = 1;
    private const int Shape = 2;
    private const int Rows = 3;
    private const int Break = 0;

    private const string NullName = "Stream Name's value is null. A value whose type has no ? is never null.";

    private const string End = "An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: ";

    private enum Level3
    {
        Low,
        High,
    }

    public static TheoryData<string, string> Refusals => new()
    {
        { "null", NullName },
        { "enum", "Level has no member with the number 8. An enum's value is one of its members." },
        {
            "case",
            "Shape has no case AdamE.Oahu.Tests.Hosting.ExporterRefusalTests+Blob. A union's value is one of its cases."
        },
        { "row", "Row.Text is null. A value whose type has no ? is never null." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_value_a_streams_codec_refuses_is_one_fault_that_ends_the_app_with_the_refusals_words(
        string refusal, string message)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        foreach (var stream in new[] { Name, Level, Shape, Rows })
            screen.Exporter.Subscribe(stream);

        // The keyed list's replay of no rows.
        var replayed = screen.Sink.Messages.Count;

        // The view model's own call is thrown nothing: the exporter reports what the codec lets go.
        switch (refusal)
        {
            case "null":
                screen.ViewModel.Name.Publish(null!);
                break;
            case "enum":
                screen.ViewModel.Level.Publish((Level3)8);
                break;
            case "case":
                screen.ViewModel.Shape.Publish(new Blob());
                break;
            case "row":
                screen.ViewModel.Rows.Apply([new ListOp<Row>.Insert(0, new Row("a", null!))]);
                break;
        }

        host.Dispatcher.RunPosted();

        // The exception the member threw is the fault, with nothing put around it, and it is reported once.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(message, fault.Message);
        Assert.Null(fault.InnerException);
        Assert.Equal(End + message, host.Loop.GetFirstFault()!.Message);
        Assert.Equal(replayed, screen.Sink.Messages.Count);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_refusal_that_leaves_a_contracts_method_is_that_methods_failure_and_no_fault()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(Break, []);

        // Nothing marks a refusal as reported, so the call that ran the method reports it as it reports any exception.
        var failure = Assert.IsType<OahuFaultException>(Assert.Single(host.Failures.Failures));
        Assert.Equal(NullName, failure.Message);
        Assert.Empty(host.Sink.Faults);
        Assert.Null(host.Loop.GetFirstFault());
    }

    [Fact]
    public void A_refusal_that_leaves_a_turn_is_a_fault_as_any_exception_there_is()
    {
        using var host = new LoopHarness();
        host.Loop.Post(static () => _ = OahuWriter.NotNull<string>(null, "Stream Name's value"));

        host.Dispatcher.RunPosted();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(NullName, fault.Message);
        Assert.Equal(End + NullName, host.Loop.GetFirstFault()!.Message);
    }

    [Fact]
    public void A_refusal_caught_where_it_was_thrown_reports_nothing()
    {
        using var host = new LoopHarness();
        host.Loop.Post(static () =>
            Assert.Throws<OahuFaultException>(() => OahuWriter.NotNull<string>(null, "Stream Name's value")));

        host.Dispatcher.RunPosted();

        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
        Assert.Null(host.Loop.GetFirstFault());
    }

    private static void WriteLevel(OahuWriter writer, Level3 value)
    {
        int index;
        switch (value)
        {
            case Level3.Low:
                index = 0;
                break;
            case Level3.High:
                index = 1;
                break;
            default:
                OahuWriter.ThrowUndeclaredEnumValue("Level", value);
                return;
        }

        writer.WriteIndex(index, 2);
    }

    private static void WriteShape(OahuWriter writer, ShapeValue value)
    {
        writer.EnterNested();
        switch (value)
        {
            case ShapeValue.Dot:
                writer.WriteIndex(0, 1);
                break;
            default:
                OahuWriter.ThrowNotACase("Shape", value.GetType());
                return;
        }

        writer.ExitNested();
    }

    private static void WriteRow(OahuWriter writer, Row row)
    {
        writer.EnterNested();
        writer.WriteString(OahuWriter.NotNull<string>(row.Key, "Row.Key"));
        writer.WriteString(OahuWriter.NotNull<string>(row.Text, "Row.Text"));
        writer.ExitNested();
    }

    private abstract record ShapeValue
    {
        public sealed record Dot : ShapeValue;
    }

    // What an assembly that references the union's can declare: a type of the union that is none of its cases.
    private sealed record Blob : ShapeValue;

    private sealed record Row(string Key, string Text) : IOahuKeyed;

    private sealed class Screen
    {
        public Screen()
        {
            Exporter = new RefusingExporter(ViewModel);
            Exporter.Connect(Sink);
        }

        public ViewModel ViewModel { get; } = new();

        public RecordingSink Sink { get; } = new();

        public RefusingExporter Exporter { get; }
    }

    private sealed class ViewModel
    {
        public EventSource<string> Name { get; } = new();

        public EventSource<Level3> Level { get; } = new();

        public EventSource<ShapeValue> Shape { get; } = new();

        public KeyedListSource<Row> Rows { get; } = new();

        // A method that encodes a value itself, and lets the refusal go.
        public void Break() => _ = OahuWriter.NotNull<string>(null, "Stream Name's value");
    }

    private sealed class RefusingExporter(ViewModel viewModel) : OahuExporter("RefusingViewModel", 0x5245465553494E47UL)
    {
        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Name => Forward(
                stream,
                viewModel.Name,
                static (writer, value) => writer.WriteString(OahuWriter.NotNull<string>(value, "Stream Name's value"))),
            Level => Forward(stream, viewModel.Level, WriteLevel),
            Shape => Forward(
                stream,
                viewModel.Shape,
                static (writer, value) => WriteShape(writer, OahuWriter.NotNull<ShapeValue>(value, "Stream Shape's value"))),
            Rows => ForwardList(stream, viewModel.Rows, WriteRow),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            if (member == Break)
                Call(argument, viewModel.Break);
        }
    }

    private sealed class RecordingSink : IOahuSink
    {
        public List<(int Stream, byte[] Bytes)> Messages { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message) => Messages.Add((stream, message.ToArray()));

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}
