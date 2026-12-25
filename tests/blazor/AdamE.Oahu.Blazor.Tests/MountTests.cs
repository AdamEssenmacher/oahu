using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>
/// The three forms of <see cref="OahuScreens.Mount{TContract}(TContract)"/>, with no component that shows the mount.
/// </summary>
[Collection(ConsoleOutput.Collection)]
public sealed class MountTests : IDisposable
{
    private readonly List<string> _log = [];
    private readonly List<OahuFailure> _failures = [];
    private readonly List<OahuTraceEvent> _traced = [];
    private readonly ManualPump _pump = new();
    private readonly LoopInitializer _initializer;

    public MountTests() => _initializer = new LoopInitializer(isBrowser: true, isMultithreaded: false, _pump.CreateHost);

    private MountRegistry Mounts => _initializer.Mounts;

    public void Dispose() => _initializer.Loop?.Dispose();

    [Fact]
    public void A_mount_creates_the_loop_and_has_an_ID_of_its_own()
    {
        Assert.Null(_initializer.Loop);

        using var first = Mounts.Mount<IBookViewModel>(new Book("Emma"), null);
        using var second = Mounts.Mount<IBookViewModel>(new Book("Emma"), null);

        Assert.NotNull(_initializer.Loop);
        Assert.True(first.Id > 0);
        Assert.Equal(first.Id + 1, second.Id);
        Assert.Equal(OahuMountState.Open, first.State);
    }

    // JavaScript holds a whole number exactly up to 2^53, and an app can pass an ID through it.
    [Fact]
    public void An_ID_is_exact_as_a_JavaScript_number()
    {
        using var mount = Mounts.Mount<IBookViewModel>(new Book("Emma"), null);

        Assert.InRange(mount.Id, 1, (1L << 53) - 1);
    }

    [Fact]
    public void A_mount_is_an_open_screen_and_is_traced_with_its_ID()
    {
        Start();
        var mount = Mounts.Mount<IBookViewModel>(new Book("Emma"), null);

        var open = Assert.Single(_initializer.Loop!.OpenScreens);
        Assert.Equal(("BookViewModel", mount.Id, OahuScreenState.Open), (open.ContractName, open.MountId, open.State));

        mount.Dispose();

        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Empty(_initializer.Loop.OpenScreens);
        // The registry issues the ID after the screen has opened.
        Assert.Equal(
            [
                (OahuTraceKind.ScreenOpening, null),
                (OahuTraceKind.ScreenOpened, null),
                (OahuTraceKind.ScreenCloseRequested, mount.Id),
                (OahuTraceKind.ScreenClosed, mount.Id),
            ],
            _traced.Select(traced => (traced.Kind, traced.MountId)));
        Assert.All(_traced, static traced => Assert.Equal("BookViewModel", traced.ContractName));
    }

    [Fact]
    public void With_no_view_owned_is_disposed_last_inside_the_close()
    {
        Start();
        OahuMount? mount = null;
        var owned = new ActionResource(() =>
        {
            Assert.Equal(OahuMountState.Closed, mount!.State);
            Assert.Null(Mounts.Use<IBookViewModel>(mount.Id));
            _log.Add("owned");
        });
        mount = Mounts.Mount<IBookViewModel>(new Book("Emma"), owned);
        Assert.Empty(_log);

        mount.Dispose();
        mount.Dispose();

        Assert.Equal(["owned"], _log);
        Assert.Empty(_failures);
    }

    [Fact]
    public void With_no_view_what_owned_throws_is_in_the_cores_report()
    {
        Start();
        var thrown = new ArithmeticException();

        Mounts.Mount<IBookViewModel>(new Book("Emma"), new LoggedResource("owned", _log, thrown)).Dispose();

        AssertTeardownFailure(Assert.Single(_failures), thrown);
    }

    [Fact]
    public void The_factory_form_closes_the_scope_with_its_child_mounts()
    {
        Start();
        OahuMount? child = null;
        var mount = Mounts.Mount<ILibraryViewModel>(scope =>
        {
            scope.Add(new LoggedResource("first", _log));
            child = scope.Add(Mounts.Mount<IBookViewModel>(new Book("Emma"), new LoggedResource("book", _log)));
            scope.Add(new LoggedResource("last", _log));
            return new Library(scope, _ => throw new NotSupportedException());
        });
        Assert.Equal(OahuMountState.Open, child!.State);

        mount.Dispose();

        Assert.Equal(["disposed last", "disposed book", "disposed first"], _log);
        Assert.Equal(OahuMountState.Closed, child.State);
        Assert.Empty(_initializer.Loop!.OpenScreens);
    }

    [Fact]
    public void A_factory_that_throws_or_returns_null_closes_the_scope()
    {
        Start();
        var thrown = new ArithmeticException();
        var closing = new TimeZoneNotFoundException();

        Assert.Same(thrown, Assert.Throws<ArithmeticException>(() => Mounts.Mount<IBookViewModel>(scope =>
        {
            scope.Add(new LoggedResource("first", _log, closing));
            throw thrown;
        })));
        Assert.Throws<InvalidOperationException>(() => Mounts.Mount<IBookViewModel>(scope =>
        {
            scope.Add(new LoggedResource("second", _log));
            return null!;
        }));

        Assert.Equal(["disposed first", "disposed second"], _log);
        var failure = Assert.Single(_failures);
        Assert.Equal((closing, "BookViewModel", null), (failure.Exception, failure.ContractName, failure.MemberName));
        Assert.Empty(_initializer.Loop!.OpenScreens);
    }

    [Fact]
    public void A_contract_with_no_exporter_disposes_owned_and_says_what_to_do()
    {
        Start();
        var closing = new ArithmeticException();

        var thrown = Assert.Throws<InvalidOperationException>(
            () => Mounts.Mount<IWithoutExporter>(new WithoutExporter(), new LoggedResource("owned", _log, closing)));

        Assert.Contains("IWithoutExporter", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("[OahuContract]", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("AdamE.Oahu package", thrown.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal(["disposed owned"], _log);
        var failure = Assert.Single(_failures);
        Assert.Equal((closing, "WithoutExporter"), (failure.Exception, failure.ContractName));
    }

    // The trace handler throws as the screen opens, which is a fault. The loop has then ended before the registration,
    // which the core refuses without closing the screen, so Mount closes it.
    [Fact]
    public void A_registration_that_throws_closes_the_screen_and_disposes_owned()
    {
        using var console = new ConsoleOutput();
        var thrown = new ArithmeticException();
        _initializer.Start(new OahuHostOptions
        {
            OnTrace = traced =>
            {
                if (traced.Kind == OahuTraceKind.ScreenOpened)
                    throw thrown;
            },
        });

        Assert.Throws<InvalidOperationException>(
            () => Mounts.Mount<IBookViewModel>(new Book("Emma"), new LoggedResource("owned", _log)));

        Assert.Same(thrown, Assert.Single(_pump.Faults));
        Assert.Equal(["disposed owned"], _log);
        Assert.Empty(_initializer.Loop!.OpenScreens);
    }

    [Fact]
    public void If_the_loop_cannot_be_created_owned_is_disposed_and_what_it_throws_is_logged()
    {
        using var console = new ConsoleOutput();
        var desktop = new LoopInitializer(isBrowser: false, isMultithreaded: false, _pump.CreateHost);

        Assert.Throws<PlatformNotSupportedException>(() => desktop.Mounts.Mount<IBookViewModel>(
            new Book("Emma"), new LoggedResource("owned", _log, new ArithmeticException())));

        Assert.Equal(["disposed owned"], _log);
        Assert.Contains("BookViewModel", console.Out, StringComparison.Ordinal);
        Assert.Contains("System.ArithmeticException", console.Out, StringComparison.Ordinal);
    }

    // The app's own initializer creates no loop on desktop .NET, so the test lends it the loop of this one.
    [Fact]
    public void The_public_list_has_a_mount_from_its_opening_to_its_close()
    {
        Assert.Empty(OahuScreens.OpenScreens);
        Assert.Null(OahuScreens.Initializer.Loop);
        using var before = Mounts.Mount<IBookViewModel>(new Book("Emma"), null);
        SetLoop(OahuScreens.Initializer, _initializer.Loop);
        try
        {
            var mount = Mounts.Mount<ILibraryViewModel>(
                static scope => new Library(scope, static _ => throw new NotSupportedException()));

            var listed = OahuScreens.OpenScreens;
            Assert.Equal(
                [
                    (before.Id, "BookViewModel", OahuScreenState.Open),
                    (mount.Id, "LibraryViewModel", OahuScreenState.Open),
                ],
                listed.Select(static screen => (screen.MountId!.Value, screen.ContractName, screen.State)));

            mount.Dispose();

            Assert.Equal(before.Id, Assert.Single(OahuScreens.OpenScreens).MountId);
            // It was a copy.
            Assert.Equal(2, listed.Count);
        }
        finally
        {
            SetLoop(OahuScreens.Initializer, null);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Loop")]
    private static extern void SetLoop(LoopInitializer initializer, OahuLoop? loop);

    // On desktop .NET the app's own initializer throws, which shows that each form reaches it.
    [Fact]
    public void The_public_forms_check_their_arguments_and_use_the_apps_loop()
    {
        var owned = new LoggedResource("owned", _log);
        Assert.Throws<ArgumentNullException>(static () => OahuScreens.Mount<IBookViewModel>((IBookViewModel)null!));
        Assert.Throws<ArgumentNullException>(() => OahuScreens.Mount<IBookViewModel>(null!, owned));
        Assert.Throws<ArgumentNullException>(static () => OahuScreens.Mount<IBookViewModel>(new Book(""), null!));
        Assert.Throws<ArgumentNullException>(
            static () => OahuScreens.Mount<IBookViewModel>((Func<OahuScope, IBookViewModel>)null!));
        Assert.Empty(_log);

        Assert.Throws<PlatformNotSupportedException>(static () => OahuScreens.Mount<IBookViewModel>(new Book("")));
        Assert.Throws<PlatformNotSupportedException>(() => OahuScreens.Mount<IBookViewModel>(new Book(""), owned));
        Assert.Equal(["disposed owned"], _log);
        Assert.Throws<PlatformNotSupportedException>(() => OahuScreens.Mount<IBookViewModel>(_ =>
        {
            _log.Add("factory");
            return new Book("");
        }));
        Assert.Equal(["disposed owned"], _log);
    }

    // A component calls the view model's method directly, so its mount is an outermost creation of a screen. No observer
    // may run in the middle of the method.
    [Fact]
    public void A_mount_leaves_the_changes_made_before_it_to_the_next_turn()
    {
        Start();
        var state = new StateSource<int>(0);
        using var subscription = state.Subscribe(new LoggingObserver(_log));
        _log.Clear();

        state.Set(1);
        Assert.Empty(_log);
        using var mount = Mounts.Mount<IBookViewModel>(new Book("Emma"), null);
        Assert.Empty(_log);

        _pump.RunOne();

        Assert.Equal(["1"], _log);
    }

    private void Start() =>
        _initializer.Start(new OahuHostOptions { OnFailure = _failures.Add, OnTrace = _traced.Add });

    internal static void AssertTeardownFailure(OahuFailure failure, Exception thrown)
    {
        var report = Assert.IsType<AggregateException>(failure.Exception);
        Assert.StartsWith("Closing the hosted screen failed.", report.Message, StringComparison.Ordinal);
        Assert.Same(thrown, Assert.Single(report.InnerExceptions));
        Assert.Equal(("BookViewModel", null), (failure.ContractName, failure.MemberName));
    }

    private sealed class WithoutExporter : IWithoutExporter;

    private sealed class ActionResource(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private class LoggingObserver(List<string> log) : IObserver<int>
    {
        public void OnNext(int value) => log.Add(value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        public void OnError(Exception error) => throw error;

        public void OnCompleted()
        {
        }
    }
}
