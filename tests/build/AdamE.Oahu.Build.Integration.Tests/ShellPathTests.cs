using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// Paths that hold what a shell reads as its own syntax, given to the commands the targets run: Exec runs them with
/// /bin/sh on macOS and Linux and with cmd on Windows. The folders' names hold, for /bin/sh, a variable, a backtick pair
/// and a command substitution that would make a file named <c>marker</c>; and for cmd, a variable, a lone percent sign,
/// an ampersand, a caret and an exclamation mark. Each path must reach the command as MSBuild holds it, and no command
/// in it may run.
/// </summary>
public sealed class ShellPathTests
{
    private const string Awkward = "oahu-shell $name `echo t` $(touch marker) %TEMP% 100% & ^!-";

    // Any file named marker under the folder: a command in a path that ran.
    private static string[] Markers(AppBuild app) =>
        [.. Directory.EnumerateFiles(app.Root, "marker*", SearchOption.AllDirectories)];

    // The generator, copied into a folder of the same kind, as a NuGet packages folder can be.
    private static string Generator(AppBuild app)
    {
        var folder = Directory.CreateDirectory(Path.Combine(app.Root, "tools " + Awkward)).FullName;
        foreach (var file in new[] { "AdamE.Oahu.Build.dll", "AdamE.Oahu.Build.deps.json", "AdamE.Oahu.Build.runtimeconfig.json" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(folder, file));
        return Path.Combine(folder, "AdamE.Oahu.Build.dll");
    }

    [Fact]
    public void The_generator_runs_from_and_for_a_folder_whose_name_is_shell_syntax_and_runs_none_of_it()
    {
        using var app = new AppBuild(folder: Awkward);
        var generator = $"-p:OahuNativeToolPath={Generator(app)}";

        app.Build(generator).Succeeded();
        app.MSBuild("-t:OahuCheckNative", generator).Succeeded();

        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], app.SwiftFiles);
        Assert.Empty(Markers(app));
    }

    // The Swift build's commands, which run on macOS alone, through the targets with stand-ins for xcodebuild and plutil:
    // the links to the runtime's XCFrameworks, and the script that builds the package, which a Debug build runs as xcodebuild build.
    [Fact]
    public void The_Swift_build_runs_for_a_package_and_a_runtime_whose_paths_are_shell_syntax_and_runs_none_of_it()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The Swift build runs on macOS.");

        using var app = new AppBuild(folder: Awkward, appItems: """<OahuSwiftPackage Include="Screens" />""");
        var package = Directory.CreateDirectory(Path.Combine(app.Root, "App", "Screens")).FullName;
        File.WriteAllText(Path.Combine(package, "Package.swift"), "// swift-tools-version: 5.9\n");
        var runtime = Path.Combine(app.Root, "runtime " + Awkward);
        foreach (var module in new[] { "OahuRuntime", "OahuSwiftUI" })
        {
            Directory.CreateDirectory(Path.Combine(runtime, $"{module}.xcframework"));
            File.WriteAllText(Path.Combine(runtime, $"{module}.xcframework", "Info.plist"), "");
        }

        var tools = Directory.CreateDirectory(Path.Combine(app.Root, "stand-ins")).FullName;
        Tool(tools, "plutil", "exit 0");
        Tool(tools, "xcodebuild", """
            action=$1 output= derived= framework=
            while (( $# )); do
                case $1 in
                    -derivedDataPath) derived=$2; shift ;;
                    -framework) framework=$2; shift ;;
                    -output) output=$2; shift ;;
                esac
                shift
            done
            if [[ $action == build ]]; then
                mkdir -p "$derived/Build/Products/Debug-iphonesimulator/PackageFrameworks/Screens.framework"
                touch "$derived/Build/Products/Debug-iphonesimulator/PackageFrameworks/Screens.framework/Info.plist"
            else
                mkdir -p "$output/ios-arm64-simulator" && cp -R "$framework" "$output/ios-arm64-simulator/" && touch "$output/Info.plist"
            fi
            """);
        app.Variables["PATH"] = $"{tools}:{Environment.GetEnvironmentVariable("PATH")}";
        app.Build("-t:Restore").Succeeded();

        // The archive's condition is read before its dependencies run, so the settings run first, as in a build.
        app.MSBuild(
            "-t:_OahuSwiftSettings;_OahuArchiveSwiftPackage", "-p:TargetPlatformIdentifier=ios", "-p:RuntimeIdentifier=iossimulator-arm64",
            "-p:SupportedOSPlatformVersion=17.0", $"-p:OahuSwiftRuntimeFolder={runtime}").Succeeded();

        foreach (var module in new[] { "OahuRuntime", "OahuSwiftUI" })
        {
            Assert.Equal(
                Path.Combine(runtime, $"{module}.xcframework"),
                new DirectoryInfo(Path.Combine(package, ".oahu", "OahuRuntime", $"{module}.xcframework")).LinkTarget);
        }

        Assert.True(File.Exists(Path.Combine(app.Root, "App", "obj", "Debug", AppBuild.Framework, "iossimulator-arm64", "oahu", "swift", "Screens.xcframework", "Info.plist")));
        Assert.Empty(Markers(app));
    }

    private static void Tool(string folder, string name, string body)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
