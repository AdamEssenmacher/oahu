using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// A contract declared in a project that generates native code, which the generator does not read: the targets tell the
/// analyzer that the project generates, and the build fails with OAHU055 on the contract. A library with a contract and
/// the targets, which generates nothing, builds. Each framework's build, a design-time build's too, tells it for its own
/// items.
/// </summary>
public sealed class ContractInGeneratingProjectTests : IDisposable
{
    private const string Screen = """
        using AdamE.Oahu;

        namespace App;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<int> Count { get; }
        }
        """;

    // The folder and the runner of a throwaway app; these tests add a project of their own beside its two.
    private readonly AppBuild _app = new(folder: "oahu-contract-in-app-");

    public void Dispose() => _app.Dispose();

    // A project with the contract, AdamE.Oahu and its analyzer, and AdamE.Oahu.Build's targets, as one that references
    // the packages has them, with these frameworks and items.
    private string Project(string frameworks, string items, bool core = true)
    {
        var folder = Path.Combine(_app.Root, "Host");
        Directory.CreateDirectory(folder);
        var references = core
            ? $"""
              <Reference Include="{AppBuild.Escaped(AppBuild.Beside("AdamE.Oahu.dll"))}" />
              <Analyzer Include="{AppBuild.Escaped(AppBuild.Beside("AdamE.Oahu.Analyzers.dll"))}" />
              """
            : "";
        File.WriteAllText(Path.Combine(folder, "Host.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="{AppBuild.Escaped(AppBuild.Beside("Props", "AdamE.Oahu.props"))}" />
              <Import Project="{AppBuild.Escaped(AppBuild.Beside("BuildTargets", "AdamE.Oahu.Build.props"))}" />
              <PropertyGroup>
                {frameworks}
                <Nullable>enable</Nullable>
                <OahuNativeToolPath>{AppBuild.Escaped(AppBuild.Beside("AdamE.Oahu.Build.dll"))}</OahuNativeToolPath>
              </PropertyGroup>
              <ItemGroup>
                {references}
                {items}
              </ItemGroup>
              <Import Project="{AppBuild.Escaped(AppBuild.Beside("BuildTargets", "AdamE.Oahu.Build.targets"))}" />
            </Project>
            """);
        File.WriteAllText(Path.Combine(folder, "Screen.cs"), Screen);
        return "Host/Host.csproj";
    }

    [Fact]
    public void A_project_that_generates_fails_on_a_contract_of_its_own()
    {
        var project = Project($"<TargetFramework>{AppBuild.Framework}</TargetFramework>",
            """<OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="Screens" />""");

        var run = _app.Run("build", project);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            $"{Path.Combine(_app.Root, "Host", "Screen.cs")}(6,18): error OAHU055: Contract App.IScreen is declared in a project that generates native code. " +
            "The generator reads the contracts of the assemblies the project references, before the project compiles, so it writes no native " +
            "model for this one, and its screen fails when it is opened. Move the contract to a library that the project references.",
            run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_library_with_a_contract_and_the_targets_builds()
    {
        var project = Project($"<TargetFramework>{AppBuild.Framework}</TargetFramework>", "");

        var run = _app.Run("build", project).Succeeded();

        Assert.DoesNotContain("OAHU055", run.Output, StringComparison.Ordinal);
    }

    private const string SwiftPackage = """<OahuSwiftPackage Include="Screens" />""";

    private const string GradleModule = """<OahuGradleModule Include="Screens" Package="com.example.screens" />""";

    // The app's own items, the Swift package and the Gradle module, each in its own platform's build alone, unless the
    // language is turned off, as the targets that add the languages say. The target is run alone, with the platform given,
    // so no platform's build is needed. The project is in the app's folder, whose Directory.Build.props, which AppBuild
    // writes, lets an Android build of it run with no Android workload installed, as in CI's build job.
    [Theory]
    [InlineData(SwiftPackage, "ios", "", "true")]
    [InlineData(GradleModule, "android", "", "true")]
    [InlineData(SwiftPackage, "macOS", "", "true")]
    [InlineData(SwiftPackage, "android", "", "false")]
    [InlineData(GradleModule, "ios", "", "false")]
    [InlineData(GradleModule, "macOS", "", "false")]
    [InlineData(SwiftPackage, "", "", "false")]
    [InlineData(GradleModule, "", "", "false")]
    [InlineData(SwiftPackage, "ios", "-p:OahuSwift=false", "false")]
    [InlineData(SwiftPackage, "macOS", "-p:OahuSwift=false", "false")]
    [InlineData(GradleModule, "android", "-p:OahuKotlin=false", "false")]
    // A module with no Package adds no language, and its build fails on that before it compiles.
    [InlineData("""<OahuGradleModule Include="Screens" />""", "android", "", "false")]
    [InlineData("", "ios", "", "false")]
    [InlineData("", "macOS", "", "false")]
    [InlineData("", "android", "", "false")]
    public void A_platforms_own_item_says_that_its_build_generates(string item, string platform, string setting, string generates)
    {
        var project = Project($"<TargetFramework>{AppBuild.Framework}</TargetFramework>", item);
        string[] arguments = ["msbuild", project, "-t:_OahuGeneratesNative", "-getProperty:OahuGeneratesNative"];
        if (platform != "")
            arguments = [.. arguments, $"-p:TargetPlatformIdentifier={platform}"];
        if (setting != "")
            arguments = [.. arguments, setting];

        var run = _app.Run(arguments).Succeeded();

        Assert.Equal(generates, run.Output.Trim());
    }

    // A language a target adds, as Kotlin for the Gradle module, is added before the analyzer config is written in a
    // design-time build too, so that an editor shows OAHU055; and none is with OahuKotlin set to false.
    [Theory]
    [InlineData("", "true")]
    [InlineData("-p:OahuKotlin=false", "false")]
    public void A_design_time_build_of_an_Android_app_says_whether_it_generates(string setting, string generates)
    {
        var project = Project($"<TargetFramework>{AppBuild.Framework}</TargetFramework>", GradleModule, core: false);
        string[] properties = ["-p:TargetPlatformIdentifier=android", .. setting == "" ? Array.Empty<string>() : [setting]];
        _app.Run(["restore", project, .. properties]).Succeeded();

        _app.Run([
            "msbuild", project, "-t:Compile", "-p:DesignTimeBuild=true", "-p:BuildingProject=false",
            "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true", .. properties]).Succeeded();

        var config = File.ReadAllLines(Path.Combine(_app.Root, "Host", "obj", "Debug", AppBuild.Framework, "Host.GeneratedMSBuildEditorConfig.editorconfig"));
        Assert.Contains($"build_property.OahuGeneratesNative = {generates}", config);
    }

    // As Visual Studio and Rider build each framework of a project to read its compiler options: the analyzer config the
    // compiler is given says that the project generates in the framework whose build has the item alone.
    [Fact]
    public void Each_frameworks_design_time_build_says_whether_it_generates()
    {
        var earlier = $"net{Environment.Version.Major - 1}.0";
        var project = Project($"<TargetFrameworks>{AppBuild.Framework};{earlier}</TargetFrameworks>",
            $"""<OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="Screens" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />""",
            core: false);
        _app.Run("restore", project).Succeeded();

        foreach (var (framework, generates) in new[] { (AppBuild.Framework, "true"), (earlier, "false") })
        {
            _app.Run(
                "msbuild", project, "-t:Compile", $"-p:TargetFramework={framework}", "-p:DesignTimeBuild=true", "-p:BuildingProject=false",
                "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true").Succeeded();

            var config = File.ReadAllLines(Path.Combine(_app.Root, "Host", "obj", "Debug", framework, "Host.GeneratedMSBuildEditorConfig.editorconfig"));
            Assert.Contains($"build_property.OahuGeneratesNative = {generates}", config);
        }
    }
}
