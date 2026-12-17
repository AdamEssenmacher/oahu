using System.Runtime.CompilerServices;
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
    public void A_resource_added_twice_is_disposed_once_at_its_newest_place()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        var twice = new Cleanup(() => log.Add("twice"));
        owner.Scope.Add(twice);
        owner.Scope.Add(new Cleanup(() => log.Add("between")));
        owner.Scope.Add(twice);

        owner.Dispose();

        Assert.Equal(["twice", "between"], log);
    }

    [Fact]
    public void Build_runs_the_factory_with_the_scope_and_returns_its_view_model()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        OahuScope? given = null;
        var built = new object();

        var returned = owner.Build(scope =>
        {
            given = scope;
            return built;
        });

        Assert.Same(owner.Scope, given);
        Assert.Same(built, returned);
        owner.Dispose();
    }

    [Fact]
    public void Build_with_a_null_factory_throws_ArgumentNullException()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();

        var thrown = Assert.Throws<ArgumentNullException>(() => owner.Build<object>(null!));

        Assert.Equal("factory", thrown.ParamName);
        owner.Dispose();
    }

    [Fact]
    public void A_factory_that_returns_null_throws_and_the_scope_stays_open()
    {
        using var host = new LoopHarness();
        var disposals = 0;
        var owner = new OahuScopeOwner();

        var thrown = Assert.Throws<InvalidOperationException>(() => owner.Build<object>(scope =>
        {
            scope.Add(new Cleanup(() => disposals++));
            return null!;
        }));

        Assert.Equal("The factory returned no view model.", thrown.Message);
        Assert.Equal(0, disposals);
        owner.Dispose();
        Assert.Equal(1, disposals);
    }

    // Build closes nothing on a failure: the host disposes the owner, and decides where what the close throws goes.
    [Fact]
    public void A_factory_that_throws_leaves_its_exception_as_itself_and_the_scope_open()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var broke = new FormatException();
        var owner = new OahuScopeOwner();

        var thrown = Record.Exception(() => owner.Build<object>(scope =>
        {
            scope.Add(new Cleanup(() => log.Add("added")));
            throw broke;
        }));

        Assert.Same(broke, thrown);
        Assert.Empty(log);
        owner.Scope.Add(new Cleanup(() => log.Add("later")));
        owner.Dispose();
        Assert.Equal(["later", "added"], log);
    }

    [Fact]
    public void A_second_Build_after_one_returned_a_view_model_throws_and_runs_no_factory()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var first = new Cleanup(() => { });
        owner.Build(_ => first);
        var called = false;

        var thrown = Assert.Throws<InvalidOperationException>(() => owner.Build(_ =>
        {
            called = true;
            return new Cleanup(() => { });
        }));

        Assert.Equal(DoneMessage, thrown.Message);
        Assert.False(called);
        owner.Dispose();
    }

    [Fact]
    public void A_Build_after_a_factory_that_threw_throws_and_runs_no_factory()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        Assert.Throws<FormatException>(() => owner.Build<object>(_ => throw new FormatException()));
        var called = false;

        var thrown = Assert.Throws<InvalidOperationException>(() => owner.Build(_ =>
        {
            called = true;
            return new object();
        }));

        Assert.Equal(DoneMessage, thrown.Message);
        Assert.False(called);
        owner.Dispose();
    }

    [Fact]
    public void A_Build_after_a_factory_that_returned_null_throws_and_runs_no_factory()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        Assert.Throws<InvalidOperationException>(() => owner.Build<object>(_ => null!));
        var called = false;

        var thrown = Assert.Throws<InvalidOperationException>(() => owner.Build(_ =>
        {
            called = true;
            return new object();
        }));

        Assert.Equal(DoneMessage, thrown.Message);
        Assert.False(called);
        owner.Dispose();
    }

    [Fact]
    public void A_Build_from_inside_the_factory_throws_and_runs_no_factory()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var called = false;
        Exception? nested = null;

        owner.Build(_ =>
        {
            nested = Record.Exception(() => owner.Build(_ =>
            {
                called = true;
                return new object();
            }));
            return new object();
        });

        Assert.Equal(
            "The scope's view model is still being built.", Assert.IsType<InvalidOperationException>(nested).Message);
        Assert.False(called);
        owner.Dispose();
    }

    [Fact]
    public void Build_after_the_close_throws_ObjectDisposedException_and_runs_no_factory()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        owner.Dispose();
        var called = false;

        Assert.Throws<ObjectDisposedException>(() => owner.Build(_ =>
        {
            called = true;
            return new object();
        }));

        Assert.False(called);
    }

    [Fact]
    public void A_close_begun_inside_the_factory_disposes_the_view_model_once_and_Build_throws()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();

        Assert.Throws<ObjectDisposedException>(() => owner.Build(scope =>
        {
            scope.Add(new Cleanup(() => log.Add("resource")));
            owner.Dispose();
            return new Cleanup(() => log.Add("view model"));
        }));

        Assert.Equal(["resource", "view model"], log);
        owner.Dispose();
        Assert.Equal(["resource", "view model"], log);
    }

    // The close disposes the view model as a held resource, and Build finds it disposed already.
    [Fact]
    public void A_view_model_the_factory_added_and_then_closed_the_scope_on_is_disposed_once_and_Build_throws()
    {
        using var host = new LoopHarness();
        var disposals = 0;
        var owner = new OahuScopeOwner();
        var model = new Cleanup(() => disposals++);

        Assert.Throws<ObjectDisposedException>(() => owner.Build(scope =>
        {
            scope.Add(model);
            owner.Dispose();
            return model;
        }));

        Assert.Equal(1, disposals);
        Assert.False(owner.Scope.KeepsDisposed);
    }

    [Fact]
    public void A_view_model_the_factory_added_after_closing_the_scope_is_disposed_once_and_Build_throws()
    {
        using var host = new LoopHarness();
        var disposals = 0;
        var owner = new OahuScopeOwner();
        var model = new Cleanup(() => disposals++);
        Exception? refused = null;

        Assert.Throws<ObjectDisposedException>(() => owner.Build(scope =>
        {
            owner.Dispose();
            refused = Record.Exception(() => scope.Add(model));
            return model;
        }));

        Assert.IsType<ObjectDisposedException>(refused);
        Assert.Equal(1, disposals);
        Assert.False(owner.Scope.KeepsDisposed);
    }

    // The older resource's disposal adds the newer again; the close has disposed it by then, and does not again.
    [Fact]
    public void A_held_resource_another_adds_again_after_the_close_disposed_it_is_disposed_once()
    {
        using var host = new LoopHarness();
        var disposals = 0;
        var owner = new OahuScopeOwner();
        Cleanup? newer = null;
        Exception? refused = null;
        owner.Scope.Add(new Cleanup(() => refused = Record.Exception(() => owner.Scope.Add(newer!))));
        newer = owner.Scope.Add(new Cleanup(() => disposals++));

        owner.Dispose();

        Assert.IsType<ObjectDisposedException>(refused);
        Assert.Equal(1, disposals);
    }

    // The older resource is still held when the newer's disposal adds it, which disposes it once, and the walk then
    // skips it.
    [Fact]
    public void A_held_resource_another_adds_again_before_the_close_reaches_it_is_disposed_once()
    {
        using var host = new LoopHarness();
        var disposals = 0;
        var owner = new OahuScopeOwner();
        var older = owner.Scope.Add(new Cleanup(() => disposals++));
        owner.Scope.Add(new Cleanup(() => Record.Exception(() => owner.Scope.Add(older))));

        owner.Dispose();

        Assert.Equal(1, disposals);
    }

    [Fact]
    public void A_closed_scope_keeps_nothing_it_disposed_and_an_Add_after_the_close_disposes_what_it_is_given()
    {
        using var host = new LoopHarness();
        var disposals = 0;
        var owner = new OahuScopeOwner();
        var resource = owner.Scope.Add(new Cleanup(() => disposals++));

        owner.Dispose();

        Assert.False(owner.Scope.KeepsDisposed);
        Assert.Throws<ObjectDisposedException>(() => owner.Scope.Add(resource));
        Assert.Equal(2, disposals);
    }

    // The close inside the factory keeps what it disposed for Build, which lets it go when the factory ends, also when
    // the factory throws.
    [Fact]
    public void A_close_begun_inside_a_factory_that_throws_keeps_nothing_once_the_factory_ends()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var broke = new FormatException();
        bool? keptInside = null;

        var thrown = Record.Exception(() => owner.Build<object>(scope =>
        {
            scope.Add(new Cleanup(() => { }));
            owner.Dispose();
            keptInside = owner.Scope.KeepsDisposed;
            throw broke;
        }));

        Assert.Same(broke, thrown);
        Assert.True(keptInside);
        Assert.False(owner.Scope.KeepsDisposed);
    }

    [Fact]
    public void Build_off_the_UI_thread_is_a_fault_and_runs_no_factory()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var called = false;

        var thrown = OtherThread.Catch(() => owner.Build(_ =>
        {
            called = true;
            return new object();
        }));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.False(called);
        owner.Dispose();
    }

    [Fact]
    public void A_view_model_that_is_not_disposable_leaves_the_close_to_its_resources()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Build(scope =>
        {
            scope.Add(new Cleanup(() => log.Add("resource")));
            return new object();
        });

        owner.Dispose();

        Assert.Equal(["resource"], log);
    }

    // The view model is disposed first, before a resource added while it was built and one added after Build returned,
    // which is newer than the view model.
    [Fact]
    public void The_close_disposes_the_view_model_first_and_then_each_resource_newest_first_one_added_later_included()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Build(scope =>
        {
            scope.Add(new Cleanup(() => log.Add("during")));
            return new Cleanup(() => log.Add("view model"));
        });
        owner.Scope.Add(new Cleanup(() => log.Add("later")));

        owner.Dispose();

        Assert.Equal(["view model", "later", "during"], log);
    }

    [Fact]
    public void A_view_model_that_adds_itself_in_its_constructor_is_disposed_once_and_first()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Build(scope =>
        {
            scope.Add(new Cleanup(() => log.Add("before")));
            var viewModel = new SelfAdding(scope, () => log.Add("view model"));
            scope.Add(new Cleanup(() => log.Add("after")));
            return viewModel;
        });
        owner.Scope.Add(new Cleanup(() => log.Add("later")));

        owner.Dispose();

        Assert.Equal(["view model", "later", "after", "before"], log);
    }

    [Fact]
    public void A_view_model_the_factory_adds_as_it_returns_it_is_disposed_once_and_first()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var owner = new OahuScopeOwner();
        owner.Build(scope => scope.Add(new Built(scope, log)));
        owner.Scope.Add(new Cleanup(() => log.Add("later")));

        owner.Dispose();

        Assert.Equal(["view model", "later", "during"], log);
    }

    // The fault a source's thread check throws to the code that set it off the loop's thread: reported, and marked so.
    private static OahuFaultException ReportedFault()
    {
        var source = new StateSource<int>(0);
        source.Subscribe(new CountingObserver<int>());
        return Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Set(1)));
    }

    private const string DoneMessage = "The scope's owner has run a factory already. An owner runs one.";

    private static void ThrowBroke() => throw new FormatException("Broke.");

    // Each look for closed mounts sets the next at twice what it left, and never below the first: a mount that closes
    // between looks is kept until the next one.
    [Fact]
    public void Each_prune_sets_the_next_at_twice_what_is_left_and_never_below_the_first()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var kept = new OahuScopeOwner();
        for (var index = 0; index <= OahuScope.FirstPrune; index++)
            kept.Scope.Add(new Cleanup(() => { }));
        // The look at the first prune left all it found, so the next is at twice that.
        kept.Scope.Add(Child(log, "kept", 1)).Dispose();
        kept.Scope.Add(new Cleanup(() => { }));
        Assert.Equal(OahuScope.FirstPrune + 3, kept.Scope.HeldCount);
        while (kept.Scope.HeldCount < 2 * OahuScope.FirstPrune)
            kept.Scope.Add(new Cleanup(() => { }));
        kept.Scope.Add(new Cleanup(() => { }));
        Assert.Equal(2 * OahuScope.FirstPrune, kept.Scope.HeldCount);
        kept.Dispose();

        var emptied = new OahuScopeOwner();
        for (var index = 0; index < OahuScope.FirstPrune; index++)
            emptied.Scope.Add(Child(log, "emptied", index + 2)).Dispose();
        emptied.Scope.Add(new Cleanup(() => { }));
        Assert.Equal(1, emptied.Scope.HeldCount);
        // The look left nothing, so the next is at the first prune again.
        emptied.Scope.Add(Child(log, "retired", 100)).Dispose();
        emptied.Scope.Add(new Cleanup(() => { }));
        Assert.Equal(3, emptied.Scope.HeldCount);
        emptied.Dispose();
    }

    [Fact]
    public void Add_off_the_UI_thread_after_the_close_is_a_fault_and_disposes_nothing()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        owner.Dispose();
        var disposals = 0;

        var thrown = OtherThread.Catch(() => owner.Scope.Add(new Cleanup(() => disposals++)));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(0, disposals);
    }

    [Fact]
    public void Add_of_null_off_the_UI_thread_throws_ArgumentNullException_and_raises_no_fault()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();

        var thrown = OtherThread.Catch(() => owner.Scope.Add<IDisposable>(null!));

        Assert.Equal("resource", Assert.IsType<ArgumentNullException>(thrown).ParamName);
        Assert.Empty(host.Sink.Faults);
        owner.Dispose();
    }

    [Fact]
    public void Build_with_a_null_factory_off_the_UI_thread_throws_ArgumentNullException_and_raises_no_fault()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();

        var thrown = OtherThread.Catch(() => owner.Build<object>(null!));

        Assert.Equal("factory", Assert.IsType<ArgumentNullException>(thrown).ParamName);
        Assert.Empty(host.Sink.Faults);
        owner.Dispose();
    }

    [Fact]
    public void Build_off_the_UI_thread_after_the_close_is_a_fault_and_runs_no_factory()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        owner.Dispose();
        var called = false;

        var thrown = OtherThread.Catch(() => owner.Build(_ =>
        {
            called = true;
            return new object();
        }));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.False(called);
    }

    // The close is checked before the one factory an owner runs: a Build after a build and the close is refused as
    // closed, as is one from inside a factory that closed the scope.
    [Fact]
    public void A_Build_once_the_close_has_begun_throws_ObjectDisposedException_whatever_the_owner_has_built()
    {
        using var host = new LoopHarness();
        var built = new OahuScopeOwner();
        built.Build(_ => new object());
        built.Dispose();
        var building = new OahuScopeOwner();
        Exception? nested = null;

        Assert.Throws<ObjectDisposedException>(() => built.Build(_ => new object()));
        Assert.Throws<ObjectDisposedException>(() => building.Build(_ =>
        {
            building.Dispose();
            nested = Record.Exception(() => building.Build(_ => new object()));
            return new object();
        }));

        Assert.IsType<ObjectDisposedException>(nested);
    }

    [Fact]
    public void A_factory_that_closes_the_scope_and_returns_null_throws_ObjectDisposedException()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();

        Assert.Throws<ObjectDisposedException>(() => owner.Build<object>(_ =>
        {
            owner.Dispose();
            return null!;
        }));
    }

    // Build lets go of what the close disposed also when the view model's disposal throws.
    [Fact]
    public void A_view_model_whose_disposal_throws_after_a_close_in_the_factory_leaves_the_scope_keeping_nothing()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var broke = new FormatException();

        var thrown = Record.Exception(() => owner.Build(_ =>
        {
            owner.Dispose();
            return new Cleanup(() => throw broke);
        }));

        Assert.Same(broke, thrown);
        Assert.False(owner.Scope.KeepsDisposed);
    }

    [Fact]
    public void A_closed_scope_keeps_no_reference_to_its_view_model()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        var model = BuildWeakly(owner);

        owner.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(model.IsAlive);
        GC.KeepAlive(owner);
    }

    [Fact]
    public void Two_failures_leave_as_one_AggregateException_that_says_the_scope_failed_to_close()
    {
        using var host = new LoopHarness();
        var owner = new OahuScopeOwner();
        owner.Scope.Add(new Cleanup(() => throw new FormatException("Older.")));
        owner.Scope.Add(new Cleanup(() => throw new FormatException("Newer.")));

        var thrown = Assert.Throws<AggregateException>(owner.Dispose);

        Assert.StartsWith("Closing the scope failed.", thrown.Message, StringComparison.Ordinal);
    }

    // Not inlined, so that no local of the test keeps the view model.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference BuildWeakly(OahuScopeOwner owner) => new(owner.Build(_ => new Cleanup(() => { })));

    private static OahuMount Child(List<string> log, string name, long id) =>
        new Exporter(log).CreateOwnedScreen(new Provider(), _ => log.Add(name + " native"))
            .RegisterMount(_ => id, _ => { });

    private sealed class Cleanup(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    // A view model that adds itself to its scope as it is constructed.
    private sealed class SelfAdding : IDisposable
    {
        private readonly Action _disposing;

        public SelfAdding(OahuScope scope, Action disposing)
        {
            _disposing = disposing;
            scope.Add(this);
        }

        public void Dispose() => _disposing();
    }

    // A view model that adds a resource as it is constructed.
    private sealed class Built : IDisposable
    {
        private readonly List<string> _log;

        public Built(OahuScope scope, List<string> log)
        {
            _log = log;
            scope.Add(new Cleanup(() => log.Add("during")));
        }

        public void Dispose() => _log.Add("view model");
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
