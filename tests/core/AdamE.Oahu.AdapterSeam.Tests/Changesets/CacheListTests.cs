using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.AdapterSeam.Tests.Changesets;

public sealed class CacheListTests
{
    [Fact]
    public void Change_sets_reach_an_observer_as_batches_that_pass_the_check()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        cache.AddOrUpdate(new Row("a", "A"));
        var list = CacheList.From(cache);
        var observer = new Recording<IReadOnlyList<ListOp<Row>>>();
        using var subscription = list.Subscribe(observer);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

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
        check.VerifyMatchesItems();
        Assert.Equal([new Row("b", "B")], check.Rows);
        test.Finish();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_error_of_the_cache_is_a_fault_on_any_thread(bool onAnotherThread)
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        cache.AddOrUpdate(new Row("a", "A"));
        var list = CacheList.From(cache);
        using var subscription = list.Subscribe(new Recording<IReadOnlyList<ListOp<Row>>>());
        var error = new FormatException("The cache failed.");

        if (onAnotherThread)
            Assert.Null(OtherThread.Catch(() => cache.Fail(error)));
        else
            cache.Fail(error);

        Assert.Same(error, Assert.Throws<OahuFaultException>(test.Finish).InnerException);
        Assert.Equal([new Row("a", "A")], list.Items);
    }

    [Fact]
    public void A_late_observer_receives_the_rows_as_one_batch()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        var list = CacheList.From(cache);
        using var early = OahuKeyedListCheck<Row>.Attach(list);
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
        early.VerifyMatchesItems();
        test.Finish();
    }

    [Fact]
    public void It_connects_to_the_cache_only_while_it_is_observed_and_replays_afresh_when_it_connects_again()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        cache.AddOrUpdate(new Row("a", "A"));
        var list = CacheList.From(cache);
        Assert.Equal(0, cache.ConnectionCount);

        var first = OahuKeyedListCheck<Row>.Attach(list);
        var second = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal(1, cache.ConnectionCount);
        first.Dispose();
        first.Dispose();
        Assert.Equal(1, cache.ConnectionCount);
        second.Dispose();
        Assert.Equal(0, cache.ConnectionCount);

        // Changed while nothing observed it: the rows and a new observer's replay see it all the same.
        cache.AddOrUpdate(new Row("b", "B"));
        cache.Remove("a");
        Assert.Equal([new Row("b", "B")], list.Items);
        Assert.Equal(0, list.IndexOf("b"));
        Assert.Equal(-1, list.IndexOf("a"));
        using var third = OahuKeyedListCheck<Row>.Attach(list);
        Assert.Equal([new Row("b", "B")], third.Rows);
        Assert.Equal(1, cache.ConnectionCount);

        test.Run(() => cache.AddOrUpdate(new Row("c", "C")));
        third.VerifyMatchesItems();
        test.Finish();
    }

    [Fact]
    public void A_change_set_sent_on_another_thread_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var cache = new KeyedCache<Row>();
        var list = CacheList.From(cache);
        using var check = OahuKeyedListCheck<Row>.Attach(list);

        var thrown = OtherThread.Catch(() => cache.AddOrUpdate(new Row("a", "A")));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Throws<OahuFaultException>(test.Finish);
        Assert.Empty(check.Rows);
        Assert.Null(check.FirstFault);
    }

    public sealed record Row(string Key, string Text) : IOahuKeyed;
}
