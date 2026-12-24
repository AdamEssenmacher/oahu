using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// Stand-in mounts and native calls: a view model that composes child screens is given the core's own mounts, with no
/// native screen behind them, and the test calls its code inside a native call, where a close waits for a later pass.
/// <see cref="OahuTestLoop.Finish"/> checks that every mount was closed.
/// </summary>
public sealed class OahuTestLoopMountTests
{
    // Mount.

    [Fact]
    public void Mount_returns_an_open_mount_with_a_positive_ID()
    {
        using var test = new OahuTestLoop();

        var mount = test.Mount<IChild>(new Child());

        Assert.Equal(OahuMountState.Open, mount.State);
        Assert.True(mount.Id > 0);
        mount.Dispose();
        test.Finish();
    }

    [Fact]
    public void Mount_IDs_are_positive_and_distinct_across_test_loops_on_parallel_threads()
    {
        const int Threads = 4;
        const int MountsEach = 50;
        using var start = new Barrier(Threads);
        var ids = new long[Threads][];
        var thrown = new Exception?[Threads];
        var threads = Enumerable.Range(0, Threads).Select(index => new Thread(() =>
        {
            try
            {
                using var test = new OahuTestLoop();
                start.SignalAndWait();
                var mounts = Enumerable.Range(0, MountsEach).Select(_ => test.Mount<IChild>(new Child())).ToList();
                ids[index] = [.. mounts.Select(mount => mount.Id)];
                mounts.ForEach(mount => mount.Dispose());
                test.Finish();
            }
            catch (Exception exception)
            {
                thrown[index] = exception;
            }
        })).ToList();

        threads.ForEach(thread => thread.Start());
        threads.ForEach(thread => thread.Join());

        Assert.All(thrown, Assert.Null);
        var all = ids.SelectMany(each => each).ToList();
        Assert.Equal(Threads * MountsEach, all.Distinct().Count());
        Assert.All(all, id => Assert.True(id > 0));
    }

    // The stand-in connects no sink: the test can connect its own, which a second sink could not. It opens no stream.
    [Fact]
    public void The_stand_in_screen_connects_no_sink_and_opens_no_stream()
    {
        using var test = new OahuTestLoop();
        var child = new Child();

        var mount = test.Mount<IChild>(child);

        Assert.Equal(0, child.OpenedStreams);
        test.Run(() => child.Exporter!.Connect(new Sink()));
        Assert.Null(test.Loop.GetFirstFault());
        mount.Dispose();
        Assert.Equal(0, child.OpenedStreams);
        test.Finish();
    }

    [Fact]
    public void Disposing_a_mount_outside_a_native_call_closes_it_at_once_and_disposes_owned_once_after_the_exporter()
    {
        using var test = new OahuTestLoop();
        var child = new Child();
        bool? exporterDisposedFirst = null;
        var owned = new Owned(() => exporterDisposedFirst = child.Token.IsCancellationRequested);
        var mount = test.Mount<IChild>(child, owned);
        test.Run(() => child.Exporter!.Run(Child.TakesToken, []));
        Assert.False(child.Token.IsCancellationRequested);

        mount.Dispose();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
        Assert.True(exporterDisposedFirst);
        mount.Dispose();
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void Mount_succeeds_inside_a_native_call()
    {
        using var test = new OahuTestLoop();
        OahuMount? mount = null;

        test.RunAsNativeCall(() => mount = test.Mount<IChild>(new Child()));

        Assert.Equal(OahuMountState.Open, mount!.State);
        mount.Dispose();
        test.Finish();
    }

    [Fact]
    public void Mount_succeeds_inside_a_delivery()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        OahuMount? mount = null;
        source.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                mount = test.Mount<IChild>(new Child());
        }));

        test.Run(() => source.Set(1));

        Assert.Equal(OahuMountState.Open, mount!.State);
        mount.Dispose();
        test.Finish();
    }

    [Fact]
    public void Mount_of_a_contract_with_no_registration_names_it_and_disposes_owned()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        var thrown = Assert.Throws<InvalidOperationException>(() => test.Mount<IUnregistered>(new Child(), owned));

        Assert.Equal($"No exporter is registered for contract '{typeof(IUnregistered)}'.", thrown.Message);
        Assert.Null(thrown.InnerException);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void An_owned_resource_that_throws_after_creation_failed_is_a_failure_and_the_creations_exception_leaves()
    {
        using var test = new OahuTestLoop();
        var broke = new ArgumentException("Owned broke.");

        var thrown = Record.Exception(() => test.Mount<IUnregistered>(new Child(), new Owned(() => throw broke)));

        Assert.Equal(
            $"No exporter is registered for contract '{typeof(IUnregistered)}'.",
            Assert.IsType<InvalidOperationException>(thrown).Message);
        var failure = Assert.Single(test.TakeFailures());
        Assert.Same(broke, failure.Exception);
        Assert.Equal(("Unregistered", null), (failure.ContractName, failure.MemberName));
        test.Finish();
    }

    // The type argument is inferred from the view model, so it is the class.
    [Fact]
    public void Mount_with_a_class_as_its_contract_names_the_class_and_says_to_pass_the_contract_interface()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        var thrown = Assert.Throws<InvalidOperationException>(() => test.Mount(new UnregisteredChild(), owned));

        var created = Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal($"No exporter is registered for contract '{typeof(UnregisteredChild)}'.", created.Message);
        Assert.Equal(
            created.Message + " If Mount inferred the view model's class, pass the contract interface as the type " +
            "argument, as in Mount<IContract>(viewModel).",
            thrown.Message);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void Mount_with_a_registered_class_as_its_contract_mounts_it()
    {
        using var test = new OahuTestLoop();

        var mount = test.Mount(new RegisteredClassChild());

        Assert.Equal(OahuMountState.Open, mount.State);
        mount.Dispose();
        test.Finish();
    }

    [Fact]
    public void Mount_on_another_thread_throws_and_raises_no_fault()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        var thrown = OnOtherThread(() => test.Mount<IChild>(new Child(), owned));

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal("Mount must be called on the thread that created the test loop.", thrown.Message);
        Assert.Null(test.Loop.GetFirstFault());
        Assert.Equal(0, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void Mount_after_the_end_throws_ObjectDisposedException()
    {
        using var test = new OahuTestLoop();
        test.Finish();
        var owned = new Owned();

        Assert.Throws<ObjectDisposedException>(() => test.Mount<IChild>(new Child(), owned));
        Assert.Equal(0, owned.Disposals);
    }

    [Fact]
    public void Mount_on_a_faulted_loop_throws_and_disposes_owned()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        OnOtherThread(() => source.Set(1));
        var owned = new Owned();

        Assert.Throws<InvalidOperationException>(() => test.Mount<IChild>(new Child(), owned));

        Assert.Equal(1, owned.Disposals);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    // A registration's own exception of another type than InvalidOperationException is not wrapped, even one that
    // derives from it.
    [Fact]
    public void Mount_of_a_class_whose_registration_throws_ObjectDisposedException_throws_it_as_itself()
    {
        using var test = new OahuTestLoop();

        var thrown = Assert.Throws<ObjectDisposedException>(() => test.Mount(new DisposedClassChild()));

        Assert.Same(DisposedClassChildRegistrationAttribute.Thrown, thrown);
        test.Finish();
    }

    // The core refuses every call into an exporter from code that reads a value, so Mount throws the fault there.
    [Fact]
    public void Mount_from_code_that_reads_a_value_throws_the_fault_disposes_owned_and_leaves_no_mount_open()
    {
        using var test = new OahuTestLoop();
        var parent = new Child();
        var parentMount = test.Mount<IChild>(parent);
        var owned = new Owned();
        Exception? refused = null;
        parent.Reading = () => refused = Record.Exception(() => test.Mount<IChild>(new Child(), owned));

        var thrown = Record.Exception(() => test.Run(() => parent.Exporter!.Run(Child.ReadsThroughCallback, [])));

        Assert.IsType<OahuFaultException>(refused);
        Assert.True(test.Loop.IsFirstFaultDiagnostic(Assert.IsType<OahuFaultException>(thrown)));
        Assert.Equal(1, owned.Disposals);
        parentMount.Dispose();
        test.Finish();
    }

    // Mount disposes the exporter it created when screen creation throws: a member it runs then is not called, and
    // records no failure.
    [Fact]
    public void Mount_on_a_faulted_loop_disposes_the_exporter_it_created()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        OnOtherThread(() => source.Set(1));
        var child = new Child();

        Assert.Throws<InvalidOperationException>(() => test.Mount<IChild>(child));
        child.Exporter!.Run(Child.Fails, []);

        Assert.Empty(test.TakeFailures());
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    // The drain that ends screen creation delivers a change whose observer faults the loop. Registration then refuses,
    // and Mount closes the screen it created, which disposes the exporter and then owned. No mount is left open.
    [Fact]
    public void Mount_whose_screen_creation_faults_the_loop_disposes_owned_and_leaves_nothing_open()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                throw new FormatException("The observer broke.");
        }));
        source.Set(1);
        var child = new Child();
        var owned = new Owned();

        Assert.Throws<InvalidOperationException>(() => test.Mount<IChild>(child, owned));

        Assert.Equal(1, owned.Disposals);
        child.Exporter!.Run(Child.Fails, []);
        Assert.Empty(test.TakeFailures());
        var fault = Assert.Throws<OahuFaultException>(test.Finish);
        Assert.IsType<FormatException>(fault.InnerException);
    }

    // The test loop issues mount IDs from long.MaxValue, so registration throws. Inside a native call the stand-in
    // screen's close waits for a later pass, and the fault the call's drain raises ends the test loop before it comes.
    [Fact]
    public void Mount_whose_registration_fails_inside_a_native_call_disposes_owned_when_a_fault_ends_the_test_loop()
    {
        using var test = new OahuTestLoop(long.MaxValue);
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>(value =>
        {
            if (value == 1)
                throw new FormatException("The observer broke.");
        }));
        var owned = new Owned();
        Exception? thrown = null;
        var disposalsInside = -1;

        var fault = Assert.Throws<OahuFaultException>(() => test.RunAsNativeCall(() =>
        {
            thrown = Record.Exception(() => test.Mount<IChild>(new Child(), owned));
            disposalsInside = owned.Disposals;
            source.Set(1);
        }));

        Assert.IsType<OverflowException>(thrown);
        Assert.Equal(0, disposalsInside);
        Assert.IsType<FormatException>(fault.InnerException);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
        Assert.Equal(1, owned.Disposals);
    }

    [Fact]
    public void Mount_of_a_null_view_model_throws_ArgumentNullException()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        var thrown = Assert.Throws<ArgumentNullException>(() => test.Mount<IChild>((IChild)null!, owned));

        Assert.Equal("viewModel", thrown.ParamName);
        Assert.Equal(0, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void An_owned_resource_that_throws_is_one_aggregate_failure()
    {
        using var test = new OahuTestLoop();
        var broke = new InvalidOperationException("Owned broke.");
        var mount = test.Mount<IChild>(new Child(), new Owned(() => throw broke));

        mount.Dispose();

        var taken = Assert.Single(test.TakeFailures());
        var failure = Assert.IsType<AggregateException>(taken.Exception);
        Assert.Same(broke, Assert.Single(failure.InnerExceptions));
        Assert.Equal(ChildExporter.ContractNativeName, taken.ContractName);
        Assert.Null(taken.MemberName);
        Assert.Equal(OahuMountState.Closed, mount.State);
        test.Finish();
    }

    // The observer watches a state unrelated to the mount, and must not run inside the code that changed the state.
    [Fact]
    public void Mount_outside_a_native_call_does_not_deliver_the_changes_its_caller_made_before_it()
    {
        using var test = new OahuTestLoop();
        var log = new List<string>();
        var state = new StateSource<int>(0);
        using var subscription = state.Subscribe(new Observer<int>(value => log.Add($"delivered {value}")));
        log.Clear();

        state.Set(1);
        log.Add("set returned");
        var mount = test.Mount<IChild>(new Child());
        log.Add("mount returned");
        test.RunPosted();

        Assert.Equal(["set returned", "mount returned", "delivered 1"], log);
        mount.Dispose();
        test.Finish();
    }

    // RunAsNativeCall.

    [Fact]
    public void A_close_requested_inside_a_native_call_runs_after_the_call_returns()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var mount = test.Mount<IChild>(new Child(), owned);
        OahuMountState? inside = null;
        var disposalsInside = -1;

        test.RunAsNativeCall(() =>
        {
            mount.Dispose();
            inside = mount.State;
            disposalsInside = owned.Disposals;
        });

        Assert.Equal(OahuMountState.Closing, inside);
        Assert.Equal(0, disposalsInside);
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void A_close_requested_in_a_native_call_inside_a_run_waits_for_the_run_to_run_the_queue()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var mount = test.Mount<IChild>(new Child(), owned);
        OahuMountState? afterTheCall = null;

        test.Run(() =>
        {
            test.RunAsNativeCall(mount.Dispose);
            afterTheCall = mount.State;
        });

        Assert.Equal(OahuMountState.Closing, afterTheCall);
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void A_nested_native_call_has_no_drain_of_its_own()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var observer = new Observer<int>();
        source.Subscribe(observer);
        int[] afterTheNestedCall = [];

        test.RunAsNativeCall(() =>
        {
            test.RunAsNativeCall(() => source.Set(1));
            afterTheNestedCall = [.. observer.Values];
        });

        Assert.Equal([0], afterTheNestedCall);
        Assert.Equal([0, 1], observer.Values);
        test.Finish();
    }

    [Fact]
    public void A_native_call_delivers_what_it_changed_before_posted_work_runs()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var order = new List<string>();
        source.Subscribe(new Observer<int>(value => order.Add("delivered " + value)));
        order.Clear();

        test.RunAsNativeCall(() =>
        {
            SynchronizationContext.Current!.Post(_ => order.Add("posted"), null);
            source.Set(1);
        });

        Assert.Equal(["delivered 1", "posted"], order);
        test.Finish();
    }

    [Fact]
    public void What_the_action_throws_is_thrown_as_itself_after_the_drain_keeps_the_queue_and_is_no_failure()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        var observer = new Observer<int>();
        source.Subscribe(observer);
        var broke = new FormatException("The action broke.");
        var posted = false;

        // A lambda that always throws converts to Func<Task> as well, and would bind to the overload that does not
        // compile: it is given as an Action.
        Action action = () =>
        {
            SynchronizationContext.Current!.Post(_ => posted = true, null);
            source.Set(1);
            throw broke;
        };
        var thrown = Record.Exception(() => test.RunAsNativeCall(action));

        Assert.Same(broke, thrown);
        Assert.Equal([0, 1], observer.Values);
        Assert.False(posted);
        Assert.Empty(test.TakeFailures());
        test.RunPosted();
        Assert.True(posted);
        test.Finish();
    }

    [Fact]
    public void An_await_inside_the_action_resumes_on_the_test_thread()
    {
        using var test = new OahuTestLoop();
        int? resumedOn = null;

        test.RunAsNativeCall(() =>
        {
            _ = Resume();
        });

        Assert.Equal(Environment.CurrentManagedThreadId, resumedOn);
        test.Finish();

        async Task Resume()
        {
            await Task.Yield();
            resumedOn = Environment.CurrentManagedThreadId;
        }
    }

    [Fact]
    public void A_nested_call_whose_exception_the_outer_action_catches_leaves_the_outer_call_as_it_was()
    {
        using var test = new OahuTestLoop();
        var inner = new FormatException("The nested action broke.");
        Exception? caught = null;
        var outerRanOn = false;

        test.RunAsNativeCall(() =>
        {
            caught = Record.Exception(() => test.RunAsNativeCall((Action)(() => throw inner)));
            outerRanOn = true;
        });

        Assert.Same(inner, caught);
        Assert.True(outerRanOn);
        test.Finish();
    }

    [Fact]
    public void An_outer_action_that_throws_after_a_nested_call_threw_throws_its_own_exception()
    {
        using var test = new OahuTestLoop();
        var inner = new FormatException("The nested action broke.");
        var outer = new ArgumentException("The outer action broke.");

        Action action = () =>
        {
            Assert.Same(inner, Record.Exception(() => test.RunAsNativeCall((Action)(() => throw inner))));
            throw outer;
        };
        var thrown = Record.Exception(() => test.RunAsNativeCall(action));

        Assert.Same(outer, thrown);
        test.Finish();
    }

    // A native call from code that reads a value is refused by the core: the action does not run, and the caller gets
    // the loop's first fault. Inside a run, the run then throws that fault.
    [Fact]
    public void A_native_call_the_core_refuses_inside_a_run_throws_the_first_fault_and_runs_no_action()
    {
        using var test = new OahuTestLoop();
        var child = new Child();
        var mount = test.Mount<IChild>(child);
        var ran = false;
        Exception? refused = null;
        child.Reading = () => refused = Record.Exception(() => test.RunAsNativeCall(() => ran = true));

        var thrown = Record.Exception(() => test.Run(() => child.Exporter!.Run(Child.ReadsThroughCallback, [])));

        Assert.False(ran);
        Assert.True(test.Loop.IsFirstFaultDiagnostic(Assert.IsType<OahuFaultException>(refused)));
        Assert.True(test.Loop.IsFirstFaultDiagnostic(Assert.IsType<OahuFaultException>(thrown)));
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        mount.Dispose();
        test.Finish();
    }

    // Outside a run the refused call is itself a run, so the first fault escaping it ends the test loop while the
    // exporter's call that read the value is still in progress. That call returns on the disposed loop.
    [Fact]
    public void A_native_call_the_core_refuses_outside_a_run_ends_the_test_loop_inside_the_exporters_call()
    {
        using var test = new OahuTestLoop();
        var child = new Child();
        var mount = test.Mount<IChild>(child);
        var ran = false;
        Exception? refused = null;
        child.Reading = () => refused = Record.Exception(() => test.RunAsNativeCall(() => ran = true));

        child.Exporter!.Run(Child.ReadsThroughCallback, []);

        Assert.False(ran);
        Assert.True(test.Loop.IsFirstFaultDiagnostic(Assert.IsType<OahuFaultException>(refused)));
        Assert.True(child.ReadMethodRan);
        Assert.Throws<ObjectDisposedException>(test.RunPosted);
        using (var next = new OahuTestLoop())
            next.Finish();
        mount.Dispose();
        test.Finish();
    }

    // Reached only by reflection or with the compile error suppressed.
    [Fact]
    public void The_overload_an_async_action_binds_to_throws_NotSupportedException_with_the_compile_errors_text()
    {
        using var test = new OahuTestLoop();
        var overload = typeof(OahuTestLoop).GetMethod(nameof(OahuTestLoop.RunAsNativeCall), [typeof(Func<Task>)])!;
        var ran = false;

        var thrown = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            overload.Invoke(test, [(Func<Task>)(() =>
            {
                ran = true;
                return Task.CompletedTask;
            })]));

        var unsupported = Assert.IsType<NotSupportedException>(thrown.InnerException);
        const string Expected =
            "RunAsNativeCall takes a synchronous Action, and this argument converts to Func<Task>: it is async, " +
            "returns a Task, never returns, or is null. Cast a synchronous lambda to Action; give async code to " +
            "Run(Func<Task>) and call RunAsNativeCall inside it.";
        Assert.Equal(Expected, unsupported.Message);
        var obsolete = Assert.Single(overload.GetCustomAttributes(typeof(ObsoleteAttribute), inherit: false));
        Assert.Equal(Expected, ((ObsoleteAttribute)obsolete).Message);
        Assert.True(((ObsoleteAttribute)obsolete).IsError);
        Assert.False(ran);
        test.Finish();
    }

    [Fact]
    public void A_run_inside_a_native_call_throws()
    {
        using var test = new OahuTestLoop();

        Assert.Throws<InvalidOperationException>(() => test.RunAsNativeCall(test.RunPosted));
        Assert.Throws<InvalidOperationException>(() => test.RunAsNativeCall(() => test.Run(() => { })));

        test.Finish();
    }

    [Fact]
    public void A_native_call_on_another_thread_throws_and_raises_no_fault()
    {
        using var test = new OahuTestLoop();
        var ran = false;

        var thrown = OnOtherThread(() => test.RunAsNativeCall(() => ran = true));

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal("A native call must be called on the thread that created the test loop.", thrown.Message);
        Assert.False(ran);
        Assert.Null(test.Loop.GetFirstFault());
        test.Finish();
    }

    [Fact]
    public void A_native_call_after_the_end_throws_ObjectDisposedException()
    {
        using var test = new OahuTestLoop();
        test.Finish();
        var ran = false;

        Assert.Throws<ObjectDisposedException>(() => test.RunAsNativeCall(() => ran = true));
        Assert.False(ran);
    }

    [Fact]
    public void A_native_call_of_a_null_action_throws_ArgumentNullException()
    {
        using var test = new OahuTestLoop();

        var thrown = Assert.Throws<ArgumentNullException>(() => test.RunAsNativeCall((Action)null!));

        Assert.Equal("action", thrown.ParamName);
        test.Finish();
    }

    // A native call made from a method the core is running, outside a run, is nested in the core's call: the close it
    // requests and the work it queues wait for that call to end and for a later run.
    [Fact]
    public void A_native_call_from_a_method_the_core_runs_outside_a_run_leaves_its_close_for_a_later_run()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var mount = test.Mount<IChild>(new Child(), owned);
        var caller = new Child();
        var callerMount = test.Mount<IChild>(caller);
        OahuMountState? afterTheNativeCall = null;
        caller.Calling = () =>
        {
            test.RunAsNativeCall(mount.Dispose);
            afterTheNativeCall = mount.State;
        };

        caller.Exporter!.Run(Child.CallsBack, []);

        Assert.Equal(OahuMountState.Closing, afterTheNativeCall);
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Equal(0, owned.Disposals);
        test.RunPosted();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
        callerMount.Dispose();
        test.Finish();
    }

    // Work posted to the synchronization context, and the delivery turn the loop posts, run in the native call's own
    // run before it returns, even nested in a core call: only what the core holds for that call waits.
    [Fact]
    public void A_native_call_from_a_method_the_core_runs_outside_a_run_runs_what_it_posted_to_the_context()
    {
        using var test = new OahuTestLoop();
        var caller = new Child();
        var callerMount = test.Mount<IChild>(caller);
        var source = new StateSource<int>(0);
        var observer = new Observer<int>();
        source.Subscribe(observer);
        var posted = false;
        bool? postedOnReturn = null;
        int[] deliveredOnReturn = [];
        caller.Calling = () =>
        {
            test.RunAsNativeCall(() =>
            {
                SynchronizationContext.Current!.Post(_ => posted = true, null);
                source.Set(1);
            });
            postedOnReturn = posted;
            deliveredOnReturn = [.. observer.Values];
        };

        caller.Exporter!.Run(Child.CallsBack, []);

        // The delivery turn the loop posted for the change is posted work too, and ran in that run.
        Assert.True(postedOnReturn);
        Assert.Equal([0, 1], deliveredOnReturn);
        Assert.Equal([0, 1], observer.Values);
        callerMount.Dispose();
        test.Finish();
    }

    // A bare loop the test creates after disposing Loop directly is the thread's loop now.
    [Fact]
    public void Mount_after_a_bare_loop_replaced_the_test_loops_loop_throws_and_binds_nothing_to_it()
    {
        using var test = new OahuTestLoop();
        test.Loop.Dispose();
        var host = new BareHost();
        using var bare = new OahuLoop(host, host, host);
        var child = new Child();
        var owned = new Owned();

        var thrown = Assert.Throws<ObjectDisposedException>(() => test.Mount<IChild>(child, owned));

        Assert.Equal(NotInForceMessage, thrown.Message);
        Assert.Null(child.Exporter);
        Assert.Equal(0, owned.Disposals);
        Assert.Equal(0, host.Posts);
        Assert.Empty(host.Failures);
    }

    [Fact]
    public void A_native_call_after_a_bare_loop_replaced_the_test_loops_loop_throws_and_runs_no_action()
    {
        using var test = new OahuTestLoop();
        test.Loop.Dispose();
        var host = new BareHost();
        using var bare = new OahuLoop(host, host, host);
        var ran = false;

        var thrown = Assert.Throws<ObjectDisposedException>(() => test.RunAsNativeCall(() => ran = true));

        Assert.Equal(NotInForceMessage, thrown.Message);
        Assert.False(ran);
        Assert.Equal(0, host.Posts);
        Assert.Empty(host.Failures);
    }

    // With no loop on the thread at all.
    [Fact]
    public void Mount_and_a_native_call_after_Loop_was_disposed_directly_throw()
    {
        using var test = new OahuTestLoop();
        test.Loop.Dispose();
        var ran = false;

        Assert.Equal(NotInForceMessage,
            Assert.Throws<ObjectDisposedException>(() => test.RunAsNativeCall(() => ran = true)).Message);
        Assert.Equal(NotInForceMessage,
            Assert.Throws<ObjectDisposedException>(() => test.Mount<IChild>(new Child())).Message);
        Assert.False(ran);
    }

    // The check that refuses a stale test loop asks nothing of the thread's other loop, even from that loop's value
    // code, where any call into an exporter is a fault.
    [Theory]
    [InlineData("RunAsNativeCall")]
    [InlineData("Mount")]
    public void A_stale_test_loop_called_from_a_replacement_loops_value_code_touches_nothing_of_that_loop(string call)
    {
        using var stale = new OahuTestLoop();
        stale.Loop.Dispose();
        var host = new BareHost();
        using var replacement = new OahuLoop(host, host, host);
        var child = new Child();
        using var exporter = new ChildExporter(child);
        // What a call with a reader that calls nothing asks of the dispatcher, once the first call has passed.
        exporter.Run(Child.ReadsThroughCallback, []);
        var before = host.Asked;
        exporter.Run(Child.ReadsThroughCallback, []);
        var perCall = host.Asked - before;
        var ran = false;
        Exception? refused = null;
        child.Reading = () => refused = Record.Exception(() =>
        {
            if (call == "RunAsNativeCall")
                stale.RunAsNativeCall(() => ran = true);
            else
                stale.Mount<IChild>(new Child());
        });

        var asked = host.Asked;
        exporter.Run(Child.ReadsThroughCallback, []);

        Assert.Empty(host.Failures);
        Assert.Null(replacement.GetFirstFault());
        Assert.Equal(0, host.Posts);
        Assert.Equal(perCall, host.Asked - asked);
        Assert.False(ran);
        Assert.Equal(NotInForceMessage, Assert.IsType<ObjectDisposedException>(refused).Message);
    }

    // A test loop whose Loop was disposed directly, and whose thread then got another test loop, is superseded.
    [Fact]
    public void Mount_on_a_superseded_test_loop_throws_and_binds_nothing_to_the_new_loop()
    {
        using var first = new OahuTestLoop();
        first.Loop.Dispose();
        using var second = new OahuTestLoop();
        var child = new Child();
        var owned = new Owned();

        var thrown = Assert.Throws<ObjectDisposedException>(() => first.Mount<IChild>(child, owned));

        Assert.Equal(SupersededMessage, thrown.Message);
        Assert.Null(child.Exporter);
        Assert.Equal(0, owned.Disposals);
        second.Finish();
    }

    [Fact]
    public void A_native_call_on_a_superseded_test_loop_throws_and_runs_no_action()
    {
        using var first = new OahuTestLoop();
        first.Loop.Dispose();
        using var second = new OahuTestLoop();
        var mount = second.Mount<IChild>(new Child());

        var thrown = Assert.Throws<ObjectDisposedException>(() => first.RunAsNativeCall(mount.Dispose));

        Assert.Equal(SupersededMessage, thrown.Message);
        Assert.Equal(OahuMountState.Open, mount.State);
        mount.Dispose();
        second.Finish();
    }

    // Finish and Dispose.

    [Fact]
    public void Finish_throws_for_a_mount_still_open_and_names_its_contract()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var mount = test.Mount<IChild>(new Child(), owned);

        var thrown = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.Equal(
            "The test loop finished with 1 mount(s) still open, of contract(s) " + ChildExporter.ContractNativeName +
            ": nothing requested their close. A view model closes the child mounts it holds.",
            thrown.Message);
        Assert.Equal(OahuMountState.Open, mount.State);
        Assert.Equal(0, owned.Disposals);

        // After the end, the mount still closes at once.
        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
    }

    [Fact]
    public void Finish_passes_when_every_mount_was_closed()
    {
        using var test = new OahuTestLoop();
        var first = test.Mount<IChild>(new Child());
        var second = test.Mount<IChild>(new Child());

        first.Dispose();
        test.RunAsNativeCall(second.Dispose);

        test.Finish();
    }

    [Fact]
    public void Finish_reports_the_queued_close_of_a_mount_left_closing_as_work_never_run()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var mount = test.Mount<IChild>(new Child(), owned);
        LeaveClosing(test, mount);

        var thrown = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.Contains("never run", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Equal(0, owned.Disposals);
    }

    // Each case leaves what the later checks find as well, and Finish throws the first in order.
    [Theory]
    [InlineData("fault")]
    [InlineData("failure")]
    [InlineData("work")]
    [InlineData("mount")]
    public void Finish_checks_the_fault_the_failures_the_work_then_the_mounts(string first)
    {
        using var test = new OahuTestLoop();
        var child = new Child();
        test.Mount<IChild>(child);
        if (first is "fault" or "failure")
            test.RunAsNativeCall(() => child.Exporter!.Run(Child.Fails, []));
        if (first is "fault" or "failure" or "work")
            ContextOf(test).Post(_ => { }, null);
        if (first is "fault")
        {
            var source = new StateSource<int>(0);
            source.Subscribe(new Observer<int>());
            OnOtherThread(() => source.Set(1));
        }

        var thrown = Record.Exception(test.Finish);

        switch (first)
        {
            case "fault":
                Assert.IsType<OahuFaultException>(thrown);
                break;
            case "failure":
                Assert.Contains("failure(s) the test never took", thrown!.Message, StringComparison.Ordinal);
                break;
            case "work":
                Assert.Contains("never run", thrown!.Message, StringComparison.Ordinal);
                break;
            default:
                Assert.Contains("mount(s) still open", thrown!.Message, StringComparison.Ordinal);
                break;
        }
    }

    [Fact]
    public void Dispose_closes_no_mount_and_disposes_no_owned_resource()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var mount = test.Mount<IChild>(new Child(), owned);

        test.Dispose();

        Assert.Equal(OahuMountState.Open, mount.State);
        Assert.Equal(0, owned.Disposals);

        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
    }

    [Fact]
    public void A_mount_left_closing_at_the_end_closes_on_a_second_Dispose()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();
        var mount = test.Mount<IChild>(new Child(), owned);
        LeaveClosing(test, mount);

        test.Dispose();
        Assert.Equal(OahuMountState.Closing, mount.State);
        Assert.Equal(0, owned.Disposals);

        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(1, owned.Disposals);
        Assert.Empty(test.TakeFailures());
    }

    // A view model that holds its child's mount itself, with Child as the book and IChild as its contract.
    [Fact]
    public void Opening_a_book_closes_the_one_before()
    {
        using var test = new OahuTestLoop();
        var books = new List<OahuMount>();
        var shelf = new Shelf(book =>
        {
            var mount = test.Mount<IChild>(book);
            books.Add(mount);
            return mount;
        });

        test.RunAsNativeCall(() => shelf.Open(new Child()));
        var first = shelf.OpenBook.Current;
        test.RunAsNativeCall(() => shelf.Open(new Child()));

        Assert.NotEqual(first, shelf.OpenBook.Current);
        Assert.Equal([OahuMountState.Closed, OahuMountState.Open], books.Select(book => book.State));
        shelf.Dispose();
        test.Finish();
    }

    private const string SupersededMessage = NotInForceMessage;

    private const string NotInForceMessage =
        "The test loop's loop was disposed directly. Mount, Open and RunAsNativeCall are refused, as they would reach the " +
        "thread's other loop, if it has one.";

    /// <summary>
    /// Requests the mount's close inside a native call whose action throws, so the run leaves the queued close in place.
    /// </summary>
    private static void LeaveClosing(OahuTestLoop test, OahuMount mount)
    {
        var stop = new FormatException("Stop before the queue runs.");
        Action action = () =>
        {
            mount.Dispose();
            throw stop;
        };
        var thrown = Record.Exception(() => test.RunAsNativeCall(action));
        Assert.Same(stop, thrown);
        Assert.Equal(OahuMountState.Closing, mount.State);
    }

    /// <summary>The context a run of <paramref name="test"/> installs, which posts to the test loop.</summary>
    private static SynchronizationContext ContextOf(OahuTestLoop test)
    {
        SynchronizationContext? context = null;
        test.Run(() => context = SynchronizationContext.Current);
        return context!;
    }

    /// <summary>Runs <paramref name="action"/> on a new thread, waits for it, and returns what it threw, if anything.</summary>
    private static Exception? OnOtherThread(Action action)
    {
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
        });
        thread.Start();
        thread.Join();
        return thrown;
    }

    /// <summary>A view model that holds its child's mount itself and closes it as it is disposed.</summary>
    private sealed class Shelf(Func<Child, OahuMount> mountBook) : IDisposable
    {
        private OahuMount? _book;

        public StateSource<long> OpenBook { get; } = new(0);

        public void Open(Child book)
        {
            _book?.Dispose();
            _book = mountBook(book);
            OpenBook.Set(_book.Id);
        }

        public void Dispose() => _book?.Dispose();
    }

    /// <summary>The host of a bare loop: it records what its loop posts and reports.</summary>
    private sealed class BareHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
    {
        private readonly Thread _thread = Thread.CurrentThread;

        public int Posts { get; private set; }

        public int Asked { get; private set; }

        public List<Exception> Failures { get; } = [];

        public bool IsOnThread
        {
            get
            {
                Asked++;
                return ReferenceEquals(Thread.CurrentThread, _thread);
            }
        }

        public bool TryPost(Action action)
        {
            Posts++;
            return true;
        }

        public void HandleFatalFault(Exception cause) => Failures.Add(cause);

        public void ReportFailure(OahuFailure failure) => Failures.Add(failure.Exception);
    }

    private sealed class Sink : IOahuSink
    {
        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }

    /// <summary>An observer that records each value, then does what the test gives it.</summary>
    private sealed class Observer<T>(Action<T>? then = null) : IObserver<T>
    {
        public List<T> Values { get; } = [];

        public void OnNext(T value)
        {
            Values.Add(value);
            then?.Invoke(value);
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}
