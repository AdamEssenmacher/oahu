using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// A real Android app with a Gradle module, built with the Android workload: it generates Kotlin into the module and
/// builds the module before the Android SDK reads the app's Android libraries, once for an app built for several
/// runtime identifiers, and not in a design-time build. The module's Gradle build is <see cref="GradleStub"/>, at the
/// project's folder. Each build is slow, so there are few; a machine without the workload skips them.
/// </summary>
public sealed class AndroidBuildTests : IDisposable
{
    private static readonly Lazy<bool> WorkloadInstalled = new(() =>
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            // Standard error is left to the console: a pipe that is never read can fill and block the probe.
            RedirectStandardOutput = true,
        };
        foreach (var argument in new[] { "workload", "list" })
            start.ArgumentList.Add(argument);
        using var run = Process.Start(start)!;
        var output = run.StandardOutput.ReadToEnd();
        run.WaitForExit();
        return Regex.IsMatch(output, @"^android\s", RegexOptions.Multiline);
    });

    private readonly AppBuild _app;

    public AndroidBuildTests()
    {
        Assert.SkipUnless(WorkloadInstalled.Value, "The Android workload is not installed.");
        _app = new AppBuild(
            appFramework: $"{AppBuild.Framework}-android",
            appProperties: """
                <SupportedOSPlatformVersion>28</SupportedOSPlatformVersion>
                <ApplicationId>com.example.app</ApplicationId>
                <RuntimeIdentifiers Condition="'$(Two)' == 'true'">android-arm64;android-x64</RuntimeIdentifiers>
                <OahuAndroidMavenRepository>$(MSBuildProjectDirectory)/../maven</OahuAndroidMavenRepository>
                <OahuAndroidVersion>1.0.0</OahuAndroidVersion>
                """,
            appItems: """<OahuGradleModule Include="Screens" Package="com.example.screens" />""");
        Directory.CreateDirectory(Path.Combine(_app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "Screens", "build.gradle.kts"), "plugins { }\n");
        Directory.CreateDirectory(Path.Combine(_app.Root, "maven"));
        _gradle = new GradleStub(Path.Combine(_app.Root, "App"), Path.Combine(_app.Root, "gradle-stub"));
    }

    private readonly GradleStub _gradle;

    public void Dispose() => _app.Dispose();

    private string Generated => Path.Combine(_app.Root, "App", "Screens", "src", "main", "kotlin", "generated");

    // The generator's summary line, one for each run, which normal verbosity shows.
    private static int Generations(BuildRun run) => Regex.Matches(run.Output, @"kotlin: \d+ written, \d+ deleted, \d+ unchanged in ").Count;

    // Where each target first runs in the app's build, by the detailed log's line for it.
    private static int At(BuildRun run, string target)
    {
        var line = run.Output.Split('\n').Select((text, index) => (text, index)).FirstOrDefault(entry =>
            entry.text.Contains($"Target \"{target}\" in file ", StringComparison.Ordinal)
            && entry.text.Contains($"{Path.DirectorySeparatorChar}App{Path.DirectorySeparatorChar}App.csproj\"", StringComparison.Ordinal));
        Assert.True(line.text is not null, $"The app's build ran no {target}.");
        return line.index;
    }

    // In one node, so that the log's lines are in the order the targets ran.
    [Fact]
    public void An_Android_build_generates_into_the_module_before_the_SDK_reads_the_apps_Android_libraries()
    {
        var run = _app.Build("-v:d", "-m:1").Succeeded();

        Assert.Equal(1, Generations(run));
        Assert.True(File.Exists(Path.Combine(Generated, "com", "example", "screens", "CounterViewModel.kt")));
        Assert.True(File.Exists(Path.Combine(Generated, ".oahu-generated")));
        Assert.True(At(run, "AndroidPrepareForBuild") < At(run, "OahuGenerateNative"));
        Assert.True(At(run, "OahuGenerateNative") < At(run, "OahuBuildGradleModule"));
        Assert.True(At(run, "OahuBuildGradleModule") < At(run, "_VerifyJavaDependencies"));
        Assert.True(At(run, "OahuBuildGradleModule") < At(run, "_CategorizeAndroidLibraries"));
        Assert.Single(_gradle.Runs);
        Assert.True(At(run, "_CategorizeAndroidLibraries") < At(run, "ResolveReferences"));
        Assert.True(At(run, "ResolveReferences") < At(run, "CoreCompile"));
    }

    // The SDK compiles once, in the app's build, and then runs a build for each identifier that resolves what it
    // publishes, and runs neither AndroidPrepareForBuild nor CoreCompile.
    [Fact]
    public void An_app_built_for_two_runtime_identifiers_generates_once()
    {
        var run = _app.Build("-p:Two=true", "-v:n").Succeeded();

        Assert.Equal(1, Generations(run));
        Assert.Single(_gradle.Runs);
        Assert.True(File.Exists(Path.Combine(Generated, "com", "example", "screens", "CounterViewModel.kt")));
    }

    // Uninstall, RunTests and the SDK's run and debugger targets run AndroidPrepareForBuild and read no Android library:
    // run alone, as they run it, it neither writes the module nor fails on one that is not a Gradle module, and runs no
    // Gradle.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_preparation_alone_generates_nothing_and_checks_no_module(bool script)
    {
        _app.Build("-t:Restore").Succeeded();
        if (!script)
            File.Delete(Path.Combine(_app.Root, "App", "Screens", "build.gradle.kts"));

        var run = _app.MSBuild("-t:AndroidPrepareForBuild", "-v:n").Succeeded();

        Assert.Equal(0, Generations(run));
        Assert.False(Directory.Exists(Generated));
        Assert.DoesNotContain("OAHU216", run.Output, StringComparison.Ordinal);
        Assert.Empty(_gradle.Runs);
    }

    // As Visual Studio and Rider build a project to read its references and compiler options, on every edit.
    [Fact]
    public void A_design_time_build_generates_nothing_and_the_check_builds_the_library_it_reads()
    {
        _app.Build("-t:Restore").Succeeded();

        _app.MSBuild(
            "-t:Compile", "-p:DesignTimeBuild=true", "-p:BuildingProject=false",
            "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true", "-v:d").Succeeded();

        Assert.False(Directory.Exists(Generated));
        Assert.Empty(_gradle.Runs);

        // The check, from a checkout whose library a design-time build did not build: it builds the library and reads
        // its contracts, and finds their files missing.
        Assert.False(File.Exists(Path.Combine(_app.Root, "Contracts", "bin", "Debug", AppBuild.Framework, "Contracts.dll")));
        var check = _app.MSBuild("-t:OahuCheckNative", "-v:n", "-clp:NoSummary");

        Assert.NotEqual(0, check.ExitCode);
        Assert.Contains($"kotlin: missing {Path.Combine(Generated, "com", "example", "screens", "CounterViewModel.kt")}", check.Output, StringComparison.Ordinal);
        Assert.Contains("error OAHU217: ", check.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Generated));
    }
}
