using System.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The script that builds the Swift package, run with stand-ins for xcodebuild and plutil, and for mv when a test makes
/// it fail: it puts the XCFramework in place, and any step that fails is its exit code, which the targets make OAHU223.
/// </summary>
public sealed class SwiftBuildScriptTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-swift-script-");

    public SwiftBuildScriptTests()
    {
        Directory.CreateDirectory(Package);
        Directory.CreateDirectory(Tools);

        // Each run's arguments go in calls. xcodebuild archive makes the archive's framework; xcodebuild build makes the
        // framework in the derived data's products, unless NO_FRAMEWORK is set; -create-xcframework copies the framework
        // it is given into the folder it makes.
        Tool("xcodebuild", """
            echo "$*" >> "$(dirname "$0")/calls"
            action=$1 output= archive= derived= framework=
            while (( $# )); do
                case $1 in
                    -archivePath) archive=$2; shift ;;
                    -derivedDataPath) derived=$2; shift ;;
                    -framework) framework=$2; shift ;;
                    -output) output=$2; shift ;;
                esac
                shift
            done
            case $action in
                archive)
                    mkdir -p "$archive/Products/usr/local/lib/Screens.framework"
                    touch "$archive/Products/usr/local/lib/Screens.framework/Info.plist" ;;
                build)
                    if [[ -z ${NO_FRAMEWORK:-} ]]; then
                        mkdir -p "$derived/Build/Products/Debug-iphonesimulator/PackageFrameworks/Screens.framework"
                        touch "$derived/Build/Products/Debug-iphonesimulator/PackageFrameworks/Screens.framework/Info.plist"
                    fi ;;
                *)
                    mkdir -p "$output/ios-arm64-simulator" && cp -R "$framework" "$output/ios-arm64-simulator/" && touch "$output/Info.plist" ;;
            esac
            """);
        Tool("plutil", "exit 0");
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private string Package => Path.Combine(_directory.FullName, "Screens");

    private string Tools => Path.Combine(_directory.FullName, "tools");

    private string Work => Path.Combine(_directory.FullName, "work");

    // The framework a Debug build makes, in the derived data's products.
    private string Built => Path.Combine(Work, "DerivedData", "Build", "Products", "Debug-iphonesimulator", "PackageFrameworks", "Screens.framework");

    // The first word of each xcodebuild run's arguments, in order.
    private string[] Actions => [.. File.ReadAllLines(Path.Combine(Tools, "calls")).Select(call => call.Split(' ')[0])];

    private void Tool(string name, string body)
    {
        var path = Path.Combine(Tools, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private (int ExitCode, string Output) Run(string configuration = "Release", bool noFramework = false)
    {
        var start = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "BuildTargets", "oahu-swift-build.sh"), Package, "Screens",
            "generic/platform=iOS Simulator", "arm64", configuration, "17.0", Work, "com.example.app.Screens", "1.0", "1",
        })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["PATH"] = $"{Tools}:{Environment.GetEnvironmentVariable("PATH")}";
        if (noFramework)
            start.Environment["NO_FRAMEWORK"] = "1";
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
        Assert.Equal(["archive", "-create-xcframework"], Actions);
        Assert.True(File.Exists(Path.Combine(Work, "Screens.xcframework", "ios-arm64-simulator", "Screens.framework", "Info.plist")));
        Assert.False(Directory.Exists(Path.Combine(Work, "staged")));
    }

    // Debug is xcodebuild build, which builds again only what changed: the framework is the one in the build's products,
    // and an archive an earlier run left, as one of the script before Debug was built, is removed.
    [Fact]
    public void A_Debug_run_builds_takes_the_build_s_framework_and_removes_an_earlier_archive()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Directory.CreateDirectory(Path.Combine(Work, "archive.xcarchive", "Products", "usr", "local", "lib", "Screens.framework"));

        var (exitCode, output) = Run("Debug");

        Assert.True(exitCode == 0, output);
        Assert.Equal(["build", "-create-xcframework"], Actions);
        Assert.True(File.Exists(Path.Combine(Work, "Screens.xcframework", "ios-arm64-simulator", "Screens.framework", "Info.plist")));
        Assert.True(File.Exists(Path.Combine(Built, "Info.plist")));
        Assert.False(Directory.Exists(Path.Combine(Work, "archive.xcarchive")));
    }

    // A framework an earlier build left in the products, which this build did not make, as when the product is no longer
    // a dynamic library, is not taken: its Info.plist is removed before the build, so the script refuses it.
    [Fact]
    public void A_Debug_build_that_makes_no_framework_is_refused_though_an_earlier_one_is_in_the_products()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Directory.CreateDirectory(Built);
        File.WriteAllText(Path.Combine(Built, "Info.plist"), "");

        var (exitCode, output) = Run("Debug", noFramework: true);

        Assert.Equal(3, exitCode);
        Assert.Contains("The build made no Screens.framework", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Work, "Screens.xcframework")));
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
