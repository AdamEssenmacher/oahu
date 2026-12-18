using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A contract whose records and union case a generated reader builds from fields it keeps aside, none of which can
/// contain itself: a record, a record struct and a case, each with an inline record struct field and a nullable one.
/// </summary>
[OahuContract]
internal interface IAllocatedRowsViewModel
{
    void Take(OahuList<AllocatedRow> rows);

    void TakeStructs(OahuList<AllocatedRowStruct> rows);

    void TakeShapes(OahuList<AllocatedShape> shapes);
}

internal readonly record struct AllocatedPoint(int X, int Y);

internal sealed record AllocatedRow(string Key, AllocatedPoint At, AllocatedPoint? Was);

internal readonly record struct AllocatedRowStruct(string Key, AllocatedPoint At, AllocatedPoint? Was);

internal abstract record AllocatedShape
{
    public sealed record Dot(string Key, AllocatedPoint At, AllocatedPoint? Was) : AllocatedShape;
}

public sealed class FieldStorageAllocationTests
{
    // The numbers the contract's declaration order gives, as docs/contract-model.md numbers them.
    private const int Take = 0, TakeStructs = 1, TakeShapes = 2;

    // Rows in the smaller message. The larger has twice as many, so the difference is this many rows.
    private const int Rows = 1000;

    // Times each count is measured. The smallest counts.
    private const int Rounds = 5;

    // Reading a list of a type that cannot contain itself allocates the list's array and what each item is made of,
    // and nothing more for each item. Compare a message with twice as many rows as another, so that what reading any
    // message allocates once cancels out, with the same rows built and their arrays allocated here. The counts are
    // bytes the runtime reports for this thread, so the comparison is exact.
    //
    // The runtime can also allocate on this thread on its own, once, at a time that other threads decide: 12,360
    // bytes in one measurement of the six, on macOS and on Windows, while other tests ran. So each count is the
    // smallest of a few rounds, as the core tests' Allocations does: a one-off allocation shows in one round only,
    // and one the reader makes on every call shows in every round. A collection in the background can raise every
    // round, started by other tests' allocations, so the project runs none.
    [Fact]
    public void Reading_rows_whose_type_cannot_contain_itself_allocates_only_the_rows()
    {
        Assert.False(
            (bool)GC.GetConfigurationVariables()["ConcurrentGC"],
            "Background collection is on, so the counts below can drift by kilobytes. The project file turns it off with " +
            "ConcurrentGarbageCollection; keep that, and run without DOTNET_gcConcurrent=1.");

        var smaller = Message(Rows, shape: false);
        var larger = Message(2 * Rows, shape: false);
        var smallerShapes = Message(Rows, shape: true);
        var largerShapes = Message(2 * Rows, shape: true);

        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IAllocatedRowsViewModel));
        var exporter = new AllocatedRowsViewModelExporter((IAllocatedRowsViewModel)viewModel);
        loop.Run(() => exporter.Connect(new RecordingSink()));

        // Room for every call, so that the list of calls does not grow inside a round.
        standIn.Calls.EnsureCapacity(6 * (1 + Rounds));

        long Read(int member, byte[] message)
        {
            var allocated = 0L;
            loop.Run(() =>
            {
                // Once first, so that what the first call allocates, such as the code's own data, is not counted.
                exporter.Run(member, message);
                allocated = Smallest(() => Allocated(() => exporter.Run(member, message)));
            });
            return allocated;
        }

        var read = Read(Take, larger) - Read(Take, smaller);
        var readStructs = Read(TakeStructs, larger) - Read(TakeStructs, smaller);
        var readShapes = Read(TakeShapes, largerShapes) - Read(TakeShapes, smallerShapes);
        var calls = standIn.Calls.Count;

        Assert.Empty(loop.TakeFailures());
        loop.Finish();
        Assert.Equal(6 * (1 + Rounds), calls);
        Assert.Equal(Built(() => new AllocatedRow(Key(), new AllocatedPoint(1, 2), null)) + Slots<AllocatedRow>(), read);
        Assert.Equal(Built(() => Key()) + Slots<AllocatedRowStruct>(), readStructs);
        Assert.Equal(
            Built(() => new AllocatedShape.Dot(Key(), new AllocatedPoint(1, 2), null)) + Slots<AllocatedShape>(), readShapes);
    }

    // What building one more row each time allocates, for as many rows as the larger message has more.
    private static long Built(Func<object> row)
    {
        var rows = new object[Rows];
        return Smallest(() =>
        {
            var allocated = Allocated(() =>
            {
                for (var i = 0; i < Rows; i++)
                    rows[i] = row();
            });
            GC.KeepAlive(rows);
            return allocated;
        });
    }

    // What an array of the larger message's rows allocates beyond one of the smaller's.
    private static long Slots<T>() =>
        Smallest(() => Allocated(() => GC.KeepAlive(new T[2 * Rows]))) -
        Smallest(() => Allocated(() => GC.KeepAlive(new T[Rows])));

    // The smallest of the rounds' counts.
    private static long Smallest(Func<long> allocated)
    {
        var smallest = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
            smallest = Math.Min(smallest, allocated());
        return smallest;
    }

    private static long Allocated(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // A new string each time, of the length every row's key has, as the reader makes one for each row.
    private static string Key() => new("key0".AsSpan());

    // A list of rows, each a key, a point and an absent point; or of the union's one case, whose index comes first.
    private static byte[] Message(int count, bool shape)
    {
        OahuList<string> keys = [.. Enumerable.Repeat("key0", count)];
        return new OahuWriter().WriteMessage((keys, shape), static (writer, message) =>
            writer.WriteList<string>(message.keys, message.shape
                ? static (writer, key) => Row(writer, key, shape: true)
                : static (writer, key) => Row(writer, key, shape: false))).ToArray();
    }

    private static void Row(OahuWriter writer, string key, bool shape)
    {
        writer.EnterNested();
        if (shape)
            writer.WriteIndex(0, 1);
        writer.WriteString(key);
        writer.EnterNested();
        writer.WriteInt(1);
        writer.WriteInt(2);
        writer.ExitNested();
        writer.WritePresence(false);
        writer.ExitNested();
    }
}
