using System.Collections.Immutable;
using AdamE.Oahu.Wire;

namespace AdamE.Oahu.Build.Tests.Emitters;

/// <summary>
/// The contract of the conformance packages' preview catalogs, and its two previews, whose replays C#'s own writer
/// encodes, as a capture holds an exporter's: a state of every value kind a contract carries, a record, a union and an
/// enum, a nullable value present and absent, nested lists, an editable, a keyed list, a day and a time of day, and
/// bytes, of a value whose base64 the Kotlin catalog splits into two constants. The Swift package and the JVM
/// module build each preview's model and compare what it reads with the values written here; the comments name them.
/// </summary>
internal static class CatalogConformance
{
    internal const string FullName = "Conformance.ICatalog";

    internal const string Signature = """
        oahu 4 contract Catalog
        stream 0 state Flag: bool
        stream 1 state Count: int
        stream 2 state Total: long
        stream 3 state Ratio: double
        stream 4 state Name: string
        stream 5 state At: instant
        stream 6 state Took: duration
        stream 7 state Tint: color
        stream 8 state Shape: CatalogShape
        stream 9 state Size: CatalogSize
        stream 10 state Spot: CatalogSpot
        stream 11 state Note: string?
        stream 12 state Lists: list<list<int>?>
        stream 13 editable Title: string
        stream 14 events Changed: unit
        stream 15 list Rows: CatalogRow
        stream 16 state Due: day
        stream 17 state Alarm: time
        stream 18 state Picture: bytes
        member 0 edit Title: stream 13
        type CatalogShape = union {Circle {Radius: double}, Square {Side: int}}
        type CatalogSize = enum {Small, Large}
        type CatalogSpot = record {X: int, Y: int?}
        type CatalogRow = keyed record {Key: string, Label: string}
        """;

    /// <summary>The title of the first preview: each character a literal of Swift or Kotlin escapes.</summary>
    internal const string FilledTitle = "Every kind: \"quoted\" \\ $dollar \\(paren) é中\U0001F600\t";

    /// <summary>
    /// The length of the first preview's bytes: the bytes from 0 to 255 over and over. The base64 of their message, a
    /// length of three bytes then them, is 65,540 characters, past the 65,535 of a Kotlin string constant, so the
    /// Kotlin catalog splits it into two.
    /// </summary>
    internal const int PictureLength = 49_152;

    private sealed record Row(string Key, string Label) : IOahuKeyed;

    /// <summary>The two previews of the contract of the set: Filled, of every value, and Empty, of the least.</summary>
    internal static ImmutableArray<CapturedPreview> Previews(ContractSet set)
    {
        var contract = set.Contracts.Single(each => each.Stamp.FullName == FullName);
        // Filled: true, -42, 9_000_000_000_123, 2.5, "Grüße", 2024-05-06T07:08:09.123Z, 90 minutes and 1 tick,
        // (10, 20, 30, 40), Square(7), Large, (3, null), "present", [[1, 2], null, []], "Draft", [a: Alpha, b: Beta],
        // 2024-02-29, the last tick of the day, 23:59:59.9999999, and PictureLength bytes of 0 to 255 over and over.
        var filled = Streams(
            writer => writer.WriteBool(true),
            writer => writer.WriteInt(-42),
            writer => writer.WriteLong(9_000_000_000_123),
            writer => writer.WriteDouble(2.5),
            writer => writer.WriteString("Grüße"),
            writer => writer.WriteInstant(new DateTimeOffset(2024, 5, 6, 7, 8, 9, 123, TimeSpan.Zero)),
            writer => writer.WriteDuration(TimeSpan.FromMinutes(90) + TimeSpan.FromTicks(1)),
            writer => writer.WriteColor(new OahuColor(10, 20, 30, 40)),
            writer => Union(writer, 1, () => writer.WriteInt(7)),
            writer => writer.WriteIndex(1, 2),
            writer => Spot(writer, 3, null),
            writer =>
            {
                writer.WritePresence(true);
                writer.WriteString("present");
            },
            writer => writer.WriteList(OahuList.Create<OahuList<int>?>(OahuList.Create(1, 2), null, OahuList<int>.Empty), Inner),
            writer => writer.WriteString("Draft"),
            writer => Rows(writer, new Row("a", "Alpha"), new Row("b", "Beta")),
            writer => writer.WriteDay(new DateOnly(2024, 2, 29)),
            writer => writer.WriteTime(TimeOnly.MaxValue),
            writer => writer.WriteBytes(OahuBytes.Create([.. Enumerable.Range(0, PictureLength).Select(at => (byte)at)])));
        // Empty: false, 0, 0, 0.0, "", the epoch, zero, (0, 0, 0, 255), Circle(1.5), Small, (0, 5), null, [], "", [], 0001-01-01,
        // midnight, no bytes.
        var empty = Streams(
            writer => writer.WriteBool(false),
            writer => writer.WriteInt(0),
            writer => writer.WriteLong(0),
            writer => writer.WriteDouble(0),
            writer => writer.WriteString(""),
            writer => writer.WriteInstant(DateTimeOffset.UnixEpoch),
            writer => writer.WriteDuration(TimeSpan.Zero),
            writer => writer.WriteColor(new OahuColor(0, 0, 0, 255)),
            writer => Union(writer, 0, () => writer.WriteDouble(1.5)),
            writer => writer.WriteIndex(0, 2),
            writer => Spot(writer, 0, 5),
            writer => writer.WritePresence(false),
            writer => writer.WriteList(OahuList<OahuList<int>?>.Empty, (_, _) => { }),
            writer => writer.WriteString(""),
            writer => Rows(writer),
            writer => writer.WriteDay(DateOnly.MinValue),
            writer => writer.WriteTime(TimeOnly.MinValue),
            writer => writer.WriteBytes(OahuBytes.Empty));
        return
        [
            new CapturedPreview("catalog-empty", "Empty", "Empty", "Conformance.CatalogPreviews.Empty", contract, empty, "/captures/catalog.json"),
            new CapturedPreview("catalog-filled", FilledTitle, "Filled", "Conformance.CatalogPreviews.Filled", contract, filled, "/captures/catalog.json"),
        ];
    }

    // The replays of streams 0 to 13 and 15 to 18, in order: the events stream 14 has none.
    private static ImmutableArray<CapturedStream> Streams(params Action<OahuWriter>[] writes) =>
        [.. writes.Select((write, at) => new CapturedStream(at < 14 ? at : at + 1, Encode(write)))];

    private static ImmutableArray<byte> Encode(Action<OahuWriter> write) => [.. new OahuWriter().WriteMessage(write, (writer, each) => each(writer))];

    private static void Union(OahuWriter writer, int @case, Action fields)
    {
        writer.EnterNested();
        writer.WriteIndex(@case, 2);
        fields();
        writer.ExitNested();
    }

    private static void Spot(OahuWriter writer, int x, int? y)
    {
        writer.EnterNested();
        writer.WriteInt(x);
        writer.WritePresence(y is not null);
        if (y is { } present)
            writer.WriteInt(present);
        writer.ExitNested();
    }

    private static void Inner(OahuWriter writer, OahuList<int>? list)
    {
        writer.WritePresence(list is not null);
        if (list is { } items)
            writer.WriteList(items, (each, item) => each.WriteInt(item));
    }

    private static void Rows(OahuWriter writer, params Row[] rows) =>
        writer.WriteBatch<Row>(
            [new ListOp<Row>.Clear(), .. rows.Select((row, at) => new ListOp<Row>.Insert(at, row))],
            (w, row) =>
            {
                w.EnterNested();
                w.WriteString(row.Key);
                w.WriteString(row.Label);
                w.ExitNested();
            });
}
