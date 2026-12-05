using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A contract whose records and union cases each have a second constructor beside the one their fields are declared
/// by: with the fields in another order, with a type a field converts to, with an optional parameter more, or with a
/// <c>params</c> one. Generated code builds a record or a
/// case by position, with an argument of each field's own type, so the constructor the fields are declared by is
/// always the one called, and a second constructor needs no rule of its own.
/// </summary>
[OahuContract]
internal interface ISecondConstructorViewModel
{
    void TakeSwapped(SecondSwapped value);

    void TakeWidened(SecondWidened value);

    void TakeLong(SecondLong value);

    void TakeDouble(SecondDouble value);

    void TakeNullable(SecondNullable value);

    void TakePoint(SecondPoint value);

    void TakeShape(SecondShape value);

    void TakeOptional(SecondOptional value);

    void TakeParams(SecondParams value);
}

/// <summary>How many times a second constructor ran. Generated code is never to run one.</summary>
internal static class SecondConstructors
{
    private static int s_calls;

    public static int Calls => Volatile.Read(ref s_calls);

    public static void Called() => Interlocked.Increment(ref s_calls);
}

// The record of the review that asked for this: a call by name, new(Name: ..., N: ...), is ambiguous between its two
// constructors, and a call by position is not.
internal sealed record SecondSwapped(string Name, int N)
{
    public SecondSwapped(int N, string Name)
        : this(Name, N) => SecondConstructors.Called();
}

internal sealed record SecondWidened(int N, string Name)
{
    public SecondWidened(long N, string Name)
        : this(checked((int)N), Name) => SecondConstructors.Called();
}

internal sealed record SecondLong(long N)
{
    public SecondLong(double N)
        : this(checked((long)N)) => SecondConstructors.Called();
}

internal sealed record SecondDouble(double X)
{
    public SecondDouble(float X)
        : this((double)X) => SecondConstructors.Called();
}

internal sealed record SecondNullable(string Name, int? N)
{
    public SecondNullable(string Name, long? N)
        : this(Name, N is { } n ? checked((int)n) : null) => SecondConstructors.Called();
}

internal readonly record struct SecondPoint(int X, int Y)
{
    public SecondPoint(long X, long Y)
        : this(checked((int)X), checked((int)Y)) => SecondConstructors.Called();
}

internal sealed record SecondOptional(string Name, int N)
{
    public SecondOptional(string Name, int N, int More = 1)
        : this(Name, N + More) => SecondConstructors.Called();
}

internal sealed record SecondParams(string Name, int N)
{
    public SecondParams(string Name, params int[] N)
        : this(Name, N.Sum()) => SecondConstructors.Called();
}

internal abstract record SecondShape
{
    public sealed record Named(string Name, int N) : SecondShape
    {
        public Named(int N, string Name)
            : this(Name, N) => SecondConstructors.Called();
    }

    public sealed record Measured(int N, double Size) : SecondShape
    {
        public Measured(long N, double Size)
            : this(checked((int)N), Size) => SecondConstructors.Called();
    }
}

public sealed class SecondConstructorTests
{
    // The numbers the contract's declaration order gives, as docs/contract-model.md numbers them.
    private const int TakeSwapped = 0, TakeWidened = 1, TakeLong = 2, TakeDouble = 3, TakeNullable = 4, TakePoint = 5, TakeShape = 6,
        TakeOptional = 7, TakeParams = 8;

    [Fact]
    public void Each_record_and_case_is_built_by_the_constructor_its_fields_are_declared_by()
    {
        // The count is the test's only witness, so it is shown to count first.
        var before = SecondConstructors.Calls;
        _ = new SecondSwapped(2, "two");
        Assert.Equal(before + 1, SecondConstructors.Calls);

        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(ISecondConstructorViewModel));
        var exporter = new SecondConstructorViewModelExporter((ISecondConstructorViewModel)viewModel);
        loop.Run(() => exporter.Connect(new RecordingSink()));
        before = SecondConstructors.Calls;

        loop.Run(() =>
        {
            exporter.Run(TakeSwapped, Record(static writer =>
            {
                writer.WriteString("seven");
                writer.WriteInt(7);
            }));
            exporter.Run(TakeWidened, Record(static writer =>
            {
                writer.WriteInt(-3);
                writer.WriteString("minus three");
            }));
            exporter.Run(TakeLong, Record(static writer => writer.WriteLong(long.MaxValue)));
            exporter.Run(TakeDouble, Record(static writer => writer.WriteDouble(0.1)));
            exporter.Run(TakeNullable, Record(static writer =>
            {
                writer.WriteString("some");
                writer.WritePresence(true);
                writer.WriteInt(5);
            }));
            exporter.Run(TakeNullable, Record(static writer =>
            {
                writer.WriteString("none");
                writer.WritePresence(false);
            }));
            exporter.Run(TakePoint, Record(static writer =>
            {
                writer.WriteInt(1);
                writer.WriteInt(-1);
            }));
            exporter.Run(TakeShape, Record(static writer =>
            {
                writer.WriteIndex(0, 2);
                writer.WriteString("named");
                writer.WriteInt(9);
            }));
            exporter.Run(TakeShape, Record(static writer =>
            {
                writer.WriteIndex(1, 2);
                writer.WriteInt(4);
                writer.WriteDouble(2.5);
            }));
            exporter.Run(TakeOptional, Record(static writer =>
            {
                writer.WriteString("optional");
                writer.WriteInt(10);
            }));
            exporter.Run(TakeParams, Record(static writer =>
            {
                writer.WriteString("params");
                writer.WriteInt(11);
            }));
        });

        Assert.Empty(loop.TakeFailures());
        Assert.Equal(before, SecondConstructors.Calls);
        Assert.Equal(
            [
                ("TakeSwapped", (object?)new SecondSwapped("seven", 7)),
                ("TakeWidened", new SecondWidened(-3, "minus three")),
                ("TakeLong", new SecondLong(long.MaxValue)),
                ("TakeDouble", new SecondDouble(0.1)),
                ("TakeNullable", new SecondNullable("some", 5)),
                ("TakeNullable", new SecondNullable("none", (int?)null)),
                ("TakePoint", new SecondPoint(1, -1)),
                ("TakeShape", new SecondShape.Named("named", 9)),
                ("TakeShape", new SecondShape.Measured(4, 2.5)),
                ("TakeOptional", new SecondOptional("optional", 10)),
                ("TakeParams", new SecondParams("params", 11)),
            ],
            standIn.Calls);

        // Those expected values were built by the declared constructors too.
        Assert.Equal(before, SecondConstructors.Calls);
        loop.Finish();
    }

    // A record's value, or a union's: one nesting level around what is written.
    private static byte[] Record(Action<OahuWriter> fields) =>
        new OahuWriter().WriteMessage(fields, static (writer, fields) =>
        {
            writer.EnterNested();
            fields(writer);
            writer.ExitNested();
        }).ToArray();
}
