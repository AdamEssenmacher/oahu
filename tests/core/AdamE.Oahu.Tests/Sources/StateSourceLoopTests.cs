using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>How a state source binds to its loop, the thread rules it keeps, and how it follows its loop.</summary>
public sealed class StateSourceLoopTests
{
    [Fact]
    public void Subscribe_needs_an_observer_and_binds_nothing_without_one()
    {
        var source = new StateSource<int>(0);
        LoopHarness? there = null;
        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            Assert.Throws<ArgumentNullException>("observer", () => source.Subscribe(null!));
        });

        try
        {
            using var host = new LoopHarness();
            using var subscription = source.Subscribe(new RecordingObserver<int>());
            Assert.Empty(host.Sink.Faults);
            Assert.Empty(there!.Sink.Faults);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void Subscribe_on_a_thread_with_no_loop_throws_and_subscribes_and_binds_nothing()
    {
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();

        var thrown = OtherThread.Catch(() => source.Subscribe(observer));

        var caught = Assert.IsType<InvalidOperationException>(thrown);
        Assert.Contains("has no Oahu loop", caught.Message);
        Assert.Empty(observer.Values);

        // Still unbound: the first subscribe on a thread with a loop binds it.
        using var host = new LoopHarness();
        using var subscription = source.Subscribe(observer);
        source.Set(1);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 1], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_set_on_a_thread_with_no_loop_before_binding_changes_the_value_and_leaves_the_source_unbound()
    {
        var source = new StateSource<int>(0);

        OtherThread.Run(() => source.Set(1));

        Assert.Equal(1, source.Current);
        using var host = new LoopHarness();
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        Assert.Equal([1], observer.Values);
        Assert.Empty(host.Sink.Faults);

        // Now bound, a set on a thread with no loop is a fault.
        var thrown = OtherThread.Catch(() => source.Set(2));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Single(host.Sink.Faults);
        Assert.Equal(1, source.Current);
    }

    [Fact]
    public void A_set_on_a_thread_with_no_loop_racing_the_first_subscribe_is_either_replayed_or_refused()
    {
        const int Iterations = 3_000;

        // Cancelled when the test ends, however it ends, so that a setter left spinning, because the subscribe failed
        // before the source bound, stops and the test fails rather than hangs.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = stop.Token;
        using var start = new Barrier(2);
        using var finish = new Barrier(2);
        StateSource<int>? shared = null;

        // For each iteration: the last value the setter wrote without a fault, and the value it was refused.
        var written = new int[Iterations];
        var refused = new int[Iterations];
        var setter = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < Iterations; i++)
                {
                    start.SignalAndWait(token);
                    var source = shared!;
                    for (var value = 1; ; value++)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            source.Set(value);
                        }
                        catch (OahuFaultException)
                        {
                            refused[i] = value;
                            break;
                        }

                        written[i] = value;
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
        setter.Start();

        var replayed = new List<int>[Iterations];
        var current = new int[Iterations];
        var faults = new int[Iterations];
        try
        {
            for (var i = 0; i < Iterations; i++)
            {
                using var host = new LoopHarness();
                var source = new StateSource<int>(0);
                shared = source;
                var observer = new RecordingObserver<int>();

                start.SignalAndWait(token);
                using var subscription = source.Subscribe(observer);
                finish.SignalAndWait(token);

                replayed[i] = observer.Values;
                current[i] = source.Current;
                faults[i] = host.Sink.Faults.Count;
            }
        }
        finally
        {
            stop.Cancel();
            setter.Join();
        }

        for (var i = 0; i < Iterations; i++)
        {
            // Every value the setter wrote before the bind is in the replay; the first after it was refused, and
            // changed nothing.
            Assert.Equal([written[i]], replayed[i]);
            Assert.Equal(written[i], current[i]);
            Assert.Equal(written[i] + 1, refused[i]);
            Assert.Equal(1, faults[i]);
        }
    }

    [Fact]
    public void A_source_binds_at_its_first_subscribe_and_never_to_another_loop()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        LoopHarness? there = null;
        Exception? thrown = null;

        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            thrown = Record.Exception(() => source.Set(1));
        });

        try
        {
            var caught = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("set off its loop's thread", caught.Message);
            Assert.Equal(caught.Message, Assert.Single(host.Sink.Faults).Message);
            Assert.Empty(there!.Sink.Faults);
            Assert.Equal(0, there.Dispatcher.PostedCount);
            Assert.Equal(0, source.Current);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void A_source_binds_at_its_first_change_on_a_thread_with_a_loop()
    {
        var source = new StateSource<int>(0);
        LoopHarness? there = null;
        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            source.Set(1);
        });

        try
        {
            using var host = new LoopHarness();
            var observer = new RecordingObserver<int>();

            var thrown = Record.Exception(() => source.Subscribe(observer));

            var caught = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("subscribed to off its loop's thread", caught.Message);
            Assert.Single(there!.Sink.Faults);
            Assert.Empty(host.Sink.Faults);
            Assert.Empty(observer.Values);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void A_set_of_an_equal_value_does_not_bind()
    {
        var source = new StateSource<int>(0);
        LoopHarness? there = null;
        OtherThread.Run(() =>
        {
            there = new LoopHarness();
            source.Set(0);
        });

        try
        {
            using var host = new LoopHarness();
            var observer = new RecordingObserver<int>();
            using var subscription = source.Subscribe(observer);

            Assert.Equal([0], observer.Values);
            Assert.Empty(host.Sink.Faults);
            Assert.Empty(there!.Sink.Faults);
        }
        finally
        {
            there!.Dispose();
        }
    }

    [Fact]
    public void A_source_stays_bound_to_a_disposed_loop_and_never_binds_to_the_threads_new_loop()
    {
        var first = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        first.Dispose();

        using var second = new LoopHarness();
        source.Set(1);
        var late = new RecordingObserver<int>();
        using var lateSubscription = source.Subscribe(late);
        second.Dispatcher.RunPosted();
        first.Dispatcher.RunPosted();

        Assert.Equal(1, source.Current);
        Assert.Equal([0], observer.Values);
        Assert.Equal([1], late.Values);
        Assert.Empty(first.Sink.Faults);
        Assert.Empty(second.Sink.Faults);
    }

    [Fact]
    public void A_set_off_the_loops_thread_is_a_fault_and_changes_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        var thrown = OtherThread.Catch(() => source.Set(1));

        var caught = Assert.IsType<OahuFaultException>(thrown);
        var fault = Assert.Single(host.Sink.Faults);
        Assert.Equal(caught.Message, fault.Message);
        Assert.Equal(0, source.Current);

        // Only the end of the app is posted: no turn for the set.
        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);
        Assert.Same(fault, end.InnerException);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([0], observer.Values);
    }

    [Fact]
    public void A_set_of_an_equal_value_off_the_loops_thread_is_a_fault_too()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new RecordingObserver<int>());

        var thrown = OtherThread.Catch(() => source.Set(0));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void A_subscribe_off_the_loops_thread_is_a_fault_and_subscribes_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var trigger = new StateSource<int>(0);
        var stranger = new RecordingObserver<int>();
        Exception? thrown = null;
        using var triggerSubscription = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                thrown = OtherThread.Catch(() => source.Subscribe(stranger));
        }));
        var watcher = new RecordingObserver<int>();
        using var watcherSubscription = source.Subscribe(watcher);

        // In one turn: the trigger's observer subscribes from another thread, which faults the loop; the turn then
        // finishes what is queued, and the source's delivery that follows does not reach the stranger.
        trigger.Set(1);
        source.Set(1);
        host.Dispatcher.RunNext();

        var caught = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("subscribed to off its loop's thread", caught.Message);
        Assert.Single(host.Sink.Faults);
        Assert.Empty(stranger.Values);
        Assert.Equal([0, 1], watcher.Values);
    }

    [Fact]
    public void Disposing_a_subscription_off_the_loops_thread_is_a_fault_and_disposes_nothing()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var trigger = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        Exception? thrown = null;
        using var triggerSubscription = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                thrown = OtherThread.Catch(subscription.Dispose);
        }));

        trigger.Set(1);
        source.Set(1);
        host.Dispatcher.RunNext();

        var caught = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("disposed off its loop's thread", caught.Message);
        Assert.Single(host.Sink.Faults);
        Assert.Equal([0, 1], observer.Values);
        subscription.Dispose();
    }

    [Fact]
    public void Disposing_a_subscription_again_off_the_loops_thread_is_still_a_fault()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var subscription = source.Subscribe(new RecordingObserver<int>());
        subscription.Dispose();

        var thrown = OtherThread.Catch(subscription.Dispose);

        var caught = Assert.IsType<OahuFaultException>(thrown);
        Assert.Contains("disposed off its loop's thread", caught.Message);
        Assert.Equal(caught.Message, Assert.Single(host.Sink.Faults).Message);

        // Again on the loop's thread, it does nothing.
        subscription.Dispose();
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData(LoopEnd.Stopped)]
    [InlineData(LoopEnd.Faulted)]
    [InlineData(LoopEnd.Disposed)]
    public void After_the_loop_ends_disposing_a_subscription_off_its_thread_is_still_a_fault_and_disposes_nothing(
        LoopEnd end)
    {
        var host = new LoopHarness();
        try
        {
            var source = new StateSource<int>(0);
            var observer = new RecordingObserver<int>();
            var subscription = source.Subscribe(observer);
            var disposed = source.Subscribe(new RecordingObserver<int>());
            disposed.Dispose();
            var faultsBefore = End(host, source, end);

            var thrown = OtherThread.Catch(subscription.Dispose);
            var thrownAgain = OtherThread.Catch(disposed.Dispose);

            var caught = Assert.IsType<OahuFaultException>(thrown);
            Assert.Contains("disposed off its loop's thread", caught.Message);
            Assert.IsType<OahuFaultException>(thrownAgain);
            Assert.Equal(faultsBefore + 2, host.Sink.Faults.Count);

            // Still subscribed: running the source's delivery by hand, as a loop that lived on would, reaches it.
            source.Set(5);
            ((IOahuLoopEntry)source).Run();
            Assert.Equal(5, observer.Values[^1]);
            subscription.Dispose();
            Assert.Equal(faultsBefore + 2, host.Sink.Faults.Count);
        }
        finally
        {
            host.Dispose();
        }
    }

    [Fact]
    public void Current_can_be_read_on_another_thread_without_a_fault()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        source.Set(3);
        var read = 0;

        OtherThread.Run(() => read = source.Current);

        Assert.Equal(3, read);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void After_the_loop_stops_a_set_changes_Current_and_nothing_is_delivered_or_thrown()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        host.Dispatcher.Mode = PostMode.Refuses;

        source.Set(1);

        Assert.True(host.Loop.IsStopped);
        Assert.Equal(1, source.Current);
        host.Dispatcher.Mode = PostMode.Queues;
        source.Set(2);
        Assert.Equal(2, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        host.Loop.Drain();
        Assert.Equal([0], observer.Values);

        var late = new RecordingObserver<int>();
        using var lateSubscription = source.Subscribe(late);
        Assert.Equal([2], late.Values);
        subscription.Dispose();
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void After_the_loop_faults_a_set_changes_Current_and_nothing_is_delivered_or_thrown()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
        var posted = host.Dispatcher.PostedCount;

        source.Set(1);

        Assert.Equal(1, source.Current);
        Assert.Equal(posted, host.Dispatcher.PostedCount);
        var late = new RecordingObserver<int>();
        using var lateSubscription = source.Subscribe(late);
        Assert.Equal([1], late.Values);
        subscription.Dispose();
        Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);
        Assert.Equal([0], observer.Values);
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void After_the_loop_is_disposed_a_set_changes_Current_and_nothing_is_delivered_or_thrown()
    {
        var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        var subscription = source.Subscribe(observer);
        host.Dispose();

        source.Set(1);

        Assert.Equal(1, source.Current);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        var late = new RecordingObserver<int>();
        using var lateSubscription = source.Subscribe(late);
        Assert.Equal([1], late.Values);
        subscription.Dispose();
        Assert.Equal([0], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void After_the_loop_is_disposed_a_set_off_its_thread_is_still_a_fault()
    {
        var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        host.Dispose();

        var thrown = OtherThread.Catch(() => source.Set(1));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Single(host.Sink.Faults);
        Assert.Equal(0, source.Current);
        Assert.Null(OahuLoop.ForCurrentThread);
    }

    /// <summary>How a loop ends.</summary>
    public enum LoopEnd
    {
        Stopped,
        Faulted,
        Disposed,
    }

    // Ends the host's loop the given way, with the source bound to it; returns the faults reported by then.
    private static int End(LoopHarness host, StateSource<int> source, LoopEnd end)
    {
        switch (end)
        {
            case LoopEnd.Stopped:
                host.Dispatcher.Mode = PostMode.Refuses;
                source.Set(1);
                Assert.True(host.Loop.IsStopped);
                break;
            case LoopEnd.Faulted:
                host.Loop.RaiseFault(new InvalidOperationException("Elsewhere."));
                break;
            case LoopEnd.Disposed:
                host.Dispose();
                break;
        }

        return host.Sink.Faults.Count;
    }
}
