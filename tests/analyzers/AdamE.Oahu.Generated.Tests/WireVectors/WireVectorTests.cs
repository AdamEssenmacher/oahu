using System.Reflection;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Vectors.Wire;
using Xunit;

namespace AdamE.Oahu.Generated.Tests.WireVectors;

/// <summary>
/// The wire format's vectors, run through a generated exporter: a vector's value, sent on the stream of its type, is
/// the vector's bytes, and the vector's bytes, given to the method of its type, are the vector's value. So the codecs
/// the generator writes for records, enums, unions, lists and nullable values write and read what every other
/// implementation of the format does.
/// </summary>
public sealed class WireVectorTests
{
    private const string TooDeep = "is at nesting depth 65, deeper than the largest nesting depth, 64.";

    private static readonly PropertyInfo[] Streams = typeof(IVectorsViewModel).GetProperties();

    private static readonly MethodInfo[] Members = [.. typeof(IVectorsViewModel).GetMethods().Where(method => !method.IsSpecialName)];

    /// <summary>The vectors a generated exporter can run.</summary>
    public static TheoryData<string> InScope => [.. VectorFile.Current.Vectors.Where(IsInScope).Select(vector => vector.Name)];

    [Theory]
    [MemberData(nameof(InScope))]
    public void A_generated_exporter_writes_and_reads_the_vector_as_the_format_says(string name)
    {
        var vector = VectorFile.Current.Vectors.Single(candidate => candidate.Name == name);
        switch (vector.Kind)
        {
            case "round-trip":
                Writes(vector, vector.Hex!);
                if (IsReceived(vector))
                    Reads(vector, vector.Hex!);
                break;
            case "decode-only":
                // A vector with no bytes to write is a value a runtime may change before a writer sees it.
                if (vector.Writes is not null)
                    Writes(vector, vector.Writes);
                if (IsReceived(vector))
                    Reads(vector, vector.Writes);
                break;
            case "encode-only":
                Writes(vector, vector.Hex!);
                break;
            case "reject":
                Rejects(vector);
                break;
            case "refuse":
                Refuses(vector);
                break;
            default:
                Assert.Fail($"The vector kind {vector.Kind} has no test here.");
                break;
        }
    }

    // What is left out, so that nothing is left out by accident: the format's two building blocks, which are not
    // values of a contract; days and times of day, until a contract can hold one; bytes for a type the screen never
    // sends, which no generated code reads; and a batch the writer refuses for the batch itself, before any generated
    // code runs.
    [Fact]
    public void The_vectors_left_out_are_the_ones_no_generated_code_runs_for()
    {
        var left = VectorFile.Current.Vectors.Where(vector => !IsInScope(vector)).ToList();

        Assert.All(left, vector => Assert.True(
            vector.Type is "varuint" or "count" || HasDayOrTime(vector.Type) ||
            (vector.Kind == "reject" && !IsReceived(vector)) ||
            (vector.Kind == "refuse" && vector.IsBatch && vector.Reason != "too-deep"),
            vector.Name));
        Assert.Equal(
            ["bool", "double", "instant", "int", "long", "string"],
            VectorFile.Current.Vectors.Where(IsInScope).Select(vector => vector.Type).Where(type => type.All(char.IsAsciiLetterLower) && type is not ("unit" or "color" or "duration")).Distinct().Order(StringComparer.Ordinal));
        Assert.Contains(VectorFile.Current.Vectors, vector => IsInScope(vector) && vector is { Kind: "refuse", IsBatch: true });
    }

    [Fact]
    public void Every_type_the_vectors_have_a_value_of_has_its_stream_and_its_method_in_the_contract()
    {
        foreach (var vector in VectorFile.Current.Vectors.Where(vector =>
            vector.Type is not ("varuint" or "count") && !HasDayOrTime(vector.Type)))
        {
            Assert.Contains(Streams, stream => stream.Name == "Send" + NameOf(vector.Type));
            if (IsReceived(vector))
                Assert.Contains(Members, member => member.Name == "Take" + NameOf(vector.Type));
        }
    }

    private static bool IsInScope(Vector vector) =>
        vector.Type is not ("varuint" or "count") && !HasDayOrTime(vector.Type) &&
        (vector.Kind != "reject" || IsReceived(vector)) &&
        (vector.Kind != "refuse" || !vector.IsBatch || vector.Reason == "too-deep");

    // Left out until a contract can hold a day or a time of day: whether the type names either, as day, day?,
    // list<time> and so on.
    private static bool HasDayOrTime(string type) =>
        type.Split(['<', '>', '?']).Any(name => name is "day" or "time");

    // The screen sends a value of any type but the no-value type, which is only ever an events stream's, and a keyed
    // list's batch, which only the view model sends.
    private static bool IsReceived(Vector vector) => vector.Type != "unit" && !vector.IsBatch;

    // The vector's value, sent on its type's stream, is these bytes.
    private static void Writes(Vector vector, string hex)
    {
        using var screen = new Screen();
        var stream = StreamOf(vector);

        screen.Send(stream, ValueOf(vector));

        Assert.Equal(hex, Convert.ToHexStringLower(Assert.Single(screen.Sink.Of(stream))));
        screen.Loop.Finish();
    }

    // The vector's bytes, given to its type's method, are its value, and that value is sent as these bytes again.
    private static void Reads(Vector vector, string? writes)
    {
        using var screen = new Screen();
        var member = MemberOf(vector);

        screen.Loop.Run(() => screen.Exporter.Run(member, Convert.FromHexString(vector.Hex!)));

        var (method, value) = Assert.Single(screen.StandIn.Calls);
        Assert.Equal(Members[member].Name, method);
        var expected = ValueOf(vector);
        Assert.Equal(expected, value);

        // A not-a-number is equal to another whatever its bits. A double on its own is compared by its bits here, and
        // a double inside a value by the bytes the value is sent as again.
        if (expected is double number)
            Assert.Equal(BitConverter.DoubleToUInt64Bits(number), BitConverter.DoubleToUInt64Bits(Assert.IsType<double>(value)));
        if (writes is null)
        {
            screen.Loop.Finish();
            return;
        }

        var stream = StreamOf(vector);
        screen.Send(stream, value);
        Assert.Equal(writes, Convert.ToHexStringLower(Assert.Single(screen.Sink.Of(stream))));
        screen.Loop.Finish();
    }

    // The vector's bytes, given to its type's method, are the exporter's fault for an argument that is not its value,
    // and the view model is not called.
    private static void Rejects(Vector vector)
    {
        using var screen = new Screen();
        var member = MemberOf(vector);

        var thrown = Assert.Throws<OahuFaultException>(() =>
            screen.Loop.Run(() => screen.Exporter.Run(member, Convert.FromHexString(vector.Hex!))));

        var fault = Assert.IsType<OahuFaultException>(thrown.InnerException);
        // The generated exporter names the member with its contract: "Member 4 (VectorsViewModel.name)'s", by the member's name.
        Assert.StartsWith($"Member {member} (", fault.Message, StringComparison.Ordinal);
        Assert.Contains(")'s argument is not its value in the wire format: ", fault.Message, StringComparison.Ordinal);
        Assert.IsType<OahuFormatException>(fault.InnerException);
        if (vector.Reason == "too-deep")
            Assert.EndsWith(TooDeep, fault.Message, StringComparison.Ordinal);
        Assert.Empty(screen.StandIn.Calls);
    }

    // The vector's value, sent on its type's stream, is refused by the writer, and nothing is sent. Every vector of
    // this kind in scope is a value nested too deep.
    private static void Refuses(Vector vector)
    {
        using var screen = new Screen();
        var stream = StreamOf(vector);
        Assert.Equal("too-deep", vector.Reason);

        var thrown = Assert.Throws<OahuFaultException>(() => screen.Send(stream, ValueOf(vector)));

        var refusal = Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.EndsWith(TooDeep, refusal.Message, StringComparison.Ordinal);
        Assert.Empty(screen.Sink.Of(stream));
    }

    private static object? ValueOf(Vector vector)
    {
        var clr = Streams[StreamOf(vector)].PropertyType.GetGenericArguments()[0];
        return vector.IsBatch
            ? VectorFile.Current.BuildBatch(vector.Type, vector.Value!.Value, clr)
            : VectorFile.Current.Build(vector.Type, vector.Value!.Value, clr);
    }

    // A stream's number is its place among the contract's properties, and a method's among its methods: the contract
    // has no editable, so its members are its methods.
    private static int StreamOf(Vector vector)
    {
        var number = Array.FindIndex(Streams, stream => stream.Name == "Send" + NameOf(vector.Type));
        Assert.True(number >= 0, $"The contract has no stream for {vector.Type}.");
        return number;
    }

    private static int MemberOf(Vector vector)
    {
        var number = Array.FindIndex(Members, member => member.Name == "Take" + NameOf(vector.Type));
        Assert.True(number >= 0, $"The contract has no method for {vector.Type}.");
        return number;
    }

    // The name the contract gives a type expression, as its summary says.
    private static string NameOf(string type) =>
        type.EndsWith('?') ? "Maybe" + NameOf(type[..^1])
        : type.StartsWith("list<", StringComparison.Ordinal) ? "ListOf" + NameOf(type["list<".Length..^1])
        : type.StartsWith("batch<", StringComparison.Ordinal) ? "BatchOf" + NameOf(type["batch<".Length..^1])
        : char.ToUpperInvariant(type[0]) + type[1..];

    // A stand-in view model, its generated exporter and a sink, on a test loop.
    private sealed class Screen : IDisposable
    {
        public Screen()
        {
            Loop = new OahuTestLoop();
            (var viewModel, StandIn) = StandInViewModel.Of(typeof(IVectorsViewModel));
            Exporter = new VectorsViewModelExporter((IVectorsViewModel)viewModel);
            Loop.Run(() => Exporter.Connect(Sink));
        }

        public OahuTestLoop Loop { get; }

        public StandInViewModel StandIn { get; }

        public VectorsViewModelExporter Exporter { get; }

        public RecordingSink Sink { get; } = new();

        // Subscribes to a stream, if the screen has not yet, and has the view model send a value on it.
        public void Send(int stream, object? value)
        {
            var source = StandIn.Stream(Streams[stream]);
            Loop.Run(() => Exporter.Subscribe(stream));
            Loop.Run(() => source.GetType().GetMethod("Publish")!.Invoke(source, [value]));
        }

        public void Dispose() => Loop.Dispose();
    }
}
