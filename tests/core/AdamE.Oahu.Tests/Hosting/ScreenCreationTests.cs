using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class ScreenCreationTests
{
    internal const string SpoiledMessage =
        "A native call reached this exporter before a screen provider's contract check released it, so it cannot be " +
        "used for a screen. Create a new exporter.";

    private const int Notices = 2;

    // A connection opened while its provider's hash is read holds a port to the refused exporter. Its later calls must
    // not reach the screen that a retry creates.
    [Fact]
    public void A_connection_opened_during_a_refused_hash_read_cannot_reach_the_screen_a_new_exporter_creates()
    {
        using var host = new LoopHarness();
        var notices = new EventSource<int>();
        var first = new NoticesExporter(notices);
        var stale = new IntSink();
        var opening = new TestScreenProvider(() =>
        {
            first.Connect(stale);
            first.Subscribe(Notices);
            return first.ContractHash;
        }, _ => throw new NotSupportedException());

        Assert.Equal(SpoiledMessage, Assert.Throws<InvalidOperationException>(() => first.CreateScreen(opening)).Message);

        var sink = new IntSink();
        TestScreenProvider Retried() => new(() => 2, exporter =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(Notices);
            return sink;
        });
        Assert.Equal(SpoiledMessage, Assert.Throws<InvalidOperationException>(() => first.CreateScreen(Retried())).Message);
        using var second = new NoticesExporter(notices);
        Assert.Same(sink, second.CreateScreen(Retried()));
        notices.Publish(1);
        host.Dispatcher.RunPosted();

        // What the stale connection does when it is used, then closed.
        first.Run(0, []);
        first.Unsubscribe(Notices);
        notices.Publish(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], sink.Values);
        Assert.Empty(stale.Values);
        Assert.Equal(0, first.MethodCalls);
        Assert.Equal(0, first.SubscribedCount);
        Assert.Equal(1, second.SubscribedCount);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // A plain mismatch spoils the exporter too, when a native call reached it during the read.
    [Fact]
    public void A_spoiled_exporter_drops_native_calls_stays_refused_and_disposes_cleanly()
    {
        using var host = new LoopHarness();
        var notices = new EventSource<int>();
        var exporter = new NoticesExporter(notices);
        var spoiling = new TestScreenProvider(() =>
        {
            exporter.Run(0, []);
            return 0;
        }, _ => throw new NotSupportedException());
        Assert.Equal(
            "Contract Notices has exporter hash 0000000000000002 and screen provider hash 0000000000000000. A native call " +
            "reached this exporter before a screen provider's contract check released it, so it cannot be used for a " +
            "screen. Create a new exporter.",
            Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(spoiling)).Message);

        var sink = new IntSink();
        exporter.Connect(sink);
        exporter.Subscribe(Notices);
        notices.Publish(1);
        exporter.Run(0, []);
        exporter.Unsubscribe(Notices);
        host.Loop.Post(() => { });
        host.Dispatcher.RunPosted();

        Assert.Empty(sink.Values);
        Assert.Equal(0, exporter.SubscribedCount);
        Assert.Equal(0, exporter.MethodCalls);
        Assert.Equal(SpoiledMessage, Assert.Throws<InvalidOperationException>(() =>
            exporter.CreateScreen(new TestScreenProvider(() => 2, _ => throw new NotSupportedException()))).Message);
        Assert.Equal(SpoiledMessage, Assert.Throws<InvalidOperationException>(() =>
            exporter.CreateOwnedScreen(new TestScreenProvider(() => 2, _ => throw new NotSupportedException()), _ => { })).Message);

        exporter.Dispose();
        Assert.Throws<ObjectDisposedException>(() => exporter.CreateScreen(UnusedProvider));
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    public void All_hash_values_can_match_and_an_exporter_creates_only_one_screen(ulong hash)
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(hash);
        var handle = new object();
        var provider = new TestScreenProvider(() => hash, actual =>
        {
            Assert.Same(exporter, actual);
            return handle;
        });

        Assert.Same(handle, exporter.CreateScreen(provider));
        Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(UnusedProvider));
    }

    [Fact]
    public void A_second_creation_reports_the_claimed_screen_after_its_provider_attaches_a_sink()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var first = new TestScreenProvider(() => 1, actual =>
        {
            var sink = new Sink();
            actual.Connect(sink);
            return sink;
        });
        exporter.CreateScreen(first);

        var error = Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(UnusedProvider));

        Assert.Equal("This exporter is already in use for a screen.", error.Message);
    }

    [Fact]
    public void A_low_bit_mismatch_names_both_hashes_in_vector_format_under_any_culture()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var provider = new TestScreenProvider(() => 0, _ => throw new NotSupportedException());

        var thrown = UnreadableCulture.Run(() => exporter.CreateScreen(provider));

        var error = Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal("Contract Counter has exporter hash 0000000000000001 and screen provider hash 0000000000000000.", error.Message);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_fault_in_a_replay_keeps_the_rejected_exporter_guarded_until_the_observer_returns()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var changed = new StateSource<bool>(false);
        var fault = new InvalidOperationException("Nested replay failed.");
        var callbackFinished = false;
        using var subscription = changed.Subscribe(new RecordingObserver<bool>(then: value =>
        {
            if (!value)
                return;

            using var replay = changed.Subscribe(new RecordingObserver<bool>(then: _ => throw fault));
            exporter.Run(0, []);
            callbackFinished = true;
        }));
        var rejected = new TestScreenProvider(() =>
        {
            changed.Set(true);
            return 0;
        }, _ => throw new NotSupportedException());

        var mismatch = Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(rejected));

        Assert.Equal("Contract Counter has exporter hash 0000000000000001 and screen provider hash 0000000000000000.", mismatch.Message);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.True(callbackFinished);
        Assert.Equal(0, exporter.MethodCalls);
    }

    [Fact]
    public void A_parent_retrying_a_rejected_child_is_told_when_it_can_retry()
    {
        using var host = new LoopHarness();
        using var parent = new Exporter(1);
        using var child = new Exporter(2);
        var wrong = new TestScreenProvider(() => 1, _ => throw new NotSupportedException());
        var handle = new object();
        var correct = new TestScreenProvider(() => 2, _ => handle);
        var provider = new TestScreenProvider(() => 1, _ =>
        {
            Assert.Throws<InvalidOperationException>(() => child.CreateScreen(wrong));
            var retry = Assert.Throws<InvalidOperationException>(() => child.CreateScreen(correct));
            Assert.Contains("retry after the enclosing delivery finishes", retry.Message, StringComparison.OrdinalIgnoreCase);
            return new object();
        });

        parent.CreateScreen(provider);

        Assert.Same(handle, child.CreateScreen(correct));
    }

    // Inside the parent's delivery the refused child is still guarded, but a native call already reached it: the retry
    // is told at once that the child cannot be used, not to wait.
    [Fact]
    public void A_parent_retrying_a_refused_child_that_a_native_call_reached_is_told_at_once_to_create_a_new_exporter()
    {
        using var host = new LoopHarness();
        using var parent = new Exporter(1);
        using var child = new Exporter(2);
        var reached = new TestScreenProvider(() =>
        {
            child.Run(0, []);
            return 1;
        }, _ => throw new NotSupportedException());
        var correct = new TestScreenProvider(() => 2, _ => throw new NotSupportedException());
        var provider = new TestScreenProvider(() => 1, _ =>
        {
            var mismatch = Assert.Throws<InvalidOperationException>(() => child.CreateScreen(reached));
            Assert.Equal("Contract Counter has exporter hash 0000000000000002 and screen provider hash 0000000000000001. " +
                SpoiledMessage, mismatch.Message);
            Assert.Equal(SpoiledMessage, Assert.Throws<InvalidOperationException>(() => child.CreateScreen(correct)).Message);
            return new object();
        });

        parent.CreateScreen(provider);

        Assert.Equal(SpoiledMessage, Assert.Throws<InvalidOperationException>(() => child.CreateScreen(correct)).Message);
        Assert.Equal(0, child.MethodCalls);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The getter's own exception reaches the host unchanged. The next creation reports that the exporter cannot be used.
    [Fact]
    public void An_unreadable_hash_after_a_native_call_throws_the_getters_exception_and_the_next_creation_reports_the_spoiled_exporter()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var error = new FormatException();
        var unreadable = new TestScreenProvider(() =>
        {
            exporter.Run(0, []);
            throw error;
        }, _ => throw new NotSupportedException());

        Assert.Same(error, Assert.Throws<FormatException>(() => exporter.CreateScreen(unreadable)));
        Assert.Equal(SpoiledMessage, Assert.Throws<InvalidOperationException>(() =>
            exporter.CreateScreen(new TestScreenProvider(() => 1, _ => throw new NotSupportedException()))).Message);
        Assert.Equal(0, exporter.MethodCalls);
    }

    [Fact]
    public void An_unreadable_hash_leaves_the_exporter_available()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var error = new FormatException();
        var unreadable = new TestScreenProvider(() => throw error, _ => throw new NotSupportedException());
        var handle = new object();

        Assert.Same(error, Assert.Throws<FormatException>(() => exporter.CreateScreen(unreadable)));
        Assert.Same(handle, exporter.CreateScreen(new TestScreenProvider(() => 1, _ => handle)));
    }

    [Fact]
    public void Neither_provider_callback_can_create_a_second_screen_and_posted_work_waits_until_the_first_returns()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var ran = false;
        var provider = new TestScreenProvider(() =>
        {
            Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(UnusedProvider));
            host.Loop.Post(() => ran = true);
            host.Dispatcher.RunPosted();
            Assert.False(ran);
            return 1;
        }, _ =>
        {
            Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(UnusedProvider));
            Assert.False(ran);
            return new object();
        });

        exporter.CreateScreen(provider);
        host.Dispatcher.RunPosted();
        Assert.True(ran);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Once_given_the_exporter_even_a_provider_that_fails_cannot_be_retried(bool throws)
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var error = new FormatException();
        var provider = new TestScreenProvider(() => 1, _ => throws ? throw error : null!);

        if (throws)
            Assert.Same(error, Assert.Throws<FormatException>(() => exporter.CreateScreen(provider)));
        else
            Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(provider));

        Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(UnusedProvider));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_disposed_exporter_cannot_be_handed_to_a_provider(bool disposeDuringRead)
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var provider = UnusedProvider;
        if (disposeDuringRead)
        {
            provider = new TestScreenProvider(() =>
            {
                exporter.Dispose();
                return 1;
            }, _ => throw new NotSupportedException());
        }
        else
        {
            exporter.Dispose();
        }

        Assert.Throws<ObjectDisposedException>(() => exporter.CreateScreen(provider));
    }

    [Fact]
    public void An_exporter_whose_loop_ended_or_which_already_has_a_sink_refuses_creation()
    {
        using var host = new LoopHarness();
        using var connected = new Exporter(1);
        using var unconnected = new Exporter(1);
        connected.Connect(new Sink());

        var error = Assert.Throws<InvalidOperationException>(() => connected.CreateScreen(UnusedProvider));
        Assert.Equal("This exporter already has a screen's sink.", error.Message);
        host.Loop.Dispose();
        Assert.Throws<InvalidOperationException>(() => unconnected.CreateScreen(UnusedProvider));
    }

    // Inside an outer native call, a provider's hash read ends the loop, so the creation fails after the claim. Once
    // the outer call has returned, the loop holds nothing of the exporter. Whether it lets go sooner is the loop's to
    // decide: until then the claim may still guard the exporter against the code in the outer call.
    [Theory]
    [InlineData("the hash read disposes the loop")]
    [InlineData("a worker stops the loop during the hash read")]
    [InlineData("a worker faults the loop during the hash read")]
    public void A_creation_that_fails_after_the_loop_ended_inside_another_native_call_leaves_the_loop_holding_nothing_of_the_exporter_once_that_call_returns(
        string ends)
    {
        using var host = new LoopHarness();
        using var parent = new Exporter(1);
        WeakReference? child = null;
        var provider = new TestScreenProvider(() => 1, _ =>
        {
            child = FailToCreate(host, ends);
            Assert.False(host.Loop.TakesWork);
            return new object();
        });

        parent.CreateScreen(provider);

        Assert.False(IsAliveAfterCollecting(child!));
        Assert.Equal(ends.Contains("faults", StringComparison.Ordinal) ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void Calling_on_another_thread_raises_one_fault_before_asking_the_provider()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);

        var refused = OtherThread.Catch(() => exporter.CreateScreen(UnusedProvider));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(fault.Message, Assert.IsType<OahuFaultException>(refused).Message);
    }

    [Fact]
    public void A_null_provider_is_refused_by_name()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);

        Assert.Throws<ArgumentNullException>("provider", () => exporter.CreateScreen<object>(null!));
    }

    // A child exporter, which nothing else holds, whose provider ends the loop as it reads the hash.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference FailToCreate(LoopHarness host, string ends)
    {
        var child = new Exporter(1);
        var provider = new TestScreenProvider(() =>
        {
            switch (ends)
            {
                case "the hash read disposes the loop":
                    host.Loop.Dispose();
                    break;
                case "a worker stops the loop during the hash read":
                    host.StopOnAWorker();
                    break;
                default:
                    OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("A fault.")));
                    break;
            }

            return 1;
        }, _ => throw new NotSupportedException());

        var error = Assert.Throws<InvalidOperationException>(() => child.CreateScreen(provider));
        Assert.Equal("A screen cannot be created after the exporter's loop has ended.", error.Message);
        return new WeakReference(child);
    }

    private static bool IsAliveAfterCollecting(WeakReference reference)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return reference.IsAlive;
    }

    private static TestScreenProvider UnusedProvider => new(() => throw new NotSupportedException(), _ => throw new NotSupportedException());

    private sealed class Exporter(ulong hash) : OahuExporter("Counter", hash)
    {
        public int MethodCalls { get; private set; }

        protected override IDisposable? OpenStream(int stream) => null;
        protected override void CallMember(int member, ReadOnlySpan<byte> argument) => Call(argument, () => MethodCalls++);
    }

    private sealed class Sink : IOahuSink
    {
        public void Receive(int stream, ReadOnlySpan<byte> message) { }
    }

    private sealed class NoticesExporter(EventSource<int> notices) : OahuExporter("Notices", 2)
    {
        public int MethodCalls { get; private set; }

        protected override IDisposable? OpenStream(int stream) =>
            stream == Notices ? Forward(stream, notices, static (writer, value) => writer.WriteInt(value)) : null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument) => Call(argument, () => MethodCalls++);
    }

    private sealed class IntSink : IOahuSink
    {
        public List<int> Values { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message) => Values.Add(new OahuReader(message).ReadInt());
    }
}

internal sealed class TestScreenProvider(Func<ulong> readHash, Func<OahuExporter, object> create) : IOahuScreenProvider<object>
{
    public ulong ContractHash => readHash();
    object IOahuScreenProvider<object>.CreateScreen(OahuExporter exporter) => create(exporter);
}
