using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

public sealed class DispatcherTests
{
    [Fact]
    public void An_action_runs_in_a_drain_and_not_inside_TryPost()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = 0;

        Assert.True(host.TryPost(() => ran++));

        Assert.Equal(0, ran);
        pump.RunAll();
        Assert.Equal(1, ran);
    }

    [Fact]
    public void Posts_before_a_drain_share_it_and_run_oldest_first()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<int>();

        for (var index = 0; index < 50; index++)
        {
            var value = index;
            Assert.True(host.TryPost(() => ran.Add(value)));
        }

        Assert.Equal(1, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(Enumerable.Range(0, 50), ran);
        Assert.Equal(1, pump.Scheduled);

        host.TryPost(() => ran.Add(50));
        Assert.Equal(2, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(Enumerable.Range(0, 51), ran);
    }

    [Fact]
    public void Posts_made_during_a_drain_share_the_next_one()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<string>();
        host.TryPost(() =>
        {
            ran.Add("first");
            Assert.True(host.TryPost(() => ran.Add("posted by first")));
            Assert.True(host.TryPost(() => ran.Add("posted by first too")));
            ran.Add("first ends");
        });
        host.TryPost(() => ran.Add("second"));

        pump.RunOne();

        Assert.Equal(["first", "first ends", "second"], ran);
        Assert.Equal(2, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(["first", "first ends", "second", "posted by first", "posted by first too"], ran);
        Assert.Equal(2, pump.Scheduled);
    }

    [Fact]
    public void Posts_from_other_threads_wait_for_the_drain_and_keep_each_thread_order()
    {
        const int Threads = 4;
        const int PerThread = 1000;
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<(int Thread, int Index)>();
        var onThread = true;
        var workers = Enumerable.Range(0, Threads).Select(thread => new Thread(() =>
        {
            for (var index = 0; index < PerThread; index++)
            {
                var value = (thread, index);
                host.TryPost(() =>
                {
                    onThread &= host.IsOnThread;
                    ran.Add(value);
                });
            }
        })).ToList();

        workers.ForEach(static worker => worker.Start());
        workers.ForEach(static worker => worker.Join());

        Assert.Empty(ran);
        Assert.Equal(1, pump.Scheduled);
        pump.RunAll();
        Assert.True(onThread);
        Assert.Equal(Threads * PerThread, ran.Count);
        for (var thread = 0; thread < Threads; thread++)
        {
            var own = ran.Where(item => item.Thread == thread).Select(static item => item.Index);
            Assert.Equal(Enumerable.Range(0, PerThread), own);
        }
    }

    [Fact]
    public void IsOnThread_is_true_only_on_the_thread_that_created_the_host()
    {
        var host = new ManualPump().CreateHost();
        var onWorker = true;
        var worker = new Thread(() => onWorker = host.IsOnThread);

        worker.Start();
        worker.Join();

        Assert.True(host.IsOnThread);
        Assert.False(onWorker);
    }

    [Fact]
    public void A_refused_drain_refuses_the_post_and_the_next_post_schedules_again()
    {
        var pump = new ManualPump { Refusal = static () => false };
        var host = pump.CreateHost();
        var ran = new List<string>();

        Assert.False(host.TryPost(() => ran.Add("refused")));
        pump.Refusal = static () => throw new InvalidOperationException("The pool threw.");
        Assert.Throws<InvalidOperationException>(() => host.TryPost(() => ran.Add("threw")));
        pump.Refusal = null;
        Assert.True(host.TryPost(() => ran.Add("accepted")));

        pump.RunAll();
        Assert.Equal(["accepted"], ran);
    }

    [Fact]
    public void Work_for_after_a_drain_runs_when_the_batch_has_and_its_own_waits_for_the_next()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<string>();
        host.TryPost(() => Assert.True(host.TryRunAfterDrain(0, () =>
        {
            ran.Add("after");
            Assert.True(host.TryRunAfterDrain(0, () => ran.Add("after the next")));
            host.TryPost(() => ran.Add("posted after"));
        })));
        host.TryPost(() => ran.Add("last of the batch"));

        pump.RunOne();
        Assert.Equal(["last of the batch", "after"], ran);
        Assert.Equal(2, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(["last of the batch", "after", "posted after", "after the next"], ran);
        Assert.Equal(2, pump.Scheduled);
    }

    [Fact]
    public void Work_for_after_a_drain_given_outside_one_schedules_it_and_can_be_refused()
    {
        var pump = new ManualPump { Refusal = static () => false };
        var host = pump.CreateHost();
        var ran = new List<string>();

        Assert.False(host.TryRunAfterDrain(0, () => ran.Add("refused")));
        pump.Refusal = null;
        Assert.True(host.TryRunAfterDrain(0, () => ran.Add("after")));
        host.TryPost(() => ran.Add("posted"));

        Assert.Empty(ran);
        Assert.Equal(1, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(["posted", "after"], ran);
    }

    [Fact]
    public void Work_for_after_a_drain_runs_by_its_order_and_then_as_it_was_given()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<string>();

        host.TryRunAfterDrain(2, () => ran.Add("2 first"));
        host.TryRunAfterDrain(1, () =>
        {
            ran.Add("1");
            host.TryRunAfterDrain(0, () => ran.Add("0, given at the end"));
        });
        host.TryRunAfterDrain(2, () => ran.Add("2 second"));
        pump.RunOne();

        Assert.Equal(["1", "2 first", "2 second"], ran);
        pump.RunOne();
        Assert.Equal(["1", "2 first", "2 second", "0, given at the end"], ran);
    }

    // Many, because a sort that is not stable keeps the order of a few.
    [Fact]
    public void Work_of_equal_order_for_after_a_drain_runs_as_it_was_given()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<int>();

        for (var i = 0; i < 50; i++)
        {
            var given = i;
            host.TryRunAfterDrain(1, () => ran.Add(given));
        }

        pump.RunOne();

        Assert.Equal(Enumerable.Range(0, 50), ran);
    }

    // The app's own schedule. On desktop .NET the pool runs the drain on another thread, which is all this checks.
    [Fact]
    public void By_default_a_drain_runs_on_the_thread_pool()
    {
        var host = new BlazorMainThreadHost(null);
        using var ran = new ManualResetEventSlim();
        var onPool = false;
        var thread = 0;

        host.TryPost(() =>
        {
            onPool = Thread.CurrentThread.IsThreadPoolThread;
            thread = Environment.CurrentManagedThreadId;
            ran.Set();
        });

        Assert.True(ran.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.True(onPool);
        Assert.NotEqual(Environment.CurrentManagedThreadId, thread);
    }
}
