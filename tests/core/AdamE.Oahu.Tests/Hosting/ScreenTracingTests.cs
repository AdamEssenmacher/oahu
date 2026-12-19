using System.Globalization;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// The loop's trace of a screen's life, and its list of the screens whose close has not finished.
/// </summary>
public sealed class ScreenTracingTests
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(20);

    private readonly List<OahuTraceEvent> _events = [];
    private readonly List<string> _log = [];

    // Each event goes to the log as its kind, screen number and mount ID, among the steps the test logs.
    private LoopHarness Harness(Action<OahuTraceEvent>? also = null) => new(traced =>
    {
        _events.Add(traced);
        _log.Add(Describe(traced));
        also?.Invoke(traced);
    });

    private static string Describe(OahuTraceEvent traced) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{traced.Kind} {traced.ContractName} {traced.ScreenId} {traced.MountId?.ToString(CultureInfo.InvariantCulture) ?? "-"}");

    [Fact]
    public void A_mount_raises_each_kind_once_in_order_and_is_listed_until_its_close_finishes()
    {
        using var host = Harness();
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));

        Assert.Equal(["ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -"], _log);
        Assert.Equal([new OahuOpenScreen("Screen", 1, null, OahuScreenState.Open)], host.Loop.OpenScreens);

        var mount = screen.RegisterMount(_ => 42, _ => _log.Add("unregister"));
        Assert.Equal([new OahuOpenScreen("Screen", 1, 42, OahuScreenState.Open)], host.Loop.OpenScreens);

        mount.Dispose();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 42", "unregister",
                "native close", "ScreenClosed Screen 1 42",
            ],
            _log);
        Assert.Empty(host.Loop.OpenScreens);
        Assert.Null(_events[0].Elapsed);
        Assert.All(_events.Skip(1), traced => Assert.True(traced.Elapsed >= TimeSpan.Zero));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Each_screen_has_its_own_number_and_the_list_is_in_the_order_they_opened()
    {
        using var host = Harness();
        var first = new Exporter().CreateOwnedScreen(new Provider(), static _ => { });
        var second = new Exporter().CreateOwnedScreen(new Provider(), static _ => { });
        var third = new Exporter().CreateOwnedScreen(new Provider(), static _ => { });

        second.Dispose();

        Assert.Equal([1L, 3L], host.Loop.OpenScreens.Select(screen => screen.ScreenId));
        first.Dispose();
        third.Dispose();
        Assert.Empty(host.Loop.OpenScreens);
    }

    [Fact]
    public void A_screen_opened_while_another_opens_is_listed_in_the_order_of_their_opened_events()
    {
        OahuScreen<Provider>? inner = null;
        using var host = Harness(traced =>
        {
            if (traced is { Kind: OahuTraceKind.ScreenOpening, ScreenId: 1 })
                inner = new Exporter().CreateOwnedScreen(new Provider(), static _ => { });
        });

        var outer = new Exporter().CreateOwnedScreen(new Provider(), static _ => { });

        Assert.Equal([2L, 1L], _events.Where(static traced => traced.Kind == OahuTraceKind.ScreenOpened)
            .Select(static traced => traced.ScreenId));
        Assert.Equal([2L, 1L], host.Loop.OpenScreens.Select(static screen => screen.ScreenId));
        inner!.Dispose();
        outer.Dispose();
        Assert.Empty(host.Loop.OpenScreens);
    }

    [Theory]
    [InlineData("provider throws")]
    [InlineData("null handle")]
    [InlineData("hash mismatch")]
    public void An_open_that_throws_raises_opening_then_open_failed_and_lists_nothing(string failure)
    {
        using var host = Harness();
        var exporter = new Exporter();
        var provider = new Provider(failure == "hash mismatch" ? 2UL : 1UL)
        {
            Creating = failure switch
            {
                "provider throws" => () => throw new InvalidOperationException("provider"),
                "null handle" => () => _log.Add("returns null"),
                _ => null,
            },
            ReturnsNull = failure == "null handle",
        };

        Assert.ThrowsAny<Exception>(() => exporter.CreateOwnedScreen(provider, _ => _log.Add("native close")));

        var expected = failure == "null handle"
            ? new[] { "ScreenOpening Screen 1 -", "returns null", "ScreenOpenFailed Screen 1 -" }
            : ["ScreenOpening Screen 1 -", "ScreenOpenFailed Screen 1 -"];
        Assert.Equal(expected, _log);
        Assert.NotNull(_events[^1].Elapsed);
        Assert.Empty(host.Loop.OpenScreens);
        exporter.Dispose();
        Assert.Equal(expected, _log);
    }

    [Theory]
    [InlineData("exporter disposed")]
    [InlineData("exporter in use")]
    [InlineData("exporter refused earlier")]
    [InlineData("loop ended")]
    public void An_open_the_exporter_refuses_before_the_provider_runs_is_traced_as_failed(string failure)
    {
        using var host = Harness();
        var exporter = new Exporter();
        switch (failure)
        {
            case "exporter disposed":
                exporter.Dispose();
                break;
            case "exporter in use":
                exporter.CreateOwnedScreen(new Provider(), static _ => { });
                break;
            case "exporter refused earlier":
                Assert.Throws<InvalidOperationException>(() => exporter.CreateOwnedScreen(new Provider(2), static _ => { }));
                break;
            default:
                host.Loop.Dispose();
                break;
        }
        _log.Clear();
        var provider = new Provider { Creating = () => _log.Add("provider runs") };

        Assert.ThrowsAny<InvalidOperationException>(() => exporter.CreateOwnedScreen(provider, static _ => { }));

        var screenId = failure is "exporter in use" or "exporter refused earlier" ? "2" : "1";
        Assert.Equal(["ScreenOpening Screen " + screenId + " -", "ScreenOpenFailed Screen " + screenId + " -"], _log);
    }

    [Fact]
    public void A_screen_disposed_during_its_creation_failed_to_open_and_its_close_is_not_traced()
    {
        using var host = Harness();
        var exporter = new Exporter();
        var provider = new Provider();
        provider.Creating = exporter.Dispose;

        Assert.Throws<ObjectDisposedException>(() => exporter.CreateOwnedScreen(provider, _ => _log.Add("native close")));

        Assert.Equal(["ScreenOpening Screen 1 -", "ScreenOpenFailed Screen 1 -", "native close"], _log);
        Assert.Empty(host.Loop.OpenScreens);
    }

    [Fact]
    public void A_call_that_fails_before_the_core_starts_or_a_standalone_screen_raises_nothing()
    {
        using var host = Harness();
        var exporter = new Exporter();

        Assert.Throws<ArgumentNullException>(() => exporter.CreateOwnedScreen<Provider>(null!, static _ => { }));
        Assert.Throws<ArgumentNullException>(() => exporter.CreateOwnedScreen(new Provider(), null!));
        exporter.CreateScreen(new Provider());
        exporter.Dispose();

        Assert.Empty(_events);
        Assert.Empty(host.Loop.OpenScreens);
    }

    [Fact]
    public void A_close_deferred_inside_a_native_call_is_listed_as_requested_then_closing_then_traced_after_its_failures()
    {
        using var host = Harness();
        var exporter = new Exporter();
        host.Failures.Reporting = _ => _log.Add("failure reported");
        OahuScreen<Provider>? screen = null;
        screen = exporter.CreateOwnedScreen(new Provider(), _ =>
        {
            _log.Add("native close " + host.Loop.OpenScreens.Single().State);
            throw new InvalidOperationException("close");
        });
        var mount = screen.RegisterMount(_ => 7, _ => _log.Add("unregister"));
        Thread.Sleep(Pause);
        exporter.Action = () =>
        {
            mount.Dispose();
            _log.Add("method returns " + host.Loop.OpenScreens.Single().State);
        };

        exporter.Run(0, []);
        Assert.Equal(OahuScreenState.CloseRequested, host.Loop.OpenScreens.Single().State);
        Thread.Sleep(Pause);
        host.Dispatcher.RunPosted();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "unregister", "ScreenCloseRequested Screen 1 7",
                "method returns CloseRequested", "native close Closing", "failure reported", "ScreenClosed Screen 1 7",
            ],
            _log);
        Assert.Empty(host.Loop.OpenScreens);
        // Half the pause still proves a measured time, and a sleep can end a little early by the stopwatch.
        Assert.True(_events[2].Elapsed >= Pause / 2, "CloseRequested gives how long the screen was open.");
        Assert.True(_events[3].Elapsed >= Pause / 2, "Closed gives the time since the request, the wait included.");
        Assert.Single(host.Failures.Failures);
    }

    [Fact]
    public void A_deferred_close_is_recorded_queued_and_its_mount_removed_before_its_handler_runs()
    {
        OahuMount? mount = null;
        LoopHarness? harness = null;
        using var host = harness = Harness(traced =>
        {
            if (traced.Kind != OahuTraceKind.ScreenCloseRequested)
                return;
            _log.Add("handler " + mount!.State + " " + harness!.Loop.OpenScreens.Single().State);
            mount.Dispose();
            _log.Add("handler returns");
        });
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        mount = screen.RegisterMount(_ => 7, _ => _log.Add("unregister " + mount!.State + " " + harness.Loop.OpenScreens.Single().State));
        exporter.Action = () => mount.Dispose();

        exporter.Run(0, []);
        host.Dispatcher.RunPosted();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "unregister Closing CloseRequested",
                "ScreenCloseRequested Screen 1 7", "handler Closing CloseRequested", "handler returns", "native close", "ScreenClosed Screen 1 7",
            ],
            _log);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_deferred_close_whose_removal_throws_is_traced_and_reports_the_failure_with_the_close()
    {
        var thrown = new InvalidOperationException("unregister");
        using var host = Harness();
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        var mount = screen.RegisterMount(_ => 7, _ =>
        {
            _log.Add("unregister");
            throw thrown;
        });
        exporter.Action = () => mount.Dispose();

        exporter.Run(0, []);
        host.Dispatcher.RunPosted();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "unregister", "ScreenCloseRequested Screen 1 7",
                "native close", "ScreenClosed Screen 1 7",
            ],
            _log);
        var failure = Assert.IsType<AggregateException>(Assert.Single(host.Failures.Failures));
        Assert.Same(thrown, Assert.Single(failure.InnerExceptions));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_immediate_close_is_traced_before_anything_closes_and_a_nested_close_runs_once()
    {
        OahuMount? mount = null;
        LoopHarness? harness = null;
        using var host = harness = Harness(traced =>
        {
            if (traced.Kind != OahuTraceKind.ScreenCloseRequested)
                return;
            _log.Add("handler " + mount!.State + " " + harness!.Loop.OpenScreens.Single().State);
            mount.Dispose();
            _log.Add("handler returns");
        });
        var screen = new Exporter().CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        mount = screen.RegisterMount(_ => 7, _ => _log.Add("unregister"));

        mount.Dispose();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 7",
                "handler Open CloseRequested", "unregister", "native close", "ScreenClosed Screen 1 7", "handler returns",
            ],
            _log);
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Empty(host.Loop.OpenScreens);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_close_requested_twice_is_traced_once(bool inNativeCall)
    {
        using var host = Harness();
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        exporter.Action = () =>
        {
            screen.Dispose();
            screen.Dispose();
            exporter.Dispose();
        };

        if (inNativeCall)
        {
            exporter.Run(0, []);
            screen.Dispose();
            host.Dispatcher.RunPosted();
        }
        else
        {
            exporter.Action();
        }
        screen.Dispose();
        exporter.Dispose();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 -", "native close",
                "ScreenClosed Screen 1 -",
            ],
            _log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_exporter_disposed_directly_or_by_the_native_side_requests_the_close(bool byTheNativeSide)
    {
        using var host = Harness();
        var exporter = new Exporter();
        exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        // The native side closes its screen from inside its own call, as a port disposed on its own does.
        exporter.Action = () =>
        {
            exporter.Dispose();
            _log.Add("native call returns");
        };

        if (byTheNativeSide)
        {
            exporter.Run(0, []);
            host.Dispatcher.RunPosted();
        }
        else
        {
            exporter.Dispose();
        }

        string[] expected = byTheNativeSide
            ? [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 -",
                "native call returns", "native close", "ScreenClosed Screen 1 -",
            ]
            : [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 -", "native close",
                "ScreenClosed Screen 1 -",
            ];
        Assert.Equal(expected, _log);
        Assert.Empty(host.Loop.OpenScreens);
    }

    [Fact]
    public void A_handler_may_open_and_close_screens_and_a_nested_close_is_not_traced_twice()
    {
        OahuScreen<Provider>? first = null;
        OahuScreen<Provider>? second = null;
        var states = new List<OahuScreenState>();
        var listedAtClosed = new List<OahuOpenScreen>();
        LoopHarness? harness = null;
        using var host = harness = Harness(traced =>
        {
            switch (traced.Kind, traced.ScreenId)
            {
                case (OahuTraceKind.ScreenOpened, 1):
                    second = new Exporter().CreateOwnedScreen(new Provider(), _ => _log.Add("native close 2"));
                    break;
                case (OahuTraceKind.ScreenCloseRequested, 1):
                    states.Add(harness!.Loop.OpenScreens.Single(screen => screen.ScreenId == 1).State);
                    first!.Dispose();
                    first.Dispose();
                    break;
                case (OahuTraceKind.ScreenClosed, 1):
                    listedAtClosed.AddRange(harness!.Loop.OpenScreens);
                    second!.Dispose();
                    break;
            }
        });

        first = new Exporter().CreateOwnedScreen(new Provider(), _ => _log.Add("native close 1"));
        var mount = first.RegisterMount(_ => 5, static _ => { });
        mount.Dispose();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenOpening Screen 2 -", "ScreenOpened Screen 2 -",
                "ScreenCloseRequested Screen 1 5", "native close 1", "ScreenClosed Screen 1 5",
                "ScreenCloseRequested Screen 2 -", "native close 2", "ScreenClosed Screen 2 -",
            ],
            _log);
        Assert.Equal([OahuScreenState.CloseRequested], states);
        Assert.Equal([new OahuOpenScreen("Screen", 2, null, OahuScreenState.Open)], listedAtClosed);
        AssertElapsedIsMeasured();
        Assert.Empty(host.Loop.OpenScreens);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_handler_that_closes_the_screen_as_it_opens_closes_it_once()
    {
        Exporter? exporter = null;
        using var host = Harness(traced =>
        {
            if (traced.Kind == OahuTraceKind.ScreenOpened)
                exporter!.Dispose();
        });
        exporter = new Exporter();

        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));

        Assert.Throws<ObjectDisposedException>(() => screen.Handle);
        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 -", "native close",
                "ScreenClosed Screen 1 -",
            ],
            _log);
        Assert.Empty(host.Loop.OpenScreens);
        AssertElapsedIsMeasured();
    }

    // Each elapsed time after the first event runs from a reading taken in this test, not from no reading at all.
    private void AssertElapsedIsMeasured() =>
        Assert.All(_events.Where(traced => traced.Kind != OahuTraceKind.ScreenOpening), traced =>
            Assert.InRange(traced.Elapsed!.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1)));

    [Fact]
    public void What_a_handler_throws_is_a_fault_and_a_faulted_loop_goes_on_tracing()
    {
        var thrown = new InvalidOperationException("trace");
        using var host = Harness(traced =>
        {
            if (traced.Kind == OahuTraceKind.ScreenOpened)
                throw thrown;
        });
        var exporter = new Exporter();

        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        Assert.Same(thrown, Assert.Single(host.Sink.Faults));
        screen.Dispose();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 -", "native close",
                "ScreenClosed Screen 1 -",
            ],
            _log);
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData("dispose during call")]
    [InlineData("dispose after post")]
    [InlineData("fault during call")]
    [InlineData("worker fault after post")]
    public void A_deferred_close_that_runs_after_the_loop_ends_is_traced_as_closed(string end)
    {
        using var host = Harness();
        var exporter = new Exporter();
        var fault = new Exception("fatal");
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        exporter.Action = () =>
        {
            screen.Dispose();
            if (end == "dispose during call")
                host.Loop.Dispose();
            if (end == "fault during call")
                host.Loop.RaiseFault(fault);
        };

        exporter.Run(0, []);
        if (end == "dispose after post")
            host.Loop.Dispose();
        if (end == "worker fault after post")
            OtherThread.Run(() => host.Loop.RaiseFault(fault));
        Assert.False(host.Loop.TakesWork);
        Assert.Equal([new OahuOpenScreen("Screen", 1, null, OahuScreenState.CloseRequested)], host.Loop.OpenScreens);

        host.Dispatcher.RunPosted();

        Assert.Equal(
            [
                "ScreenOpening Screen 1 -", "ScreenOpened Screen 1 -", "ScreenCloseRequested Screen 1 -", "native close",
                "ScreenClosed Screen 1 -",
            ],
            _log);
        Assert.Empty(host.Loop.OpenScreens);
    }

    [Fact]
    public void A_deferred_close_that_never_runs_stays_listed_as_requested()
    {
        using var host = Harness();
        var exporter = new Exporter();
        var screen = exporter.CreateOwnedScreen(new Provider(), _ => _log.Add("native close"));
        // The dispatcher stops taking work, so the deferred close is never posted.
        exporter.Action = () =>
        {
            screen.Dispose();
            host.Dispatcher.Mode = PostMode.Refuses;
        };

        exporter.Run(0, []);
        host.Dispatcher.RunPosted();

        Assert.Equal([new OahuOpenScreen("Screen", 1, null, OahuScreenState.CloseRequested)], host.Loop.OpenScreens);
        Assert.DoesNotContain("native close", _log);

        // The host closes it again on the UI thread, as the remarks of Dispose say.
        screen.Dispose();
        Assert.Empty(host.Loop.OpenScreens);
        Assert.Equal("ScreenClosed Screen 1 -", _log[^1]);
    }

    [Fact]
    public void The_list_is_kept_without_a_handler()
    {
        using var host = new LoopHarness();
        var screen = new Exporter().CreateOwnedScreen(new Provider(), static _ => { });

        Assert.Equal([new OahuOpenScreen("Screen", 1, null, OahuScreenState.Open)], host.Loop.OpenScreens);
        screen.Dispose();
        Assert.Empty(host.Loop.OpenScreens);
    }

    [Fact]
    public void The_list_is_read_on_the_loop_s_thread()
    {
        using var host = new LoopHarness();

        var thrown = OtherThread.Catch(() => _ = host.Loop.OpenScreens);

        Assert.IsType<InvalidOperationException>(thrown);
    }

    [Fact]
    public void Without_a_handler_a_screen_s_trace_points_allocate_nothing()
    {
        using var host = new LoopHarness();
        var loop = host.Loop;
        long readings = 0;

        // The steps of one screen, as the exporter and the screen's owner take them.
        var allocated = Allocations.Smallest(() =>
        {
            var screenId = loop.ScreenOpening("Screen", out var openingAt);
            var openedAt = loop.Now();
            loop.ScreenOpened("Screen", screenId, openingAt, openedAt);
            loop.ScreenMounted(screenId, 9);
            var requestedAt = loop.Now();
            loop.ScreenCloseRequested("Screen", screenId, 9, openedAt, requestedAt);
            loop.ScreenClosing(screenId);
            loop.ScreenClosed("Screen", screenId, 9, requestedAt);
            readings |= openingAt | openedAt | requestedAt;
        });

        Assert.Equal(0, allocated);
        Assert.Equal(0, readings);
    }

    private sealed class Provider(ulong hash = 1) : IOahuScreenProvider<Provider>, IOahuSink
    {
        public ulong ContractHash => hash;

        public Action? Creating { get; set; }

        public bool ReturnsNull { get; init; }

        Provider IOahuScreenProvider<Provider>.CreateScreen(OahuExporter exporter)
        {
            exporter.Connect(this);
            Creating?.Invoke();
            return ReturnsNull ? null! : this;
        }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }

    private sealed class Exporter() : OahuExporter("Screen", 1)
    {
        public Action Action { get; set; } = () => { };

        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument) => Call(argument, Action);
    }
}
