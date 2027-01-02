using System.ComponentModel;
using System.Diagnostics;

namespace AdamE.Oahu.Cli;

/// <summary>What a program the tool ran left: its exit code and everything it wrote.</summary>
internal sealed record ToolResult(int ExitCode, string Output, string Error)
{
    /// <summary>Both streams as one text, for a message.</summary>
    public string Text => (Output + "\n" + Error).Trim();
}

/// <summary>Runs another program, such as <c>dotnet</c>, and waits for it.</summary>
internal static class Tools
{
    /// <summary>
    /// Runs a program in a folder and returns what it wrote. Each argument reaches the program as given, spaces
    /// included. A program that cannot start or runs past the time limit gives exit code 1 and a message saying so.
    /// </summary>
    public static ToolResult Run(string folder, int seconds, string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // Messages the tool reads or passes on are the same on every machine.
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_NOLOGO"] = "1";
        try
        {
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            // Both pipes are read while waiting: a program that fills one it is not read from never exits.
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(seconds * 1000))
            {
                process.Kill(entireProcessTree: true);
                return new(1, "", $"{tool} did not finish in {seconds} seconds.");
            }
            return new(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch (Win32Exception e)
        {
            return new(1, "", $"{tool} could not start: {e.Message}");
        }
    }
}
