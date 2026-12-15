using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class ScopeTests
{
    [Fact]
    public void An_owner_created_on_a_thread_with_no_loop_throws()
    {
        var thrown = OtherThread.Catch(() => _ = new OahuScopeOwner());

        Assert.IsType<InvalidOperationException>(thrown);
    }

    [Fact]
    public void Add_returns_its_argument_and_a_null_argument_throws_and_is_not_held()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var resource = new Cleanup(() => { });

        Assert.Same(resource, owner.Scope.Add(resource));
        var thrown = Assert.Throws<ArgumentNullException>(() => owner.Scope.Add<IDisposable>(null!));

        Assert.Equal("resource", thrown.ParamName);
        Assert.Equal(1, owner.Scope.HeldCount);
        owner.Dispose();
    }

    [Fact]
    public void The_close_disposes_each_resource_once_newest_first_and_a_second_close_does_nothing()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Scope.Add(new Cleanup(() => log.Add("first")));
        owner.Scope.Add(new Cleanup(() => log.Add("second")));
        owner.Scope.Add(new Cleanup(() => log.Add("third")));

        owner.Dispose();
        owner.Dispose();

        Assert.Equal(["third", "second", "first"], log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_resource_that_throws_does_not_stop_the_rest_and_one_failure_leaves_as_itself_with_its_stack()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Scope.Add(new Cleanup(() => log.Add("first")));
        owner.Scope.Add(new Cleanup(ThrowBroke));
        owner.Scope.Add(new Cleanup(() => log.Add("third")));

        var thrown = Assert.Throws<FormatException>(owner.Dispose);

        Assert.Equal("Broke.", thrown.Message);
        Assert.Contains(nameof(ThrowBroke), thrown.StackTrace);
        Assert.Equal(["third", "first"], log);
    }

    [Fact]
    public void Two_failures_leave_as_one_AggregateException_in_the_order_thrown()
    {
        using var host = new LoopHarness();
        var older = new FormatException();
        var newer = new InvalidOperationException();
        var owner = new OahuScopeOwner();
        owner.Scope.Add(new Cleanup(() => throw older));
        owner.Scope.Add(new Cleanup(() => throw newer));

        var thrown = Assert.Throws<AggregateException>(owner.Dispose);

        Assert.Equal([newer, older], thrown.InnerExceptions);
    }

    [Fact]
    public void Add_after_the_close_disposes_the_resource_and_throws_ObjectDisposedException()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        owner.Dispose();
        var disposals = 0;

        Assert.Throws<ObjectDisposedException>(() => owner.Scope.Add(new Cleanup(() => disposals++)));

        Assert.Equal(1, disposals);
        owner.Dispose();
        Assert.Equal(1, disposals);
    }

    [Fact]
    public void Add_after_the_close_of_a_resource_whose_disposal_throws_throws_what_it_threw()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        owner.Dispose();
        var broke = new FormatException();

        var thrown = Assert.Throws<FormatException>(() => owner.Scope.Add(new Cleanup(() => throw broke)));

        Assert.Same(broke, thrown);
    }

    [Fact]
    public void Add_from_inside_a_resources_disposal_during_the_close_disposes_the_resource_and_throws()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        Exception? thrown = null;
        owner.Scope.Add(new Cleanup(() => log.Add("first")));
        owner.Scope.Add(new Cleanup(() =>
            thrown = Record.Exception(() => owner.Scope.Add(new Cleanup(() => log.Add("late"))))));

        owner.Dispose();

        Assert.IsType<ObjectDisposedException>(thrown);
        Assert.Equal(["late", "first"], log);
    }

    [Fact]
    public void Add_off_the_UI_thread_is_a_fault_and_the_resource_is_not_held()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var disposals = 0;

        var thrown = OtherThread.Catch(() => owner.Scope.Add(new Cleanup(() => disposals++)));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(0, owner.Scope.HeldCount);
        owner.Dispose();
        Assert.Equal(0, disposals);
    }

    [Fact]
    public void A_close_off_the_UI_thread_reports_a_fault_closes_nothing_and_a_later_close_on_the_thread_closes()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var disposals = 0;
        owner.Scope.Add(new Cleanup(() => disposals++));

        var thrown = OtherThread.Catch(owner.Dispose);

        Assert.Null(thrown);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(0, disposals);
        owner.Dispose();
        Assert.Equal(1, disposals);
    }

    // Past the first prune, Add forgets a mount that has closed and keeps every other resource, a mount that is still
    // open included, which still closes with the scope.
    [Fact]
    public void A_closed_mount_is_forgotten_and_a_live_mount_added_after_it_still_closes_with_the_scope()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        var retired = owner.Scope.Add(Child(log, "retired", 1));
        retired.Dispose();
        var live = owner.Scope.Add(Child(log, "live", 2));
        for (var index = 2; index < OahuScope.FirstPrune; index++)
            owner.Scope.Add(new Cleanup(() => { }));
        Assert.Equal(OahuScope.FirstPrune, owner.Scope.HeldCount);

        owner.Scope.Add(new Cleanup(() => log.Add("last")));

        Assert.Equal(OahuScope.FirstPrune, owner.Scope.HeldCount);
        owner.Dispose();
        Assert.Equal(OahuMountState.Closed, live.State);
        Assert.Equal(["retired native", "last", "live native"], log);
    }

    // The scope as a screen's owned resource: the screen closes it last, after its exporter, and what a member throws
    // is one of the screen's teardown failures.
    [Fact]
    public void As_a_screens_owned_resource_the_scope_closes_its_child_mounts_after_the_exporter_and_joins_its_failures()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var broke = new FormatException();
        var owner = new OahuScopeOwner();
        var exporter = new Exporter(log);
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("parent native"), owner);
        var parent = screen.RegisterMount(_ => 10, _ => log.Add("parent unregister"));
        exporter.Subscribe(0);
        var first = owner.Scope.Add(Child(log, "first", 1));
        owner.Scope.Add(new Cleanup(() => throw broke));
        var second = owner.Scope.Add(Child(log, "second", 2));

        parent.Dispose();

        Assert.Equal(OahuMountState.Closed, first.State);
        Assert.Equal(OahuMountState.Closed, second.State);
        Assert.Equal(["parent unregister", "parent native", "parent stream", "second native", "first native"], log);
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(broke, Assert.Single(report.InnerExceptions));
    }

    [Fact]
    public void A_scope_closed_inside_a_native_call_leaves_a_member_mount_closing_until_the_pass()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        var child = owner.Scope.Add(Child(log, "child", 1));
        var caller = new Exporter(log) { Action = owner.Dispose };

        caller.Run(0, []);

        Assert.Equal(OahuMountState.Closing, child.State);
        Assert.Empty(log);
        host.Dispatcher.RunPosted();
        Assert.Equal(OahuMountState.Closed, child.State);
        Assert.Equal(["child native"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // A mount whose close waits for a pass is not one that has closed, so the prune keeps it. Once the loop has ended
    // with no pass left, the scope's close is what closes it.
    [Fact]
    public void The_prune_keeps_a_closing_mount_and_the_close_after_the_loop_ended_closes_it()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        var closing = new List<OahuMount>();
        var caller = new Exporter(log)
        {
            Action = () =>
            {
                for (var index = 0; index < OahuScope.FirstPrune; index++)
                {
                    var child = owner.Scope.Add(Child(log, "child", index + 1));
                    child.Dispose();
                    closing.Add(child);
                }
                owner.Scope.Add(new Cleanup(() => log.Add("last")));
            },
        };

        caller.Run(0, []);
        host.Loop.Dispose();

        Assert.Equal(OahuScope.FirstPrune + 1, owner.Scope.HeldCount);
        Assert.All(closing, child => Assert.Equal(OahuMountState.Closing, child.State));
        owner.Dispose();
        Assert.All(closing, child => Assert.Equal(OahuMountState.Closed, child.State));
        Assert.Equal(["last", .. Enumerable.Repeat("child native", OahuScope.FirstPrune)], log);
    }

    // A held resource whose disposal closes the scope again finds the close begun, and the close goes on.
    [Fact]
    public void A_resource_that_closes_the_scope_from_its_disposal_does_not_restart_the_close()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Scope.Add(new Cleanup(() => log.Add("first")));
        owner.Scope.Add(new Cleanup(() =>
        {
            owner.Dispose();
            log.Add("second");
        }));

        owner.Dispose();

        Assert.Equal(["second", "first"], log);
    }

    // A fault the loop has reported already, such as the one a thread check threw, is not a failure of the close.
    [Fact]
    public void A_member_that_throws_a_fault_the_loop_reported_leaves_the_close_throwing_nothing()
    {
        using var host = new LoopHarness();
        var fault = ReportedFault();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Scope.Add(new Cleanup(() => log.Add("first")));
        owner.Scope.Add(new Cleanup(() => throw fault));

        var thrown = Record.Exception(owner.Dispose);

        Assert.Null(thrown);
        Assert.Equal(["first"], log);
        Assert.Single(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void With_a_fault_the_loop_reported_and_one_other_failure_only_the_other_leaves_as_itself()
    {
        using var host = new LoopHarness();
        var fault = ReportedFault();
        var broke = new FormatException();
        var owner = new OahuScopeOwner();
        owner.Scope.Add(new Cleanup(() => throw broke));
        owner.Scope.Add(new Cleanup(() => throw fault));

        var thrown = Record.Exception(owner.Dispose);

        Assert.Same(broke, thrown);
    }

    [Fact]
    public void A_resource_added_twice_is_disposed_twice()
    {
        using var host = new LoopHarness();
        var disposals = 0;
        var owner = new OahuScopeOwner();
        var resource = new Cleanup(() => disposals++);
        owner.Scope.Add(resource);
        owner.Scope.Add(resource);

        owner.Dispose();

        Assert.Equal(2, disposals);
    }

    // The fault a source's thread check throws to the code that set it off the loop's thread: reported, and marked so.
    private static OahuFaultException ReportedFault()
    {
        var source = new StateSource<int>(0);
        source.Subscribe(new CountingObserver<int>());
        return Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Set(1)));
    }

    private static void ThrowBroke() => throw new FormatException("Broke.");

    private static OahuMount Child(List<string> log, string name, long id) =>
        new Exporter(log).CreateOwnedScreen(new Provider(), _ => log.Add(name + " native"))
            .RegisterMount(_ => id, _ => { });

    private sealed class Cleanup(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class Provider : IOahuScreenProvider<Provider>, IOahuSink
    {
        public ulong ContractHash => 1;

        Provider IOahuScreenProvider<Provider>.CreateScreen(OahuExporter exporter)
        {
            exporter.Connect(this);
            return this;
        }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }

    private sealed class Exporter(List<string> log) : OahuExporter("Screen", 1)
    {
        public Action Action { get; set; } = () => { };

        protected override IDisposable OpenStream(int stream) => new Cleanup(() => log.Add("parent stream"));

        protected override void CallMember(int member, ReadOnlySpan<byte> argument) => Call(argument, Action);
    }
}
