using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// What a fault does to a real process, through <c>OahuLoop.EndProcess</c> and the default <c>HandleFatalFault</c>. Those end
/// the process they are called in, so no test can call them in the test run: each test here starts the probe app,
/// <c>tests/core/AdamE.Oahu.EndProcessProbe</c>, with a scenario, and reads what it wrote and how it ended.
/// </summary>
/// <remarks>
/// Each scenario runs on CoreCLR, and on NativeAOT when the environment variable <c>OAHU_END_PROCESS_PROBE_NATIVE</c>
/// names a NativeAOT build of the probe, which <c>dotnet publish tests/core/AdamE.Oahu.EndProcessProbe -c Release</c>
/// makes. Without it, the NativeAOT cases are skipped.
/// </remarks>
public sealed class EndProcessTests
{
    // The environment variable that names the probe's NativeAOT executable.
    private const string NativeProbe = "OAHU_END_PROCESS_PROBE_NATIVE";

    // How long a probe has to end. The fail-fast takes well under a second; the rest is the process starting.
    private static readonly TimeSpan EndsWithin = TimeSpan.FromSeconds(20);

    private const string OffThreadMessage =
        "A state or editable source was set off its loop's thread. A source is changed only on the thread of the loop " +
        "it is bound to: the UI thread.";

    // How the end of the app names a fault of Oahu's own: by its type and its message, which Oahu wrote.
    private const string OffThread = "An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: " + OffThreadMessage;

    public static TheoryData<string> Runtimes => ["CoreCLR", "NativeAOT"];

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_fault_in_a_turn_ends_the_process_there_once_the_sink_has_it(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a turn");

        // The sink has it, and the process ends: the app's crash handler does not run, and the turn does not go on.
        Assert.Equal(["REPORTED InvalidOperationException"], output);
        AssertEnded(exitCode, error, Named("System.InvalidOperationException"));
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_fault_on_another_thread_ends_the_process_on_that_thread(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "another thread");

        Assert.Equal(["REPORTED OahuFaultException"], output);
        AssertEnded(exitCode, error, OffThread);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_fault_on_a_background_thread_ends_the_process_though_the_main_thread_returns_while_the_sink_has_it(
        string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a background thread as the app returns");

        // The main thread returned, and the process did not end with it: the sink, still at work, ended it.
        Assert.Equal(["REPORTED OahuFaultException", "RETURNED"], output);
        AssertEnded(exitCode, error, OffThread);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_sink_that_implements_nothing_ends_the_process_the_same_way(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "the default sink");

        Assert.Empty(output);
        AssertEnded(exitCode, error, Named("System.InvalidOperationException"));
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void An_app_that_marks_exceptions_handled_does_not_keep_the_process_running(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "an app that marks exceptions handled");

        Assert.Equal(["REPORTED InvalidOperationException"], output);
        AssertEnded(exitCode, error, Named("System.InvalidOperationException"));
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void Two_threads_that_fault_at_once_end_the_process_once(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "two threads at once");

        // Each fault reaches its sink, unless the other has ended the process first. Neither thread goes on.
        Assert.InRange(output.Length, 1, 2);
        Assert.All(output, line => Assert.Equal("REPORTED OahuFaultException", line));
        AssertEnded(exitCode, error, OffThread);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_fault_whose_text_blocks_ends_the_process_without_reading_it(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a fault whose text blocks");

        Assert.Equal(["TEXT LOCK TAKEN", "REPORTED FaultNeedingLock"], output);
        AssertEnded(exitCode, error, Named("FaultNeedingLock"));
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_fault_whose_text_raises_another_ends_the_process_without_reading_it(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a fault whose text raises another");

        Assert.Equal(["REPORTED FaultWithText"], output);
        AssertEnded(exitCode, error, Named("FaultWithText"));
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_fault_whose_text_blocks_on_its_second_read_ends_the_process_after_the_sink_read_it_once(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a sink that reads the fault's text once");

        // The sink reads the message to log it. Nothing reads it again: not Oahu, and not the runtime.
        Assert.Equal(["REPORTED FaultReadOnce: Read once."], output);
        AssertEnded(exitCode, error, Named("FaultReadOnce"));
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_culture_whose_formats_and_name_block_does_not_keep_the_process_from_ending(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a culture that blocks");

        Assert.Equal(["CULTURE SET", "REPORTED InvalidOperationException"], output);
        AssertEnded(exitCode, error, Named("System.InvalidOperationException"));
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_rule_broken_on_a_thread_whose_culture_blocks_ends_the_process_once_the_sink_has_it(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a rule broken on a thread whose culture blocks");

        // Where the rule was broken is recorded without asking the thread's culture, which would block the fault before
        // the sink has it.
        Assert.Equal(["WORKER ENTERED", "REPORTED OahuFaultException"], output);
        AssertEnded(exitCode, error, OffThread);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_sink_that_throws_has_the_loop_end_the_process_naming_the_fault_and_what_the_sink_threw(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a sink that throws");

        Assert.Equal(["REPORTED InvalidOperationException"], output);
        AssertEnded(
            exitCode,
            error,
            "An Oahu fault ended the app: System.InvalidOperationException. The fault sink threw " +
            "System.InvalidOperationException as it handled it.");
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_widened_forwarding_adapter_caches_the_derived_value_until_the_source_changes(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a widened forwarding adapter");

        Assert.True(exitCode == 0, error);
        Assert.Equal(["draft draft 1", "published published 2"], output);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_keyed_list_over_a_connection_replays_delivers_and_disconnects(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a connected keyed list");

        Assert.True(exitCode == 0, error);
        Assert.Equal(["Clear { } Insert { Index = 0, Item = a }, Insert { Index = 1, Item = b }, disconnected"], output);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_keyed_list_over_an_observable_collection_follows_it_and_its_items(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "an observable collection");

        Assert.True(exitCode == 0, error);
        Assert.Equal(
            ["Clear { } Insert { Index = 0, Item = a }, Insert { Index = 1, Item = b }, Remove { Index = 0 } Insert { Index = 0, Item = c }"],
            output);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_keyed_list_over_a_collection_of_row_states_follows_it_and_its_items_states(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a collection of row states");

        // The read before the turn has the new row; the turn delivers it, and after the last observer a read maps afresh.
        Assert.True(exitCode == 0, error);
        Assert.Equal(
            [
                "Clear { } Insert { Index = 0, Item = a }, Insert { Index = 1, Item = b }, c b, " +
                "Remove { Index = 0 } Insert { Index = 0, Item = c }, d b",
            ],
            output);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_keyed_list_over_a_collection_property_follows_its_replacement(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a collection property");

        Assert.True(exitCode == 0, error);
        Assert.Equal(["Clear { } Insert { Index = 0, Item = a }, Insert { Index = 1, Item = b }"], output);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void A_state_over_a_property_and_one_over_a_command_deliver_their_changes(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "a property and a command");

        Assert.True(exitCode == 0, error);
        Assert.Equal(["count 0, can 0, count 3, can 1"], output);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public void An_editable_over_a_property_delivers_what_its_setter_settles_on(string runtime)
    {
        var (exitCode, output, error) = RunProbe(runtime, "an editable property");

        Assert.True(exitCode == 0, error);
        Assert.Equal(["count 0, count 3, count 5"], output);
    }

    // How the end of the app names a fault that is not Oahu's own: by its type alone.
    private static string Named(string type) => "An Oahu fault ended the app: " + type + ".";

    // Starts the probe for the scenario on the runtime, and waits for it to end.
    private static (int ExitCode, string[] Output, string Error) RunProbe(string runtime, string scenario)
    {
        var start = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (runtime == "NativeAOT")
        {
            var native = Environment.GetEnvironmentVariable(NativeProbe);
            if (string.IsNullOrEmpty(native))
                Assert.Skip($"{NativeProbe} does not name a NativeAOT build of the probe.");
            Assert.True(File.Exists(native), $"{NativeProbe} names no file: " + native);
            start.FileName = native;
        }
        else
        {
            var probe = typeof(EndProcessTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "EndProcessProbe").Value!;
            Assert.True(File.Exists(probe), "The probe app is not built: " + probe);
            start.FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
            start.ArgumentList.Add(probe);
        }

        start.ArgumentList.Add(scenario);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(EndsWithin))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The probe for '{scenario}' on {runtime} did not end within {EndsWithin.TotalSeconds} seconds.");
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
        Assert.StartsWith(message, error[named..]);
    }
}
