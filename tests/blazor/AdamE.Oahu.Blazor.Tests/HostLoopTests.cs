using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>A real loop on the host, with the drains run by hand, and what the host does with failures and faults.</summary>
[Collection(ConsoleOutput.Collection)]
public sealed class HostLoopTests
{
    private static readonly string FailureLine =
        "TasksViewModel.save failed: System.IO.IOException" + Environment.NewLine;

    private static readonly string ArithmeticFaultLine =
        "An Oahu fault ends the app: System.ArithmeticException" + Environment.NewLine;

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
    public void An_action_at_a_drains_end_that_throws_is_a_fault_and_the_rest_of_the_end_runs()
    {
        var steps = new List<string>();
        var pump = new ManualPump();
        var host = pump.CreateHost();
        var thrown = new ArithmeticException();
        using var console = new ConsoleOutput();
        host.TryRunAfterDrain(0, () => throw thrown);
        host.TryRunAfterDrain(1, () => steps.Add($"next, in the end of drain {host.Ending}"));

        pump.RunOne();

        Assert.Same(thrown, Assert.Single(pump.Faults));
        Assert.Equal(["next, in the end of drain 1"], steps);
        Assert.Equal(0, host.Ending);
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

    [Fact]
    public void The_defaults_write_a_failure_to_standard_output_and_a_fault_to_standard_error_without_their_messages()
    {
        var ended = 0;
        var host = new BlazorMainThreadHost(null, _ => ended++, NoFailFast, new ManualPump().Schedule);
        using var console = new ConsoleOutput();

        host.ReportFailure(new OahuFailure(new IOException("private"), "TasksViewModel", "save"));
        Assert.Equal(0, ended);
        Assert.Equal(FailureLine, console.Out);
        Assert.Equal("", console.Error);
        host.HandleFatalFault(new ArithmeticException("private"));

        Assert.Equal(1, ended);
        Assert.Equal(FailureLine, console.Out);
        Assert.Equal(ArithmeticFaultLine, console.Error);
    }

    [Fact]
    public void A_fault_is_on_standard_error_before_OnFault_has_it_and_a_failure_is_OnFailure_s_alone()
    {
        using var console = new ConsoleOutput();
        var steps = new List<string>();
        var host = new BlazorMainThreadHost(
            new OahuHostOptions
            {
                OnFailure = _ => steps.Add("failure: " + console.Out + console.Error),
                OnFault = _ => steps.Add("fault: " + console.Error),
            },
            _ => steps.Add("end"),
            NoFailFast,
            new ManualPump().Schedule);

        host.ReportFailure(new OahuFailure(new IOException(), "TasksViewModel", "save"));
        host.HandleFatalFault(new ArithmeticException());

        Assert.Equal(["failure: ", "fault: " + ArithmeticFaultLine, "end"], steps);
        Assert.Equal("", console.Out);
        Assert.Equal(ArithmeticFaultLine, console.Error);
    }

    [Fact]
    public void A_fault_is_on_standard_error_when_OnFault_throws()
    {
        using var console = new ConsoleOutput();
        var thrown = new NotSupportedException();
        var ended = false;
        var host = new BlazorMainThreadHost(
            new OahuHostOptions { OnFault = _ => throw thrown }, _ => ended = true, NoFailFast, new ManualPump().Schedule);

        Assert.Same(thrown, Assert.Throws<NotSupportedException>(() => host.HandleFatalFault(new ArithmeticException())));

        Assert.False(ended);
        Assert.Equal(ArithmeticFaultLine, console.Error);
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
        using var console = new ConsoleOutput();

        state.Set(1);
        harness.Pump.RunAll();

        Assert.IsType<ArithmeticException>(Assert.Single(harness.Unhandled));
        Assert.Empty(harness.Pump.Faults);
        Assert.Equal(
            "Blazor could not handle an exception of an Oahu component, System.ArithmeticException: " +
            "System.NotSupportedException" + Environment.NewLine,
            console.Error);
        Assert.Equal("", console.Out);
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
