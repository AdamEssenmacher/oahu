using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Conformance;

/// <summary>
/// What a fault does to a running Terminal.Gui app: it ends the process, as on every other host. No test can raise
/// one in the test run, so each test here starts the probe app,
/// <c>tests/terminal/AdamE.Oahu.TerminalGui.FaultProbe</c>, with a scenario, and reads what it wrote and how it ended.
/// </summary>
public sealed class FaultTests
{
    // How long a probe has to end: the app starts, draws, and faults a tenth of a second later.
    private static readonly TimeSpan EndsWithin = TimeSpan.FromSeconds(30);

    private const string OffThread =
        "AdamE.Oahu.OahuFaultException: A state or editable source was set off its loop's thread. A source is changed " +
        "only on the thread of the loop it is bound to: the UI thread.";

    [Fact]
    public void The_probe_runs_to_its_end_when_nothing_faults()
    {
        var (exitCode, output, error) = RunProbe("nothing");
        Assert.True(exitCode == 0, error);
        Assert.Equal(["RETURNED"], output);
    }

    [Theory]
    [InlineData("an observer throws", "ProbeException")]
    [InlineData("a batch that is not valid", "System.InvalidOperationException")]
    [InlineData("a continuation throws", "ProbeException")]
    public void A_fault_on_the_ui_thread_ends_the_process_and_names_its_type(string scenario, string type)
    {
        var (exitCode, output, error) = RunProbe(scenario);

        // The run did not return, and the host's own line names the fault before the process's last words do.
        Assert.Empty(output);
        Assert.Contains("An Oahu fault ends the app: " + type, error, StringComparison.Ordinal);
        AssertEnded(exitCode, error, "An Oahu fault ended the app: " + type + ".");
    }

    [Fact]
    public void A_fault_on_a_worker_thread_ends_the_process_while_the_app_is_running()
    {
        var (exitCode, output, error) = RunProbe("a worker thread");
        Assert.Empty(output);
        Assert.Contains("An Oahu fault ends the app: " + OffThread, error, StringComparison.Ordinal);
        AssertEnded(exitCode, error, "An Oahu fault ended the app: " + OffThread);
    }

    [Fact]
    public void The_apps_fault_handler_has_the_fault_and_the_process_still_ends()
    {
        var (exitCode, output, error) = RunProbe("a fault handler");
        Assert.Equal(["REPORTED ProbeException"], output);
        Assert.DoesNotContain("An Oahu fault ends the app", error, StringComparison.Ordinal);
        AssertEnded(exitCode, error, "An Oahu fault ended the app: ProbeException.");
    }

    [Fact]
    public void A_slow_fault_handler_on_a_worker_finishes_before_the_process_ends()
    {
        // The UI thread stops at its next iteration and stays there. The handler does not wait for it.
        var (exitCode, output, error) = RunProbe("a slow fault handler");
        Assert.Equal(["REPORTING OahuFaultException", "REPORTED"], output);
        AssertEnded(exitCode, error, "An Oahu fault ended the app: " + OffThread);
    }

    // Starts the probe for the scenario, with no terminal, and waits for it to end.
    private static (int ExitCode, string[] Output, string Error) RunProbe(string scenario)
    {
        var probe = typeof(FaultTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FaultProbe").Value!;
        Assert.True(File.Exists(probe), "The probe app is not built: " + probe);
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(probe);
        start.ArgumentList.Add(scenario);

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(EndsWithin))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The probe for '{scenario}' did not end within {EndsWithin.TotalSeconds} seconds.");
        }

        process.WaitForExit();
        return (
            process.ExitCode,
            output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            error.Result);
    }

    // The process was ended by a fail-fast, not by returning, and its last words are the ones expected.
    private static void AssertEnded(int exitCode, string error, string message)
    {
        Assert.NotEqual(0, exitCode);

        // A fail-fast aborts the process: SIGABRT, which a parent sees as 128 + 6.
        if (!OperatingSystem.IsWindows())
            Assert.Equal(134, exitCode);

        var named = error.IndexOf("An Oahu fault ended the app:", StringComparison.Ordinal);
        Assert.True(named >= 0, "The process's error output names no fault: " + error);
        Assert.StartsWith(message, error[named..], StringComparison.Ordinal);
    }
}
