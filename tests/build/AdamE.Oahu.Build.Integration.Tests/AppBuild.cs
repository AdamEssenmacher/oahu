using System.Diagnostics;
using System.Security;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>What one run of <c>dotnet</c> gave: its exit code and everything it printed.</summary>
internal sealed record BuildRun(int ExitCode, string Output)
{
    /// <summary>Fails with what the run printed unless it succeeded.</summary>
    internal BuildRun Succeeded()
    {
        Assert.True(ExitCode == 0, Output);
        return this;
    }
}

/// <summary>
/// A throwaway app in a folder of its own: a library of contracts, and an app that references it and the package's build
/// targets, as an app that references AdamE.Oahu.Build does, with the build targets of AdamE.Oahu.iOS, which an iOS app
/// has with them. The app generates Swift into <c>Swift/Generated</c>, in the
/// module that <c>SwiftModule</c> names, and declares a target ordered after <c>OahuGenerateNative</c> by its name, which
/// stands in for a target that builds the generated files: when it runs, it writes whether they are there.
/// </summary>
/// <remarks>
/// The folder's name holds a space, an ampersand, an apostrophe and an é, which the targets must pass to the tool
/// intact, and read back from it in the tool's UTF-8, as on Windows they would otherwise not.
/// </remarks>
internal sealed class AppBuild : IDisposable
{
    private readonly DirectoryInfo _directory;

    /// <summary>A contract, with the native name <c>CounterViewModel</c>.</summary>
    internal const string Counter = """
        using AdamE.Oahu;

        namespace App.Screens;

        [OahuContract]
        public interface ICounterViewModel
        {
            IOahuState<int> Count { get; }

            void Increment();
        }
        """;

    /// <summary>The framework the library and the app target: the one that runs these tests.</summary>
    internal static readonly string Framework = $"net{Environment.Version.Major}.0";

    /// <param name="contract">The library's one source file.</param>
    /// <param name="appItems">The app's items in place of its one <c>OahuNativeLanguage</c>.</param>
    /// <param name="targetFrameworks">
    /// The app's <c>TargetFrameworks</c>, in place of its one <c>TargetFramework</c>: it then imports the targets as NuGet
    /// does, in each framework's build and not in the build of the project as a whole, and references the library in
    /// <see cref="Framework"/>'s build alone.
    /// </param>
    /// <param name="targetsIn">
    /// The one framework whose build imports the targets, as NuGet imports them where the package is referenced alone;
    /// unset, each framework's build does.
    /// </param>
    /// <param name="folder">The start of the name of the folder that holds the projects.</param>
    /// <param name="appFramework">The app's one <c>TargetFramework</c>, in place of <see cref="Framework"/>.</param>
    /// <param name="appProperties">More of the app's properties.</param>
    /// <param name="macHost">The app has the build targets of AdamE.Oahu.macOS, in place of AdamE.Oahu.iOS's.</param>
    internal AppBuild(
        string contract = Counter, string? appItems = null, string? targetFrameworks = null, string? targetsIn = null,
        string folder = "oahu-native-build R&D'é-", string? appFramework = null, string? appProperties = null, bool macHost = false)
    {
        _directory = Directory.CreateTempSubdirectory(folder);
        Directory.CreateDirectory(Path.Combine(Root, "Contracts"));
        Directory.CreateDirectory(Path.Combine(Root, "App"));
        File.WriteAllText(Path.Combine(Root, "Contracts", "Contracts.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="{Escaped(Beside("Props", "AdamE.Oahu.props"))}" />
              <PropertyGroup>
                <TargetFramework>{Framework}</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{Escaped(Beside("AdamE.Oahu.dll"))}" />
                <Analyzer Include="{Escaped(Beside("AdamE.Oahu.Analyzers.dll"))}" />
              </ItemGroup>
            </Project>
            """);
        WriteContract(contract);
        var frameworks = targetFrameworks is null
            ? $"<TargetFramework>{appFramework ?? Framework}</TargetFramework>"
            : $"<TargetFrameworks>{targetFrameworks}</TargetFrameworks>";
        var inFramework = (targetFrameworks, targetsIn) switch
        {
            (null, _) => "",
            (_, null) => """ Condition="'$(TargetFramework)' != ''" """,
            _ => $""" Condition="'$(TargetFramework)' == '{targetsIn}'" """,
        };
        var library = targetFrameworks is null ? "" : $""" Condition="'$(TargetFramework)' == '{Framework}'" """;
        // A test of the targets alone sets the app's platform as a global property, -p:TargetPlatformIdentifier=android,
        // for a project of no platform's framework. With that, the SDK imports the Android workload, and a build that
        // resolves references, as generation does, fails with NETSDK1147 where none is installed, as in CI's build job.
        // So the workload's resolver is off for it, and the platform and its version taken as supported, the version
        // Android's API level 37, which restore needs and Clean checks against SupportedOSPlatformVersion: the
        // targets run with no Android SDK on every machine. The contracts library builds for no platform. An app of a
        // platform's framework, as net11.0-android, is untouched.
        File.WriteAllText(Path.Combine(Root, "Directory.Build.props"), """
            <Project>
              <PropertyGroup Condition="'$(TargetPlatformIdentifier)' == 'android'">
                <MSBuildEnableWorkloadResolver>false</MSBuildEnableWorkloadResolver>
                <TargetPlatformSupported>true</TargetPlatformSupported>
                <TargetPlatformVersion>37.0</TargetPlatformVersion>
                <TargetPlatformVersionSupported>true</TargetPlatformVersionSupported>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(Root, "App", "App.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="{Escaped(Beside("BuildTargets", "AdamE.Oahu.Build.props"))}"{inFramework}/>
              <PropertyGroup>
                {frameworks}
                <OahuNativeToolPath>{Escaped(Beside("AdamE.Oahu.Build.dll"))}</OahuNativeToolPath>
                <OahuPreviewRunnerPath>{Escaped(Beside("AdamE.Oahu.Build.PreviewRunner.dll"))}</OahuPreviewRunnerPath>
                <SwiftModule Condition="'$(SwiftModule)' == ''">Screens</SwiftModule>
                {appProperties}
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Contracts/Contracts.csproj" GlobalPropertiesToRemove="TargetPlatformIdentifier"{library}/>
                {appItems ?? """<OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="$(SwiftModule)" />"""}
              </ItemGroup>
              <Import Project="{Escaped(Beside("BuildTargets", "AdamE.Oahu.Build.targets"))}"{inFramework}/>
              <Import Project="{Escaped(macHost ? Beside("MacTargets", "AdamE.Oahu.macOS.targets") : Beside("IosTargets", "AdamE.Oahu.iOS.targets"))}"{inFramework}/>
              <Target Name="AfterGeneration" AfterTargets="OahuGenerateNative" Condition="'$(DesignTimeBuild)' != 'true' and '@(OahuNativeLanguage)' != ''">
                <WriteLinesToFile File="$(IntermediateOutputPath)after-generation" Lines="$([System.IO.File]::Exists('Swift/Generated/.oahu-generated'))" Overwrite="true" />
              </Target>
            </Project>
            """);
        File.WriteAllText(Path.Combine(Root, "App", "Program.cs"), "internal static class Program { private static void Main() { } }");
    }

    /// <summary>
    /// The folder that holds the two projects, every link on its path followed, as the build sees it: the system's
    /// temporary folder is reached through one on macOS.
    /// </summary>
    internal string Root => field ??= Real(_directory.FullName);

    /// <summary>Environment variables of each run of <c>dotnet</c>, over the test's own.</summary>
    internal Dictionary<string, string> Variables { get; } = [];

    /// <summary>The folder the app generates Swift into.</summary>
    internal string Swift => Path.Combine(Root, "App", "Swift", "Generated");

    /// <summary>The file the stand-in for a later target writes when it runs: <c>True</c> when the files were there.</summary>
    internal string AfterGeneration => Path.Combine(Root, "App", "obj", "Debug", Framework, "after-generation");

    /// <summary>The app's compiled assembly.</summary>
    internal string Compiled => Path.Combine(Root, "App", "obj", "Debug", Framework, "App.dll");

    /// <summary>The generated Swift files, by name.</summary>
    internal string[] SwiftFiles => Directory.Exists(Swift)
        ? [.. Directory.EnumerateFiles(Swift, "*.swift").Select(Path.GetFileName).Order(StringComparer.Ordinal)!]
        : [];

    /// <summary>Replaces the contracts library's one source file.</summary>
    internal void WriteContract(string contract) => File.WriteAllText(Path.Combine(Root, "Contracts", "Contract.cs"), contract);

    /// <summary>Builds the app, and the library with it.</summary>
    internal BuildRun Build(params string[] arguments) => Dotnet(["build", "App/App.csproj", .. arguments]);

    /// <summary>Runs <c>dotnet msbuild</c> on the app.</summary>
    internal BuildRun MSBuild(params string[] arguments) => Dotnet(["msbuild", "App/App.csproj", .. arguments]);

    /// <summary>Runs <c>dotnet</c> in the folder that holds the projects, with the arguments given.</summary>
    internal BuildRun Run(params string[] arguments) => Dotnet(arguments);

    public void Dispose()
    {
        try
        {
            _directory.Delete(recursive: true);
        }
        catch (IOException)
        {
            // A build that was still ending holds a file. The folder is the system's temporary one.
        }
    }

    /// <summary>
    /// Writes a stand-in for one of the runtime's XCFrameworks into the folder: the Info.plist that xcodebuild writes for
    /// one slice of the platform, <c>ios</c> or <c>macos</c>, which the targets read, and no slice.
    /// </summary>
    internal static void WriteXCFramework(string folder, string module, string platform)
    {
        var framework = Directory.CreateDirectory(Path.Combine(folder, $"{module}.xcframework")).FullName;
        File.WriteAllText(Path.Combine(framework, "Info.plist"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0">
            <dict>
            	<key>AvailableLibraries</key>
            	<array>
            		<dict>
            			<key>LibraryIdentifier</key>
            			<string>slice</string>
            			<key>LibraryPath</key>
            			<string>{module}.framework</string>
            			<key>SupportedArchitectures</key>
            			<array>
            				<string>arm64</string>
            			</array>
            			<key>SupportedPlatform</key>
            			<string>{platform}</string>
            		</dict>
            	</array>
            	<key>CFBundlePackageType</key>
            	<string>XFWK</string>
            </dict>
            </plist>
            """);
    }

    internal static string Real(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var real = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            real = Path.Combine(real, part);
            if (new DirectoryInfo(real).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                real = target.FullName;
        }

        return real;
    }

    // A file beside the test assembly, where its build put it.
    internal static string Beside(params string[] path) => Path.Combine([AppContext.BaseDirectory, .. path]);

    private BuildRun Dotnet(string[] arguments)
    {
        // No compiler server and no build nodes are left running, and none that is running is used: each build loads the
        // targets and the generator this test run built.
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in arguments.Concat(["-nologo", "--disable-build-servers", "-p:UseSharedCompilation=false", "-nodeReuse:false"]))
            start.ArgumentList.Add(argument);

        // The build is the throwaway app's own: nothing of the build that started these tests is passed on.
        foreach (var variable in start.Environment.Keys.Where(key =>
            key.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase) || key.StartsWith("DOTNET_CLI_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(variable);
        }

        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        foreach (var (name, value) in Variables)
            start.Environment[name] = value;

        using var run = Process.Start(start)!;
        var output = run.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = run.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!run.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            run.Kill(entireProcessTree: true);
            throw new TimeoutException($"dotnet {string.Join(' ', arguments)} did not end in five minutes.");
        }

        return new BuildRun(run.ExitCode, output.Result + errors.Result);
    }

    // A path as a project file's attribute or property holds it: escaped for MSBuild, which reads %, $, @, ', ;, * and ?
    // in it as its own syntax, then for XML.
    internal static string Escaped(string path) =>
        SecurityElement.Escape(path.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("$", "%24", StringComparison.Ordinal).Replace("@", "%40", StringComparison.Ordinal)
            .Replace("'", "%27", StringComparison.Ordinal).Replace(";", "%3B", StringComparison.Ordinal)
            .Replace("*", "%2A", StringComparison.Ordinal).Replace("?", "%3F", StringComparison.Ordinal));
}
