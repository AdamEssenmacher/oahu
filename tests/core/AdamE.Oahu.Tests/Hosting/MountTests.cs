using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class MountTests
{
    [Theory]
    [InlineData("mount")]
    [InlineData("owner")]
    [InlineData("exporter")]
    public void A_close_outside_a_native_call_runs_at_once_and_each_later_disposal_does_nothing(string closer)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var (exporter, screen, mount) = Mount(log);
        Assert.Equal(5, mount.Id);
        Assert.Equal(OahuMountState.Open, mount.State);

        Closer(closer, exporter, screen, mount)();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "native", "owned"], log);
        mount.Dispose();
        screen.Dispose();
        exporter.Dispose();
        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "native", "owned"], log);
        Assert.Equal(5, mount.Id);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("mount")]
    [InlineData("owner")]
    [InlineData("exporter")]
    public void A_close_inside_a_native_call_is_closing_until_a_later_dispatcher_pass_runs_it(string closer)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var (exporter, screen, mount) = Mount(log);
        OahuMountState? inside = null;
        exporter.Action = () =>
        {
            Closer(closer, exporter, screen, mount)();
            inside = mount.State;
        };

        exporter.Run(0, []);

        Assert.Equal(OahuMountState.Closing, inside);
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Empty(log);
        // While the loop takes work, a further request leaves the close to the posted pass.
        mount.Dispose();
        screen.Dispose();
        exporter.Dispose();
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Empty(log);

        host.Dispatcher.RunPosted();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "native", "owned"], log);
        mount.Dispose();
        Assert.Equal(["unregister 5", "native", "owned"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("post refused")]
    [InlineData("loop disposed")]
    public void A_mount_left_closing_with_no_pass_to_run_it_closes_when_disposed_again(string end)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var (exporter, _, mount) = Mount(log);
        exporter.Action = mount.Dispose;
        if (end == "post refused")
            host.Dispatcher.Mode = PostMode.Refuses;

        exporter.Run(0, []);
        if (end == "loop disposed")
            host.Loop.Dispose();

        Assert.False(host.Loop.TakesWork);
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Empty(log);

        mount.Dispose();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "native", "owned"], log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["unregister 5", "native", "owned"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_close_accepted_before_the_loop_ended_reaches_closed_on_its_pass()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var (exporter, _, mount) = Mount(log);
        exporter.Action = mount.Dispose;
        exporter.Run(0, []);
        host.Loop.Dispose();
        Assert.Equal(OahuMountState.Closing, mount.State);

        host.Dispatcher.RunPosted();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "native", "owned"], log);
    }

    [Fact]
    public void Code_that_teardown_calls_reads_closed_and_its_disposal_does_nothing()
    {
        using var host = new LoopHarness();
        var states = new List<OahuMountState>();
        OahuMount? mount = null;
        void Read()
        {
            states.Add(mount!.State);
            mount.Dispose();
        }
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => Read(), new Cleanup(Read));
        mount = screen.RegisterMount(_ => 3, _ => Read());

        mount.Dispose();

        Assert.Equal([OahuMountState.Closed, OahuMountState.Closed, OahuMountState.Closed], states);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void The_state_reports_completion_and_teardown_failures_still_reach_the_failure_sink()
    {
        using var host = new LoopHarness();
        var removal = new FormatException();
        var native = new InvalidOperationException();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => throw native);
        var mount = screen.RegisterMount(_ => 1, _ => throw removal);

        mount.Dispose();

        Assert.Equal(OahuMountState.Closed, mount.State);
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Equal([removal, native], report.InnerExceptions);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_worker_can_read_the_ID_but_cannot_close_the_mount()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var (_, _, mount) = Mount(log);
        long read = 0;

        OtherThread.Run(() => read = mount.Id);
        OtherThread.Run(mount.Dispose);

        Assert.Equal(5, read);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(OahuMountState.Open, mount.State);
        Assert.Empty(log);
        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "native", "owned"], log);
    }

    // A view model that knows only the core's app-facing types composes a child screen through its mount, and
    // publishes the child's ID in its own contract value. Closing the child leaves the parent's own screen open.
    [Fact]
    public void A_view_model_holds_a_child_mount_publishes_its_ID_and_closes_it_from_a_member()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var parent = new ParentViewModel();
        var parentExporter = new Exporter(parent.Child) { Action = parent.Hide };
        var parentProvider = new Provider();
        using var parentScreen = parentExporter.CreateOwnedScreen(parentProvider, _ => log.Add("parent native"));
        parentExporter.Subscribe(0);
        var (_, _, mount) = Mount(log);

        parent.Show(mount);
        host.Dispatcher.RunPosted();
        Assert.Equal([null, 5L], parentProvider.Values);

        parentExporter.Run(0, []);

        // The member's change reached the parent's screen before the call returned; the child's close waits.
        Assert.Equal([null, 5L, null], parentProvider.Values);
        Assert.Equal(OahuMountState.Closing, parent.ChildState);
        Assert.Empty(log);
        host.Dispatcher.RunPosted();
        Assert.Equal(OahuMountState.Closed, parent.ChildState);
        Assert.Equal(["unregister 5", "native", "owned"], log);
        Assert.Same(parentProvider, parentScreen.Handle);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_close_requested_in_a_delivery_turn_outside_a_native_call_is_closed_at_once()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var (_, _, mount) = Mount(log);
        var source = new StateSource<int>(0);
        OahuMountState? inside = null;
        using var subscription = source.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value != 1)
                return;
            mount.Dispose();
            inside = mount.State;
        }));

        source.Set(1);
        Assert.Null(inside);
        host.Dispatcher.RunPosted();

        Assert.Equal(OahuMountState.Closed, inside);
        Assert.Equal(["unregister 5", "native", "owned"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_mount_disposed_from_another_screens_native_close_is_closing_until_the_posted_pass()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var (_, _, mount) = Mount(log);
        OahuMountState? inside = null;
        var other = new Exporter().CreateOwnedScreen(new Provider(), _ =>
        {
            mount.Dispose();
            inside = mount.State;
            log.Add("other native");
        });

        other.Dispose();

        Assert.Equal(OahuMountState.Closing, inside);
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Equal(["other native"], log);
        host.Dispatcher.RunPosted();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["other native", "unregister 5", "native", "owned"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // A mount a view model keeps after the close keeps nothing of the screen once it has seen the close, and answers
    // Closed from then on. Until it has seen it, the owner is still reached through the mount.
    [Theory]
    [InlineData("mount disposed")]
    [InlineData("owner disposed, then state read")]
    [InlineData("deferred, then state read after the pass")]
    public void A_mount_that_has_seen_its_screen_closed_lets_go_of_it(string close)
    {
        using var host = new LoopHarness();
        var (mount, owner) = CloseAndKeepMount(host, close);

        if (close != "mount disposed")
        {
            Collect();
            Assert.True(owner.IsAlive, "The mount let go of its screen before it saw the close.");
            Assert.Equal(OahuMountState.Closed, mount.State);
        }
        Collect();

        Assert.False(owner.IsAlive, "The closed screen's owner is still reachable from its mount.");
        Assert.Equal(OahuMountState.Closed, mount.State);
        mount.Dispose();
        OtherThread.Run(mount.Dispose);
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(5, mount.Id);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (OahuMount Mount, WeakReference Owner) CloseAndKeepMount(LoopHarness host, string close)
    {
        var (exporter, screen, mount) = Mount([]);
        switch (close)
        {
            case "mount disposed":
                mount.Dispose();
                break;
            case "owner disposed, then state read":
                screen.Dispose();
                break;
            default:
                exporter.Action = mount.Dispose;
                exporter.Run(0, []);
                Assert.Equal(OahuMountState.Closing, mount.State);
                host.Dispatcher.RunPosted();
                break;
        }
        return (mount, new WeakReference(screen));
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static (Exporter Exporter, OahuScreen<Provider> Screen, OahuMount Mount) Mount(List<string> log)
    {
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("native"), new Cleanup(() => log.Add("owned")));
        var mount = screen.RegisterMount(_ => 5, id => log.Add($"unregister {id}"));
        return (exporter, screen, mount);
    }

    private static Action Closer(string closer, Exporter exporter, OahuScreen<Provider> screen, OahuMount mount) =>
        closer switch
        {
            "mount" => mount.Dispose,
            "owner" => screen.Dispose,
            _ => exporter.Dispose,
        };

    private sealed class ParentViewModel
    {
        private OahuMount? _child;

        // A contract that may have no child carries a nullable long: no mount ID is zero.
        public StateSource<long?> Child { get; } = new(null);

        public OahuMountState? ChildState => _child?.State;

        public void Show(OahuMount child)
        {
            _child = child;
            Child.Set(child.Id);
        }

        public void Hide()
        {
            _child?.Dispose();
            Child.Set(null);
        }
    }

    private sealed class Cleanup(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class Provider : IOahuScreenProvider<Provider>, IOahuSink
    {
        public ulong ContractHash => 1;

        public List<long?> Values { get; } = [];

        Provider IOahuScreenProvider<Provider>.CreateScreen(OahuExporter exporter)
        {
            exporter.Connect(this);
            return this;
        }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            var reader = new OahuReader(message);
            Values.Add(reader.ReadPresence() ? reader.ReadLong() : null);
        }
    }

    private sealed class Exporter(IOahuState<long?>? child = null) : OahuExporter("Screen", 1)
    {
        public Action Action { get; set; } = () => { };

        protected override IDisposable OpenStream(int stream) =>
            Forward(stream, child ?? new StateSource<long?>(null), static (writer, value) =>
            {
                writer.WritePresence(value.HasValue);
                if (value is { } id)
                    writer.WriteLong(id);
            });

        protected override void CallMember(int member, ReadOnlySpan<byte> argument) => Call(argument, Action);
    }
}
