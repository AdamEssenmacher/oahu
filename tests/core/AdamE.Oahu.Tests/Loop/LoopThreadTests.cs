using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

public sealed class LoopThreadTests
{
    [Fact]
    public void A_loop_is_the_loop_of_the_thread_it_is_created_on()
    {
        Assert.Null(OahuLoop.ForCurrentThread);

        using var host = new LoopHarness();

        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
        Assert.True(host.Loop.IsOnThread);
    }

    [Fact]
    public void A_second_loop_on_a_thread_throws_while_the_first_is_alive()
    {
        using var host = new LoopHarness();

        var thrown = Assert.Throws<InvalidOperationException>(() => new OahuLoop(new FakeDispatcher(), new RecordingFaultSink(), new RecordingFailureSink()));

        Assert.Contains("already has an Oahu loop", thrown.Message);
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void Disposing_a_loop_frees_its_thread_for_another()
    {
        var first = new LoopHarness();
        first.Dispose();

        Assert.Null(OahuLoop.ForCurrentThread);
        using var second = new LoopHarness();
        Assert.Same(second.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void A_thread_can_create_and_discard_many_loops()
    {
        for (var i = 0; i < 100; i++)
        {
            using var host = new LoopHarness();
            Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
        }

        Assert.Null(OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void Disposing_a_loop_again_does_nothing()
    {
        var host = new LoopHarness();
        host.Dispose();
        using var next = new LoopHarness();

        host.Dispose();

        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void Two_threads_each_have_their_own_loop()
    {
        using var host = new LoopHarness();
        OahuLoop? other = null;
        OahuLoop? foundThere = null;

        OtherThread.Run(() =>
        {
            Assert.Null(OahuLoop.ForCurrentThread);
            using var there = new LoopHarness();
            other = there.Loop;
            foundThere = OahuLoop.ForCurrentThread;
        });

        Assert.NotNull(other);
        Assert.Same(other, foundThere);
        Assert.NotSame(host.Loop, other);
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void A_loop_is_not_found_on_another_thread()
    {
        using var host = new LoopHarness();
        OahuLoop? found = host.Loop;
        var onThread = true;

        OtherThread.Run(() =>
        {
            found = OahuLoop.ForCurrentThread;
            onThread = host.Loop.IsOnThread;
        });

        Assert.Null(found);
        Assert.False(onThread);
    }

    [Fact]
    public void A_loop_must_be_created_on_the_thread_its_dispatcher_serves()
    {
        FakeDispatcher? elsewhere = null;
        OtherThread.Run(() => elsewhere = new FakeDispatcher());

        var thrown = Assert.Throws<InvalidOperationException>(() => new OahuLoop(elsewhere!, new RecordingFaultSink(), new RecordingFailureSink()));

        Assert.Contains("thread its dispatcher serves", thrown.Message);
        Assert.Null(OahuLoop.ForCurrentThread);
    }

    [Fact]
    public void A_loop_needs_a_dispatcher_a_fault_sink_and_a_failure_sink()
    {
        Assert.Throws<ArgumentNullException>(
            "dispatcher", () => new OahuLoop(null!, new RecordingFaultSink(), new RecordingFailureSink()));
        Assert.Throws<ArgumentNullException>(
            "faultSink", () => new OahuLoop(new FakeDispatcher(), null!, new RecordingFailureSink()));
        Assert.Throws<ArgumentNullException>(
            "failureSink", () => new OahuLoop(new FakeDispatcher(), new RecordingFaultSink(), null!));
        Assert.Null(OahuLoop.ForCurrentThread);
    }

    // Only the thread that created a loop disposes it. A dispose on another thread throws before it changes anything:
    // the loop still takes work, delivers and is the thread's loop, and its thread disposes it as before. A dispatcher
    // whose IsOnThread is true on every thread breaks its contract, but the loop still knows its own thread: a dispose
    // on another thread throws there too, rather than end a loop it cannot let go of.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dispose_on_another_thread_throws_and_leaves_the_loop_as_it_was(bool onEveryThread)
    {
        using var host = new LoopHarness();
        host.Dispatcher.OnEveryThread = onEveryThread;
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        var thrown = OtherThread.Catch(host.Loop.Dispose);

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.True(host.Loop.TakesWork);
        Assert.Same(host.Loop, OahuLoop.ForCurrentThread);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        source.Set(1);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 1], observer.Values);

        host.Dispose();
        Assert.Null(OahuLoop.ForCurrentThread);

        // Once the loop is disposed, disposing it again does nothing, on any thread: there is nothing left to change.
        Assert.Null(OtherThread.Catch(host.Loop.Dispose));
        Assert.Null(OahuLoop.ForCurrentThread);
        using var next = new LoopHarness();
        Assert.Null(OtherThread.Catch(host.Loop.Dispose));
        host.Loop.Dispose();
        Assert.Same(next.Loop, OahuLoop.ForCurrentThread);
        Assert.True(next.Loop.TakesWork);
        Assert.Empty(host.Sink.Faults);
    }
}
