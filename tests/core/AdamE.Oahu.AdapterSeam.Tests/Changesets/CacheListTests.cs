using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.AdapterSeam.Tests.Changesets;

public sealed class CacheListTests
{
    [Fact]
    public void Change_sets_reach_an_observer_as_batches()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        cache.AddOrUpdate(new Row("a", "A"));
        var list = new CacheList<Row>(cache);
        var observer = new Recording<IReadOnlyList<ListOp<Row>>>();
        using var subscription = list.Subscribe(observer);

        test.Run(() =>
        {
            cache.AddOrUpdate(new Row("b", "B"), new Row("a", "A2"));
            cache.Remove("a");
        });

        Assert.Equal(2, observer.Values.Count);
        // The replay: a clear, then the rows.
        Assert.Equal([new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, new Row("a", "A"))], observer.Values[0]);
        Assert.Equal(
            [
                new ListOp<Row>.Insert(1, new Row("b", "B")),
                new ListOp<Row>.Replace(0, new Row("a", "A2")),
                new ListOp<Row>.Remove(0),
            ],
            observer.Values[1]);
        Assert.Equal([new Row("b", "B")], list.Items);
        test.Finish();
    }

    [Fact]
    public void A_late_observer_receives_the_rows_as_one_batch()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        var list = new CacheList<Row>(cache);
        using var early = list.Subscribe(new Recording<IReadOnlyList<ListOp<Row>>>());
        test.Run(() => cache.AddOrUpdate(new Row("a", "A"), new Row("b", "B")));

        var late = new Recording<IReadOnlyList<ListOp<Row>>>();
        using var subscription = list.Subscribe(late);

        Assert.Equal(
            [
                [
                    new ListOp<Row>.Clear(),
                    new ListOp<Row>.Insert(0, new Row("a", "A")),
                    new ListOp<Row>.Insert(1, new Row("b", "B")),
                ],
            ],
            late.Values);
        test.Finish();
    }

    [Fact]
    public void It_connects_to_the_cache_only_while_it_is_observed()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        var list = new CacheList<Row>(cache);
        Assert.Equal(0, cache.ConnectionCount);

        var first = list.Subscribe(new Recording<IReadOnlyList<ListOp<Row>>>());
        var second = list.Subscribe(new Recording<IReadOnlyList<ListOp<Row>>>());
        Assert.Equal(1, cache.ConnectionCount);
        first.Dispose();
        first.Dispose();
        Assert.Equal(1, cache.ConnectionCount);
        second.Dispose();
        Assert.Equal(0, cache.ConnectionCount);

        // Changed while nothing observed it: the rows and a new observer's replay see it all the same.
        cache.AddOrUpdate(new Row("a", "A"));
        Assert.Equal([new Row("a", "A")], list.Items);
        var late = new Recording<IReadOnlyList<ListOp<Row>>>();
        using var third = list.Subscribe(late);
        Assert.Equal([[new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, new Row("a", "A"))]], late.Values);
        test.Finish();
    }

    [Fact]
    public void A_change_set_sent_on_another_thread_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        var list = new CacheList<Row>(cache);
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<Row>>>());

        var thrown = OtherThread.Catch(() => cache.AddOrUpdate(new Row("a", "A")));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Throws<OahuFaultException>(test.Finish);
        Assert.Empty(list.Items);
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;
}
