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
        // The mount is removed at the request; the rest of the close waits.
        Assert.Equal(["unregister 5"], log);
        // While the loop takes work, a further request leaves the close to the posted pass.
        mount.Dispose();
        screen.Dispose();
        exporter.Dispose();
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Equal(["unregister 5"], log);

        host.Dispatcher.RunPosted();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "native", "owned"], log);
        mount.Dispose();
        Assert.Equal(["unregister 5", "native", "owned"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The retry closes what the request left, and does not remove the mount a second time.
    [Theory]
    [InlineData("post refused")]
    [InlineData("loop disposed")]
    public void A_mount_left_closing_with_no_pass_to_run_it_closes_when_disposed_again(string end)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var registry = new Registry();
        var (exporter, _, mount) = Mount(log, registry);
        exporter.Action = mount.Dispose;
        if (end == "post refused")
            host.Dispatcher.Mode = PostMode.Refuses;

        exporter.Run(0, []);
        if (end == "loop disposed")
            host.Loop.Dispose();

        Assert.False(host.Loop.TakesWork);
        Assert.Equal(OahuMountState.Closing, mount.State);
        log.Add(registry.Lookup(5));
        Assert.Equal(["unregister 5", "lookup 5 none"], log);

        mount.Dispose();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "lookup 5 none", "native", "owned"], log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["unregister 5", "lookup 5 none", "native", "owned"], log);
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

        // The member's change reached the parent's screen before the call returned. The child's ID no longer
        // resolves; the rest of its close waits.
        Assert.Equal([null, 5L, null], parentProvider.Values);
        Assert.Equal(OahuMountState.Closing, parent.ChildState);
        Assert.Equal(["unregister 5"], log);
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
        Assert.Equal(["unregister 5", "other native"], log);
        host.Dispatcher.RunPosted();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "other native", "native", "owned"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // From registration until close is requested, the ID resolves. A close requested inside a native call removes it
    // in the request, once, however the close is requested and however often, and the deferred close does not remove
    // it again. Until then the screen still runs members.
    [Theory]
    [InlineData("mount")]
    [InlineData("owner")]
    [InlineData("exporter")]
    public void A_close_requested_inside_a_native_call_removes_the_ID_in_the_request_once(string closer)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var registry = new Registry();
        var (exporter, screen, mount) = Mount(log, registry);
        void RequestEach()
        {
            mount.Dispose();
            screen.Dispose();
            exporter.Dispose();
        }
        log.Add(registry.Lookup(5));
        exporter.Action = () =>
        {
            Closer(closer, exporter, screen, mount)();
            log.Add(registry.Lookup(5));
            RequestEach();
        };

        exporter.Run(0, []);
        log.Add(registry.Lookup(5));
        RequestEach();
        // The closing screen still runs a member, which requests the close again inside a native call.
        exporter.Run(0, []);
        Assert.Equal(OahuMountState.Closing, mount.State);
        host.Dispatcher.RunPosted();
        RequestEach();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(
            ["lookup 5 found", "unregister 5", "lookup 5 none", "lookup 5 none", "lookup 5 none", "native", "owned"],
            log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // A removal that fails at the request does not throw to the caller of Dispose. Its failure waits for the close and
    // is reported first, with the others, in one report. A close that never runs reports nothing, removal included.
    [Theory]
    [InlineData("pass runs")]
    [InlineData("host disposes again")]
    [InlineData("close never runs")]
    public void A_removal_failure_at_the_request_is_reported_first_when_the_close_runs(string end)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var removal = new FormatException();
        var native = new InvalidOperationException();
        var owned = new ArgumentException();
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ =>
        {
            log.Add("native");
            throw native;
        }, new Cleanup(() =>
        {
            log.Add("owned");
            throw owned;
        }));
        var mount = screen.RegisterMount(_ => 5, id =>
        {
            log.Add($"unregister {id}");
            throw removal;
        });
        Exception? thrown = new();
        exporter.Action = () => thrown = Record.Exception(mount.Dispose);
        if (end != "pass runs")
            host.Dispatcher.Mode = PostMode.Refuses;

        exporter.Run(0, []);

        Assert.Null(thrown);
        Assert.Equal(["unregister 5"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Equal(OahuMountState.Closing, mount.State);
        if (end == "pass runs")
            host.Dispatcher.RunPosted();
        else if (end == "host disposes again")
            mount.Dispose();

        if (end == "close never runs")
        {
            Assert.False(host.Loop.TakesWork);
            host.Dispatcher.RunPosted();
            Assert.Equal(OahuMountState.Closing, mount.State);
            Assert.Equal(["unregister 5"], log);
            Assert.Empty(host.Failures.Failures);
        }
        else
        {
            Assert.Equal(OahuMountState.Closed, mount.State);
            Assert.Equal(["unregister 5", "native", "owned"], log);
            var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
            Assert.Equal([removal, native, owned], report.InnerExceptions);
        }
        Assert.Empty(host.Sink.Faults);
    }

    // A removal at the request that raises a fault and throws it does not also report it as a failure when the close
    // runs, and the rest of the close still runs.
    [Fact]
    public void A_fault_a_removal_at_the_request_throws_is_not_reported_again_as_a_failure()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var fault = new InvalidOperationException("A fault.");
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("native"), new Cleanup(() => log.Add("owned")));
        var mount = screen.RegisterMount(_ => 5, id =>
        {
            log.Add($"unregister {id}");
            host.Loop.RaiseFault(fault);
            throw fault;
        });
        exporter.Action = mount.Dispose;

        exporter.Run(0, []);
        Assert.Equal(["unregister 5"], log);
        host.Dispatcher.RunPosted();

        Assert.Equal(["unregister 5", "native", "owned"], log);
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Single(host.Sink.Faults);
        Assert.DoesNotContain(host.Failures.Failures, failure =>
            ReferenceEquals(failure, fault)
            || failure is AggregateException aggregate && aggregate.InnerExceptions.Contains(fault));
    }

    // Removal is called once. An entry the throwing callback left in the registry still resolves after the request
    // and after the close, as Oahu does not call the callback again.
    [Fact]
    public void An_entry_a_throwing_removal_leaves_in_place_still_resolves_and_is_not_removed_again()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var registry = new Registry();
        var removal = new FormatException();
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("native"), new Cleanup(() => log.Add("owned")));
        var mount = screen.RegisterMount(handle =>
        {
            registry.Add(5, handle);
            return 5;
        }, id =>
        {
            log.Add($"unregister {id}");
            throw removal;
        });
        exporter.Action = mount.Dispose;

        exporter.Run(0, []);
        log.Add(registry.Lookup(5));
        host.Dispatcher.RunPosted();
        log.Add(registry.Lookup(5));
        mount.Dispose();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "lookup 5 found", "native", "owned", "lookup 5 found"], log);
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(removal, Assert.Single(report.InnerExceptions));
        Assert.Empty(host.Sink.Faults);
    }

    // Outside any native call the close runs in the request, as it always has: the removal sees the screen Closed,
    // and its failure reaches the sink before Dispose returns.
    [Theory]
    [InlineData("mount")]
    [InlineData("owner")]
    [InlineData("exporter")]
    public void A_close_requested_outside_a_native_call_removes_the_ID_as_the_close_runs(string closer)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var registry = new Registry();
        var removal = new FormatException();
        OahuMount? mount = null;
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("native"), new Cleanup(() => log.Add("owned")));
        mount = screen.RegisterMount(handle =>
        {
            registry.Add(5, handle);
            return 5;
        }, id =>
        {
            log.Add($"unregister {id}");
            registry.Remove(id);
            log.Add($"state {mount!.State}");
            throw removal;
        });

        var thrown = Record.Exception(Closer(closer, exporter, screen, mount));
        var reported = host.Failures.Failures.Count;
        log.Add(registry.Lookup(5));

        Assert.Null(thrown);
        Assert.Equal(1, reported);
        Assert.Equal(["unregister 5", "state Closed", "native", "owned", "lookup 5 none"], log);
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(removal, Assert.Single(report.InnerExceptions));
        Assert.Empty(host.Sink.Faults);
    }

    // The removal runs inside the native call that requested the close. Code it runs reads Closing, and its requests
    // to close start nothing. Dispatcher work it pumps waits, a change it makes reaches the still subscribed screen
    // before the outermost call returns, and the call is counted out, so a later close outside a call runs at once.
    [Fact]
    public void A_removal_at_the_request_runs_inside_that_native_call_and_what_it_reenters_is_harmless()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var child = new StateSource<long?>(0);
        var exporter = new Exporter(child);
        var provider = new Provider();
        var screen = exporter.CreateOwnedScreen(provider, _ => log.Add("native"), new Cleanup(() => log.Add("owned")));
        exporter.Subscribe(0);
        OahuMount? mount = null;
        mount = screen.RegisterMount(_ => 5, id =>
        {
            log.Add($"unregister {id}");
            log.Add($"state {mount!.State}");
            mount.Dispose();
            screen.Dispose();
            exporter.Dispose();
            child.Set(7);
            host.Dispatcher.RunPosted();
            log.Add($"state {mount.State}");
        });
        exporter.Action = () =>
        {
            mount.Dispose();
            log.Add("request returns");
        };

        exporter.Run(0, []);

        Assert.Equal(["unregister 5", "state Closing", "state Closing", "request returns"], log);
        Assert.Equal([0L, 7L], provider.Values);
        Assert.Equal(OahuMountState.Closing, mount.State);
        host.Dispatcher.RunPosted();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(["unregister 5", "state Closing", "state Closing", "request returns", "native", "owned"], log);

        var otherLog = new List<string>();
        var (_, _, other) = Mount(otherLog);
        other.Dispose();
        Assert.Equal(OahuMountState.Closed, other.State);
        Assert.Equal(["unregister 5", "native", "owned"], otherLog);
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

    private static (Exporter Exporter, OahuScreen<Provider> Screen, OahuMount Mount) Mount(List<string> log,
        Registry? registry = null)
    {
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("native"), new Cleanup(() => log.Add("owned")));
        var mount = screen.RegisterMount(handle =>
        {
            registry?.Add(5, handle);
            return 5;
        }, id =>
        {
            log.Add($"unregister {id}");
            registry?.Remove(id);
        });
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

    // The native mount registry, as a native view reaches it.
    private sealed class Registry
    {
        private readonly Dictionary<long, object> _screens = [];

        public void Add(long id, object handle) => _screens.Add(id, handle);

        public void Remove(long id) => _screens.Remove(id);

        public string Lookup(long id) => _screens.ContainsKey(id) ? $"lookup {id} found" : $"lookup {id} none";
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

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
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
