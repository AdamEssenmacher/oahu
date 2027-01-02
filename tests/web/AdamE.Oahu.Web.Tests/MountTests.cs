using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Web.Tests;

/// <summary>
/// A mount, from <see cref="OahuScreens.Mount{TContract}(TContract)"/> to its close, and the port the page calls, with
/// a page the test plays.
/// </summary>
public sealed class MountTests : IDisposable
{
    private readonly List<string> _log;
    private readonly List<OahuFailure> _failures = [];
    private readonly List<OahuTraceEvent> _traced = [];
    private readonly List<string> _failFasts = [];
    private readonly ManualPump _pump = new();
    private readonly FakePage _page = new();
    private readonly LoopInitializer _initializer;

    public MountTests()
    {
        _log = _page.Log;
        _initializer = new LoopInitializer(
            isBrowser: true,
            isMultithreaded: false,
            _pump.CreateHost,
            _page,
            _failFasts.Add);
        _page.Port = _initializer.Screens;
        _initializer.Start(new OahuHostOptions { OnFailure = _failures.Add, OnTrace = _traced.Add });
    }

    private WebScreens Screens => _initializer.Screens;

    public void Dispose() => _initializer.Loop?.Dispose();

    [Fact]
    public void A_mount_opens_the_pages_model_with_its_replay()
    {
        using var mount = Screens.Mount<ICounterViewModel>(new Counter(), null);

        Assert.Equal(
            ["open 1 CounterViewModel", "subscribe 1 0", "receive 1 0 00", "opened 1", "register 1 as 1"], _log);
        Assert.Equal(1, mount.Id);
        Assert.Equal(OahuMountState.Open, mount.State);
        Assert.Equal(1, Screens.OpenCount);
    }

    [Fact]
    public void Each_screen_has_a_number_of_its_own()
    {
        using var first = Screens.Mount<ICounterViewModel>(new Counter(), null);
        first.Dispose();
        _log.Clear();

        using var second = Screens.Mount<ICounterViewModel>(new Counter(), null);

        Assert.Contains("open 2 CounterViewModel", _log);
        Assert.Equal(2, second.Id);
    }

    [Fact]
    public void A_call_from_the_page_delivers_its_change_before_it_returns()
    {
        using var mount = Screens.Mount<ICounterViewModel>(new Counter(), null);
        _log.Clear();

        Screens.Run(1, 0, []);

        Assert.Equal(["receive 1 0 02"], _log);
        Assert.Empty(_pump.Faults);
    }

    [Fact]
    public void A_change_made_in_csharp_reaches_the_page_in_a_later_drain()
    {
        var counter = new Counter();
        using var mount = Screens.Mount<ICounterViewModel>(counter, null);
        _log.Clear();

        counter.Increment();
        counter.Increment();

        Assert.Empty(_log);
        _pump.RunAll();
        Assert.Equal(["receive 1 0 04"], _log);
    }

    [Fact]
    public void An_awaited_call_is_completed_through_the_sink_once_its_task_ends()
    {
        var counter = new Counter();
        using var mount = Screens.Mount<ICounterViewModel>(counter, null);
        _log.Clear();

        Assert.False(Screens.RunAwaited(1, 1, 7, []));
        Assert.Empty(_log);
        counter.Waiting!.SetResult();
        _pump.RunAll();

        Assert.Equal(["complete 1 7"], _log);
    }

    [Fact]
    public void A_cancel_from_the_page_cancels_the_calls_token()
    {
        var counter = new Counter();
        using var mount = Screens.Mount<ICounterViewModel>(counter, null);
        Assert.False(Screens.RunAwaited(1, 1, 7, []));
        Assert.False(counter.Token.IsCancellationRequested);

        Screens.Cancel(1, 7);

        Assert.True(counter.Token.IsCancellationRequested);
    }

    [Fact]
    public void Disposing_the_mount_closes_in_the_teardown_order()
    {
        var counter = new Counter();
        var mount = Screens.Mount<ICounterViewModel>(counter, new LoggedResource("owned", _log));
        Assert.False(Screens.RunAwaited(1, 1, 7, []));
        _log.Clear();

        mount.Dispose();
        mount.Dispose();

        // The ID goes first, then the page's model, which unsubscribes inside its close, then what the mount owned.
        Assert.Equal(["unregister 1", "close 1", "closed 1", "disposed owned"], _log);
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(0, Screens.OpenCount);
        Assert.Empty(_initializer.Loop!.OpenScreens);
        // The exporter went after the page's model: the call that was running saw its token cancelled, and is never
        // completed.
        Assert.True(counter.Token.IsCancellationRequested);
        counter.Waiting!.SetResult();
        _pump.RunAll();
        Assert.DoesNotContain(_log, static line => line.StartsWith("complete", StringComparison.Ordinal));
        Assert.Empty(_failures);
        Assert.Empty(_pump.Faults);
    }

    [Fact]
    public void A_mount_is_an_open_screen_and_is_traced_with_its_ID()
    {
        var mount = Screens.Mount<ICounterViewModel>(new Counter(), null);

        var open = Assert.Single(_initializer.Loop!.OpenScreens);
        Assert.Equal(
            ("CounterViewModel", mount.Id, OahuScreenState.Open), (open.ContractName, open.MountId, open.State));

        mount.Dispose();

        Assert.Equal(
            [
                (OahuTraceKind.ScreenOpening, null),
                (OahuTraceKind.ScreenOpened, null),
                (OahuTraceKind.ScreenCloseRequested, mount.Id),
                (OahuTraceKind.ScreenClosed, mount.Id),
            ],
            _traced.Select(traced => (traced.Kind, traced.MountId)));
    }

    [Fact]
    public void A_closed_screens_port_takes_no_call()
    {
        Screens.Mount<ICounterViewModel>(new Counter(), null).Dispose();

        var thrown = Assert.Throws<InvalidOperationException>(() => Screens.Run(1, 0, []));

        Assert.Contains("screen 1, which is not open", thrown.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => Screens.Subscribe(1, 0));
        Assert.Throws<InvalidOperationException>(() => Screens.Unsubscribe(1, 0));
        Assert.Throws<InvalidOperationException>(() => Screens.RunAwaited(1, 1, 1, []));
        Assert.Throws<InvalidOperationException>(() => Screens.Cancel(1, 1));
        Assert.Throws<InvalidOperationException>(() => Screens.Connect(1));
        Assert.Throws<InvalidOperationException>(() => Screens.Run(99, 0, []));
        Assert.Empty(_pump.Faults);
        Assert.Empty(_failFasts);
    }

    [Fact]
    public void A_close_the_page_asks_for_is_the_mounts_close()
    {
        var mount = Screens.Mount<ICounterViewModel>(new Counter(), new LoggedResource("owned", _log));
        _log.Clear();

        Screens.RequestClose(1);
        Screens.RequestClose(1);
        Screens.RequestClose(99);

        Assert.Equal(["unregister 1", "close 1", "closed 1", "disposed owned"], _log);
        Assert.Equal(OahuMountState.Closed, mount.State);
    }

    [Fact]
    public void A_close_requested_inside_a_call_removes_the_ID_at_once_and_closes_in_a_later_drain()
    {
        var counter = new Counter();
        var mount = Screens.Mount<ICounterViewModel>(counter, null);
        counter.OnLeave = mount.Dispose;
        _log.Clear();

        Screens.Run(1, 2, []);

        Assert.Equal(["unregister 1"], _log);
        Assert.Equal(OahuMountState.Closing, mount.State);
        // Until the close runs the screen is live.
        Screens.Run(1, 0, []);
        Assert.Equal(["unregister 1", "receive 1 0 02"], _log);

        _pump.RunAll();

        Assert.Equal(["unregister 1", "receive 1 0 02", "close 1", "closed 1"], _log);
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Equal(0, Screens.OpenCount);
    }

    [Fact]
    public void A_fault_the_page_reports_reaches_the_fault_sink()
    {
        using var mount = Screens.Mount<ICounterViewModel>(new Counter(), null);

        Screens.ReportFault(1, "The page broke a rule.");

        Assert.Contains("The page broke a rule.", Assert.IsType<OahuFaultException>(Assert.Single(_pump.Faults)).Message, StringComparison.Ordinal);
        Assert.Empty(_failFasts);
        // The fault sink told the page that .NET ends.
        Assert.Equal("end", _log[^1]);
    }

    [Fact]
    public void A_fault_for_a_screen_that_is_not_open_tells_the_page_and_ends_the_process()
    {
        _page.Failures["end"] = new ArithmeticException();

        Screens.ReportFault(5, "The page broke a rule.");

        // The page is told first, and what it throws does not keep the process.
        Assert.Equal(["end"], _log);
        Assert.Equal(
            ["An Oahu fault ended the app. The page reported it for screen 5, which is not open: The page broke a rule."],
            _failFasts);
    }

    [Fact]
    public void A_port_call_that_threw_is_a_fault_with_its_cause_and_ends_the_process()
    {
        using var mount = Screens.Mount<ICounterViewModel>(new Counter(), null);
        _log.Clear();
        var thrown = new ArithmeticException("A message of the app's.");

        // The exporter lets no exception go from a call, so no call of the page's makes the port fail: the test does.
        Screens.Fail(Screens.Find(1), thrown);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(_pump.Faults));
        Assert.Equal("The web port failed with System.ArithmeticException.", fault.Message);
        Assert.Same(thrown, fault.InnerException);
        // The test's fault sink returns where an app's ends the process, so the port ends it, and tells the page again.
        Assert.Equal(["The web port failed with System.ArithmeticException."], _failFasts);
        Assert.Equal(["end", "end"], _log);
    }

    [Fact]
    public void A_contract_the_page_has_no_model_of_is_refused_and_owned_is_disposed()
    {
        var thrown = Assert.Throws<InvalidOperationException>(
            () => Screens.Mount<IAbsentViewModel>(new Counter(), new LoggedResource("owned", _log)));

        Assert.Contains("Contract AbsentViewModel has no screen in the page", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(["disposed owned"], _log);
        Assert.Equal(0, Screens.OpenCount);
        Assert.Empty(_initializer.Loop!.OpenScreens);
    }

    [Fact]
    public void A_model_generated_from_another_version_is_refused_before_the_page_opens_it()
    {
        _page.Hashes["CounterViewModel"] = "0123456789abcdef";

        var thrown = Assert.Throws<InvalidOperationException>(
            () => Screens.Mount<ICounterViewModel>(new Counter(), new LoggedResource("owned", _log)));

        Assert.Contains("0123456789abcdef", thrown.Message, StringComparison.Ordinal);
        Assert.Contains(FakePage.HashOf<ICounterViewModel>(), thrown.Message, StringComparison.Ordinal);
        Assert.Equal(["disposed owned"], _log);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789abcde")]
    [InlineData("0123456789abcdefg")]
    [InlineData("0123456789abcdeg")]
    [InlineData("+123456789abcdef")]
    public void A_hash_that_is_not_sixteen_hexadecimal_digits_is_refused(string hash)
    {
        _page.Hashes["CounterViewModel"] = hash;

        var thrown = Assert.Throws<InvalidOperationException>(() => Screens.Mount<ICounterViewModel>(new Counter(), null));

        Assert.Contains("is not 16 hexadecimal digits", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_log);
    }

    [Fact]
    public void A_page_that_has_not_started_its_side_is_named()
    {
        var cause = new InvalidOperationException("No module named oahu.");
        _page.Failures["contractHash"] = cause;

        var thrown = Assert.Throws<InvalidOperationException>(
            () => Screens.Mount<ICounterViewModel>(new Counter(), new LoggedResource("owned", _log)));

        Assert.Contains("OahuWebHost.start(runtime, screens)", thrown.Message, StringComparison.Ordinal);
        Assert.Same(cause, thrown.InnerException);
        Assert.Equal(["disposed owned"], _log);
    }

    [Fact]
    public void A_model_that_fails_to_open_leaves_no_screen()
    {
        var cause = new ArithmeticException();
        _page.Failures["open"] = cause;

        Assert.Same(cause, Assert.Throws<ArithmeticException>(
            () => Screens.Mount<ICounterViewModel>(new Counter(), new LoggedResource("owned", _log))));

        Assert.Equal(["open 1 CounterViewModel", "disposed owned"], _log);
        Assert.Equal(0, Screens.OpenCount);
        Assert.Empty(_initializer.Loop!.OpenScreens);
        Assert.Throws<InvalidOperationException>(() => Screens.Run(1, 0, []));
    }

    [Fact]
    public void A_page_that_issues_no_positive_ID_closes_the_screen()
    {
        _page.NextMount = 0;

        Assert.Throws<InvalidOperationException>(
            () => Screens.Mount<ICounterViewModel>(new Counter(), new LoggedResource("owned", _log)));

        Assert.Contains("close 1", _log);
        Assert.Equal("disposed owned", _log[^1]);
        Assert.Equal(0, Screens.OpenCount);
    }

    [Fact]
    public void What_the_page_throws_as_it_closes_is_reported_and_the_rest_of_the_close_runs()
    {
        var thrown = new ArithmeticException();
        _page.Failures["close"] = thrown;
        var mount = Screens.Mount<ICounterViewModel>(new Counter(), new LoggedResource("owned", _log));

        mount.Dispose();

        Assert.Equal("disposed owned", _log[^1]);
        Assert.Equal(0, Screens.OpenCount);
        var failure = Assert.Single(_failures);
        Assert.Equal("CounterViewModel", failure.ContractName);
        Assert.Same(thrown, Assert.Single(Assert.IsType<AggregateException>(failure.Exception).InnerExceptions));
    }

    [Fact]
    public void The_factory_form_closes_the_scope_with_the_screen()
    {
        var mount = Screens.Mount<ICounterViewModel>(scope =>
        {
            scope.Add(new LoggedResource("first", _log));
            scope.Add(new LoggedResource("last", _log));
            return new Counter();
        });
        _log.Clear();

        mount.Dispose();

        Assert.Equal(["unregister 1", "close 1", "closed 1", "disposed last", "disposed first"], _log);
    }

    [Fact]
    public void A_factory_that_throws_closes_the_scope_and_opens_nothing()
    {
        var thrown = new ArithmeticException();

        Assert.Same(thrown, Assert.Throws<ArithmeticException>(() => Screens.Mount<ICounterViewModel>(scope =>
        {
            scope.Add(new LoggedResource("first", _log));
            throw thrown;
        })));

        Assert.Equal(["disposed first"], _log);
    }

    [Fact]
    public void ShowRoot_gives_the_page_the_mounts_ID()
    {
        using var mount = Screens.Mount<ICounterViewModel>(new Counter(), null);
        _log.Clear();

        Screens.ShowRoot(mount);

        Assert.Equal(["root 1"], _log);

        _page.Failures["showRoot"] = new ArithmeticException();
        Assert.Contains(
            "OahuWebHost.start", Assert.Throws<InvalidOperationException>(() => Screens.ShowRoot(mount)).Message, StringComparison.Ordinal);
    }
}
