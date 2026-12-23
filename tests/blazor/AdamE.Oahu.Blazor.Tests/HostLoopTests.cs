using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>A real loop on the host, with the drains run by hand, and what the host does with failures and faults.</summary>
public sealed class HostLoopTests
{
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

        source.Set(3);
        Assert.Equal([2], heard);
        pump.RunAll();
        Assert.Equal([2, 3], heard);
        Assert.Empty(pump.Faults);
        Assert.Null(loop.GetFirstFault());
    }

    [Fact]
    public void A_failing_method_reaches_OnFailure_with_its_contract()
    {
        var failures = new List<OahuFailure>();
        var host = new ManualPump().CreateHost(new OahuHostOptions { OnFailure = failures.Add });
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();

        exporter.Run(0, []);

        var failure = Assert.Single(failures);
        Assert.Same(ProbeExporter.Thrown, failure.Exception);
        Assert.Equal("Probe", failure.ContractName);
        Assert.Null(loop.GetFirstFault());
    }

    [Fact]
    public void A_failure_handler_that_throws_is_a_fault_which_OnFault_has_before_the_process_ends()
    {
        var steps = new List<string>();
        var thrown = new InvalidOperationException("The failure handler threw.");
        var host = new BlazorMainThreadHost(
            new OahuHostOptions
            {
                OnFailure = _ => throw thrown,
                OnFault = fault => steps.Add("fault " + ReferenceEquals(fault, thrown)),
            },
            fault => steps.Add("end " + ReferenceEquals(fault, thrown)),
            NoFailFast,
            new ManualPump().Schedule);
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();

        exporter.Run(0, []);

        Assert.Equal(["fault True", "end True"], steps);
    }

    [Fact]
    public void A_posted_action_that_throws_is_a_fault_and_the_rest_of_the_batch_runs()
    {
        var steps = new List<string>();
        var pump = new ManualPump();
        var host = new BlazorMainThreadHost(
            new OahuHostOptions { OnFault = fault => steps.Add("fault " + fault.Message) },
            fault => steps.Add("end " + fault.Message),
            NoFailFast,
            pump.Schedule);
        host.TryPost(static () => throw new InvalidOperationException("thrown"));
        host.TryPost(() => steps.Add("next"));

        pump.RunOne();

        Assert.Equal(["fault thrown", "end thrown", "next"], steps);
    }

    [Fact]
    public void A_fault_handler_that_throws_fails_fast_naming_both_types()
    {
        var ended = false;
        var messages = new List<string>();
        var pump = new ManualPump();
        var host = new BlazorMainThreadHost(
            new OahuHostOptions { OnFault = static _ => throw new NotSupportedException() },
            _ => ended = true,
            messages.Add,
            pump.Schedule);
        host.TryPost(static () => throw new ArithmeticException());

        pump.RunOne();

        Assert.False(ended);
        var message = Assert.Single(messages);
        Assert.Contains(typeof(ArithmeticException).FullName!, message, StringComparison.Ordinal);
        Assert.Contains(typeof(NotSupportedException).FullName!, message, StringComparison.Ordinal);
    }

    // This test and the next are the only ones that write to standard error, which the whole process shares.
    [Fact]
    public void The_defaults_write_the_types_to_standard_error_and_leave_the_messages_out()
    {
        var ended = 0;
        var host = new BlazorMainThreadHost(null, _ => ended++, NoFailFast, new ManualPump().Schedule);
        var original = Console.Error;
        using var written = new StringWriter();
        Console.SetError(written);
        try
        {
            host.ReportFailure(new OahuFailure(new IOException("private"), "TasksViewModel", "save"));
            Assert.Equal(0, ended);
            host.HandleFatalFault(new ArithmeticException("private"));
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.Equal(1, ended);
        Assert.Equal(
            "TasksViewModel.save failed: System.IO.IOException" + Environment.NewLine +
            "An Oahu fault ends the app: System.ArithmeticException" + Environment.NewLine,
            written.ToString());
    }

    [Fact]
    public void An_exception_that_Blazor_cannot_handle_is_written_to_standard_error_and_is_no_fault()
    {
        using var harness = new ComponentHarness { HandlingFailure = new NotSupportedException("private") };
        var state = new StateSource<int>(0);
        harness.Show(new Script
        {
            OnInitialized = component => component.ObserveState(state),
            ShouldRender = () => state.Current == 0 ? true : throw new ArithmeticException("private"),
        });
        var original = Console.Error;
        using var written = new StringWriter();
        Console.SetError(written);
        try
        {
            state.Set(1);
            harness.Pump.RunAll();
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.IsType<ArithmeticException>(Assert.Single(harness.Unhandled));
        Assert.Empty(harness.Pump.Faults);
        Assert.Equal(
            "Blazor could not handle an exception of an Oahu component, System.ArithmeticException: " +
            "System.NotSupportedException" + Environment.NewLine,
            written.ToString());
    }

    private static void NoFailFast(string message) =>
        throw new InvalidOperationException("Unexpected fail-fast: " + message);

    private sealed class Observer<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error) => throw new InvalidOperationException("Unexpected error.", error);

        public void OnNext(T value) => onNext(value);
    }
}
