using System.Text;

namespace AdamE.Oahu.Build;

/// <summary>
/// The native code generator's command: <c>dotnet exec AdamE.Oahu.Build.dll</c> with the arguments
/// <see cref="NativeCommandLine"/> reads.
/// </summary>
/// <remarks>
/// <para>
/// <b>Exit codes.</b> 0 when the run succeeded, warnings or not; 1 when it checked, with no error, and a write would
/// change a folder; 2 for any error: of the command line, a contract, an emitter, a folder, the tool itself, or a cancelled
/// run.
/// </para>
/// <para>
/// <b>Output.</b> Standard output has the run's lines, as <see cref="PipelineResult.Lines"/> says; standard error has its
/// diagnostics, each as MSBuild reads one from a tool: <c>/abs/App.Contracts.dll : error OAHU231: [kotlin] …</c>, or
/// <c>oahu-native</c> in place of the path when it is about no assembly. Both are UTF-8 without a byte order mark,
/// each line ends in a line feed, and every line is one line: a line break or control character in a path or a message
/// is written as an escape.
/// </para>
/// <para>
/// <b>Failures.</b> An exception the tool does not expect is <see cref="NativeRules.ToolFailed"/>, with its type and the
/// first line of its message, and no stack trace: that names the bug without a log too long to read in a build's
/// output. Ctrl+C cancels the run, which stops at its next check and gives <see cref="NativeRules.Cancelled"/>; a
/// second Ctrl+C ends the process at once. What a cancelled write had begun, the next run repairs.
/// </para>
/// </remarks>
internal static class NativeTool
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Runs the tool on the process's arguments, current folder, standard output and standard error.</summary>
    internal static int Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, @event) =>
        {
            // The first Ctrl+C asks the run to stop; a second one is not held back.
            @event.Cancel = !cancellation.IsCancellationRequested;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            using var output = Writer(Console.OpenStandardOutput());
            using var error = Writer(Console.OpenStandardError());
            return Run(args, Environment.CurrentDirectory, output, error, NativeEmitters.All, cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    /// <summary>Runs the tool: reads the arguments, runs the pipeline, and prints its lines and diagnostics.</summary>
    /// <param name="args">The arguments.</param>
    /// <param name="currentFolder">The absolute path relative paths are resolved against.</param>
    /// <param name="output">Takes the run's lines.</param>
    /// <param name="error">Takes the diagnostics.</param>
    /// <param name="emitters">The emitters, by language.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The exit code.</returns>
    internal static int Run(
        IReadOnlyList<string> args, string currentFolder, TextWriter output, TextWriter error,
        IReadOnlyDictionary<string, Func<INativeEmitter>> emitters, CancellationToken cancellationToken)
    {
        try
        {
            var (request, errors) = NativeCommandLine.Read(args, currentFolder);
            if (request is null)
            {
                foreach (var each in errors)
                    Print(error, each.ToString());
                return 2;
            }

            var result = NativePipeline.Run(request, emitters, cancellationToken);
            foreach (var diagnostic in result.Diagnostics)
                Print(error, diagnostic.ToString());
            foreach (var line in result.Lines)
                Print(output, line);
            // Opt-in records for the CLI. Keep paths out of MSBuild's diagnostic and escaping syntax.
            if (result.ExitCode != 2 && Environment.GetEnvironmentVariable("OAHU_NATIVE_CHANGES") == "1")
            {
                foreach (var file in result.Changes)
                    Print(output, $"oahu-change-v1 {file.Change} {Convert.ToBase64String(Utf8.GetBytes(file.Path))}");
                Print(output, $"oahu-change-v1 end {result.Changes.Length}");
            }
            return result.ExitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Print(error, new NativeDiagnostic(NativeRules.Cancelled, NativeSeverity.Error,
                "The run was cancelled. A folder it had begun to write is made current by the next run.", null).ToString());
            return 2;
        }
        catch (Exception exception)
        {
            Print(error, new NativeDiagnostic(NativeRules.ToolFailed, NativeSeverity.Error,
                $"The tool failed: {exception.GetType().FullName}: {EmitContext.Bounded(exception.Message)}. This is a bug of AdamE.Oahu.Build.", null).ToString());
            return 2;
        }
    }

    // A line, on one line, ending in a line feed.
    private static void Print(TextWriter writer, string line)
    {
        writer.Write(NativeDiagnostic.OneLine(line));
        writer.Write('\n');
    }

    private static StreamWriter Writer(Stream stream) => new(stream, Utf8) { AutoFlush = true, NewLine = "\n" };
}
