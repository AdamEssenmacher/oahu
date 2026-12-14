using System.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The script that archives the Swift package, run with stand-ins for xcodebuild and plutil, and for mv when a test makes
/// it fail: it puts the XCFramework in place, and any step that fails is its exit code, which the targets make OAHU223.
/// </summary>
public sealed class SwiftBuildScriptTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-swift-script-");

    public SwiftBuildScriptTests()
    {
        Directory.CreateDirectory(Package);
        Directory.CreateDirectory(Tools);

        // xcodebuild archive makes the archive's framework; -create-xcframework makes the folder it is given.
        Tool("xcodebuild", """
            output= archive=
            while (( $# )); do
                case $1 in
                    -archivePath) archive=$2; shift ;;
                    -output) output=$2; shift ;;
                esac
                shift
            done
            if [[ -n $archive ]]; then
                mkdir -p "$archive/Products/usr/local/lib/Screens.framework"
                touch "$archive/Products/usr/local/lib/Screens.framework/Info.plist"
            else
                mkdir -p "$output" && touch "$output/Info.plist"
            fi
            """);
        Tool("plutil", "exit 0");
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private string Package => Path.Combine(_directory.FullName, "Screens");

    private string Tools => Path.Combine(_directory.FullName, "tools");

    private string Work => Path.Combine(_directory.FullName, "work");

    private void Tool(string name, string body)
    {
        var path = Path.Combine(Tools, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private (int ExitCode, string Output) Run()
    {
        var start = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "BuildTargets", "oahu-swift-build.sh"), Package, "Screens",
            "generic/platform=iOS Simulator", "arm64", "Release", "17.0", Work, "com.example.app.Screens", "1.0", "1",
        })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["PATH"] = $"{Tools}:{Environment.GetEnvironmentVariable("PATH")}";
        using var run = Process.Start(start)!;
        var output = run.StandardOutput.ReadToEnd() + run.StandardError.ReadToEnd();
        run.WaitForExit();
        return (run.ExitCode, output);
    }

    [Fact]
    public void A_run_puts_the_XCFramework_in_place_and_leaves_no_staging_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");

        var (exitCode, output) = Run();

        Assert.True(exitCode == 0, output);
        Assert.True(File.Exists(Path.Combine(Work, "Screens.xcframework", "Info.plist")));
        Assert.False(Directory.Exists(Path.Combine(Work, "staged")));
    }

    [Fact]
    public void A_move_that_fails_is_the_scripts_failure_and_says_so()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Tool("mv", "exit 1");

        var (exitCode, output) = Run();

        Assert.Equal(6, exitCode);
        Assert.Contains("Could not move ", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Work, "Screens.xcframework")));
    }
}
