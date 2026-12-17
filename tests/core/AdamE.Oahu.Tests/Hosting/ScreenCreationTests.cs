using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class ScreenCreationTests
{
    internal const string CalledDuringHashReadMessage =
        "A native call reached this exporter while a screen provider's contract hash was being read, so it cannot be " +
        "used for a screen. Create a new exporter.";

    internal const string RefusedMessage =
        "A screen provider's contract check refused this exporter, so it cannot be used for a screen. Create a new " +
        "exporter.";

    internal const string Rebuild = " The native code was generated from another version of the contract: rebuild the " +
        "app so that the native code is generated and built again.";

    private const int Notices = 2;

    // A connection opened while its provider's hash is read holds a port to the refused exporter. Its later calls must
    // not reach the screen that a new exporter creates.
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

        Assert.Equal(CalledDuringHashReadMessage, Assert.Throws<InvalidOperationException>(() => first.CreateScreen(opening)).Message);

        var sink = new IntSink();
        TestScreenProvider Retried() => new(() => 2, exporter =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(Notices);
            return sink;
        });
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() => first.CreateScreen(Retried())).Message);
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

    // A getter builds a party that holds the exporter, as a port would, and makes no call through it. A retry of the
    // same exporter would let that party reach the new screen, so the exporter is refused for good: the party can only
    // reach an exporter with no screen.
    [Fact]
    public void A_silent_party_built_during_a_refused_hash_read_cannot_reach_the_screen_a_new_exporter_creates()
    {
        using var host = new LoopHarness();
        var notices = new EventSource<int>();
        var first = new NoticesExporter(notices);
        OahuExporter? held = null;
        var wrong = new TestScreenProvider(() =>
        {
            held = first;
            return 0;
        }, _ => throw new NotSupportedException());

        Assert.Equal("Contract Notices has exporter hash 0000000000000002 and screen provider hash 0000000000000000." +
            Rebuild, Assert.Throws<InvalidOperationException>(() => first.CreateScreen(wrong)).Message);

        var sink = new IntSink();
        var created = 0;
        TestScreenProvider Right() => new(() => 2, exporter =>
        {
            created++;
            exporter.Connect(sink);
            exporter.Subscribe(Notices);
            return sink;
        });
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() => first.CreateScreen(Right())).Message);
        Assert.Equal(0, created);
        using var second = new NoticesExporter(notices);
        Assert.Same(sink, second.CreateScreen(Right()));
        notices.Publish(1);
        host.Dispatcher.RunPosted();

        // The party is used, then closed.
        held!.Run(0, []);
        held.Unsubscribe(Notices);
        notices.Publish(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], sink.Values);
        Assert.Equal(0, first.MethodCalls);
        Assert.Equal(0, first.SubscribedCount);
        Assert.Equal(1, second.SubscribedCount);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
        first.Dispose();
    }

    // A mismatch that a native call accompanied says so, and the exporter is refused for good.
    [Fact]
    public void A_refused_exporter_drops_native_calls_stays_refused_and_disposes_cleanly()
    {
        using var host = new LoopHarness();
        var notices = new EventSource<int>();
        var exporter = new NoticesExporter(notices);
        var calling = new TestScreenProvider(() =>
        {
            exporter.Run(0, []);
            return 0;
        }, _ => throw new NotSupportedException());
        Assert.Equal(
            "Contract Notices has exporter hash 0000000000000002 and screen provider hash 0000000000000000. The native " +
            "code was generated from another version of the contract: rebuild the app so that the native code is " +
            "generated and built again. A native call reached this exporter while a screen provider's contract hash was " +
            "being read, so it cannot be used for a screen. Create a new exporter.",
            Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(calling)).Message);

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
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() =>
            exporter.CreateScreen(new TestScreenProvider(() => 2, _ => throw new NotSupportedException()))).Message);
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() =>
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
        Assert.Equal("Contract Counter has exporter hash 0000000000000001 and screen provider hash 0000000000000000." +
            Rebuild, error.Message);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    // The observer runs once the refused creation has thrown, and its native call finds the exporter refused.
    [Fact]
    public void A_native_call_from_an_observer_that_faults_after_a_refused_check_is_dropped()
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

        Assert.Equal("Contract Counter has exporter hash 0000000000000001 and screen provider hash 0000000000000000." +
            Rebuild, mismatch.Message);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        Assert.True(callbackFinished);
        Assert.Equal(0, exporter.MethodCalls);
    }

    // Inside the parent's delivery, the refused child is told at once that it cannot be used, whatever refused it. A new
    // child exporter creates the screen.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_parent_retrying_a_refused_child_is_told_at_once_to_create_a_new_exporter(bool called)
    {
        using var host = new LoopHarness();
        using var parent = new Exporter(1);
        using var child = new Exporter(2);
        var wrong = new TestScreenProvider(() =>
        {
            if (called)
                child.Run(0, []);
            return 1;
        }, _ => throw new NotSupportedException());
        var handle = new object();
        var correct = new TestScreenProvider(() => 2, _ => handle);
        var provider = new TestScreenProvider(() => 1, _ =>
        {
            var mismatch = Assert.Throws<InvalidOperationException>(() => child.CreateScreen(wrong));
            Assert.Equal("Contract Counter has exporter hash 0000000000000002 and screen provider hash 0000000000000001." +
                Rebuild + (called ? " " + CalledDuringHashReadMessage : ""), mismatch.Message);
            Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() => child.CreateScreen(correct)).Message);
            return new object();
        });

        parent.CreateScreen(provider);

        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() => child.CreateScreen(correct)).Message);
        using var newChild = new Exporter(2);
        Assert.Same(handle, newChild.CreateScreen(correct));
        Assert.Equal(0, child.MethodCalls);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The getter's own exception reaches the host unchanged. The next creation reports that the exporter cannot be used.
    [Fact]
    public void An_unreadable_hash_after_a_native_call_throws_the_getters_exception_and_the_next_creation_reports_the_refusal()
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
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() =>
            exporter.CreateScreen(new TestScreenProvider(() => 1, _ => throw new NotSupportedException()))).Message);
        Assert.Equal(0, exporter.MethodCalls);
    }

    [Fact]
    public void An_unreadable_hash_refuses_the_exporter_and_a_new_exporter_creates_the_screen()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter(1);
        var error = new FormatException();
        var unreadable = new TestScreenProvider(() => throw error, _ => throw new NotSupportedException());
        var handle = new object();
        var correct = new TestScreenProvider(() => 1, _ => handle);

        Assert.Same(error, Assert.Throws<FormatException>(() => exporter.CreateScreen(unreadable)));
        Assert.Equal(RefusedMessage, Assert.Throws<InvalidOperationException>(() => exporter.CreateScreen(correct)).Message);
        using var fresh = new Exporter(1);
        Assert.Same(handle, fresh.CreateScreen(correct));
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

    // Inside an outer native call, a provider's hash read ends the loop, so the check refuses the exporter. The refusal
    // is the exporter's own state: the loop keeps nothing of the exporter, and once the outer call has returned nothing
    // else does either.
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

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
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

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}

internal sealed class TestScreenProvider(Func<ulong> readHash, Func<OahuExporter, object> create) : IOahuScreenProvider<object>
{
    public ulong ContractHash => readHash();
    object IOahuScreenProvider<object>.CreateScreen(OahuExporter exporter) => create(exporter);
}
