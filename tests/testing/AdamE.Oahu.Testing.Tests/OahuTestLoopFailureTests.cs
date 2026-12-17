using System.Globalization;
using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// Failures in the test loop: a method called through an exporter that threw, or whose task failed. The test loop
/// records them, the test takes them, and <see cref="OahuTestLoop.Finish"/> checks that it did. A task that ends on the
/// test loop's thread has its end reported in the run that ends it, as are the completion of a call run awaited and the
/// end of one that the close cancels.
/// </summary>
public sealed class OahuTestLoopFailureTests
{
    private const int Fails = 0;
    private const int FailsLater = 1;
    private const int Waits = 2;

    [Fact]
    public void A_failure_does_not_end_the_run_and_the_test_takes_it()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();
        var ranAfter = false;

        test.Run(() =>
        {
            screen.Run(Fails);
            ranAfter = true;
        });

        Assert.True(ranAfter);
        var failure = Assert.Single(test.TakeFailures());
        Assert.Equal("Save broke.", failure.Exception.Message);

        // A handwritten exporter that gives no names: the member is named by its number.
        Assert.Equal("ScreenViewModel", failure.ContractName);
        Assert.Equal("0", failure.MemberName);
        test.Finish();
    }

    [Fact]
    public void Taking_the_failures_forgets_them_and_keeps_the_order()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();

        test.Run(() => screen.Run(Fails));
        test.Run(() => screen.Run(Fails));

        Assert.Equal(2, test.TakeFailures().Count);
        Assert.Empty(test.TakeFailures());
        test.Finish();
    }

    [Fact]
    public void A_task_that_fails_later_is_recorded_in_the_run_that_observes_it()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();

        test.Run(() => screen.Run(FailsLater));
        Assert.Empty(test.TakeFailures());

        var failure = new InvalidOperationException("Load broke.");
        screen.ViewModel.Pending.SetException(failure);
        Assert.Empty(test.TakeFailures());

        // The end posted the report before SetException returned: the next run runs it.
        test.RunPosted();
        Assert.Same(failure, Assert.Single(test.TakeFailures()).Exception);
        test.Finish();
    }

    // The thread has the test loop's synchronization context during a run, as a UI thread has its own. The end is
    // still observed on it, at once, and not queued to the thread pool, which would post the report after the run had
    // ended.
    [Fact]
    public void A_task_that_fails_in_a_run_is_reported_in_that_run()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(FailsLater));
        var failure = new InvalidOperationException("Load broke.");

        test.Run(() => screen.ViewModel.Pending.SetException(failure));

        Assert.Same(failure, Assert.Single(test.TakeFailures()).Exception);
        test.Finish();
    }

    [Fact]
    public void A_task_run_awaited_that_ends_in_a_run_has_its_completion_sent_in_that_run()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();
        var sink = new CompletionSink();
        screen.Exporter.Connect(sink);
        var over = true;
        test.Run(() => over = screen.Exporter.RunAwaited(FailsLater, 4, []));
        Assert.False(over);

        test.Run(screen.ViewModel.Pending.SetResult);

        Assert.Equal([4L], sink.Completed);
        test.Finish();
    }

    [Fact]
    public void A_task_run_awaited_that_the_close_cancels_has_its_end_run_in_the_run_of_the_close()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();
        var sink = new CompletionSink();
        screen.Exporter.Connect(sink);
        test.Run(() => screen.Exporter.RunAwaited(Waits, 4, []));

        test.Run(screen.Exporter.Dispose);

        Assert.True(screen.ViewModel.Waiting.Task.IsCanceled);
        Assert.Empty(sink.Completed);
        Assert.Empty(test.TakeFailures());
        test.Finish();
    }

    // A task that ends on another thread, as a worker ends it, is reported too: its end is posted from that thread.
    [Fact]
    public void A_task_that_fails_on_another_thread_is_reported_in_a_later_run()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(FailsLater));
        var failure = new InvalidOperationException("Load broke.");

        Assert.Null(OnAWorker(() => screen.ViewModel.Pending.SetException(failure)));

        test.RunPosted();
        Assert.Same(failure, Assert.Single(test.TakeFailures()).Exception);
        test.Finish();
    }

    [Fact]
    public void Finish_throws_a_failure_the_test_never_took()
    {
        var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(Fails));

        var thrown = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.StartsWith("The test loop finished with 1 failure(s) the test never took, from ScreenViewModel.0:", thrown.Message);
        Assert.Equal("Save broke.", thrown.InnerException!.Message);

        // Finish took them: the test loop is over, and nothing is thrown again.
        Assert.Empty(test.TakeFailures());
        test.Dispose();
    }

    [Fact]
    public void Finish_throws_several_failures_the_test_never_took_together()
    {
        var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(Fails));
        test.Run(() => screen.Run(Fails));

        var thrown = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.StartsWith("The test loop finished with 2 failure(s)", thrown.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(thrown.InnerException).InnerExceptions.Count);
    }

    // Finish takes the failures before it throws them, so nothing it builds afterwards may read the UI culture.
    [Fact]
    public void Finish_throws_both_failures_in_order_when_the_UI_culture_name_cannot_be_read() =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop();
            var screen = new Screen();
            var load = new InvalidOperationException("Load broke.");
            screen.ViewModel.Pending.SetException(load);
            test.Run(() => screen.Run(FailsLater));
            test.Run(() => screen.Run(Fails));

            Exception? thrown = null;
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = new UnreadableUICulture();
            try
            {
                test.Finish();
            }
            catch (Exception exception)
            {
                // Kept unread until the culture is restored.
                thrown = exception;
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }

            var error = Assert.IsType<InvalidOperationException>(thrown);
            Assert.StartsWith("The test loop finished with 2 failure(s)", error.Message);
            var carried = Assert.IsType<AggregateException>(error.InnerException);
            Assert.StartsWith("The test loop recorded multiple exceptions.", carried.Message);
            Assert.Collection(carried.InnerExceptions,
                first => Assert.Same(load, first),
                second => Assert.Equal("Save broke.", second.Message));
            Assert.Empty(test.TakeFailures());
            test.Dispose();
        });

    [Fact]
    public void Finish_throws_the_first_fault_before_a_failure()
    {
        var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(Fails));
        var worker = new Thread(() =>
        {
            try
            {
                screen.ViewModel.Count.Set(9);
            }
            catch (OahuFaultException)
            {
                // Thrown to the worker too.
            }
        });

        // A source bound to the test loop is set on another thread: a fault.
        worker.Start();
        worker.Join();

        Assert.Throws<OahuFaultException>(test.Finish);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Wrong_thread_source_and_exporter_calls_fault_only_the_ended_loop(bool finish, bool callExporter) =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop();
            var screen = new Screen();
            test.Run(() => screen.ViewModel.Count.Set(1));
            if (finish)
                test.Finish();
            else
                test.Dispose();

            Assert.Null(test.Loop.GetFirstFault());
            if (callExporter)
            {
                Assert.Null(OnAWorker(() => screen.Run(FailsLater)));
                var fault = Assert.IsType<OahuFaultException>(test.Loop.GetFirstFault()?.InnerException);
                Assert.StartsWith("An exporter was used on a thread other than its loop's.", fault.Message);
            }
            else
            {
                var thrown = Assert.IsType<OahuFaultException>(OnAWorker(() => screen.ViewModel.Count.Set(9)));
                Assert.Equal(thrown.Message, test.Loop.GetFirstFault()?.InnerException?.Message);
            }

            Assert.Throws<ObjectDisposedException>(test.Finish);
            Assert.Null(Record.Exception(test.Dispose));
            using var next = new OahuTestLoop();
            next.Finish();
        });

    // An async test that resumed on another thread has its dispose refused there, and that refusal is what fails the
    // test. It carries the recorded fault and any untaken failures. The thread's next test loop recovers the
    // abandoned one and reports nothing.
    [Theory]
    [InlineData("a fault")]
    [InlineData("a failure")]
    [InlineData("a fault and two failures")]
    public void A_refused_Dispose_carries_the_recorded_fault_and_untaken_failures(string observed) =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop();
            var screen = new Screen();
            switch (observed)
            {
                case "a fault":
                    RaiseFaultOnAWorker(test, screen);
                    break;
                case "a failure":
                    test.Run(() => screen.Run(Fails));
                    break;
                case "a fault and two failures":
                    test.Run(() => screen.Run(Fails));
                    test.Run(() => screen.Run(Fails));
                    RaiseFaultOnAWorker(test, screen);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(observed), observed, "No such observation.");
            }

            var refusal = Assert.IsType<InvalidOperationException>(OnAWorker(test.Dispose));

            Assert.Contains("The inner exception carries the loop's first fault, if recorded, and any untaken failures.", refusal.Message);
            Assert.EndsWith("The refusal leaves them available to the owning thread.", refusal.Message);
            switch (observed)
            {
                case "a fault":
                    Assert.True(test.Loop.IsFirstFaultDiagnostic(refusal.InnerException as OahuFaultException));
                    break;
                case "a failure":
                    Assert.Equal("Save broke.", refusal.InnerException!.Message);
                    break;
                default:
                    var all = Assert.IsType<AggregateException>(refusal.InnerException).InnerExceptions;
                    Assert.Equal(3, all.Count);
                    Assert.True(test.Loop.IsFirstFaultDiagnostic(all[0] as OahuFaultException));
                    Assert.All(all.Skip(1), failure => Assert.Equal("Save broke.", failure.Message));
                    break;
            }

            using var next = new OahuTestLoop();
            next.Finish();
        });

    [Fact]
    public void A_refused_Dispose_carries_both_failures_in_order_when_the_UI_culture_name_cannot_be_read() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var screen = new Screen();
            test.Run(() => screen.Run(Fails));
            test.Run(() => screen.Run(Fails));

            var thrown = OnAWorker(() =>
            {
                var previous = CultureInfo.CurrentUICulture;
                CultureInfo.CurrentUICulture = new UnreadableUICulture();
                try
                {
                    test.Dispose();
                }
                finally
                {
                    CultureInfo.CurrentUICulture = previous;
                }
            });

            var refusal = Assert.IsType<InvalidOperationException>(thrown);
            var carried = Assert.IsType<AggregateException>(refusal.InnerException).InnerExceptions;
            var taken = test.TakeFailures();
            Assert.Equal(2, taken.Count);
            Assert.Collection(carried,
                first => Assert.Same(taken[0].Exception, first),
                second => Assert.Same(taken[1].Exception, second));
            test.Finish();
        });

    // With nothing observed, or with the failures taken, the refusal carries nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_refused_Dispose_has_no_inner_exception_without_a_fault_or_untaken_failures(bool failureTaken) =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop();
            var screen = new Screen();
            if (failureTaken)
            {
                test.Run(() => screen.Run(Fails));
                Assert.Single(test.TakeFailures());
            }

            var refusal = Assert.IsType<InvalidOperationException>(OnAWorker(test.Dispose));

            Assert.Null(refusal.InnerException);
            Assert.DoesNotContain("The inner exception", refusal.Message);
            using var next = new OahuTestLoop();
            next.Finish();
        });

    // Nobody may observe a refusal, as when a test starts Dispose on another thread and never awaits it. So it takes
    // nothing: Finish on the test loop's thread still throws the first fault.
    [Fact]
    public void After_an_unobserved_refusal_Finish_still_throws_the_first_fault() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var screen = new Screen();
            test.Run(() => screen.Run(Fails));
            RaiseFaultOnAWorker(test, screen);
            AfterUnobservedRefusal(test, () =>
            {
                var fault = Assert.Throws<OahuFaultException>(test.Finish);
                Assert.True(test.Loop.IsFirstFaultDiagnostic(fault));
            });
        });

    // And the failures stay for the test to take, or for Finish to report.
    [Theory]
    [InlineData("TakeFailures")]
    [InlineData("Finish")]
    public void After_an_unobserved_refusal_the_failures_are_still_there(string reports) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var screen = new Screen();
            test.Run(() => screen.Run(Fails));
            test.Run(() => screen.Run(Fails));
            AfterUnobservedRefusal(test, () =>
            {
                switch (reports)
                {
                    case "TakeFailures":
                        Assert.Equal(2, test.TakeFailures().Count);
                        test.Finish();
                        break;
                    case "Finish":
                        var error = Assert.Throws<InvalidOperationException>(test.Finish);
                        Assert.Equal(2, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions.Count);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(reports), reports, "No such report.");
                }
            });
        });

    // A test that observes the refusal and then finishes sees what it carried again, by design: the test loop cannot
    // tell an observed refusal from an unobserved one, and a failure reported twice is better than one missed.
    [Fact]
    public void After_an_observed_refusal_Finish_reports_what_it_carried_again() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var screen = new Screen();
            test.Run(() => screen.Run(Fails));
            RaiseFaultOnAWorker(test, screen);
            var refusal = Assert.IsType<InvalidOperationException>(OnAWorker(test.Dispose));
            var carried = Assert.IsType<AggregateException>(refusal.InnerException).InnerExceptions;

            var fault = Assert.Throws<OahuFaultException>(test.Finish);
            Assert.True(test.Loop.IsFirstFaultDiagnostic(fault));
            Assert.Same(carried[1], Assert.Single(test.TakeFailures()).Exception);
        });

    // A refusal and the test loop's own thread taking the failures at the same time: the refusal carries some or all
    // of them, and the test loop's thread still gets every one, once, so none is lost.
    [Fact]
    public void A_refusal_racing_TakeFailures_never_takes_a_failure_from_the_test_loop_s_thread() =>
        OnItsOwnThread(() =>
        {
            for (var round = 0; round < 200; round++)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                using var test = new OahuTestLoop();
                var screen = new Screen();
                for (var i = 0; i < 4; i++)
                    test.Run(() => screen.Run(Fails));
                var taken = new List<Exception>();
                Exception? refusal = null;
                using var start = new Barrier(2);

                var worker = new Thread(() =>
                {
                    start.SignalAndWait(CancellationToken.None);
                    refusal = Record.Exception(test.Dispose);
                });
                worker.Start();
                start.SignalAndWait(CancellationToken.None);
                taken.AddRange(test.TakeFailures().Select(failure => failure.Exception));
                worker.Join();
                taken.AddRange(test.TakeFailures().Select(failure => failure.Exception));

                var inner = Assert.IsType<InvalidOperationException>(refusal).InnerException;
                IReadOnlyList<Exception> carried = inner switch
                {
                    null => [],
                    AggregateException several => several.InnerExceptions,
                    var one => [one],
                };
                Assert.Equal(4, taken.Count);
                Assert.Equal(4, taken.Distinct().Count());
                Assert.All(carried, failure => Assert.Contains(failure, taken));
                test.Finish();
            }
        });

    // A refusal and Finish on the test loop's thread at the same time: Finish always throws the first fault, whether
    // or not the refusal came first and carried it too.
    [Fact]
    public void A_refusal_racing_Finish_never_takes_the_first_fault_from_it() =>
        OnItsOwnThread(() =>
        {
            for (var round = 0; round < 200; round++)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                using var test = new OahuTestLoop();
                var screen = new Screen();
                RaiseFaultOnAWorker(test, screen);
                Exception? refusal = null;
                using var start = new Barrier(2);

                var worker = new Thread(() =>
                {
                    start.SignalAndWait(CancellationToken.None);
                    refusal = Record.Exception(test.Dispose);
                });
                worker.Start();
                start.SignalAndWait(CancellationToken.None);
                var finished = Record.Exception(test.Finish);
                worker.Join();

                Assert.True(test.Loop.IsFirstFaultDiagnostic(Assert.IsType<OahuFaultException>(finished)));
                if (refusal is not null)
                    Assert.True(test.Loop.IsFirstFaultDiagnostic(
                        Assert.IsType<OahuFaultException>(refusal.InnerException)));
            }
        });

    [Fact]
    public void Dispose_does_not_check_failures()
    {
        var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(Fails));

        test.Dispose();

        Assert.Single(test.TakeFailures());
    }

    [Fact]
    public void Failures_can_be_taken_on_another_thread()
    {
        using var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(Fails));
        IReadOnlyList<OahuFailure>? taken = null;

        var worker = new Thread(() => taken = test.TakeFailures());
        worker.Start();
        worker.Join();

        Assert.Single(taken!);
        test.Finish();
    }

    // A source bound to the test loop, by a set in a run, is set on another thread: a fault, which is thrown to the
    // worker too.
    private static void RaiseFaultOnAWorker(OahuTestLoop test, Screen screen)
    {
        test.Run(() => screen.ViewModel.Count.Set(screen.ViewModel.Count.Current + 1));
        Assert.IsType<OahuFaultException>(OnAWorker(() => screen.ViewModel.Count.Set(9)));
    }

    // Keep the refusal unobserved during the owner's checks, then observe it even if an assertion throws.
    private static void AfterUnobservedRefusal(OahuTestLoop test, Action checkOwner)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var dispose = Task.Run(test.Dispose, cancellation);
        SpinWait.SpinUntil(() => dispose.IsCompleted || cancellation.IsCancellationRequested);
        AggregateException? refusal;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            checkOwner();
        }
        finally
        {
            refusal = dispose.Exception;
        }
        Assert.IsType<InvalidOperationException>(refusal?.InnerException);
    }

    // Runs a test's body on a thread of its own, as the test loop's thread, and rethrows what it threw. A body that
    // fails before its test loop is disposed then leaves that loop on its own thread, not on the test runner's.
    private static void OnItsOwnThread(Action body)
    {
        if (OnAWorker(body) is { } failure)
            ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>
    /// Runs <paramref name="action"/> on a new thread, waits for it, and returns what it threw, if anything.
    /// </summary>
    private static Exception? OnAWorker(Action action)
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

    private sealed class Screen
    {
        public Screen()
        {
            Exporter = new ScreenExporter(ViewModel);
        }

        public ViewModel ViewModel { get; } = new();

        public ScreenExporter Exporter { get; }

        public void Run(int member) => Exporter.Run(member, []);
    }

    private sealed class ViewModel
    {
        public StateSource<int> Count { get; } = new(0);

        public TaskCompletionSource Pending { get; } = new();

        public void Save()
        {
            Count.Set(Count.Current + 1);
            throw new InvalidOperationException("Save broke.");
        }

        public Task Load() => Pending.Task;

        // Ends cancelled when its token is cancelled, on the thread that cancels it: the close's.
        public TaskCompletionSource Waiting { get; } = new();

        public Task Wait(CancellationToken token)
        {
            token.Register(() => Waiting.TrySetCanceled(token));
            return Waiting.Task;
        }
    }

    private sealed class CompletionSink : IOahuSink
    {
        public List<long> Completed { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
        }

        public void Complete(long call) => Completed.Add(call);
    }

    private sealed class ScreenExporter(ViewModel viewModel) : OahuExporter("ScreenViewModel", 0x53435245454E564DUL)
    {
        protected override IDisposable? OpenStream(int stream) => null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case Fails:
                    Call(argument, viewModel.Save);
                    break;
                case FailsLater:
                    CallTask(argument, viewModel.Load);
                    break;
                case Waits:
                    CallTask(argument, viewModel.Wait);
                    break;
                default:
                    // No member has this number: nothing is called, and Run raises the fault.
                    break;
            }
        }
    }
}
