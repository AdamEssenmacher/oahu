using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing.Tests;
using Xunit;

[assembly: ShelfRegistration]
[assembly: DisposableChildRegistration]

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// Mounts whose view model is built with a scope: the scope holds what the view model adds, and closes last when the
/// mount closes, or when creating the mount fails.
/// </summary>
public sealed class OahuTestLoopScopeTests
{
    [Fact]
    public void A_parent_built_by_the_factory_closes_its_child_mounts_and_resources_when_its_mount_is_disposed()
    {
        using var test = new OahuTestLoop();
        var children = new List<OahuMount>();
        var owned = new Owned();

        var parent = test.Mount<IChild>(scope =>
        {
            for (var index = 0; index < 3; index++)
                children.Add(scope.Add(test.Mount<IChild>(new Child())));
            scope.Add(owned);
            return new Child();
        });

        Assert.All(children, child => Assert.Equal(OahuMountState.Open, child.State));
        parent.Dispose();
        Assert.Equal(OahuMountState.Closed, parent.State);
        Assert.All(children, child => Assert.Equal(OahuMountState.Closed, child.State));
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    [Fact]
    public void A_factory_that_throws_at_the_third_of_four_child_mounts_closes_the_two_it_made_and_its_exception_leaves()
    {
        using var test = new OahuTestLoop();
        var children = new List<OahuMount>();
        var broke = new FormatException("The third child broke.");

        var thrown = Record.Exception(() => test.Mount<IChild>(scope =>
        {
            for (var index = 0; index < 4; index++)
            {
                if (index == 2)
                    throw broke;
                children.Add(scope.Add(test.Mount<IChild>(new Child())));
            }
            return new Child();
        }));

        Assert.Same(broke, thrown);
        Assert.Equal(2, children.Count);
        Assert.All(children, child => Assert.Equal(OahuMountState.Closed, child.State));
        test.Finish();
    }

    [Fact]
    public void A_factory_that_returns_null_throws_and_closes_the_scope()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        var thrown = Assert.Throws<InvalidOperationException>(() => test.Mount<IChild>(scope =>
        {
            scope.Add(owned);
            return null!;
        }));

        Assert.Equal("The factory returned no view model.", thrown.Message);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    // The null check comes before the thread check, as for the view model of the other overload.
    [Fact]
    public void A_null_factory_throws_ArgumentNullException_also_on_another_thread()
    {
        using var test = new OahuTestLoop();

        var here = Assert.Throws<ArgumentNullException>(() => test.Mount((Func<OahuScope, IChild>)null!));
        var elsewhere = OnOtherThread(() => test.Mount((Func<OahuScope, IChild>)null!));

        Assert.Equal("factory", here.ParamName);
        Assert.Equal("factory", Assert.IsType<ArgumentNullException>(elsewhere).ParamName);
        test.Finish();
    }

    [Fact]
    public void A_factory_mount_on_another_thread_throws_calls_no_factory_and_raises_no_fault()
    {
        using var test = new OahuTestLoop();
        var called = false;

        var thrown = OnOtherThread(() => test.Mount<IChild>(_ =>
        {
            called = true;
            return new Child();
        }));

        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal("Mount must be called on the thread that created the test loop.", thrown.Message);
        Assert.False(called);
        Assert.Null(test.Loop.GetFirstFault());
        test.Finish();
    }

    [Fact]
    public void A_factory_mount_after_the_end_throws_ObjectDisposedException_and_calls_no_factory()
    {
        using var test = new OahuTestLoop();
        test.Finish();
        var called = false;

        Assert.Throws<ObjectDisposedException>(() => test.Mount<IChild>(_ =>
        {
            called = true;
            return new Child();
        }));

        Assert.False(called);
    }

    [Fact]
    public void A_contract_with_no_registration_throws_after_the_factory_ran_and_closes_the_scope()
    {
        using var test = new OahuTestLoop();
        var owned = new Owned();

        var thrown = Assert.Throws<InvalidOperationException>(() => test.Mount<IUnregistered>(scope =>
        {
            scope.Add(owned);
            return new Child();
        }));

        Assert.Equal($"No exporter is registered for contract '{typeof(IUnregistered)}'.", thrown.Message);
        Assert.Equal(1, owned.Disposals);
        test.Finish();
    }

    // The scope disposes the view model first, before what it added while built.
    [Fact]
    public void A_disposable_view_model_the_factory_returns_is_disposed_once_first_when_its_mount_closes()
    {
        using var test = new OahuTestLoop();
        var log = new List<string>();
        OahuMount? child = null;
        DisposableChild? viewModel = null;

        var parent = test.Mount<IDisposableChild>(scope =>
        {
            child = scope.Add(test.Mount<IChild>(new Child()));
            scope.Add(new Owned(() => log.Add($"resource: child {child.State}")));
            return viewModel = new DisposableChild(() => log.Add($"view model: child {child.State}"));
        });

        Assert.Empty(log);
        parent.Dispose();
        Assert.Equal(["view model: child Open", "resource: child Open"], log);
        Assert.Equal(1, viewModel!.Disposals);
        Assert.Equal(OahuMountState.Closed, child!.State);
        test.Finish();
    }

    // A resource added after the mount was made is newer than the view model, and is still disposed after it.
    [Fact]
    public void A_disposable_view_model_is_disposed_before_a_resource_added_after_its_mount_was_made()
    {
        using var test = new OahuTestLoop();
        var log = new List<string>();
        OahuScope? held = null;

        var parent = test.Mount<IDisposableChild>(scope =>
        {
            held = scope;
            scope.Add(new Owned(() => log.Add("during")));
            return new DisposableChild(() => log.Add("view model"));
        });
        var later = held!.Add(test.Mount<IChild>(new Child()));
        held.Add(new Owned(() => log.Add($"later: child {later.State}")));

        parent.Dispose();

        Assert.Equal(["view model", "later: child Open", "during"], log);
        Assert.Equal(OahuMountState.Closed, later.State);
        test.Finish();
    }

    // A factory that disposes the test loop's Loop and makes another test loop on the thread is refused once it
    // returns, so its child's exporter never binds to the replacement's loop. Its scope closes, and the replacement
    // holds nothing of it.
    [Fact]
    public void A_factory_that_disposes_the_loop_and_makes_a_replacement_is_refused_and_its_scope_closes()
    {
        using var test = new OahuTestLoop();
        OahuTestLoop? replacement = null;
        var owned = new Owned();
        var child = new Child();

        // A replacement left on the thread would break the tests that run on it next.
        try
        {
            var thrown = Record.Exception(() => test.Mount<IChild>(scope =>
            {
                scope.Add(owned);
                test.Loop.Dispose();
                replacement = new OahuTestLoop();
                return child;
            }));

            Assert.Equal(
                "The test loop's loop was disposed directly. Mount, Open and RunAsNativeCall are refused, as they would " +
                "reach the thread's other loop, if it has one.",
                Assert.IsType<ObjectDisposedException>(thrown).Message);
            Assert.Null(child.Exporter);
            Assert.Equal(1, owned.Disposals);
            replacement!.Finish();
        }
        finally
        {
            replacement?.Dispose();
        }
    }

    // As above, for a factory that ends the test loop itself.
    [Fact]
    public void A_factory_that_disposes_the_test_loop_and_makes_a_replacement_is_refused_and_its_scope_closes()
    {
        var test = new OahuTestLoop();
        OahuTestLoop? replacement = null;
        var owned = new Owned();
        var child = new Child();

        // A replacement left on the thread would break the tests that run on it next.
        try
        {
            var thrown = Record.Exception(() => test.Mount<IChild>(scope =>
            {
                scope.Add(owned);
                test.Dispose();
                replacement = new OahuTestLoop();
                return child;
            }));

            Assert.StartsWith("The test loop is over.", Assert.IsType<ObjectDisposedException>(thrown).Message);
            Assert.Null(child.Exporter);
            Assert.Equal(1, owned.Disposals);
            replacement!.Finish();
        }
        finally
        {
            replacement?.Dispose();
        }
    }

    [Fact]
    public void A_disposable_view_model_is_disposed_with_its_scope_when_its_exporter_is_not_created()
    {
        using var test = new OahuTestLoop();
        var log = new List<string>();

        Assert.Throws<InvalidOperationException>(() => test.Mount<IUnregistered>(scope =>
        {
            scope.Add(new Owned(() => log.Add("resource")));
            return new DisposableChild(() => log.Add("view model"));
        }));

        Assert.Equal(["view model", "resource"], log);
        test.Finish();
    }

    // The loop has faulted, so it refuses to create the screen: the core never took the scope.
    [Fact]
    public void A_screen_the_core_refuses_to_create_closes_the_scope()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        OnOtherThread(() => source.Set(1));
        var owned = new Owned();

        Assert.Throws<InvalidOperationException>(() => test.Mount<IChild>(scope =>
        {
            scope.Add(owned);
            return new Child();
        }));

        Assert.Equal(1, owned.Disposals);
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    // A fault the loop has reported already that a scope's resource throws as the scope closes after the factory
    // threw is not a failure: the factory's exception leaves, and the test takes no failure.
    [Fact]
    public void A_scope_resource_that_throws_a_fault_the_loop_reported_after_the_factory_threw_is_no_failure()
    {
        using var test = new OahuTestLoop();
        var source = new StateSource<int>(0);
        source.Subscribe(new Observer<int>());
        var fault = Assert.IsType<OahuFaultException>(OnOtherThread(() => source.Set(1)));
        var factoryBroke = new FormatException("The factory broke.");

        var thrown = Record.Exception(() => test.Mount<IChild>(scope =>
        {
            scope.Add(new Owned(() => throw fault));
            throw factoryBroke;
        }));

        Assert.Same(factoryBroke, thrown);
        Assert.Empty(test.TakeFailures());
        Assert.Throws<OahuFaultException>(test.Finish);
    }

    // From code that reads a value the core refuses the exporter's creation after the factory ran, and the fault is
    // thrown. The scope is closed before it leaves.
    [Fact]
    public void A_factory_mount_from_code_that_reads_a_value_throws_the_fault_and_closes_the_scope()
    {
        using var test = new OahuTestLoop();
        var parent = new Child();
        var parentMount = test.Mount<IChild>(parent);
        var owned = new Owned();
        Exception? refused = null;
        parent.Reading = () => refused = Record.Exception(() => test.Mount<IChild>(scope =>
        {
            scope.Add(owned);
            return new Child();
        }));

        var thrown = Record.Exception(() => test.Run(() => parent.Exporter!.Run(Child.ReadsThroughCallback, [])));

        Assert.IsType<OahuFaultException>(refused);
        Assert.True(test.Loop.IsFirstFaultDiagnostic(Assert.IsType<OahuFaultException>(thrown)));
        Assert.Equal(1, owned.Disposals);
        parentMount.Dispose();
        test.Finish();
    }

    // Inside a native call a factory mount that succeeds closes its scope, newest first, when its mount's close runs
    // on the pass after another native call requested it.
    [Fact]
    public void A_factory_mount_made_and_closed_inside_native_calls_closes_its_scope_newest_first_on_the_pass()
    {
        using var test = new OahuTestLoop();
        var log = new List<string>();
        OahuMount? first = null;
        OahuMount? second = null;
        OahuMount? parent = null;
        test.RunAsNativeCall(() => parent = test.Mount<IChild>(scope =>
        {
            first = scope.Add(test.Mount<IChild>(new Child()));
            scope.Add(new Owned(() => log.Add($"older: {first!.State} {second!.State}")));
            second = scope.Add(test.Mount<IChild>(new Child()));
            scope.Add(new Owned(() => log.Add($"newer: {first!.State} {second!.State}")));
            return new Child();
        }));

        test.RunAsNativeCall(() =>
        {
            parent!.Dispose();
            log.Add($"requested: {parent.State}");
        });

        Assert.Equal(
            ["requested: Closing", "newer: Open Open", "older: Open Closed"],
            log);
        Assert.Equal(OahuMountState.Closed, first!.State);
        test.Finish();
    }

    // The message names the contract the exporter was created for, for a factory mount as for the other overload,
    // and for a class registered as its own contract. Finish closes neither mount, so neither scope is closed.
    [Fact]
    public void Finish_names_the_contract_of_a_factory_mount_left_open_and_closes_no_scope()
    {
        var test = new OahuTestLoop();
        var owned = new Owned();
        test.Mount<IChild>(scope =>
        {
            scope.Add(owned);
            return new Child();
        });
        test.Mount(_ => new RegisteredClassChild());

        var thrown = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.Contains(
            "2 mount(s) still open, of contract(s) " + ChildExporter.ContractNativeName +
            ", RegisteredClassChildViewModel:",
            thrown.Message);
        Assert.Equal(0, owned.Disposals);
    }

    // The drain that ends screen creation delivers a change whose observer faults the loop. Registration then refuses,
    // and the screen, which owns the scope, closes in teardown order, the scope last, before the exception leaves. What the scope throws then is one of the screen's teardown failures.
    [Fact]
    public void A_registration_that_fails_closes_the_scope_with_the_screen_and_reports_what_it_threw()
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
        var broke = new ArgumentException("The scope's resource broke.");
        var disposals = 0;

        Assert.Throws<InvalidOperationException>(() => test.Mount<IChild>(scope =>
        {
            scope.Add(new Owned(() =>
            {
                disposals++;
                throw broke;
            }));
            return child;
        }));

        Assert.Equal(1, disposals);
        var failure = Assert.IsType<AggregateException>(Assert.Single(test.TakeFailures()).Exception);
        Assert.Same(broke, Assert.Single(failure.InnerExceptions));
        Assert.IsType<FormatException>(Assert.Throws<OahuFaultException>(test.Finish).InnerException);
    }

    [Fact]
    public void A_scope_resource_that_throws_after_the_factory_threw_is_a_failure_and_the_factorys_exception_leaves()
    {
        using var test = new OahuTestLoop();
        var broke = new ArgumentException("The scope's resource broke.");
        var factoryBroke = new FormatException("The factory broke.");

        var thrown = Record.Exception(() => test.Mount<IChild>(scope =>
        {
            scope.Add(new Owned(() => throw broke));
            throw factoryBroke;
        }));

        Assert.Same(factoryBroke, thrown);
        var failure = Assert.Single(test.TakeFailures());
        Assert.Same(broke, failure.Exception);
        Assert.Equal(("Child", null), (failure.ContractName, failure.MemberName));
        test.Finish();
    }

    [Fact]
    public void Inside_a_native_call_a_failing_factory_leaves_its_child_mounts_closing_until_the_queued_work_runs()
    {
        using var test = new OahuTestLoop();
        var broke = new FormatException("The factory broke.");
        OahuMount? child = null;
        Exception? thrown = null;
        OahuMountState? inside = null;

        test.RunAsNativeCall(() =>
        {
            thrown = Record.Exception(() => test.Mount<IChild>(scope =>
            {
                child = scope.Add(test.Mount<IChild>(new Child()));
                throw broke;
            }));
            inside = child!.State;
        });

        Assert.Same(broke, thrown);
        Assert.Equal(OahuMountState.Closing, inside);
        Assert.Equal(OahuMountState.Closed, child!.State);
        test.Finish();
    }

    // The example in docs/loop.md, with Child as the book and IChild as its contract. The page's own code is compiled and
    // run by LoopPageTests, in AdamE.Oahu.Generated.Tests. The shelf retires a book early by disposing its mount, and its
    // scope forgets it.
    [Fact]
    public void Opening_a_book_closes_the_one_before()
    {
        using var test = new OahuTestLoop();
        var books = new List<OahuMount>();
        Shelf? shelf = null;
        var shelfMount = test.Mount<IShelf>(scope => shelf = new Shelf(scope, book =>
        {
            var mount = test.Mount<IChild>(book);
            books.Add(mount);
            return mount;
        }));

        test.RunAsNativeCall(() => shelf!.Open(new Child()));
        var first = shelf!.OpenBook.Current;
        test.RunAsNativeCall(() => shelf.Open(new Child()));

        Assert.NotEqual(first, shelf.OpenBook.Current);
        Assert.Equal([OahuMountState.Closed, OahuMountState.Open], books.Select(book => book.State));
        shelfMount.Dispose();
        Assert.Equal([OahuMountState.Closed, OahuMountState.Closed], books.Select(book => book.State));
        test.Finish();
    }

    [Fact]
    public void A_child_built_with_its_own_scope_inside_the_parents_factory_closes_its_children_with_the_parent()
    {
        using var test = new OahuTestLoop();
        var grandchildren = new List<OahuMount>();

        var parent = test.Mount<IChild>(scope =>
        {
            scope.Add(test.Mount<IChild>(inner =>
            {
                grandchildren.Add(inner.Add(test.Mount<IChild>(new Child())));
                grandchildren.Add(inner.Add(test.Mount<IChild>(new Child())));
                return new Child();
            }));
            return new Child();
        });

        parent.Dispose();
        Assert.All(grandchildren, grandchild => Assert.Equal(OahuMountState.Closed, grandchild.State));
        test.Finish();
    }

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

    /// <summary>An observer that does what the test gives it.</summary>
    private sealed class Observer<T>(Action<T>? then = null) : IObserver<T>
    {
        public void OnNext(T value) => then?.Invoke(value);

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}

/// <summary>The contract of the shelf in docs/loop.md, which a hand-written exporter is registered for.</summary>
internal interface IShelf;

/// <summary>The shelf of the example in docs/loop.md, with Child as its book.</summary>
internal sealed class Shelf(OahuScope scope, Func<Child, OahuMount> mountBook) : IShelf
{
    private OahuMount? _book;

    public StateSource<long> OpenBook { get; } = new(0);

    public void Open(Child book)
    {
        _book?.Dispose();
        _book = scope.Add(mountBook(book));
        OpenBook.Set(_book.Id);
    }
}

/// <summary>The hand-written exporter of <see cref="IShelf"/>, which exposes nothing.</summary>
internal sealed class ShelfExporter() : OahuExporter("ShelfViewModel", 0x5348454C46UL)
{
    protected override IDisposable? OpenStream(int stream) => null;

    protected override void CallMember(int member, ReadOnlySpan<byte> argument)
    {
    }
}

/// <summary>The registration <see cref="OahuExporter.Create{TContract}"/> finds for <see cref="IShelf"/>.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class ShelfRegistrationAttribute : OahuExporterRegistrationAttribute<IShelf>
{
    public override OahuExporter CreateExporter(IShelf viewModel) => new ShelfExporter();
}

/// <summary>The contract of a disposable child view model, which a hand-written exporter is registered for.</summary>
internal interface IDisposableChild;

/// <summary>A disposable child view model, which counts its disposals and runs what the test gives it.</summary>
internal sealed class DisposableChild(Action disposing) : IDisposableChild, IUnregistered, IDisposable
{
    public int Disposals { get; private set; }

    public void Dispose()
    {
        Disposals++;
        disposing();
    }
}

/// <summary>The hand-written exporter of <see cref="IDisposableChild"/>, which exposes nothing.</summary>
internal sealed class DisposableChildExporter() : OahuExporter("DisposableChildViewModel", 0x4449535043UL)
{
    protected override IDisposable? OpenStream(int stream) => null;

    protected override void CallMember(int member, ReadOnlySpan<byte> argument)
    {
    }
}

/// <summary>
/// The registration <see cref="OahuExporter.Create{TContract}"/> finds for <see cref="IDisposableChild"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class DisposableChildRegistrationAttribute : OahuExporterRegistrationAttribute<IDisposableChild>
{
    public override OahuExporter CreateExporter(IDisposableChild viewModel) => new DisposableChildExporter();
}
