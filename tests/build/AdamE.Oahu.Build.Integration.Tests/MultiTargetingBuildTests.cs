using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// An app with several target frameworks, whose builds run at the same time under <c>-m</c>: a language in each of them is
/// <c>OAHU225</c> before any of them runs, and a language of one framework generates in that framework's build alone. The
/// frameworks are the one that runs these tests and the one before it, which need no workload on any system.
/// </summary>
public sealed class MultiTargetingBuildTests
{
    private static readonly string Earlier = $"net{Environment.Version.Major - 1}.0";

    private static readonly string Both = $"{AppBuild.Framework};{Earlier}";

    // The generator's summary line, one for each run, which normal verbosity shows.
    private static int Generations(BuildRun run) => Regex.Matches(run.Output, @"swift: \d+ written, \d+ deleted, \d+ unchanged in ").Count;

    // Built with dotnet msbuild, which leaves out the summary that repeats each error, so each error is one line.
    [Fact]
    public void A_language_in_each_frameworks_build_is_one_error_that_says_how_to_condition_it_and_nothing_is_generated()
    {
        using var app = new AppBuild(targetFrameworks: Both);
        app.Build("-t:Restore").Succeeded();

        var run = app.MSBuild("-m", "-v:n", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU225: "));
        Assert.Contains(
            "error OAHU225: App targets several frameworks, and its OahuNativeLanguage item swift in Swift/Generated is in each framework's build, so their generator runs would write that folder at the same time. Condition the item on one framework, as with Condition=\"'$(TargetFramework)' == 'net11.0-ios'\".",
            run.Output, StringComparison.Ordinal);
        Assert.Equal(0, Generations(run));
        Assert.False(Directory.Exists(app.Swift));
        Assert.False(Directory.Exists(Path.GetDirectoryName(app.Compiled)));
    }

    // Each item is its own error, and a condition true without a TargetFramework is seen too: this check cannot tell it
    // from one true in each framework's build.
    [Fact]
    public void Each_language_seen_without_a_framework_is_its_own_error()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="Screens" />
            <OahuNativeLanguage Include="swift" Folder="Other/Generated" Name="Other" Condition="'$(TargetFramework)' != '{Earlier}'" />
            """);

        app.Build("-t:Restore").Succeeded();

        var run = app.MSBuild("-clp:NoSummary");

        Assert.Equal(2, Regex.Matches(run.Output, "error OAHU225: ").Count);
        Assert.Contains("OahuNativeLanguage item swift in Other/Generated is in each framework's build", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_language_conditioned_on_one_framework_generates_once_in_its_build()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="Screens" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            """);

        var run = app.Build("-m", "-v:n").Succeeded();

        Assert.DoesNotContain("OAHU225", run.Output, StringComparison.Ordinal);
        Assert.Equal(1, Generations(run));
        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], app.SwiftFiles);
        Assert.Equal(["True"], File.ReadAllLines(app.AfterGeneration));
    }

    // As dotnet build -f, or an IDE's build of one framework: there is no build of the project as a whole.
    [Fact]
    public void One_frameworks_build_alone_generates_its_languages()
    {
        using var app = new AppBuild(targetFrameworks: Both);

        var run = app.Build("-f", AppBuild.Framework, "-v:n").Succeeded();

        Assert.DoesNotContain("OAHU225", run.Output, StringComparison.Ordinal);
        Assert.Equal(1, Generations(run));
        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], app.SwiftFiles);
    }

    // The build of the project as a whole still runs, for one framework's build.
    [Fact]
    public void TargetFrameworks_of_one_framework_generates_once_with_no_error()
    {
        using var app = new AppBuild(targetFrameworks: AppBuild.Framework);

        var run = app.Build("-v:n").Succeeded();

        Assert.DoesNotContain("OAHU225", run.Output, StringComparison.Ordinal);
        Assert.Equal(1, Generations(run));
        Assert.True(File.Exists(app.Compiled));
    }
}
