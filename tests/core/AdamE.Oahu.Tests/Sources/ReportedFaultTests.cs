using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>
/// A fault that code outside Oahu reports through a source it holds, for each kind of source and for the action a state
/// made from notifications gives its listen function.
/// </summary>
public sealed class ReportedFaultTests
{
    public static TheoryData<string> Sources => ["state", "editable", "list", "events"];

    public static TheoryData<string> SourcesAndNotification => ["state", "editable", "list", "events", "notification"];

    [Theory]
    [MemberData(nameof(SourcesAndNotification))]
    public void On_the_loops_thread_the_sink_is_given_the_exception_itself_and_the_loop_takes_no_more_work(string kind)
    {
        using var host = new LoopHarness();
        var source = Reported.Of(kind);
        using var subscription = source.Subscribe();
        var cause = new UpstreamFailed();

        source.ReportFault(cause);

        Assert.Same(cause, Assert.Single(host.Sink.Faults));
        Assert.Equal(Environment.CurrentManagedThreadId, host.Sink.ThreadOf(cause));
        Assert.Null(host.Sink.TraceWhenReported(cause));
        Assert.Same(cause, host.Loop.GetFirstFault()!.InnerException);
        Assert.False(host.Loop.TakesWork);
    }

    [Theory]
    [MemberData(nameof(SourcesAndNotification))]
    public void On_another_thread_the_exception_is_the_only_fault_and_the_sink_has_it_there(string kind)
    {
        using var host = new LoopHarness();
        var source = Reported.Of(kind);
        using var subscription = source.Subscribe();
        var cause = new UpstreamFailed();
        var reporter = 0;

        var thrown = OtherThread.Catch(() =>
        {
            reporter = Environment.CurrentManagedThreadId;
            source.ReportFault(cause);
        });

        Assert.Null(thrown);
        Assert.Same(cause, Assert.Single(host.Sink.Faults));
        Assert.Equal(reporter, host.Sink.ThreadOf(cause));
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void Before_the_source_is_bound_it_binds_to_the_threads_loop(string kind)
    {
        var source = Reported.Of(kind);
        var cause = new UpstreamFailed();
        using var host = new LoopHarness();

        source.ReportFault(cause);

        Assert.Same(cause, Assert.Single(host.Sink.Faults));

        // Bound now: a subscribe on another thread is a fault of that loop.
        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => source.Subscribe()));
        Assert.Equal(2, host.Sink.Faults.Count);
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void Before_the_source_is_bound_a_thread_with_no_loop_is_refused_and_nothing_is_reported_or_bound(string kind)
    {
        using var host = new LoopHarness();
        var source = Reported.Of(kind);

        var thrown = OtherThread.Catch(() => source.ReportFault(new UpstreamFailed()));

        Assert.Contains("has no Oahu loop", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Empty(host.Sink.Faults);

        // Still unbound: the first subscribe binds it here.
        using var subscription = source.Subscribe();
        Assert.Empty(host.Sink.Faults);
    }

    // The state binds before it listens, so its action always has a loop, and a thread with none gives no action.
    [Fact]
    public void A_state_from_notifications_can_report_as_it_starts_to_listen_and_gives_no_action_without_a_loop()
    {
        var cause = new UpstreamFailed();
        var listens = 0;
        var state = OahuState.FromNotification(() => 1, (_, reportFault) =>
        {
            listens++;
            reportFault(cause);
            return new Nothing();
        });

        Assert.IsType<InvalidOperationException>(
            OtherThread.Catch(() => state.Subscribe(new RecordingObserver<int>())));
        Assert.Equal(0, listens);

        using var host = new LoopHarness();
        using var subscription = state.Subscribe(new RecordingObserver<int>());

        Assert.Equal(1, listens);
        Assert.Same(cause, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void A_state_from_notifications_reports_after_its_listening_has_ended_too()
    {
        using var host = new LoopHarness();
        var source = Reported.Of("notification");
        source.Subscribe().Dispose();
        var cause = new UpstreamFailed();

        source.ReportFault(cause);

        Assert.Same(cause, Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [MemberData(nameof(SourcesAndNotification))]
    public void A_null_cause_is_refused_and_reports_nothing(string kind)
    {
        using var host = new LoopHarness();
        var source = Reported.Of(kind);
        using var subscription = source.Subscribe();

        Assert.Throws<ArgumentNullException>("cause", () => source.ReportFault(null!));

        Assert.Empty(host.Sink.Faults);
        Assert.True(host.Loop.TakesWork);
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void A_null_cause_binds_nothing(string kind)
    {
        var source = Reported.Of(kind);
        using var elsewhere = new LoopElsewhere(
            () => Assert.Throws<ArgumentNullException>("cause", () => source.ReportFault(null!)));

        using var host = new LoopHarness();
        using var subscription = source.Subscribe();

        Assert.Empty(elsewhere.Harness.Sink.Faults);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [MemberData(nameof(SourcesAndNotification))]
    public void One_exception_reported_twice_reaches_the_sink_once_and_another_reaches_it_too(string kind)
    {
        using var host = new LoopHarness();
        var source = Reported.Of(kind);
        using var subscription = source.Subscribe();
        var first = new UpstreamFailed();
        var second = new UpstreamFailed();

        source.ReportFault(first);
        source.ReportFault(first);
        Assert.Null(OtherThread.Catch(() => source.ReportFault(first)));
        source.ReportFault(second);

        Assert.Equal([first, second], host.Sink.Faults);
        Assert.Same(first, host.Loop.GetFirstFault()!.InnerException);
    }

    [Theory]
    [MemberData(nameof(SourcesAndNotification))]
    public void Reported_and_then_thrown_from_an_observer_it_is_one_fault(string kind)
    {
        using var host = new LoopHarness();
        var source = Reported.Of(kind);
        using var subscription = source.Subscribe();
        var cause = new UpstreamFailed();
        var trigger = new StateSource<int>(0);
        using var throwing = trigger.Subscribe(new RecordingObserver<int>(then: value =>
        {
            if (value == 0)
                return;

            source.ReportFault(cause);
            throw cause;
        }));

        trigger.Set(1);
        host.Dispatcher.RunPosted();

        Assert.Same(cause, Assert.Single(host.Sink.Faults));
    }

    [Theory]
    [MemberData(nameof(SourcesAndNotification))]
    public void A_disposed_loop_still_hands_the_exception_to_its_sink_once(string kind)
    {
        var host = new LoopHarness();
        var source = Reported.Of(kind);
        using (source.Subscribe())
        {
        }

        host.Dispose();
        var cause = new UpstreamFailed();
        source.ReportFault(cause);
        source.ReportFault(cause);

        Assert.Same(cause, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void An_event_source_bound_by_the_report_drops_what_it_held()
    {
        var events = new EventSource<int>(hold: 2);
        events.Publish(1);
        Assert.Equal(1, events.HeldCount);
        using var host = new LoopHarness();

        events.ReportFault(new UpstreamFailed());

        Assert.Equal(0, events.HeldCount);
    }

    [Fact]
    public void An_event_source_bound_by_the_report_to_a_loop_that_has_ended_drops_what_it_held()
    {
        var events = new EventSource<int>(hold: 2);
        events.Publish(1);
        using var host = new LoopHarness();
        var cause = new UpstreamFailed();
        new StateSource<int>(0).ReportFault(cause);
        Assert.False(host.Loop.TakesWork);

        // The same exception again: the loop has it already, so its report runs nothing that would drop for the source.
        events.ReportFault(cause);

        Assert.Equal(0, events.HeldCount);
        Assert.Same(cause, Assert.Single(host.Sink.Faults));
    }

    private sealed class UpstreamFailed : Exception;

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed record Row(string Key) : IOahuKeyed;

    /// <summary>One kind of source, with what the tests do to every kind.</summary>
    private sealed record Reported(Func<IDisposable> Subscribe, Action<Exception> ReportFault)
    {
        public static Reported Of(string kind)
        {
            switch (kind)
            {
                case "state":
                    var state = new StateSource<int>(0);
                    return new(() => state.Subscribe(new RecordingObserver<int>()), state.ReportFault);
                case "editable":
                    var editable = new EditableSource<int>(0);
                    return new(() => editable.Subscribe(new RecordingObserver<int>()), editable.ReportFault);
                case "list":
                    var list = new KeyedListSource<Row>();
                    return new(() => list.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<Row>>>()), list.ReportFault);
                case "events":
                    var events = new EventSource<int>();
                    return new(() => events.Subscribe(new RecordingObserver<int>()), events.ReportFault);
                case "notification":
                    // Given to the listen function, so there is none until the state is subscribed to.
                    Action<Exception>? given = null;
                    var notified = OahuState.FromNotification(() => 0, (_, reportFault) =>
                    {
                        given = reportFault;
                        return new Nothing();
                    });
                    return new(() => notified.Subscribe(new RecordingObserver<int>()), cause => given!(cause));
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
    }
}
