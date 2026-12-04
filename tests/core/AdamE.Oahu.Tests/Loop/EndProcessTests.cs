using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// What a fault does to a real process, through <c>OahuLoop.EndProcess</c> and the default <c>HandleFatalFault</c>. Those end
/// the process they are called in, so no test can call them in the test run: each test here starts the probe app,
/// <c>tests/core/AdamE.Oahu.EndProcessProbe</c>, with a scenario, and reads what it wrote and how it ended.
/// </summary>
public sealed class EndProcessTests
{
    // What the probe exits with when its fault did not end the process.
    private const int ReturnedExitCode = 0;

    private const string OffThreadMessage =
        "A state or editable source was set off its loop's thread. A source is changed only on the thread of the loop " +
        "it is bound to: the UI thread.";

    // How the end of the app names a fault of Oahu's own: by its type and its message, which Oahu wrote.
    private const string NamedOffThread = "An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: " + OffThreadMessage;

    // The last words of a process whose crash handlers returned: the end of the app, then the fault written out.
    private static readonly string Fault =
        Named("System.InvalidOperationException") + Environment.NewLine +
        "System.InvalidOperationException: The observer broke.";

    private static readonly string OffThread =
        NamedOffThread + Environment.NewLine + "AdamE.Oahu.OahuFaultException: " + OffThreadMessage;

    [Fact]
    public void A_fault_in_a_turn_ends_the_process_there_after_the_sinks_report_and_the_unhandled_exception_event()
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
        AssertEnded(exitCode, error, Another(Named("System.InvalidOperationException")));
    }

    [Fact]
    public void Two_threads_that_fault_at_once_run_the_handlers_once()
    {
        var (exitCode, output, error) = RunProbe("two threads at once");

        // Both faults are reported. One thread ends the process, and the other waits for it to.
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
        AssertEnded(exitCode, error, Deadline(NamedOffThread));
    }

    [Fact]
    public void The_deadline_ends_the_process_without_the_faults_text_when_that_needs_the_lock_the_handler_waits_for()
    {
        var (exitCode, output, error) = RunProbe(
            "a handler and the fault's text that need a lock held by the faulting thread");

        Assert.Equal(
            [
                "REPORTED FaultNeedingLock",
                "HANDLER 1|OahuFaultException|FaultNeedingLock|the loop's thread|in a turn: True",
                "LOGGER WAITING FOR LOCK",
            ],
            output);
        AssertEnded(exitCode, error, Deadline(Named("FaultNeedingLock")));
    }

    [Fact]
    public void The_deadline_ends_the_process_when_the_faults_text_blocks()
    {
        var (exitCode, output, error) = RunProbe("a fault whose text blocks");

        // The text is read before the handlers run, so they do not run.
        Assert.Equal(["TEXT LOCK TAKEN", "REPORTED FaultNeedingLock"], output);
        AssertEnded(exitCode, error, Deadline(Named("FaultNeedingLock")));
    }

    [Fact]
    public void A_handler_that_waits_for_a_thread_that_faults_cannot_keep_the_process_from_ending()
    {
        var (exitCode, output, error) = RunProbe("a handler that waits for a thread that faults");

        // The other thread's fault is reported, and it waits for the first to end the process. The handlers do not run
        // for it, and the deadline ends the process with the first fault.
        Assert.Equal(
            [
                "REPORTED InvalidOperationException",
                "HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True",
                "REPORTED OahuFaultException",
            ],
            output);
        AssertEnded(exitCode, error, Deadline(Named("System.InvalidOperationException")));
    }

    [Fact]
    public void A_fault_whose_text_raises_another_ends_the_process_with_the_first()
    {
        var (exitCode, output, error) = RunProbe("a fault whose text raises another");

        // Its text is read before the crash handlers run. The fault that raises is reported and ends the process at
        // once, with the first, and the handlers do not run.
        Assert.Equal(["REPORTED FaultWithText", "REPORTED InvalidOperationException"], output);
        AssertEnded(exitCode, error, Another(Named("FaultWithText")));
    }

    [Fact]
    public void A_sink_that_implements_nothing_ends_the_process_the_same_way()
    {
        var (exitCode, output, error) = RunProbe("the default sink");

        Assert.Equal(["HANDLER 1|OahuFaultException|InvalidOperationException|the loop's thread|in a turn: True"], output);
        AssertEnded(exitCode, error, Fault);
    }

    // How the end of the app names a fault that is not Oahu's own: by its type alone.
    private static string Named(string type) => "An Oahu fault ended the app: " + type + ".";

    // The last words when the deadline ended the process. The fault is named, and not written out.
    private static string Deadline(string named) => named + " The app's crash handlers did not return within 5 seconds.";

    // The last words when the app's code raised another fault while the process was ending.
    private static string Another(string named) => named + " Another fault was raised while the process was ending.";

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
