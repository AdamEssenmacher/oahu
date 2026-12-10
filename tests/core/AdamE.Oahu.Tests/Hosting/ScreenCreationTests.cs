using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class ScreenCreationTests
{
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
}

internal sealed class TestScreenProvider(Func<ulong> readHash, Func<OahuExporter, object> create) : IOahuScreenProvider<object>
{
    public ulong ContractHash => readHash();
    object IOahuScreenProvider<object>.CreateScreen(OahuExporter exporter) => create(exporter);
}
