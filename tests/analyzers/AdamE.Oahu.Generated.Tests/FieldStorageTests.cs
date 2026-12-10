using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A contract whose records and union cases a generated reader builds from fields it keeps on the heap: a nullable
/// record struct field, a record struct with one, a union case with only one, and a record and a case with more than
/// eight fields of which one is a list.
/// </summary>
[OahuContract]
internal interface IFieldStorageViewModel
{
    void TakeMaybe(StoredMaybe value);

    void TakeSize(StoredSize value);

    void TakeNine(StoredNine value);

    void TakeShape(StoredShape value);
}

internal readonly record struct StoredPoint(int X, int Y);

internal sealed record StoredMaybe(string Name, StoredPoint? At, StoredPoint? Was);

internal readonly record struct StoredSize(int Width, StoredPoint? Corner);

internal sealed record StoredNine(
    string A, int B, long C, double D, string? E, int? F, OahuList<int> G, int H, string I);

internal abstract record StoredShape
{
    public sealed record Dot(StoredPoint? At) : StoredShape;

    public sealed record Row(
        string A, int B, long C, double D, string? E, int? F, OahuList<int> G, int H, string I) : StoredShape;
}

public sealed class FieldStorageTests
{
    // The numbers the contract's declaration order gives, as docs/contract-model.md numbers them.
    private const int TakeMaybe = 0, TakeSize = 1, TakeNine = 2, TakeShape = 3;

    [Fact]
    public void Fields_kept_on_the_heap_are_read_present_and_absent_in_order()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IFieldStorageViewModel));
        var exporter = new FieldStorageViewModelExporter((IFieldStorageViewModel)viewModel);
        loop.Run(() => exporter.Connect(new RecordingSink()));

        loop.Run(() =>
        {
            exporter.Run(TakeMaybe, Record(static writer =>
            {
                writer.WriteString("first present");
                Point(writer, 1, -2);
                writer.WritePresence(false);
            }));
            exporter.Run(TakeMaybe, Record(static writer =>
            {
                writer.WriteString("second present");
                writer.WritePresence(false);
                Point(writer, 3, 4);
            }));
            exporter.Run(TakeSize, Record(static writer =>
            {
                writer.WriteInt(5);
                Point(writer, 6, 7);
            }));
            exporter.Run(TakeSize, Record(static writer =>
            {
                writer.WriteInt(8);
                writer.WritePresence(false);
            }));
            exporter.Run(TakeNine, Record(static writer => Nine(writer, "nine", present: true)));
            exporter.Run(TakeNine, Record(static writer => Nine(writer, "nine absent", present: false)));
            exporter.Run(TakeShape, Record(static writer =>
            {
                writer.WriteIndex(0, 2);
                Point(writer, 9, 10);
            }));
            exporter.Run(TakeShape, Record(static writer =>
            {
                writer.WriteIndex(0, 2);
                writer.WritePresence(false);
            }));
            exporter.Run(TakeShape, Record(static writer =>
            {
                writer.WriteIndex(1, 2);
                Nine(writer, "row", present: true);
            }));
        });

        Assert.Empty(loop.TakeFailures());
        Assert.Equal(
            [
                ("TakeMaybe", (object?)new StoredMaybe("first present", new StoredPoint(1, -2), null)),
                ("TakeMaybe", new StoredMaybe("second present", null, new StoredPoint(3, 4))),
                ("TakeSize", new StoredSize(5, new StoredPoint(6, 7))),
                ("TakeSize", new StoredSize(8, null)),
                ("TakeNine", new StoredNine("nine", 1, 2L, 3.5, "five", 6, [7, -7], 8, "nine")),
                ("TakeNine", new StoredNine("nine absent", 1, 2L, 3.5, null, null, [7, -7], 8, "nine absent")),
                ("TakeShape", new StoredShape.Dot(new StoredPoint(9, 10))),
                ("TakeShape", new StoredShape.Dot(null)),
                ("TakeShape", new StoredShape.Row("row", 1, 2L, 3.5, "five", 6, [7, -7], 8, "row")),
            ],
            standIn.Calls);
        loop.Finish();
    }

    // A present record struct: its presence, then its fields one nesting level in.
    private static void Point(OahuWriter writer, int x, int y)
    {
        writer.WritePresence(true);
        writer.EnterNested();
        writer.WriteInt(x);
        writer.WriteInt(y);
        writer.ExitNested();
    }

    // The nine fields of StoredNine and of StoredShape.Row. The first and last are the same text, so a reader that
    // swaps two fields of one type is not hidden by equal values elsewhere.
    private static void Nine(OahuWriter writer, string text, bool present)
    {
        writer.WriteString(text);
        writer.WriteInt(1);
        writer.WriteLong(2);
        writer.WriteDouble(3.5);
        writer.WritePresence(present);
        if (present)
            writer.WriteString("five");
        writer.WritePresence(present);
        if (present)
            writer.WriteInt(6);
        writer.WriteList<int>([7, -7], static (writer, item) => writer.WriteInt(item));
        writer.WriteInt(8);
        writer.WriteString(text);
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
