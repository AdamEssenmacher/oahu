using System.Diagnostics;
using System.Text;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The tool's command: its exit codes, its lines on standard output and its diagnostics on standard error, each one
/// line; run in process with the fake emitters, and as a process with <c>dotnet exec</c> on the built tool.
/// </summary>
public sealed class NativeToolTests : IDisposable
{
    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-tool-");

    public void Dispose()
    {
        _stamps.Dispose();
        _directory.Delete(recursive: true);
    }

    private string Assembly => field ??= _stamps.Build("App.Contracts", [StampReaderTests.Screen]).ImplementationPath;

    private (int Exit, string Output, string Error) Run(IReadOnlyDictionary<string, Func<INativeEmitter>>? emitters, CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(args, _directory.FullName, output, error, emitters ?? NativePipelineTests.Fakes(), cancellationToken);
        return (exit, output.ToString(), error.ToString());
    }

    private (int Exit, string Output, string Error) Run(params string[] args) => Run(null, TestContext.Current.CancellationToken, args);

    [Fact]
    public void A_good_run_is_exit_0_with_its_summary_lines_on_standard_output_each_ending_in_a_line_feed()
    {
        var (exit, output, error) = Run("--assembly", Assembly, "--swift-out", "Swift", "--swift-module", "App", "--kotlin-out", "Kotlin", "--kotlin-package", "app");

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        Assert.Equal(
            $"kotlin: 4 written, 0 deleted, 0 unchanged in {Path.Combine(_directory.FullName, "Kotlin")}\n" +
            $"swift: 4 written, 0 deleted, 0 unchanged in {Path.Combine(_directory.FullName, "Swift")}\n",
            output);
    }

    [Fact]
    public void A_check_of_a_stale_folder_is_exit_1_and_an_error_is_exit_2()
    {
        var stale = Run("--assembly", Assembly, "--swift-out", "Swift", "--swift-module", "App", "--check");
        var wrong = Run("--assembly", Assembly, "--swift-out", "Swift", "--swift-module", "App", "--check", "--kotlin-out", "Swift", "--kotlin-package", "app");

        Assert.Equal(1, stale.Exit);
        Assert.StartsWith($"swift: missing {Path.Combine(_directory.FullName, "Swift")}", stale.Output, StringComparison.Ordinal);
        Assert.Equal("", stale.Error);
        Assert.Equal(2, wrong.Exit);
        Assert.Equal("", wrong.Output);
        Assert.StartsWith("oahu-native : error OAHU204: ", wrong.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagnostics_go_to_standard_error_in_the_form_msbuild_reads()
    {
        var (exit, output, error) = Run("--assembly", Assembly, "--swift-out", "Swift", "--swift-module", "");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Equal("oahu-native : error OAHU205: The option --swift-module needs a value.\n", error);
    }

    [Fact]
    public void An_exception_the_tool_does_not_expect_is_one_line_with_no_stack_trace_and_exit_2()
    {
        var emitters = new Dictionary<string, Func<INativeEmitter>>(StringComparer.Ordinal)
        {
            ["swift"] = () => throw new InvalidOperationException("the registry broke\n   at Somewhere()"),
        };

        var (exit, output, error) = Run(emitters, TestContext.Current.CancellationToken, "--assembly", Assembly, "--swift-out", "Swift", "--swift-module", "App");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Equal(
            "oahu-native : error OAHU213: The tool failed: System.InvalidOperationException: the registry broke. This is a bug of AdamE.Oahu.Build.\n",
            error);
        Assert.False(Directory.Exists(Path.Combine(_directory.FullName, "Swift")));
    }

    // A build of the tool without a language's emitter refuses a run that asks for that language as the tool prints it:
    // OAHU212 on one line, exit 2, nothing on standard output, and no folder of the run touched, the other language's
    // included.
    [Fact]
    public void A_run_that_asks_for_a_language_the_build_lacks_is_OAHU212_and_exit_2()
    {
        var emitters = new Dictionary<string, Func<INativeEmitter>>(StringComparer.Ordinal) { ["swift"] = () => new FakeEmitter() };
        var kotlin = Path.Combine(_directory.FullName, "Kotlin");

        var (exit, output, error) = Run(emitters, TestContext.Current.CancellationToken,
            "--assembly", Assembly, "--swift-out", "Swift", "--swift-module", "App", "--kotlin-out", "Kotlin", "--kotlin-package", "app");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Equal(
            $"oahu-native : error OAHU212: [kotlin] this build of the tool has no kotlin emitter, so it cannot generate the kotlin output for {kotlin}. " +
            "Leave the kotlin output out of the run, or use a build of AdamE.Oahu.Build that has its emitter.\n",
            error);
        Assert.False(Directory.Exists(kotlin));
        Assert.False(Directory.Exists(Path.Combine(_directory.FullName, "Swift")));
    }

    [Fact]
    public void A_cancelled_run_is_one_diagnostic_and_exit_2()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var (exit, output, error) = Run(null, cancellation.Token, "--assembly", Assembly, "--swift-out", "Swift", "--swift-module", "App");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Equal("oahu-native : error OAHU214: The run was cancelled. A folder it had begun to write is made current by the next run.\n", error);
        Assert.False(Directory.Exists(Path.Combine(_directory.FullName, "Swift")));
    }

    [Fact]
    public void A_folder_whose_name_has_a_line_break_is_printed_on_one_line()
    {
        try
        {
            Directory.Delete(Directory.CreateDirectory(Path.Combine(_directory.FullName, "Probe\nName")).FullName);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Assert.Skip("This file system does not take a line break in a file name.");
        }

        var (exit, output, _) = Run("--assembly", Assembly, "--swift-out", "Out\nSwift", "--swift-module", "App");

        Assert.Equal(0, exit);
        Assert.Equal($"swift: 4 written, 0 deleted, 0 unchanged in {Path.Combine(_directory.FullName, "Out")}\\nSwift\n", output);
    }

    // The tool built as it ships, run with dotnet exec in another current folder: its streams are UTF-8 with no byte
    // order mark and line feeds only. A usage error is exit 2; exits 0 and 1 are shown in process above, and a Kotlin run
    // below and a Swift run in NativeToolSwiftTests, with the emitters the tool ships.
    [Fact]
    public void The_built_tool_runs_with_dotnet_exec_and_exits_2_on_an_error()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Généré")).FullName;
        File.Copy(Assembly, Path.Combine(folder, "App.Contracts.dll"));
        var (exit, output, error) = Exec(folder, ["--assembly", "App.Contracts.dll", "--swift-out", "Swift"]);

        Assert.Equal(2, exit);
        Assert.Empty(output);
        Assert.False(error.AsSpan().StartsWith(Encoding.UTF8.Preamble), "no byte order mark");
        Assert.DoesNotContain((byte)'\r', error);
        var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(error);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        var line = Assert.Single(text.TrimEnd('\n').Split('\n'));
        Assert.Equal("oahu-native : error OAHU205: The option --swift-out is given without --swift-module: the swift output needs both.", line);
        Assert.False(Directory.Exists(Path.Combine(folder, "Swift")));
        Assert.False(Directory.Exists(Path.Combine(folder, "Kotlin")));
    }

    // The built tool writes Kotlin with the emitter compiled into it.
    [Fact]
    public void The_built_tool_writes_Kotlin_with_dotnet_exec()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Généré")).FullName;
        File.Copy(Assembly, Path.Combine(folder, "App.Contracts.dll"));

        var (exit, output, error) = Exec(folder, ["--assembly", "App.Contracts.dll", "--kotlin-out", "Kotlin", "--kotlin-package", "com.example.app"]);

        Assert.Equal(0, exit);
        Assert.Empty(error);
        var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(output);
        Assert.StartsWith("kotlin: 4 written, 0 deleted, 0 unchanged in ", text, StringComparison.Ordinal);
        Assert.EndsWith($"{Path.DirectorySeparatorChar}Généré{Path.DirectorySeparatorChar}Kotlin\n", text, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(folder, "Kotlin", "com", "example", "app", "ScreenViewModel.kt")));
    }

    private static (int Exit, byte[] Output, byte[] Error) Exec(string currentFolder, string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = currentFolder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "AdamE.Oahu.Build.dll"));
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        var reading = Task.WhenAll(
            process.StandardOutput.BaseStream.CopyToAsync(output, TestContext.Current.CancellationToken),
            process.StandardError.BaseStream.CopyToAsync(error, TestContext.Current.CancellationToken));
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(60)), "the tool ends");
        reading.Wait(TestContext.Current.CancellationToken);
        return (process.ExitCode, output.ToArray(), error.ToArray());
    }
}
