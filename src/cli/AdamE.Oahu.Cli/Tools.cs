using System.ComponentModel;
using System.Diagnostics;

namespace AdamE.Oahu.Cli;

internal sealed record Result(int ExitCode, string Output, string Error)
{
    public string Text => (Output + "\n" + Error).Trim();
}

internal static class Tools
{
    // Use ArgumentList so a path with spaces stays one argument. Drain both pipes while waiting.
    public static Result Run(string directory, int seconds, string tool, params string[] args) =>
        Execute(directory, seconds, tool, args, null);

    public static Result Gradle(string root, string wrapper, string[] args) =>
        Execute(root, 180, wrapper, args, root);

    private static Result Execute(string directory, int seconds, string tool, string[] args, string? gradleRoot)
    {
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        if (gradleRoot is not null)
            start.Environment["OAHU_GRADLE_ROOT"] = gradleRoot;
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        try
        {
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(seconds * 1000))
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                return new(1, "", $"{tool} timed out after {seconds} seconds.");
            }
            if (!Task.WaitAll([output, error], 5000))
                return new(1, "", $"{tool} did not close its output.");
            return new(process.ExitCode, output.Result, error.Result);
        }
        catch (Win32Exception e)
        {
            return new(1, "", $"{tool}: {e.Message}");
        }
    }
}
