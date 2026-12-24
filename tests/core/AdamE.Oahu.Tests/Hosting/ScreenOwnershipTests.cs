using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

public sealed class ScreenOwnershipTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void All_steps_run_once_and_failures_reach_the_host_together(bool nativeFails, bool cancelFails, bool ownedFails)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var native = new InvalidOperationException("native");
        var cancel = new InvalidOperationException("cancel");
        var owned = new InvalidOperationException("owned");
        var provider = new Provider();
        var exporter = new Exporter();
        exporter.UnsubscribeAction = () => log.Add("unsubscribe");
        exporter.CancelAction = () =>
        {
            log.Add("cancel");
            if (cancelFails)
                throw cancel;
        };
        host.Failures.Reporting = _ => log.Add("reported");
        OahuScreen<Provider>? screen = null;
        screen = exporter.CreateOwnedScreen(provider, handle =>
        {
            Assert.Same(provider, handle);
            log.Add("native");
            screen!.Dispose();
            if (nativeFails)
                throw native;
        }, new Cleanup(() =>
        {
            log.Add("owned");
            screen!.Dispose();
            if (ownedFails)
                throw owned;
        }));
        Assert.Same(provider, screen.Handle);
        exporter.Subscribe(0);
        exporter.Run(1, []);
        Assert.False(exporter.Pending.Task.IsCompleted);

        screen.Dispose();
        screen.Dispose();

        Assert.Throws<ObjectDisposedException>(() => screen.Handle);
        Assert.Equal(0, exporter.SubscribedCount);
        Assert.True(exporter.Pending.Task.IsCanceled);
        List<Exception> expected = [];
        if (nativeFails) expected.Add(native);
        if (cancelFails) expected.Add(cancel);
        if (ownedFails) expected.Add(owned);
        if (expected.Count > 0)
        {
            var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
            Assert.Equal(expected, report.InnerExceptions);
            Assert.Equal(["native", "unsubscribe", "cancel", "owned", "reported"], log);
        }
        else
        {
            Assert.Empty(host.Failures.Failures);
            Assert.Equal(["native", "unsubscribe", "cancel", "owned"], log);
        }
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("running")]
    [InlineData("dispose during call")]
    [InlineData("dispose after post")]
    [InlineData("fault during call")]
    [InlineData("worker fault after post")]
    public void A_deferred_close_runs_on_a_later_UI_pass_even_if_ordinary_work_is_dropped(string end)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var exporter = new Exporter();
        var fault = new Exception("fatal");
        var thread = Environment.CurrentManagedThreadId;
        var screen = exporter.CreateOwnedScreen(new Provider(), _ =>
        {
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            log.Add("close");
        });
        exporter.Action = () =>
        {
            screen.Dispose();
            screen.Dispose();
            if (end == "dispose during call")
                host.Loop.Dispose();
            if (end == "fault during call")
                host.Loop.RaiseFault(fault);
            host.Dispatcher.RunPosted();
            log.Add("method returns");
        };
        exporter.Run(0, []);
        Assert.Equal(["method returns"], log);
        host.Loop.Post(() => log.Add("ordinary"));
        if (end == "dispose after post")
            host.Loop.Dispose();
        if (end == "worker fault after post")
            OtherThread.Run(() => host.Loop.RaiseFault(fault));

        host.Dispatcher.RunPosted();
        // After shutdown, Dispose can finish a close the dispatcher missed.
        Assert.Contains("close", log);
        screen.Dispose();

        string[] expected = end == "running" ? ["method returns", "close", "ordinary"] : ["method returns", "close"];
        Assert.Equal(expected, log);
        if (end.Contains("fault", StringComparison.Ordinal))
            Assert.Same(fault, Assert.Single(host.Sink.Faults));
        else
            Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_native_close_that_pumps_delivery_cannot_send_to_its_closing_screen(bool deferred)
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        var other = new RecordingObserver<int>();
        using var subscription = exporter.State.Subscribe(other);
        var provider = new Provider();
        var received = 0;
        var screen = exporter.CreateOwnedScreen(provider, _ =>
        {
            host.Dispatcher.RunPosted();
            Assert.Equal([0, 1], other.Values);
            Assert.Equal(1, exporter.SubscribedCount);
        });
        provider.OnReceive = () =>
        {
            received++;
            Assert.Same(provider, screen.Handle);
        };
        exporter.Subscribe(1);
        Assert.Equal(1, received);

        if (deferred)
        {
            exporter.Action = screen.Dispose;
            exporter.Run(0, []);
        }
        exporter.State.Set(1);
        if (deferred)
            host.Dispatcher.RunNext();
        else
            screen.Dispose();

        Assert.Equal(1, received);
        Assert.Equal(0, exporter.SubscribedCount);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_close_reached_in_another_native_call_waits_until_that_call_returns()
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        var count = 0;
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => count++);
        exporter.Action = screen.Dispose;
        exporter.Run(0, []);
        exporter.Action = host.Dispatcher.RunPosted;
        exporter.Run(0, []);
        Assert.Equal(0, count);

        host.Dispatcher.RunPosted();
        Assert.Equal(1, count);
    }

    [Fact]
    public void A_close_reached_by_posted_work_waits_for_the_turn_to_end()
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        var log = new List<string>();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("closed"));
        host.Loop.Post(() =>
        {
            host.Dispatcher.RunNext();
            log.Add("work returned");
        });
        exporter.Action = screen.Dispose;
        exporter.Run(0, []);

        host.Dispatcher.RunNext();
        Assert.Equal(["work returned"], log);
        Assert.Equal(1, host.Dispatcher.PostedCount);

        host.Dispatcher.RunPosted();
        Assert.Equal(["work returned", "closed"], log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shutdown_can_finish_an_accepted_close_if_the_dispatcher_has_stopped_pumping(bool retryThroughExporter)
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        var count = 0;
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => count++);
        exporter.Action = screen.Dispose;
        exporter.Run(0, []);
        Assert.True(host.Dispatcher.PostedCount > 0);

        host.Loop.Dispose();
        if (retryThroughExporter)
            exporter.Dispose();
        else
            screen.Dispose();
        Assert.Equal(1, count);

        host.Dispatcher.RunPosted();
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(PostMode.Refuses)]
    [InlineData(PostMode.Throws)]
    [InlineData(PostMode.RunsInline)]
    internal void A_host_can_finish_a_refused_close_after_the_native_call(PostMode mode)
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        var count = 0;
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => count++);
        exporter.Action = screen.Dispose;
        host.Dispatcher.Mode = mode;
        exporter.Run(0, []);
        Assert.Equal(0, count);
        Assert.False(host.Loop.TakesWork);

        screen.Dispose();
        screen.Dispose();
        Assert.Equal(1, count);
        Assert.Equal(mode == PostMode.RunsInline ? 1 : 0, host.Sink.Faults.Count);
    }

    [Fact]
    public void A_stream_teardown_fault_keeps_its_fatal_identity_and_remaining_cleanup_runs()
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        var fault = new Exception("broken unsubscribe");
        var failure = new Exception("native close");
        var cleaned = false;
        exporter.UnsubscribeAction = () => throw fault;
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => throw failure, new Cleanup(() => cleaned = true));
        exporter.Subscribe(0);

        screen.Dispose();

        Assert.True(cleaned);
        Assert.Same(fault, Assert.Single(host.Sink.Faults));
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(failure, Assert.Single(report.InnerExceptions));
    }

    [Fact]
    public void The_thread_check_precedes_validation_of_the_close_callback()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter();

        var error = OtherThread.Catch(() => exporter.CreateOwnedScreen(new Provider(), null!));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(fault.Message, Assert.IsType<OahuFaultException>(error).Message);
    }

    [Fact]
    public void A_cancellation_callbacks_aggregate_is_one_failure_inside_the_cleanup_report()
    {
        using var host = new LoopHarness();
        var failure = new AggregateException(new InvalidOperationException(), new FormatException());
        var exporter = new Exporter { CancelAction = () => throw failure };
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => { });
        exporter.Run(1, []);

        screen.Dispose();

        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(failure, Assert.Single(report.InnerExceptions));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_sink_that_throws_while_reporting_teardown_failures_raises_a_fault()
    {
        using var host = new LoopHarness();
        var cleanup = new Exception("native cleanup");
        var sink = new Exception("failure sink");
        host.Failures.Reporting = _ => throw sink;
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => throw cleanup);

        screen.Dispose();

        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(cleanup, Assert.Single(report.InnerExceptions));
        Assert.Same(sink, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void A_worker_cannot_claim_or_perform_the_close()
    {
        using var host = new LoopHarness();
        var count = 0;
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => count++);
        OtherThread.Run(screen.Dispose);
        Assert.Equal(0, count);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        screen.Dispose();
        Assert.Equal(1, count);
    }

    [Fact]
    public void A_failed_creation_leaves_resources_with_the_caller()
    {
        using var host = new LoopHarness();
        using var exporter = new Exporter();
        var log = new List<string>();
        var resource = new Cleanup(() => log.Add("owned"));
        var provider = new Provider();
        Assert.Throws<ArgumentNullException>(() => exporter.CreateOwnedScreen(provider, null!, resource));
        Assert.Throws<InvalidOperationException>(() => exporter.CreateOwnedScreen(new Provider(2), _ => log.Add("stale"), resource));
        Assert.Throws<InvalidOperationException>(() => exporter.CreateOwnedScreen(provider, _ => log.Add("refused"), resource));
        Assert.Empty(log);

        // The refused exporter cannot be used for a screen again. The resource can go with a new one.
        using var fresh = new Exporter();
        fresh.CreateOwnedScreen(provider, _ => log.Add("current"), resource).Dispose();
        Assert.Equal(["current", "owned"], log);
    }

    [Fact]
    public void Only_one_controller_can_be_created_even_if_the_factory_reenters()
    {
        using var host = new LoopHarness();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => { });
        var releases = 0;
        var controller = new Cleanup(() => releases++);
        Assert.Throws<ArgumentNullException>(() => screen.CreateContainer<object>(null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() => screen.CreateContainer(_ => controller, null!));

        var result = screen.CreateContainer(_ =>
        {
            Assert.Throws<InvalidOperationException>(() => screen.CreateContainer(_ => new object(), _ => { }));
            return controller;
        }, controllerToRelease => controllerToRelease.Dispose());

        Assert.Same(controller, result);
        Assert.Throws<InvalidOperationException>(() => screen.CreateContainer(_ => new object(), _ => { }));
        screen.Dispose();
        Assert.Equal(0, releases);
        Assert.Throws<ObjectDisposedException>(() => screen.CreateContainer(_ => new object(), _ => { }));
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("null")]
    [InlineData("shutdown")]
    public void Failed_container_creation_closes_the_screen_and_preserves_the_creation_error(string cause)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var original = new FormatException();
        var cleanup = new Exception("native close");
        var release = new Exception("controller release");
        var exporter = new Exporter { UnsubscribeAction = () => log.Add("unsubscribe") };
        var screen = exporter.CreateOwnedScreen(new Provider(), _ =>
        {
            log.Add("native");
            throw cleanup;
        }, new Cleanup(() => log.Add("owned")));
        exporter.Subscribe(0);

        var error = Record.Exception(() => screen.CreateContainer<object>(_ =>
        {
            if (cause == "throw")
                throw original;
            if (cause == "null")
                return null!;
            host.Loop.Dispose();
            return new object();
        }, _ =>
        {
            log.Add("release");
            throw release;
        }));

        if (cause == "throw")
            Assert.Same(original, error);
        else if (cause == "null")
            Assert.Equal("The platform returned a null container.", Assert.IsType<InvalidOperationException>(error).Message);
        else
            Assert.IsType<InvalidOperationException>(error);
        string[] expectedSteps = cause == "shutdown"
            ? ["release", "native", "unsubscribe", "owned"]
            : ["native", "unsubscribe", "owned"];
        Assert.Equal(expectedSteps, log);
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Exception[] expectedFailures = cause == "shutdown" ? [release, cleanup] : [cleanup];
        Assert.Equal(expectedFailures, report.InnerExceptions);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_close_in_the_creation_drain_releases_the_unreturned_controllers_subscription()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var platformState = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        var exporter = new Exporter();
        var provider = new Provider();
        var screen = exporter.CreateOwnedScreen(provider, _ => log.Add("native"));
        exporter.Subscribe(1);
        provider.OnReceive = () =>
        {
            log.Add("delivery");
            screen.Dispose();
        };

        Assert.Throws<ObjectDisposedException>(() => screen.CreateContainer(_ =>
        {
            var controller = new { Subscription = platformState.Subscribe(observer) };
            exporter.State.Set(1);
            log.Add("factory returns");
            return controller;
        }, controller =>
        {
            log.Add("release");
            controller.Subscription.Dispose();
        }));

        Assert.Equal(["factory returns", "delivery"], log);
        Assert.Equal([0], observer.Values);
        host.Dispatcher.RunPosted();
        Assert.Equal(["factory returns", "delivery", "release", "native"], log);
        platformState.Set(1);
        host.Dispatcher.RunPosted();
        Assert.Equal([0], observer.Values);
        screen.Dispose();
        Assert.Equal(["factory returns", "delivery", "release", "native"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_close_during_controller_creation_waits_for_a_later_pass_and_prevents_presentation()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("native"));

        Assert.Throws<ObjectDisposedException>(() => screen.CreateContainer(_ =>
        {
            screen.Dispose();
            host.Dispatcher.RunPosted();
            return new Cleanup(() => log.Add("release"));
        }, controller => controller.Dispose()));

        Assert.Empty(log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["release", "native"], log);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_creation_inside_another_native_call_closes_in_a_later_pass(bool closeAfterReturn)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var outer = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("outer native"));
        var inner = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("inner native"));
        var original = new FormatException();

        var result = outer.CreateContainer(_ =>
        {
            var error = Record.Exception(() => inner.CreateContainer(_ =>
            {
                if (!closeAfterReturn)
                    throw original;
                inner.Dispose();
                return new Cleanup(() => log.Add("release"));
            }, controller => controller.Dispose()));
            if (closeAfterReturn)
                Assert.IsType<ObjectDisposedException>(error);
            else
                Assert.Same(original, error);
            Assert.Empty(log);
            return new object();
        }, _ => log.Add("outer release"));

        Assert.NotNull(result);
        Assert.Empty(log);
        host.Dispatcher.RunPosted();
        string[] expected = closeAfterReturn ? ["release", "inner native"] : ["inner native"];
        Assert.Equal(expected, log);
        inner.Dispose();
        outer.Dispose();
        Assert.Equal([.. expected, "outer native"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_nested_creation_that_ends_the_loop_closes_in_a_later_pass()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var outer = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("outer native"));
        var inner = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("inner native"));

        Assert.Throws<InvalidOperationException>(() => outer.CreateContainer(_ =>
        {
            Assert.Throws<InvalidOperationException>(() => inner.CreateContainer(_ =>
            {
                host.Loop.Dispose();
                return new Cleanup(() => log.Add("release"));
            }, controller => controller.Dispose()));
            return new object();
        }, _ => log.Add("outer release")));

        Assert.Equal(["outer release", "outer native"], log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["outer release", "outer native", "release", "inner native"], log);
        inner.Dispose();
        Assert.Equal(4, log.Count);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_close_and_a_loop_end_during_creation_report_the_close()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("native"));

        Assert.Throws<ObjectDisposedException>(() => screen.CreateContainer(_ =>
        {
            screen.Dispose();
            host.Loop.Dispose();
            return new Cleanup(() => log.Add("release"));
        }, controller => controller.Dispose()));

        Assert.Equal(["release", "native"], log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_container_cannot_be_created_after_the_loop_ends_and_the_screen_stays_with_the_host()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("native"));
        host.Loop.Dispose();

        Assert.Throws<InvalidOperationException>(() => screen.CreateContainer(_ =>
        {
            log.Add("factory");
            return new object();
        }, _ => log.Add("release")));

        Assert.Empty(log);
        screen.Dispose();
        Assert.Equal(["native"], log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_worker_cannot_construct_a_platform_controller()
    {
        using var host = new LoopHarness();
        using var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => { });
        var called = false;
        var error = OtherThread.Catch(() => screen.CreateContainer(_ =>
        {
            called = true;
            return new object();
        }, _ => { }));

        Assert.False(called);
        Assert.IsType<OahuFaultException>(error);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_mount_and_a_container_cannot_claim_the_same_screen(bool mountFirst)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("close"));
        void CheckClaim()
        {
            Assert.Throws<InvalidOperationException>(() => screen.RegisterMount(_ => 1, _ => { }));
            Assert.Throws<InvalidOperationException>(() => screen.CreateContainer(_ => new object(), _ => { }));
        }

        if (mountFirst)
            Assert.Equal(71, screen.RegisterMount(_ => { CheckClaim(); return 71; }, id => log.Add($"remove {id}")).Id);
        else
            screen.CreateContainer(_ => { CheckClaim(); return new object(); }, _ => log.Add("release"));
        CheckClaim();
        screen.Dispose();
        screen.Dispose();

        string[] expected = mountFirst ? ["remove 71", "close"] : ["close"];
        Assert.Equal(expected, log);
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [InlineData("registered")]
    [InlineData("close during registration")]
    [InlineData("shutdown during registration")]
    [InlineData("registration throws")]
    [InlineData("zero ID")]
    [InlineData("negative ID")]
    public void Mount_cleanup_preserves_registration_errors_and_attempts_every_step_in_order(string scenario)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var registration = new FormatException();
        var removal = new InvalidOperationException();
        var native = new Exception();
        var exporter = new Exporter { UnsubscribeAction = () => log.Add("unsubscribe") };
        var screen = exporter.CreateOwnedScreen(new Provider(), _ =>
        {
            log.Add("native");
            throw native;
        }, new Cleanup(() => log.Add("owned")));
        exporter.Subscribe(0);

        var error = Record.Exception(() =>
        {
            var mount = screen.RegisterMount(_ =>
            {
                if (scenario == "registration throws") throw registration;
                if (scenario == "zero ID") return 0;
                if (scenario == "negative ID") return long.MinValue;
                if (scenario == "close during registration") screen.Dispose();
                if (scenario == "shutdown during registration") host.Loop.Dispose();
                return 9;
            }, key =>
            {
                log.Add($"remove {key}");
                throw removal;
            });
            Assert.Equal(9, mount.Id);
        });

        if (scenario == "close during registration")
        {
            Assert.IsType<ObjectDisposedException>(error);
            Assert.Empty(log);
            host.Dispatcher.RunPosted();
        }
        else if (scenario == "registration throws") Assert.Same(registration, error);
        else if (scenario == "registered") Assert.Null(error);
        else if (scenario.EndsWith(" ID", StringComparison.Ordinal))
            Assert.Equal("The native registry returned a mount ID that is not positive.", Assert.IsType<InvalidOperationException>(error).Message);
        else Assert.IsType<InvalidOperationException>(error);
        screen.Dispose();
        screen.Dispose();
        bool receivedId = scenario is not ("registration throws" or "zero ID" or "negative ID");
        string[] steps = receivedId ? ["remove 9", "native", "unsubscribe", "owned"] : ["native", "unsubscribe", "owned"];
        Exception[] failures = receivedId ? [removal, native] : [native];
        Assert.Equal(steps, log);
        Assert.Equal(failures, Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures)).InnerExceptions);
        Assert.Empty(host.Sink.Faults);
    }

    // Before the registry has issued an ID there is nothing to remove at the request: the registry still resolves the
    // ID it is issuing, and the close removes it once registration has returned.
    [Theory]
    [InlineData("owner")]
    [InlineData("exporter")]
    public void A_close_requested_during_registration_removes_the_ID_when_the_close_runs(string closer)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var registry = new Dictionary<long, Provider>();
        string Lookup() => registry.ContainsKey(9) ? "lookup 9 found" : "lookup 9 none";
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("native"), new Cleanup(() => log.Add("owned")));
        Action close = closer == "owner" ? screen.Dispose : exporter.Dispose;

        var error = Record.Exception(() => screen.RegisterMount(handle =>
        {
            registry.Add(9, handle);
            close();
            log.Add(Lookup());
            return 9;
        }, id =>
        {
            log.Add($"remove {id}");
            registry.Remove(id);
        }));
        log.Add(Lookup());

        Assert.IsType<ObjectDisposedException>(error);
        Assert.Equal(["lookup 9 found", "lookup 9 found"], log);
        host.Dispatcher.RunPosted();
        log.Add(Lookup());
        Assert.Equal(["lookup 9 found", "lookup 9 found", "remove 9", "native", "owned", "lookup 9 none"], log);
        screen.Dispose();
        Assert.Equal(6, log.Count);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The change waiting is made after the screen was created, so only the presentation could deliver it early. What
    // changes as the platform presents the screen waits behind it.
    [Theory]
    [InlineData("mount")]
    [InlineData("container")]
    public void A_presentation_with_a_change_waiting_delivers_nothing_before_the_next_turn(string presentation)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var earlier = new StateSource<int>(0);
        using var subscription = earlier.Subscribe(new RecordingObserver<int>(then: value => log.Add($"earlier {value}")));
        var exporter = new Exporter();
        var provider = new Provider();
        var screen = exporter.CreateOwnedScreen(provider, _ => { });
        exporter.Subscribe(1);
        provider.OnReceive = () => log.Add($"screen {provider.Values[^1]}");
        log.Clear();

        earlier.Set(1);
        if (presentation == "mount")
        {
            screen.RegisterMount(_ =>
            {
                exporter.State.Set(2);
                return 9;
            }, _ => { });
        }
        else
        {
            screen.CreateContainer(_ =>
            {
                exporter.State.Set(2);
                return new object();
            }, _ => { });
        }

        Assert.Empty(log);
        host.Dispatcher.RunPosted();
        Assert.Equal(["earlier 1", "screen 2"], log);
        screen.Dispose();
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // A close requested in the drain that ends presentation, inside the native call, removes a mount at once. A
    // container's unreturned controller is still released when the close runs, just before the native close.
    [Theory]
    [InlineData("mount")]
    [InlineData("container")]
    public void A_close_in_the_presentation_drain_removes_a_mount_at_once_and_releases_a_container_on_the_pass(
        string presentation)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var exporter = new Exporter();
        var provider = new Provider();
        var screen = exporter.CreateOwnedScreen(provider, _ => log.Add("native"));
        exporter.Subscribe(1);
        provider.OnReceive = () =>
        {
            log.Add("delivery");
            screen.Dispose();
        };
        Action present = presentation == "mount"
            ? () => screen.RegisterMount(_ =>
            {
                exporter.State.Set(1);
                return 9;
            }, id => log.Add($"remove {id}"))
            : () => screen.CreateContainer(_ =>
            {
                exporter.State.Set(1);
                return new object();
            }, _ => log.Add("release"));

        Assert.Throws<ObjectDisposedException>(present);

        string[] atReturn = presentation == "mount" ? ["delivery", "remove 9"] : ["delivery"];
        Assert.Equal(atReturn, log);
        host.Dispatcher.RunPosted();
        string[] closed = presentation == "mount" ? ["delivery", "remove 9", "native"] : ["delivery", "release", "native"];
        Assert.Equal(closed, log);
        screen.Dispose();
        Assert.Equal(closed, log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_worker_cannot_register_a_mount()
    {
        using var host = new LoopHarness();
        using var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => { });
        var registered = false;
        var error = OtherThread.Catch(() => screen.RegisterMount(_ =>
        {
            registered = true;
            return 1;
        }, _ => { }));
        Assert.False(registered);
        Assert.IsType<OahuFaultException>(error);
        Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disposing_an_owned_exporter_closes_the_native_screen_before_ending_its_streams(bool insideCall)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var exporter = new Exporter
        {
            UnsubscribeAction = () => log.Add("unsubscribe"),
            CancelAction = () => log.Add("cancel"),
        };
        var screen = exporter.CreateOwnedScreen(new Provider(), _ =>
        {
            exporter.Dispose();
            log.Add("native close returned");
        }, new Cleanup(() => log.Add("owned")));
        screen.RegisterMount(_ => 42, _ => log.Add("unregister"));
        exporter.Subscribe(0);
        exporter.Run(1, []);

        if (insideCall)
        {
            exporter.Action = exporter.Dispose;
            exporter.Run(0, []);
            screen.Dispose();
            // The mount is removed at the request; the rest of the close waits.
            Assert.Equal(["unregister"], log);
            Assert.False(exporter.Pending.Task.IsCompleted);
            host.Dispatcher.RunPosted();
        }
        else
        {
            exporter.Dispose();
        }

        Assert.Equal(["unregister", "native close returned", "unsubscribe", "cancel", "owned"], log);
        Assert.True(exporter.Pending.Task.IsCanceled);
        screen.Dispose();
        exporter.Dispose();
        Assert.Equal(5, log.Count);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disposal_before_ownership_transfers_closes_only_the_unreturned_handle(bool disposeInDrain)
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        var handle = new object();
        var state = new StateSource<int>(0);
        using var subscription = state.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 1)
                exporter.Dispose();
        }));
        var provider = new TestScreenProvider(() => 1, _ =>
        {
            if (disposeInDrain)
                state.Set(1);
            else
                exporter.Dispose();
            return handle;
        });
        var closed = new List<object>();
        var resourceDisposals = 0;
        var resource = new Cleanup(() => resourceDisposals++);
        var closeFailure = new FormatException();

        Assert.Throws<ObjectDisposedException>(() => exporter.CreateOwnedScreen(provider, result =>
        {
            closed.Add(result);
            exporter.Dispose();
            throw closeFailure;
        }, resource));

        exporter.Dispose();
        host.Dispatcher.RunPosted();
        Assert.Same(handle, Assert.Single(closed));
        Assert.Equal(0, resourceDisposals);
        resource.Dispose();
        Assert.Equal(1, resourceDisposals);
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(closeFailure, Assert.Single(report.InnerExceptions));
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_nested_failed_transfer_can_close_on_a_later_pass_or_at_shutdown(bool shutdown)
    {
        using var host = new LoopHarness();
        using var parent = new Exporter();
        var child = new Exporter();
        var provider = new TestScreenProvider(() => 1, exporter =>
        {
            exporter.Dispose();
            return new object();
        });
        var closed = 0;
        parent.Action = () =>
        {
            Assert.Throws<ObjectDisposedException>(() => child.CreateOwnedScreen(provider, _ => closed++));
            host.Dispatcher.RunPosted();
            Assert.Equal(0, closed);
        };

        parent.Run(0, []);
        Assert.Equal(0, closed);
        if (shutdown)
        {
            host.Loop.Dispose();
            child.Dispose();
            Assert.Equal(1, closed);
        }
        host.Dispatcher.RunPosted();
        Assert.Equal(1, closed);
        child.Dispose();
        Assert.Equal(1, closed);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_failed_ownership_transfer_leaves_direct_exporter_disposal_synchronous()
    {
        using var host = new LoopHarness();
        var exporter = new Exporter();
        // A refused contract check ends the exporter's use for a screen, so the transfer that fails here is refused
        // before the check.
        Assert.Throws<ArgumentNullException>(() => exporter.CreateOwnedScreen(new Provider(), null!));
        exporter.CreateScreen(new Provider());
        exporter.Run(1, []);
        exporter.Action = () =>
        {
            exporter.Dispose();
            Assert.True(exporter.Pending.Task.IsCanceled);
        };
        exporter.Run(0, []);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The first screen's owned resource presents the next screen: a fresh exporter, its owned screen, a mount, and the
    // stream the native screen subscribes to.
    [Theory]
    [InlineData("owner")]
    [InlineData("exporter")]
    [InlineData("owner inside a member")]
    [InlineData("exporter inside a member")]
    [InlineData("owner inside a message")]
    public void A_screen_presented_from_the_owned_resource_after_teardown_receives_its_state(string close)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var next = new NextScreen(log);
        var exporter = new Exporter { UnsubscribeAction = () => log.Add("first unsubscribe") };
        var provider = new Provider();
        var screen = exporter.CreateOwnedScreen(provider, _ => log.Add("first native"), new Cleanup(() =>
        {
            log.Add("first owned");
            next.Present();
            log.Add("first owned returns");
        }));
        screen.RegisterMount(_ => 1, id => log.Add($"first unregister {id}"));
        exporter.Subscribe(0);
        exporter.Subscribe(1);
        Action dispose = close.StartsWith("owner", StringComparison.Ordinal) ? screen.Dispose : exporter.Dispose;

        if (close.EndsWith("member", StringComparison.Ordinal))
        {
            exporter.Action = dispose;
            exporter.Run(0, []);
        }
        else if (close.EndsWith("message", StringComparison.Ordinal))
        {
            provider.OnReceive = dispose;
            exporter.State.Set(1);
            host.Dispatcher.RunNext();
        }
        else
        {
            dispose();
        }

        string[] teardown =
        [
            "first unregister 1", "first native", "first unsubscribe", "first owned", "next presented",
            "first owned returns",
        ];
        if (close.Contains("inside", StringComparison.Ordinal))
        {
            // The mount is removed at the request. The rest of the close waits for a later dispatcher pass, where the
            // owned resource runs outside any native call.
            Assert.Equal(["first unregister 1"], log);
            host.Dispatcher.RunNext();
        }
        Assert.Equal(teardown, log);
        // The replay reached the new sink during its Subscribe, and the change made during registration was drained
        // before RegisterMount returned: both before the owned resource returned.
        Assert.Equal([0, 1], next.ValuesWhenPresented);

        next.Exporter!.State.Set(5);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 1, 5], next.Provider.Values);

        screen.Dispose();
        exporter.Dispose();
        Assert.Equal(teardown, log);
        next.Screen!.Dispose();
        Assert.Equal([.. teardown, "next unregister 2", "next native"], log);
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_failure_after_the_owned_resource_presents_the_next_screen_reaches_the_sink_and_spares_that_screen()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var next = new NextScreen(log);
        var failure = new FormatException();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => log.Add("first native"), new Cleanup(() =>
        {
            next.Present();
            throw failure;
        }));

        screen.Dispose();

        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(failure, Assert.Single(report.InnerExceptions));
        Assert.Equal([0, 1], next.ValuesWhenPresented);
        next.Exporter!.State.Set(5);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 1, 5], next.Provider.Values);
        next.Screen!.Dispose();
        Assert.Equal(["first native", "next presented", "next unregister 2", "next native"], log);
        Assert.Single(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    // The deferred close never ran on a pass while the loop took work, so creation inside the owned resource is
    // refused. The refusal leaves the owned resource and reaches the failure sink, not the caller of Dispose.
    [Theory]
    [InlineData("loop disposed, host disposes")]
    [InlineData("loop disposed, accepted pass runs")]
    [InlineData("post refused, host disposes")]
    public void A_screen_cannot_be_presented_from_the_owned_resource_once_the_loop_has_ended(string end)
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var next = new NextScreen(log);
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => log.Add("first native"), new Cleanup(() =>
        {
            log.Add("first owned");
            next.Present();
        }));
        exporter.Action = screen.Dispose;
        if (end.StartsWith("post refused", StringComparison.Ordinal))
            host.Dispatcher.Mode = PostMode.Refuses;
        exporter.Run(0, []);
        Assert.Empty(log);
        if (end.StartsWith("loop disposed", StringComparison.Ordinal))
            host.Loop.Dispose();
        Assert.False(host.Loop.TakesWork);

        var thrown = Record.Exception(end.EndsWith("pass runs", StringComparison.Ordinal)
            ? host.Dispatcher.RunPosted
            : screen.Dispose);

        Assert.Null(thrown);
        Assert.Equal(["first native", "first owned"], log);
        var error = Assert.IsType<InvalidOperationException>(next.Error);
        var report = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(error, Assert.Single(report.InnerExceptions));
        if (end.StartsWith("loop disposed", StringComparison.Ordinal))
        {
            // The disposed loop is no longer the thread's loop, so the next exporter cannot even be constructed.
            Assert.Null(next.Exporter);
            Assert.StartsWith("An exporter must be created on a thread that has an Oahu loop", error.Message, StringComparison.Ordinal);
        }
        else
        {
            // A stopped loop is still the thread's loop: the exporter is built and the screen creation refused.
            Assert.NotNull(next.Exporter);
            Assert.Null(next.Screen);
            Assert.Equal("A screen cannot be created after the exporter's loop has ended.", error.Message);
            next.Exporter.Dispose();
        }
        screen.Dispose();
        Assert.Equal(["first native", "first owned"], log);
        Assert.Empty(host.Sink.Faults);
    }

    private sealed class NextScreen(List<string> log)
    {
        public Provider Provider { get; } = new();
        public Exporter? Exporter { get; private set; }
        public OahuScreen<Provider>? Screen { get; private set; }
        public int[] ValuesWhenPresented { get; private set; } = [];
        public Exception? Error { get; private set; }

        public void Present()
        {
            try
            {
                Exporter = new Exporter();
                Screen = Exporter.CreateOwnedScreen(Provider, _ => log.Add("next native"));
                Exporter.Subscribe(1);
                // The view model changes as the mount registers. The outermost registration drains that change.
                Screen.RegisterMount(_ =>
                {
                    Exporter.State.Set(1);
                    return 2;
                }, id => log.Add($"next unregister {id}"));
                ValuesWhenPresented = [.. Provider.Values];
                log.Add("next presented");
            }
            catch (Exception error)
            {
                Error = error;
                throw;
            }
        }
    }

    private sealed class Cleanup(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class Provider(ulong hash = 1) : IOahuScreenProvider<Provider>, IOahuSink
    {
        public ulong ContractHash => hash;
        Provider IOahuScreenProvider<Provider>.CreateScreen(OahuExporter exporter)
        {
            exporter.Connect(this);
            return this;
        }
        public Action? OnReceive { get; set; }
        public List<int> Values { get; } = [];
        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            if (stream == 1)
            {
                var reader = new OahuReader(message);
                Values.Add(reader.ReadInt());
            }
            OnReceive?.Invoke();
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }

    private sealed class Exporter() : OahuExporter("Screen", 1)
    {
        public Action Action { get; set; } = () => { };
        public Action UnsubscribeAction { get; set; } = () => { };
        public TaskCompletionSource Pending { get; } = new();
        public Action CancelAction { get; set; } = () => { };
        public StateSource<int> State { get; } = new(0);
        protected override IDisposable OpenStream(int stream) => stream == 1
            ? Forward(stream, State, static (writer, value) => writer.WriteInt(value))
            : new Cleanup(UnsubscribeAction);
        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            if (member == 0)
                Call(argument, Action);
            else
                CallTask(argument, token =>
                {
                    token.Register(() =>
                    {
                        Pending.SetCanceled(token);
                        CancelAction();
                    });
                    return Pending.Task;
                });
        }
    }
}
