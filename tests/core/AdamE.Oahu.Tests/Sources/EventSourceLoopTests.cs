using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>How an event source binds to its loop, the thread rules it keeps, and how it follows its loop.</summary>
public sealed class EventSourceLoopTests
{
    [Fact]
    public void Subscribe_on_a_thread_with_no_loop_throws_and_subscribes_and_binds_nothing()
    {
        var source = new EventSource<int>();
        var observer = new RecordingObserver<int>();

        var thrown = OtherThread.Catch(() => source.Subscribe(observer));

        var caught = Assert.IsType<InvalidOperationException>(thrown);
        Assert.Contains("has no Oahu loop", caught.Message);

        // Still unbound: the first subscribe on a thread with a loop binds it.
        using var host = new LoopHarness();
        using var subscription = source.Subscribe(observer);
        source.Publish(1);
        host.Dispatcher.RunPosted();
        Assert.Equal([1], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_publish_on_a_thread_with_no_loop_before_binding_is_dropped_and_leaves_the_source_unbound()
    {
        var source = new EventSource<int>();

        OtherThread.Run(() => source.Publish(1));

        using var host = new LoopHarness();
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        host.Dispatcher.RunPosted();
        Assert.Empty(observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_publish_on_a_thread_with_no_loop_racing_the_first_subscribe_is_either_dropped_or_refused()
    {
        const int Iterations = 3_000;

        // Cancelled when the test ends, however it ends, so that a publisher left spinning stops.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = stop.Token;
        using var start = new Barrier(2);
        using var finish = new Barrier(2);
        EventSource<int>? shared = null;
        var publisher = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < Iterations; i++)
                {
                    start.SignalAndWait(token);
                    var source = shared!;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            source.Publish(1);
                        }
                        catch (OahuFaultException)
                        {
                            break;
                        }
                    }

                    finish.SignalAndWait(token);
                }
            }
            catch (OperationCanceledException)
            {
                // The test ended early; it has failed already.
            }
        })
        {
            IsBackground = true,
        };
        publisher.Start();

        var posted = new int[Iterations];
        var faults = new int[Iterations];
        try
        {
            for (var i = 0; i < Iterations; i++)
            {
                using var host = new LoopHarness();
                var source = new EventSource<int>();
                shared = source;

                start.SignalAndWait(token);
                using var subscription = source.Subscribe(new RecordingObserver<int>());
                finish.SignalAndWait(token);

                posted[i] = host.Dispatcher.PostedCount;
                faults[i] = host.Sink.Faults.Count;
            }
        }
        finally
        {
            stop.Cancel();
            publisher.Join();
        }

        // Every publish before the bind was dropped; the first after it was refused, and published nothing: only the
        // end of the app is posted, no delivery turn.
        Assert.All(posted, count => Assert.Equal(1, count));
        Assert.All(faults, count => Assert.Equal(1, count));
    }

    [Fact]
    public void A_source_binds_at_its_first_subscribe_and_never_to_another_loop()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        LoopHarness? there = null;
        Exception? thrown = null;

        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            thrown = Record.Exception(() => source.Publish(1));
        });

        try
        {
            var caught = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("published to off its loop's thread", caught.Message);
            Assert.Equal(caught.Message, Assert.Single(host.Sink.Faults).Message);
            Assert.Empty(there!.Sink.Faults);
            Assert.Equal(0, there.Dispatcher.PostedCount);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void A_source_binds_at_its_first_publish_on_a_thread_with_a_loop()
    {
        var source = new EventSource<int>();
        LoopHarness? there = null;
        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            source.Publish(1);
        });

        try
        {
            using var host = new LoopHarness();

            var thrown = Record.Exception(() => source.Subscribe(new RecordingObserver<int>()));

            var caught = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("subscribed to off its loop's thread", caught.Message);
            Assert.Single(there!.Sink.Faults);
            Assert.Empty(host.Sink.Faults);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void Publishing_subscribing_or_disposing_off_the_loops_thread_is_a_fault_and_does_nothing()
    {
        using var host = new LoopHarness();
        var source = new EventSource<int>();
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        var stranger = new RecordingObserver<int>();
        Exception? published = null, subscribed = null, disposed = null;
        var trigger = new StateSource<int>(0);
        using var triggerSubscription = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value != 1)
                return;
            published = OtherThread.Catch(() => source.Publish(2));
            subscribed = OtherThread.Catch(() => source.Subscribe(stranger));
            disposed = OtherThread.Catch(subscription.Dispose);
        }));

        // In one turn: the trigger's observer breaks the rules from another thread, which faults the loop; the turn
        // then finishes what is queued, and the source's delivery that follows reaches the observer still subscribed,
        // with only the occurrence published on the loop's thread, and not the stranger.
        trigger.Set(1);
        source.Publish(1);
        host.Dispatcher.RunNext();

        Assert.Contains("published to off its loop's thread", Assert.IsType<OahuFaultException>(published).Message);
        Assert.Contains("subscribed to off its loop's thread", Assert.IsType<OahuFaultException>(subscribed).Message);
        Assert.Contains("disposed off its loop's thread", Assert.IsType<OahuFaultException>(disposed).Message);
        Assert.Equal(3, host.Sink.Faults.Count);
        Assert.Equal([1], observer.Values);
        Assert.Empty(stranger.Values);
        subscription.Dispose();
    }

    [Theory]
    [InlineData(StateSourceLoopTests.LoopEnd.Stopped)]
    [InlineData(StateSourceLoopTests.LoopEnd.Faulted)]
    [InlineData(StateSourceLoopTests.LoopEnd.Disposed)]
    public void After_the_loop_ends_a_publish_does_nothing_and_a_subscribe_succeeds_and_receives_nothing(
        StateSourceLoopTests.LoopEnd end)
    {
        var host = new LoopHarness();
        try
        {
            var source = new EventSource<int>();
            var observer = new RecordingObserver<int>();
            using var subscription = source.Subscribe(observer);
            switch (end)
            {
                case StateSourceLoopTests.LoopEnd.Stopped:
                    host.Dispatcher.Mode = PostMode.Refuses;
                    source.Publish(0);
                    Assert.True(host.Loop.IsStopped);
                    host.Dispatcher.Mode = PostMode.Queues;
                    break;
                case StateSourceLoopTests.LoopEnd.Faulted:
                    host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
                    break;
                case StateSourceLoopTests.LoopEnd.Disposed:
                    host.Dispose();
                    break;
            }

            var faults = host.Sink.Faults.Count;
            var posted = host.Dispatcher.PostedCount;

            var late = new RecordingObserver<int>();
            using var lateSubscription = source.Subscribe(late);
            source.Publish(1);

            Assert.Equal(posted, host.Dispatcher.PostedCount);
            Assert.Equal(faults, host.Sink.Faults.Count);
            Assert.Empty(observer.Values);
            Assert.Empty(late.Values);

            // On another thread they are still faults.
            Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Publish(2)));
            Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Subscribe(late)));
            Assert.Equal(faults + 2, host.Sink.Faults.Count);
        }
        finally
        {
            host.Dispose();
        }
    }
}
