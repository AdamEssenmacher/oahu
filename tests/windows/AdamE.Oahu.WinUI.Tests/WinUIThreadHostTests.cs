using System.Collections.Concurrent;
using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.WinUI.Tests;

public sealed class WinUIThreadHostTests
{
    [Fact]
    public void State_changes_immediately_but_observers_hear_the_settled_value_on_the_next_turn()
    {
        var queue = new ManualQueue();
        var host = queue.CreateHost();
        using var loop = host.CreateLoop();
        var state = new StateSource<int>(41);
        var values = new List<int>();
        using var observation = state.Subscribe(new Observer(values.Add));

        state.Set(42);
        state.Set(43);
        Assert.Equal(43, state.Current);
        Assert.Equal([41], values);

        queue.RunOne();
        Assert.Equal([41, 43], values);
        Assert.Empty(queue.Actions);
        Assert.Empty(queue.Ended);
    }

    [Fact]
    public void UI_and_worker_posts_share_the_queue_and_a_post_from_a_callback_waits_its_turn()
    {
        var queue = new ManualQueue();
        var host = queue.CreateHost();
        var steps = new List<int>();
        Assert.True(host.IsOnThread);
        Assert.True(host.TryPost(() =>
        {
            steps.Add(1);
            Assert.True(host.TryPost(() => steps.Add(3)));
        }));

        bool? workerOnThread = null;
        bool? accepted = null;
        var worker = new Thread(() =>
        {
            workerOnThread = host.IsOnThread;
            accepted = host.TryPost(() => steps.Add(host.IsOnThread ? 2 : -1));
        });
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.False(workerOnThread);
        Assert.True(accepted);
        Assert.Empty(steps);

        queue.RunOne();
        Assert.Equal([1], steps);
        queue.RunOne();
        queue.RunOne();
        Assert.Equal([1, 2, 3], steps);
        Assert.Empty(queue.Actions);
    }

    [Fact]
    public void Refusal_stops_delivery_but_a_worker_fault_still_ends_the_process_on_that_worker()
    {
        var queue = new ManualQueue();
        var steps = new List<(string Step, Exception Cause, int Thread)>();
        var options = new OahuHostOptions
        {
            OnFault = cause => steps.Add(("report", cause, Environment.CurrentManagedThreadId)),
        };
        var host = new WinUIThreadHost(queue.Post, options,
            cause => steps.Add(("end", cause, Environment.CurrentManagedThreadId)));
        using var loop = host.CreateLoop();
        var state = new StateSource<int>(0);
        var values = new List<int>();
        using var observation = state.Subscribe(new Observer(values.Add));

        queue.Refuse = true;
        state.Set(1);
        queue.Refuse = false;
        state.Set(2);
        Assert.Equal(1, queue.Posts);
        Assert.Empty(queue.Actions);
        Assert.Equal([0], values);
        Assert.Empty(steps);

        var fault = new ArithmeticException();
        var worker = new Thread(() => state.ReportFault(fault));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.Equal([("report", fault, worker.ManagedThreadId), ("end", fault, worker.ManagedThreadId)], steps);
        Assert.Equal(1, queue.Posts);
    }

    [Fact]
    public void A_throwing_observer_faults_the_loop_with_the_original_exception()
    {
        var queue = new ManualQueue();
        var faults = new List<Exception>();
        var host = queue.CreateHost(new OahuHostOptions { OnFault = faults.Add });
        using var loop = host.CreateLoop();
        var state = new StateSource<int>(0);
        var error = new ArithmeticException();
        using var observation = state.Subscribe(new Observer(value =>
        {
            if (value == 1)
                throw error;
        }));
        state.Set(1);
        queue.RunOne();
        Assert.Same(error, Assert.Single(faults));
        Assert.Same(error, Assert.Single(queue.Ended));
    }

    [Fact]
    public void The_failure_handler_receives_the_contract_and_member_without_ending_the_app()
    {
        var queue = new ManualQueue();
        var failures = new List<OahuFailure>();
        var host = queue.CreateHost(new OahuHostOptions { OnFailure = failures.Add });
        var failure = new OahuFailure(new IOException(), "Tasks", "save");
        host.ReportFailure(failure);
        Assert.Same(failure, Assert.Single(failures));
        Assert.Empty(queue.Ended);
    }

    [Fact]
    public void The_loop_uses_the_supplied_trace_handler_and_rejects_a_second_loop()
    {
        var queue = new ManualQueue();
        Action<OahuTraceEvent> trace = _ => { };
        var host = queue.CreateHost(new OahuHostOptions { OnTrace = trace });
        using var loop = host.CreateLoop();
        Assert.Same(trace, loop.OnTrace);
        Assert.Throws<InvalidOperationException>(() => queue.CreateHost().CreateLoop());
    }

    [Fact]
    public void A_failure_handler_that_throws_faults_the_loop()
    {
        var queue = new ManualQueue();
        var error = new InvalidOperationException();
        var faults = new List<Exception>();
        var host = queue.CreateHost(new OahuHostOptions { OnFailure = _ => throw error, OnFault = faults.Add });
        using var loop = host.CreateLoop();
        using var exporter = new FailingExporter();
        exporter.Run(0, []);
        Assert.Same(error, Assert.Single(faults));
        Assert.Same(error, Assert.Single(queue.Ended));
    }

    // Exercise the loop's failure path. A view's own direct method calls do not go through that path.
    private sealed class FailingExporter() : OahuExporter("Probe", 1)
    {
        protected override IDisposable? OpenStream(int stream) => null;
        protected override void CallMember(int member, ReadOnlySpan<byte> argument) =>
            Call(argument, static () => throw new IOException());
    }

    private sealed class ManualQueue
    {
        internal readonly ConcurrentQueue<Action> Actions = new();
        internal readonly List<Exception> Ended = [];
        internal bool Refuse;
        internal int Posts;

        internal WinUIThreadHost CreateHost(OahuHostOptions? options = null) => new(Post, options, Ended.Add);

        internal bool Post(Action action)
        {
            Interlocked.Increment(ref Posts);
            if (Refuse)
                return false;
            Actions.Enqueue(action);
            return true;
        }

        internal void RunOne()
        {
            Assert.True(Actions.TryDequeue(out var action));
            action();
        }
    }

    private sealed class Observer(Action<int> receive) : IObserver<int>
    {
        public void OnNext(int value) => receive(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}
