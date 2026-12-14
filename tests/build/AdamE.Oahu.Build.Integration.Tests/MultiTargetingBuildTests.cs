using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// An app with several target frameworks, whose builds can run at the same time: a folder that two frameworks' builds
/// generate into is <c>OAHU225</c> in each of them, before either generates, however they are built; a folder of one
/// framework's build generates there alone. The frameworks are the one that runs these tests and the one before it,
/// which need no workload; restore downloads the earlier one's targeting pack from the package feed when the machine
/// does not have it.
/// </summary>
public sealed class MultiTargetingBuildTests
{
    private static readonly string Earlier = $"net{Environment.Version.Major - 1}.0";

    private static readonly string Both = $"{AppBuild.Framework};{Earlier}";

    // The error each framework's build gives, with the frameworks in TargetFrameworks' order.
    private static readonly string Refused =
        $"error OAHU225: App generates swift into Swift/Generated in its builds for {AppBuild.Framework} and {Earlier}, which can run at the same time. Condition the item on the one framework whose build generates it, as with Condition=\"'$(TargetFramework)' == 'net11.0-ios'\".";

    // The generator's summary line, one for each run, which normal verbosity shows.
    private static int Generations(BuildRun run) => Regex.Matches(run.Output, @"swift: \d+ written, \d+ deleted, \d+ unchanged in ").Count;

    private static int Errors(BuildRun run) => Regex.Matches(run.Output, "error OAHU225: ").Count;

    // With dotnet msbuild, which leaves out the summary that repeats each error, each error is one line. The referencing
    // project targets both frameworks too, and its builds build the app's for each, as a test project's would. A static
    // graph build may build one framework's app again, as the build of the project as a whole asks for it with other
    // properties, and that build refuses too: one error for each framework, and one more when it does.
    [Theory]
    [InlineData("App", "-m", 2, true)]
    [InlineData("App", "-graphBuild -m:2", 2, false)]
    [InlineData("App", "-t:Pack -p:Configuration=Debug", 2, true)]
    [InlineData("App", "-p:TargetFramework={framework}", 1, true)]
    [InlineData("Tests", "-m", 2, true)]
    public void A_folder_in_each_frameworks_build_is_an_error_in_each_and_nothing_is_generated(string project, string arguments, int errors, bool exactly)
    {
        using var app = new AppBuild(targetFrameworks: Both);
        Directory.CreateDirectory(Path.Combine(app.Root, "Tests"));
        File.WriteAllText(Path.Combine(app.Root, "Tests", "Tests.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>{Both}</TargetFrameworks></PropertyGroup>
              <ItemGroup><ProjectReference Include="../App/App.csproj" /></ItemGroup>
            </Project>
            """);
        var path = $"{project}/{project}.csproj";
        app.Run("restore", path).Succeeded();

        var run = app.Run(["msbuild", path, .. arguments.Replace("{framework}", AppBuild.Framework, StringComparison.Ordinal).Split(' '), "-v:n", "-clp:NoSummary"]);

        Assert.NotEqual(0, run.ExitCode);
        if (exactly)
            Assert.Equal(errors, Errors(run));
        else
            Assert.InRange(Errors(run), errors, errors + 1);
        Assert.Contains(Refused, run.Output, StringComparison.Ordinal);
        Assert.Equal(0, Generations(run));
        Assert.False(Directory.Exists(app.Swift));
        Assert.DoesNotContain("NU5026", run.Output, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string[]> OneFrameworksFolders => new()
    {
        { Both, $"""Folder="Swift/Generated" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" """, ["Generated"] },
        // True in the build of the project as a whole, which has no framework, and in one framework's build.
        { Both, $"""Folder="Swift/Generated" Condition="'$(TargetFramework)' != '{Earlier}'" """, ["Generated"] },
        { Both, """Folder="Swift/$(TargetFramework)" """, [AppBuild.Framework, Earlier] },
        { AppBuild.Framework, """Folder="Swift/Generated" """, ["Generated"] },
    };

    [Theory]
    [MemberData(nameof(OneFrameworksFolders))]
    public void A_folder_of_one_frameworks_build_is_generated_there_alone(string frameworks, string item, string[] folders)
    {
        using var app = new AppBuild(targetFrameworks: frameworks, appItems: $"""<OahuNativeLanguage Include="swift" Name="Screens" {item}/>""");

        var run = app.Build("-m", "-v:n").Succeeded();

        Assert.DoesNotContain("OAHU225", run.Output, StringComparison.Ordinal);
        Assert.Equal(folders.Length, Generations(run));
        Assert.Equal(
            folders.Order(StringComparer.Ordinal),
            Directory.EnumerateDirectories(Path.Combine(app.Root, "App", "Swift")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // A relative and an absolute path, a ./, a trailing separator and another case are one folder.
    [Fact]
    public void Two_spellings_of_one_folder_are_one_folder()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuNativeLanguage Include="swift" Name="Screens" Folder="Swift/Generated" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            <OahuNativeLanguage Include="swift" Name="Screens" Folder="$(MSBuildProjectDirectory)/./swift/generated/" Condition="'$(TargetFramework)' == '{Earlier}'" />
            """);
        app.Build("-t:Restore").Succeeded();

        var run = app.MSBuild("-m", "-v:n", "-clp:NoSummary");

        Assert.Equal(2, Errors(run));
        Assert.Equal(0, Generations(run));
    }

    // The Swift an iOS build adds for its Swift package, against another framework's item into the package's generated
    // folder. Without the iOS workload, the earlier framework stands in for the iOS one, and each framework's check runs
    // alone, as it does before the generator.
    [Fact]
    public void The_Swift_an_iOS_build_adds_is_one_of_its_folders()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuSwiftPackage Include="Screens" />
            <OahuNativeLanguage Include="swift" Name="Screens" Folder="Screens/Sources/Screens/Generated" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            """);
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Screens", "Package.swift"), "// swift-tools-version: 5.9\n");
        File.WriteAllText(Path.Combine(app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{Earlier}'"><TargetPlatformIdentifier>ios</TargetPlatformIdentifier></PropertyGroup>
            </Project>
            """);

        foreach (var framework in new[] { AppBuild.Framework, Earlier })
        {
            var run = app.MSBuild("-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={framework}", "-clp:NoSummary");

            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains(
                $"error OAHU225: App generates swift into Screens/Sources/Screens/Generated in its builds for {AppBuild.Framework} and {Earlier},",
                run.Output, StringComparison.Ordinal);
        }
    }
}
