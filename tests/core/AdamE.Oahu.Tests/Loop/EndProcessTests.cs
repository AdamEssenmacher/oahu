using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// What a fault does to a real process, through the default <c>EndApp</c> and <c>OahuLoop.EndProcess</c>. Those end
/// the process they are called in, so no test can call them in the test run: each test here starts the probe app,
/// <c>tests/core/AdamE.Oahu.EndProcessProbe</c>, with a scenario, and reads what it wrote and how it ended.
/// </summary>
public sealed class EndProcessTests
{
    // What the probe exits with when its fault did not end the process.
    private const int ReturnedExitCode = 0;

    private const string Fault = "An Oahu fault ended the app: System.InvalidOperationException: The observer broke.";

    private const string OffThread =
        "An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: A state or editable source was set off its " +
        "loop's thread.";

    [Fact]
    public void A_fault_in_a_turn_ends_the_process_there_after_the_report_and_the_unhandled_exception_event()
    {
        var (exitCode, output, error) = RunProbe("a turn");

        // Reported, then the app's crash handlers, on the loop's thread with the turn still running, and no more.
        Assert.Equal(
            ["REPORTED InvalidOperationException", "HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True"],
            output);
        AssertEnded(exitCode, error, Fault);
    }

    [Fact]
    public void A_fault_on_another_thread_ends_the_process_on_that_thread()
    {
        var (exitCode, output, error) = RunProbe("another thread");

        Assert.Equal(
            ["REPORTED OahuFaultException", "HANDLER 1|OahuFaultException|OahuFaultException|another thread|in a turn: False"],
            output);
        AssertEnded(exitCode, error, OffThread);
    }

    [Theory]
    [InlineData("a handler that throws")]
    [InlineData("an app that marks exceptions handled")]
    public void Nothing_the_apps_handlers_do_keeps_the_process_running(string scenario)
    {
        var (exitCode, output, error) = RunProbe(scenario);

        Assert.Equal(
            ["REPORTED InvalidOperationException", "HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True"],
            output);
        AssertEnded(exitCode, error, Fault);
    }

    [Fact]
    public void A_handler_that_faults_runs_once_and_the_process_ends_with_the_first_fault()
    {
        var (exitCode, output, error) = RunProbe("a handler that faults");

        // The handler's own fault is reported, and ends the process at once: the handlers do not run for it, and the
        // handler that raised it does not go on.
        Assert.Equal(
            [
                "REPORTED InvalidOperationException",
                "HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True",
                "REPORTED InvalidOperationException",
            ],
            output);
        AssertEnded(exitCode, error, Fault);
    }

    [Fact]
    public void Two_threads_that_fault_at_once_run_the_handlers_once()
    {
        var (exitCode, output, error) = RunProbe("two threads at once");

        // Both faults are reported. One thread ends the process, and the other waits for it.
        Assert.Equal(
            [
                "HANDLER 1|OahuFaultException|OahuFaultException|another thread|in a turn: False",
                "REPORTED OahuFaultException",
                "REPORTED OahuFaultException",
            ],
            output.Order());
        AssertEnded(exitCode, error, OffThread);
    }

    [Fact]
    public void A_background_fault_as_the_app_exits_keeps_the_process_alive_until_the_fault_ends_it()
    {
        var (exitCode, output, error) = RunProbe("a background fault as the app exits");

        Assert.Equal(
            [
                "REPORTED OahuFaultException",
                "HANDLER 1|OahuFaultException|OahuFaultException|another thread|in a turn: False",
                "HANDLER FOREGROUND: True",
                "MAIN RETURNING",
                "HANDLER DONE",
            ],
            output);
        AssertEnded(exitCode, error, OffThread);
    }

    [Fact]
    public void A_single_fault_ends_the_process_even_if_its_crash_handler_deadlocks()
    {
        var (exitCode, output, error) = RunProbe("a handler that needs a lock held by the faulting thread");

        Assert.Equal(
            [
                "REPORTED OahuFaultException",
                "HANDLER 1|OahuFaultException|OahuFaultException|another thread|in a turn: False",
                "LOGGER WAITING FOR LOCK",
            ],
            output);
        AssertEnded(exitCode, error, OffThread);
    }

    [Fact]
    public void A_handler_that_waits_for_a_thread_that_faults_cannot_keep_the_process_from_ending()
    {
        var (exitCode, output, error) = RunProbe("a handler that waits for a thread that faults");

        // The other thread's fault is reported. It waits for the first to end the process, then ends it itself, with
        // the first fault, and the handlers do not run for it.
        Assert.Equal(
            [
                "REPORTED InvalidOperationException",
                "HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True",
                "REPORTED OahuFaultException",
            ],
            output);
        AssertEnded(exitCode, error, Fault);
    }

    [Fact]
    public void A_fault_whose_Message_raises_another_reaches_the_sink_first()
    {
        var (exitCode, output, error) = RunProbe("a fault whose Message raises another");

        // Both reach the sink, the first first. Reading the first's message raised the second, which ends the process.
        Assert.Equal(
            [
                "REPORTED FaultWithMessage",
                "REPORTED InvalidOperationException",
                "HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True",
            ],
            output);
        AssertEnded(exitCode, error, "An Oahu fault ended the app: System.InvalidOperationException: Raised as the message was read.");
    }

    [Fact]
    public void A_sink_of_its_own_that_calls_EndProcess_last_ends_the_process_the_same_way()
    {
        var (exitCode, output, error) = RunProbe("a sink of its own");

        Assert.Equal(
            [
                "REPORTED InvalidOperationException",
                "FLUSHED",
                "HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True",
            ],
            output);
        AssertEnded(exitCode, error, Fault);
    }

    // Starts the probe for the scenario with the host that runs these tests, and waits for it to end.
    private static (int ExitCode, string[] Output, string Error) RunProbe(string scenario)
    {
        var probe = typeof(EndProcessTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "EndProcessProbe").Value!;
        Assert.True(File.Exists(probe), "The probe app is not built: " + probe);

        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(probe);
        start.ArgumentList.Add(scenario);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(TimeSpan.FromMinutes(1)))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The probe for '{scenario}' did not end.");
        }

        process.WaitForExit();
        return (
            process.ExitCode,
            output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            error.Result);
    }

    // The process did not exit of its own accord, and the fault its last words name first is the one expected.
    private static void AssertEnded(int exitCode, string error, string message)
    {
        Assert.NotEqual(ReturnedExitCode, exitCode);
        var named = error.IndexOf("An Oahu fault ended the app:", StringComparison.Ordinal);
        Assert.True(named >= 0, "The process's error output names no fault: " + error);
        Assert.StartsWith(message, error[named..]);
    }
}
