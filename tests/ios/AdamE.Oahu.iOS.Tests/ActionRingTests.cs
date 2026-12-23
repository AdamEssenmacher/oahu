using AdamE.Oahu.Apple;
using Xunit;

namespace AdamE.Oahu.iOS.Tests;

public sealed class ActionRingTests
{
    [Fact]
    public void Take_on_an_empty_ring_returns_null()
    {
        var ring = new ActionRing(static () => true);

        Assert.Null(ring.Take());
    }

    [Fact]
    public void Each_accepted_post_posts_once_and_actions_are_taken_oldest_first()
    {
        var posts = 0;
        var ring = new ActionRing(() => { posts++; return true; });
        var ran = new List<int>();

        for (var index = 0; index < 3; index++)
        {
            var value = index;
            Assert.True(ring.Post(() => ran.Add(value)));
        }

        Assert.Equal(3, posts);
        while (ring.Take() is { } action)
            action();
        Assert.Equal([0, 1, 2], ran);
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void Growing_after_the_head_wrapped_keeps_the_order()
    {
        var ring = new ActionRing(static () => true);
        var ran = new List<int>();
        var next = 0;
        void Post()
        {
            var value = next++;
            ring.Post(() => ran.Add(value));
        }

        // Move the head past the start, fill the first sixteen slots across the wrap, then grow twice.
        for (var index = 0; index < 10; index++)
            Post();
        for (var index = 0; index < 10; index++)
            ring.Take()!();
        for (var index = 0; index < 40; index++)
            Post();

        Assert.Equal(40, ring.Count);
        while (ring.Take() is { } action)
            action();
        Assert.Equal(Enumerable.Range(0, 50), ran);
    }

    [Fact]
    public void A_refused_post_takes_its_action_back_and_leaves_the_others()
    {
        var accept = true;
        var ring = new ActionRing(() => accept);
        var ran = new List<string>();

        Assert.True(ring.Post(() => ran.Add("first")));
        accept = false;
        Assert.False(ring.Post(() => ran.Add("refused")));
        accept = true;
        Assert.True(ring.Post(() => ran.Add("last")));

        Assert.Equal(2, ring.Count);
        while (ring.Take() is { } action)
            action();
        Assert.Equal(["first", "last"], ran);
    }

    [Fact]
    public void A_throwing_post_takes_its_action_back_and_throws_to_the_caller()
    {
        var mode = "accept";
        var ring = new ActionRing(() => mode == "throw" ? throw new InvalidOperationException("The post threw.") : true);
        var ran = new List<string>();

        ring.Post(() => ran.Add("first"));
        mode = "throw";
        Assert.Throws<InvalidOperationException>(() => ring.Post(() => ran.Add("threw")));
        mode = "accept";
        ring.Post(() => ran.Add("last"));

        while (ring.Take() is { } action)
            action();
        Assert.Equal(["first", "last"], ran);
    }

    [Fact]
    public async Task A_callback_cannot_take_the_action_until_its_post_returns()
    {
        ActionRing? ring = null;
        Task<Action?>? taking = null;
        ring = new ActionRing(() =>
        {
            // A callback on another thread waits for the lock until the post is decided.
            taking = Task.Run(() => ring!.Take());
            Assert.False(taking.Wait(TimeSpan.FromMilliseconds(100)));
            return true;
        });

        Action posted = static () => { };
        Assert.True(ring.Post(posted));

        Assert.Same(posted, await taking!);
    }

    [Fact]
    public void Concurrent_posts_are_each_taken_once_in_each_thread_order()
    {
        const int Threads = 4;
        const int PerThread = 1000;
        var ring = new ActionRing(static () => true);
        var ran = new List<(int Thread, int Index)>();

        Parallel.For(0, Threads, thread =>
        {
            for (var index = 0; index < PerThread; index++)
            {
                var value = (thread, index);
                ring.Post(() => ran.Add(value));
            }
        });

        while (ring.Take() is { } action)
            action();
        Assert.Equal(Threads * PerThread, ran.Count);
        for (var thread = 0; thread < Threads; thread++)
        {
            var own = ran.Where(item => item.Thread == thread).Select(item => item.Index);
            Assert.Equal(Enumerable.Range(0, PerThread), own);
        }
    }
}
