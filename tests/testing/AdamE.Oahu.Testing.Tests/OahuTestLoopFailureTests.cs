using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// Failures in the test loop: a method called through an exporter that threw, or whose task failed. The test loop
/// records them, the test takes them, and <see cref="OahuTestLoop.Finish"/> checks that it did.
/// </summary>
public sealed class OahuTestLoopFailureTests
{
    private const int Fails = 0;
    private const int FailsLater = 1;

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
        Assert.Equal("Save broke.", Assert.Single(test.TakeFailures()).Message);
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

        // The task is complete, but its continuation may still be waiting to post the report.
        // RunPosted drains only work already queued. Keep pumping until the report arrives.
        IReadOnlyList<Exception> failures = [];
        Assert.True(SpinWait.SpinUntil(() =>
        {
            test.RunPosted();
            failures = test.TakeFailures();
            return failures.Count != 0;
        }, test.RunTimeout), "The exporter did not report the completed task's failure.");

        Assert.Same(failure, Assert.Single(failures));
        test.Finish();
    }

    [Fact]
    public void Finish_throws_a_failure_the_test_never_took()
    {
        var test = new OahuTestLoop();
        var screen = new Screen();
        test.Run(() => screen.Run(Fails));

        var thrown = Assert.Throws<InvalidOperationException>(test.Finish);

        Assert.StartsWith("The test loop finished with 1 failure(s) the test never took", thrown.Message);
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
        IReadOnlyList<Exception>? taken = null;

        var worker = new Thread(() => taken = test.TakeFailures());
        worker.Start();
        worker.Join();

        Assert.Single(taken!);
        test.Finish();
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
                default:
                    // No member has this number: nothing is called, and Run raises the fault.
                    break;
            }
        }
    }
}
