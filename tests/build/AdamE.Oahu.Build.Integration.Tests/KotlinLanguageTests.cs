using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The Kotlin language an Android build adds for the app's Gradle module, read without building: a build for Android
/// needs its workload, so the target that adds it runs alone, with the platform given.
/// </summary>
public sealed class KotlinLanguageTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: """
        <OahuGradleModule Include="Screens" Package="com.example.screens" Condition="'$(NoModule)' != 'true'" />
        <OahuGradleModule Include="Other" Package="com.example.other" Condition="'$(Two)' == 'true'" />
        """);

    public KotlinLanguageTests()
    {
        Directory.CreateDirectory(Path.Combine(_app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "Screens", "build.gradle.kts"), "plugins { }\n");
        _app.Build("-t:Restore").Succeeded();
    }

    public void Dispose() => _app.Dispose();

    // The languages after the target that adds Kotlin, one line each: its name, folder and name.
    private string[] Languages(params string[] properties)
    {
        var run = _app.MSBuild(["-t:_OahuAddKotlinLanguage", "-getItem:OahuNativeLanguage", .. properties]).Succeeded();
        using var json = System.Text.Json.JsonDocument.Parse(run.Output);
        return
        [
            .. json.RootElement.GetProperty("Items").GetProperty("OahuNativeLanguage").EnumerateArray().Select(item =>
                $"{item.GetProperty("Identity").GetString()} {item.GetProperty("Folder").GetString()} {item.GetProperty("Name").GetString()}"),
        ];
    }

    private BuildRun Refused(params string[] properties)
    {
        var run = _app.MSBuild(["-t:_OahuAddKotlinLanguage", "-p:TargetPlatformIdentifier=android", "-clp:NoSummary", .. properties]);
        Assert.NotEqual(0, run.ExitCode);
        return run;
    }

    [Fact]
    public void An_Android_build_generates_Kotlin_into_the_modules_Kotlin_sources_in_its_package()
    {
        var module = Path.Combine(_app.Root, "App", "Screens") + Path.DirectorySeparatorChar;

        Assert.Equal([$"kotlin {module}src/main/kotlin/generated com.example.screens"], Languages("-p:TargetPlatformIdentifier=android"));
    }

    [Fact]
    public void The_folder_is_the_projects_when_it_names_it()
    {
        Assert.Equal(
            ["kotlin Elsewhere/Generated com.example.screens"],
            Languages("-p:TargetPlatformIdentifier=android", "-p:OahuKotlinGeneratedFolder=Elsewhere/Generated"));
    }

    [Theory]
    [InlineData("-p:TargetPlatformIdentifier=ios")]
    [InlineData("-p:TargetPlatformIdentifier=android", "-p:OahuKotlin=false")]
    [InlineData("-p:TargetPlatformIdentifier=android", "-p:NoModule=true")]
    public void Kotlin_is_added_only_for_Android_with_a_module_and_not_turned_off(params string[] properties) =>
        Assert.Empty(Languages(properties));

    [Fact]
    public void A_Groovy_build_script_is_a_Gradle_module_too()
    {
        var module = Path.Combine(_app.Root, "App", "Screens");
        File.Move(Path.Combine(module, "build.gradle.kts"), Path.Combine(module, "build.gradle"));

        Assert.Single(Languages("-p:TargetPlatformIdentifier=android"));
    }

    // Each a mistake an Android build alone reports: another framework's build, and a build that is not for Android,
    // ask nothing of the module.
    [Fact]
    public void A_build_that_is_not_for_Android_reports_nothing_of_the_module()
    {
        File.Delete(Path.Combine(_app.Root, "App", "Screens", "build.gradle.kts"));

        _app.MSBuild("-t:_OahuAddKotlinLanguage;_OahuNativeFolders", "-p:Two=true").Succeeded();
    }

    [Fact]
    public void Two_modules_are_an_error()
    {
        var run = Refused("-p:Two=true");

        Assert.Contains(
            "error OAHU216: The project declares more than one OahuGradleModule, Screens, Other, and an app has one Gradle module.",
            run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_without_its_package_is_an_error()
    {
        using var app = new AppBuild(appItems: """<OahuGradleModule Include="Screens" />""");
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Screens", "build.gradle.kts"), "plugins { }\n");

        var run = app.MSBuild("-restore", "-t:_OahuNativeArguments", "-p:TargetPlatformIdentifier=android", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU216: "));
        Assert.Contains(
            "error OAHU216: The OahuGradleModule Screens has no Package: name the Kotlin package of its generated models, as with Package=\"com.example.screens\".",
            run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_folder_without_a_build_script_is_an_error()
    {
        File.Delete(Path.Combine(_app.Root, "App", "Screens", "build.gradle.kts"));

        var run = Refused();

        Assert.Contains(
            $"error OAHU216: The OahuGradleModule Screens is not a Gradle module: there is no build.gradle.kts or build.gradle in {Path.Combine(_app.Root, "App", "Screens")}{Path.DirectorySeparatorChar}.",
            run.Output, StringComparison.Ordinal);
    }

    // The arguments of an Android build with a module, which generates early: Kotlin's, into the module, with the
    // references that ResolveAssemblyReferences resolves, the library's among them.
    [Fact]
    public void The_arguments_of_an_Android_build_name_Kotlin_and_the_resolved_references()
    {
        _app.MSBuild("-t:_OahuNativeArguments", "-p:TargetPlatformIdentifier=android").Succeeded();

        var arguments = File.ReadAllLines(Path.Combine(_app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu-native.rsp"));
        Assert.Contains($"--kotlin-out \"{Path.Combine(_app.Root, "App", "Screens")}{Path.DirectorySeparatorChar}src/main/kotlin/generated\"", arguments);
        Assert.Contains("--kotlin-package \"com.example.screens\"", arguments);
        Assert.Contains($"--reference \"{Path.Combine(_app.Root, "Contracts", "bin", "Debug", AppBuild.Framework, "Contracts.dll")}\"", arguments);
    }

    // As the Android SDK lists the assembly of the app's resources before it writes it: a reference that is missing and
    // in the project's intermediate folder is left out, and one missing anywhere else reaches the generator, which
    // reports it.
    [Theory]
    [InlineData("$(IntermediateOutputPath)Later.dll", false)]
    [InlineData("$(MSBuildProjectDirectory)/$(IntermediateOutputPath)Later.dll", false)]
    [InlineData("../Contracts/bin/Missing.dll", true)]
    public void A_missing_reference_is_left_out_only_in_the_projects_intermediate_folder(string reference, bool reported)
    {
        File.WriteAllText(Path.Combine(_app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <Target Name="AddReference" AfterTargets="ResolveAssemblyReferences">
                <ItemGroup><ReferencePath Include="{reference}" /></ItemGroup>
              </Target>
            </Project>
            """);

        var run = _app.MSBuild("-t:OahuGenerateNative", "-p:TargetPlatformIdentifier=android", "-clp:NoSummary");

        var arguments = File.ReadAllText(Path.Combine(_app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu-native.rsp"));
        Assert.Equal(reported, System.Text.RegularExpressions.Regex.IsMatch(arguments, @"(Later|Missing)\.dll"));
        if (reported)
        {
            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains("Missing.dll : error OAHU203: The assembly cannot be read", run.Output, StringComparison.Ordinal);
        }
        else
        {
            run.Succeeded();
            Assert.True(File.Exists(Path.Combine(_app.Root, "App", "Screens", "src", "main", "kotlin", "generated", "com", "example", "screens", "CounterViewModel.kt")));
        }
    }

    // A reference that exists in the project's intermediate folder stays: only a missing one is left out there.
    [Fact]
    public void A_reference_that_exists_in_the_projects_intermediate_folder_stays()
    {
        File.WriteAllText(Path.Combine(_app.Root, "App", "Directory.Build.targets"), """
            <Project>
              <Target Name="AddReference" AfterTargets="ResolveAssemblyReferences">
                <Copy SourceFiles="@(ReferencePath)" DestinationFiles="$(IntermediateOutputPath)Present.dll" Condition="'%(Filename)' == 'System.Runtime'" />
                <ItemGroup><ReferencePath Include="$(IntermediateOutputPath)Present.dll" /></ItemGroup>
              </Target>
            </Project>
            """);

        _app.MSBuild("-t:OahuGenerateNative", "-p:TargetPlatformIdentifier=android").Succeeded();

        var arguments = File.ReadAllLines(Path.Combine(_app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu-native.rsp"));
        Assert.Contains(arguments, line => line.StartsWith("--reference ", StringComparison.Ordinal) && line.EndsWith($"{Path.DirectorySeparatorChar}Present.dll\"", StringComparison.Ordinal));
    }
}
