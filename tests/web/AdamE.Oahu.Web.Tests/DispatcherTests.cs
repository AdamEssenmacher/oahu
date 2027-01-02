using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Web.Tests;

/// <summary>The host as the loop's dispatcher, with its drains run by hand.</summary>
public sealed class DispatcherTests
{
    [Fact]
    public void An_action_runs_in_a_drain_and_not_inside_TryPost()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = 0;

        Assert.True(host.TryPost(() => ran++));

        Assert.Equal(0, ran);
        pump.RunAll();
        Assert.Equal(1, ran);
    }

    [Fact]
    public void Posts_before_a_drain_share_it_and_run_oldest_first()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<int>();

        for (var index = 0; index < 50; index++)
        {
            var value = index;
            Assert.True(host.TryPost(() => ran.Add(value)));
        }

        Assert.Equal(1, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(Enumerable.Range(0, 50), ran);
        Assert.Equal(1, pump.Scheduled);

        host.TryPost(() => ran.Add(50));
        Assert.Equal(2, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(Enumerable.Range(0, 51), ran);
    }

    [Fact]
    public void Posts_made_during_a_drain_wait_for_the_next_one()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var ran = new List<string>();
        host.TryPost(() =>
        {
            ran.Add("first");
            Assert.True(host.TryPost(() => ran.Add("posted by first")));
            ran.Add("first ends");
        });
        host.TryPost(() => ran.Add("second"));

        pump.RunOne();

        Assert.Equal(["first", "first ends", "second"], ran);
        Assert.Equal(2, pump.Scheduled);
        pump.RunOne();
        Assert.Equal(["first", "first ends", "second", "posted by first"], ran);
    }

    [Fact]
    public void A_refused_drain_refuses_the_post_and_queues_nothing()
    {
        var pump = new ManualPump { Refusal = static () => false };
        var host = pump.CreateHost();
        var ran = 0;

        Assert.False(host.TryPost(() => ran++));

        pump.Refusal = null;
        Assert.True(host.TryPost(() => ran += 10));
        pump.RunAll();
        Assert.Equal(10, ran);
    }

    [Fact]
    public void Only_the_creating_thread_is_the_loops_thread()
    {
        var host = new ManualPump().CreateHost();
        var elsewhere = true;
        var thread = new Thread(() => elsewhere = host.IsOnThread);
        thread.Start();
        thread.Join();

        Assert.True(host.IsOnThread);
        Assert.False(elsewhere);
    }

    [Fact]
    public void An_action_that_throws_reaches_the_fault_sink_and_the_batch_goes_on()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var thrown = new ArithmeticException();
        var ran = 0;
        host.TryPost(() => throw thrown);
        host.TryPost(() => ran++);

        pump.RunAll();

        Assert.Same(thrown, Assert.Single(pump.Faults));
        Assert.Equal(1, ran);
    }

    [Fact]
    public void An_observer_hears_a_change_only_after_the_pump_runs()
    {
        var pump = new ManualPump();
        var host = pump.CreateHost();
        using var loop = new OahuLoop(host, host, host);
        var source = new StateSource<int>(0);
        var heard = new List<int>();
        using var subscription = source.Subscribe(new Observer<int>(heard.Add));
        pump.RunAll();
        heard.Clear();

        source.Set(1);
        source.Set(2);

        Assert.Empty(heard);
        pump.RunAll();
        Assert.Equal([2], heard);
        Assert.Empty(pump.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fault_is_told_to_the_page_and_given_to_OnFault_before_the_process_ends(bool pageThrows)
    {
        var page = new FakePage();
        var steps = page.Log;
        if (pageThrows)
            page.Failures["end"] = new InvalidOperationException("The page's function threw.");
        var thrown = new ArithmeticException();
        var host = new WebMainThreadHost(
            new OahuHostOptions { OnFault = fault => steps.Add("fault " + ReferenceEquals(fault, thrown)) },
            page,
            fault => steps.Add("end " + ReferenceEquals(fault, thrown)),
            static message => throw new InvalidOperationException(message),
            new ManualPump().Schedule);
        var error = Console.Error;
        using var written = new StringWriter();
        Console.SetError(written);
        try
        {
            host.HandleFatalFault(thrown);
        }
        finally
        {
            Console.SetError(error);
        }

        // What the page throws does not keep the fault from the app's handler or the process from ending.
        Assert.Equal(["end", "fault True", "end True"], steps);
        Assert.Equal("An Oahu fault ends the app: System.ArithmeticException" + Environment.NewLine, written.ToString());
    }

    [Fact]
    public void The_page_is_told_of_a_fault_also_when_OnFault_throws()
    {
        var page = new FakePage();
        var thrown = new TimeoutException();
        var host = new WebMainThreadHost(
            new OahuHostOptions { OnFault = _ => throw thrown },
            page,
            static _ => throw new InvalidOperationException("The process ended although the handler threw."),
            static message => throw new InvalidOperationException(message),
            new ManualPump().Schedule);
        var error = Console.Error;
        Console.SetError(TextWriter.Null);
        try
        {
            // The loop answers what the sink throws by ending the process itself.
            Assert.Same(thrown, Assert.Throws<TimeoutException>(() => host.HandleFatalFault(new ArithmeticException())));
        }
        finally
        {
            Console.SetError(error);
        }

        Assert.Equal(["end"], page.Log);
    }

    private sealed class Observer<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(T value) => onNext(value);
    }
}
