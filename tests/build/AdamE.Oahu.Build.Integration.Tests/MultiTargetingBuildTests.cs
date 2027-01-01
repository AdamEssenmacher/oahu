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

    // The Kotlin an Android build adds for its Gradle module, against another framework's item into the module's
    // generated folder. Without the Android workload, this framework stands in for the Android one, and each framework's
    // check runs alone, as it does before the generator.
    [Fact]
    public void The_Kotlin_an_Android_build_adds_is_one_of_its_folders()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuGradleModule Include="Screens" Package="com.example.screens" />
            <OahuNativeLanguage Include="kotlin" Name="com.example.screens" Folder="Screens/src/main/kotlin/generated" Condition="'$(TargetFramework)' == '{Earlier}'" />
            """);
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Screens", "build.gradle.kts"), "plugins { }\n");
        File.WriteAllText(Path.Combine(app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{AppBuild.Framework}'"><TargetPlatformIdentifier>android</TargetPlatformIdentifier></PropertyGroup>
            </Project>
            """);

        foreach (var framework in new[] { AppBuild.Framework, Earlier })
        {
            var run = app.MSBuild("-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={framework}", "-clp:NoSummary");

            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains(
                $"error OAHU225: App generates kotlin into Screens/src/main/kotlin/generated in its builds for {AppBuild.Framework} and {Earlier},",
                run.Output, StringComparison.Ordinal);
        }
    }

    // The previews folder of the Kotlin an Android build adds, against another framework's item into it: the same check
    // as the generated folder's, as in the test above.
    [Fact]
    public void The_Kotlin_previews_folder_an_Android_build_adds_is_one_of_its_folders()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuGradleModule Include="Screens" Package="com.example.screens" />
            <OahuNativeLanguage Include="swift" Name="Screens" Folder="Screens/src/debug/kotlin/generated" Condition="'$(TargetFramework)' == '{Earlier}'" />
            """);
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Screens", "build.gradle.kts"), "plugins { }\n");
        File.WriteAllText(Path.Combine(app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{AppBuild.Framework}'"><TargetPlatformIdentifier>android</TargetPlatformIdentifier></PropertyGroup>
            </Project>
            """);

        foreach (var framework in new[] { AppBuild.Framework, Earlier })
        {
            var run = app.MSBuild("-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={framework}", "-clp:NoSummary");

            Assert.NotEqual(0, run.ExitCode);
            Assert.Contains(
                $"error OAHU225: App generates kotlin previews and swift into Screens/src/debug/kotlin/generated in its builds for {AppBuild.Framework} and {Earlier},",
                run.Output, StringComparison.Ordinal);
        }
    }

    // An app for Android and iOS that declares both its Gradle module and its Swift package: each framework's build
    // adds its own language, into its own folder, and neither refuses. This framework stands in for the Android one
    // and the earlier for the iOS one, as above, and each framework's languages and check run alone, as they do
    // before the generator.
    [Fact]
    public void An_app_for_Android_and_iOS_has_each_language_in_its_own_build()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: """
            <OahuGradleModule Include="Kotlin" Package="com.example.screens" />
            <OahuSwiftPackage Include="Swift" />
            """);
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Kotlin"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Kotlin", "build.gradle.kts"), "plugins { }\n");
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Swift"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Swift", "Package.swift"), "// swift-tools-version: 5.9\n");
        File.WriteAllText(Path.Combine(app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{AppBuild.Framework}'"><TargetPlatformIdentifier>android</TargetPlatformIdentifier></PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == '{Earlier}'"><TargetPlatformIdentifier>ios</TargetPlatformIdentifier></PropertyGroup>
            </Project>
            """);

        string[] Languages(string framework)
        {
            var run = app.MSBuild(
                "-t:_OahuCheckFrameworkFolders;_OahuAddSwiftLanguage;_OahuAddKotlinLanguage", $"-p:TargetFramework={framework}",
                "-getItem:OahuNativeLanguage").Succeeded();
            using var json = System.Text.Json.JsonDocument.Parse(run.Output);
            return
            [
                .. json.RootElement.GetProperty("Items").GetProperty("OahuNativeLanguage").EnumerateArray().Select(item =>
                    $"{item.GetProperty("Identity").GetString()} {item.GetProperty("Folder").GetString()}"),
            ];
        }

        var folder = Path.Combine(app.Root, "App") + Path.DirectorySeparatorChar;
        Assert.Equal([$"kotlin {folder}Kotlin{Path.DirectorySeparatorChar}src/main/kotlin/generated"], Languages(AppBuild.Framework));
        Assert.Equal([$"swift {folder}Swift{Path.DirectorySeparatorChar}Sources/Swift/Generated"], Languages(Earlier));
    }

    // One Swift package in the builds of an iOS and a macOS framework: both generate into it, so each refuses, until the
    // item is conditioned on one of them, as the message says. The two frameworks stand in for them, as above.
    [Fact]
    public void One_Swift_package_of_an_iOS_and_a_macOS_build_is_refused_until_one_has_it()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuSwiftPackage Include="Screens" Condition="'$(OnlyOne)' != 'true' or '$(TargetFramework)' == '{Earlier}'" />
            """);
        File.WriteAllText(Path.Combine(app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{AppBuild.Framework}'"><TargetPlatformIdentifier>macOS</TargetPlatformIdentifier></PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == '{Earlier}'"><TargetPlatformIdentifier>ios</TargetPlatformIdentifier></PropertyGroup>
            </Project>
            """);

        foreach (var framework in new[] { AppBuild.Framework, Earlier })
        {
            BuildRun Check(params string[] properties) =>
                app.MSBuild(["-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={framework}", "-clp:NoSummary", .. properties]);

            var run = Check();
            Assert.NotEqual(0, run.ExitCode);
            Assert.Equal(1, Errors(run));
            Assert.Contains(
                $"error OAHU225: App generates swift into Screens/Sources/Screens/Generated in its builds for {AppBuild.Framework} and {Earlier},",
                run.Output, StringComparison.Ordinal);
            Check("-p:OnlyOne=true").Succeeded();
        }
    }

    // The same package with a module for each framework, so that the generated folders differ: each build still links its
    // own platform's runtime into the package, so each refuses, until each framework has a package of its own, as the
    // message says. One of them writes the folder in another letter case, which is one folder all the same, named once.
    [Fact]
    public void One_Swift_package_is_refused_also_when_each_framework_has_a_module_of_its_own_in_it()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuSwiftPackage Include="Screens" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            <OahuSwiftPackage Include="./screens/" Condition="'$(TargetFramework)' == '{Earlier}' and '$(OwnPackage)' != 'true'" />
            <OahuSwiftPackage Include="Phone" Condition="'$(TargetFramework)' == '{Earlier}' and '$(OwnPackage)' == 'true'" />
            """);
        File.WriteAllText(Path.Combine(app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{AppBuild.Framework}'">
                <TargetPlatformIdentifier>macOS</TargetPlatformIdentifier>
                <OahuSwiftModule>MacScreens</OahuSwiftModule>
              </PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == '{Earlier}'">
                <TargetPlatformIdentifier>ios</TargetPlatformIdentifier>
                <OahuSwiftModule>PhoneScreens</OahuSwiftModule>
              </PropertyGroup>
            </Project>
            """);

        foreach (var framework in new[] { AppBuild.Framework, Earlier })
        {
            BuildRun Check(params string[] properties) =>
                app.MSBuild(["-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={framework}", "-clp:NoSummary", .. properties]);

            var run = Check();
            Assert.NotEqual(0, run.ExitCode);
            Assert.Equal(1, Errors(run));
            Assert.Contains(
                $"error OAHU225: App builds the Swift package Screens in its builds for {AppBuild.Framework} and {Earlier}, which can run at the same time, and each links its own Oahu runtime into the package. Give each framework a Swift package in a folder of its own, with each OahuSwiftPackage conditioned on its framework, as with Condition=\"'$(TargetFramework)' == 'net11.0-ios'\".",
                run.Output, StringComparison.Ordinal);
            Check("-p:OwnPackage=true").Succeeded();
        }
    }

    // The same package once more, with the iOS build's path to it through a symbolic link: the package's own folder, a
    // folder above it, or a link to a path that has a link on it itself. It is one folder all the same, so each build
    // refuses, and says that the two paths are one; a link to another package, or to nothing yet, is a folder of its own.
    [Theory]
    [InlineData("Alias")]
    [InlineData("Link/Screens")]
    [InlineData("Chain")]
    public void One_Swift_package_is_refused_also_through_a_symbolic_link(string linked)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The check follows links on macOS and Linux.");
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuSwiftPackage Include="Swift/Screens" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            <OahuSwiftPackage Include="$(PhonePackage)" Condition="'$(TargetFramework)' == '{Earlier}'" />
            """);
        var folder = Path.Combine(app.Root, "App");
        foreach (var package in new[] { "Screens", "Phone" })
        {
            Directory.CreateDirectory(Path.Combine(folder, "Swift", package));
            File.WriteAllText(Path.Combine(folder, "Swift", package, "Package.swift"), "// swift-tools-version: 5.9\n");
        }
        Directory.CreateSymbolicLink(Path.Combine(folder, "Alias"), "Swift/Screens");
        Directory.CreateSymbolicLink(Path.Combine(folder, "Link"), "Swift");
        Directory.CreateSymbolicLink(Path.Combine(folder, "Chain"), "Link/Screens");
        Directory.CreateSymbolicLink(Path.Combine(folder, "Other"), "Swift/Phone");
        Directory.CreateSymbolicLink(Path.Combine(folder, "Dangling"), "Swift/Missing");
        File.WriteAllText(Path.Combine(folder, "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{AppBuild.Framework}'">
                <TargetPlatformIdentifier>macOS</TargetPlatformIdentifier>
                <OahuSwiftModule>MacScreens</OahuSwiftModule>
              </PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == '{Earlier}'">
                <TargetPlatformIdentifier>ios</TargetPlatformIdentifier>
                <OahuSwiftModule>PhoneScreens</OahuSwiftModule>
              </PropertyGroup>
            </Project>
            """);

        foreach (var framework in new[] { AppBuild.Framework, Earlier })
        {
            BuildRun Check(string package) => app.MSBuild(
                "-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={framework}", "-clp:NoSummary", $"-p:PhonePackage={package}");

            var run = Check(linked);
            Assert.NotEqual(0, run.ExitCode);
            Assert.Equal(1, Errors(run));
            Assert.Contains(
                $"error OAHU225: App builds the Swift packages Swift/Screens and {linked}, one folder through a symbolic link, in its builds for {AppBuild.Framework} and {Earlier}, which can run at the same time,",
                run.Output, StringComparison.Ordinal);
            Check("Other").Succeeded();
            Check("Dangling").Succeeded();
        }
    }

    // Two packages whose folders' names differ only in a space at the end, however the second is written: two folders
    // with no link between them, so each build passes. The build reads the folder a path leads to as a line the shell
    // prints, and leaves out the white space at a line's end. The folder with the space is still one folder through a link.
    [Theory]
    [InlineData("Swift/Screens%20")]
    [InlineData("Swift/Screens /")]
    [InlineData("Swift/Screens%20/")]
    public void Swift_packages_whose_folders_differ_in_a_space_at_the_end_are_two_packages(string spaced)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "No folder's name ends in a space on Windows, and the check follows links on macOS and Linux.");
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuSwiftPackage Include="$(MacPackage)" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            <OahuSwiftPackage Include="$(PhonePackage)" Condition="'$(TargetFramework)' == '{Earlier}'" />
            """);
        var folder = Path.Combine(app.Root, "App");
        Directory.CreateDirectory(Path.Combine(folder, "Swift", "Screens"));
        Directory.CreateDirectory(Path.Combine(folder, "Swift", "Screens "));
        Directory.CreateSymbolicLink(Path.Combine(folder, "Alias"), "Swift/Screens ");
        File.WriteAllText(Path.Combine(folder, "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{AppBuild.Framework}'">
                <TargetPlatformIdentifier>macOS</TargetPlatformIdentifier>
                <OahuSwiftModule>MacScreens</OahuSwiftModule>
              </PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == '{Earlier}'">
                <TargetPlatformIdentifier>ios</TargetPlatformIdentifier>
                <OahuSwiftModule>PhoneScreens</OahuSwiftModule>
              </PropertyGroup>
            </Project>
            """);

        foreach (var framework in new[] { AppBuild.Framework, Earlier })
        {
            BuildRun Check(string macPackage) => app.MSBuild(
                "-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={framework}", "-clp:NoSummary", $"-p:MacPackage={macPackage}",
                $"-p:PhonePackage={spaced}");

            Check("Swift/Screens").Succeeded();
            var run = Check("Alias");
            Assert.NotEqual(0, run.ExitCode);
            Assert.Equal(1, Errors(run));
            Assert.Contains(
                $"error OAHU225: App builds the Swift packages Alias and Swift/Screens , one folder through a symbolic link, in its builds for {AppBuild.Framework} and {Earlier}, which can run at the same time,",
                run.Output, StringComparison.Ordinal);
        }
    }

    // Two packages, each in two frameworks' builds and through a link in one of them: an error names the paths and the
    // frameworks of one package, and not the other's.
    [Fact]
    public void Each_shared_Swift_package_is_an_error_of_its_own()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The check follows links on macOS and Linux.");
        string[] frameworks = [.. Enumerable.Range(0, 4).Select(back => $"net{Environment.Version.Major - back}.0")];
        string[] packages = ["Screens", "Alias", "Phone", "Other"];
        using var app = new AppBuild(targetFrameworks: string.Join(';', frameworks), appItems: string.Concat(
            frameworks.Zip(packages, (framework, package) =>
                $"""<OahuSwiftPackage Include="{package}" Condition="'$(TargetFramework)' == '{framework}'" />""")));
        var folder = Path.Combine(app.Root, "App");
        Directory.CreateDirectory(Path.Combine(folder, "Screens"));
        Directory.CreateDirectory(Path.Combine(folder, "Phone"));
        Directory.CreateSymbolicLink(Path.Combine(folder, "Alias"), "Screens");
        Directory.CreateSymbolicLink(Path.Combine(folder, "Other"), "Phone");
        File.WriteAllText(Path.Combine(folder, "Directory.Build.targets"), """
            <Project>
              <PropertyGroup><TargetPlatformIdentifier>ios</TargetPlatformIdentifier></PropertyGroup>
            </Project>
            """);

        var run = app.MSBuild("-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={frameworks[0]}", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            $"error OAHU225: App builds the Swift packages Screens and Alias, one folder through a symbolic link, in its builds for {frameworks[0]} and {frameworks[1]}, which",
            run.Output, StringComparison.Ordinal);
    }

    // As NuGet imports the targets where the package is referenced alone: the other framework's build has no folders to
    // give, and is not asked for them.
    [Fact]
    public void A_framework_whose_build_does_not_import_the_targets_has_no_folders()
    {
        using var app = new AppBuild(targetFrameworks: Both, targetsIn: AppBuild.Framework);

        var run = app.Build("-m", "-v:n").Succeeded();

        Assert.Equal(1, Generations(run));
        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], app.SwiftFiles);
    }

    // A Swift package without its Package.swift yet is the iOS build's error alone: another framework's check reads the
    // folder the package's Swift would go to without it. The earlier framework stands in for the iOS one, as above.
    [Fact]
    public void A_Swift_package_without_its_manifest_is_an_error_of_the_iOS_build_alone()
    {
        using var app = new AppBuild(targetFrameworks: Both, appItems: $"""
            <OahuSwiftPackage Include="Screens" />
            <OahuNativeLanguage Include="swift" Name="Screens" Folder="Swift/Generated" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            """);
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <PropertyGroup Condition="'$(TargetFramework)' == '{Earlier}'"><TargetPlatformIdentifier>ios</TargetPlatformIdentifier></PropertyGroup>
            </Project>
            """);

        app.MSBuild("-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={AppBuild.Framework}", "-clp:NoSummary").Succeeded();
        var ios = app.MSBuild("-t:_OahuCheckFrameworkFolders;_OahuAddSwiftLanguage", $"-p:TargetFramework={Earlier}", "-clp:NoSummary");

        Assert.NotEqual(0, ios.ExitCode);
        Assert.Single(Regex.Matches(ios.Output, "error OAHU216: The OahuSwiftPackage Screens is not a Swift package"));
    }
    // A framework whose workload the machine lacks, as an iOS one on Linux: its build cannot run, and its evaluation, which
    // the check asks for its folders, still gives them. Tizen's workload is one no machine these tests run on has.
    [Fact]
    public void A_framework_whose_workload_is_missing_still_gives_its_folders()
    {
        using var app = new AppBuild(targetFrameworks: $"{AppBuild.Framework};{AppBuild.Framework}-tizen", appItems: $"""
            <OahuNativeLanguage Include="swift" Name="Screens" Folder="Swift/Generated" Condition="'$(TargetFramework)' == '{AppBuild.Framework}'" />
            <OahuNativeLanguage Include="swift" Name="Screens" Folder="Swift/Generated" Condition="'$(TargetFramework)' == '{AppBuild.Framework}-tizen' and '$(Clash)' == 'true'" />
            """);

        app.MSBuild("-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={AppBuild.Framework}").Succeeded();
        var clash = app.MSBuild("-t:_OahuCheckFrameworkFolders", $"-p:TargetFramework={AppBuild.Framework}", "-p:Clash=true", "-clp:NoSummary");

        Assert.Single(Regex.Matches(clash.Output, $"error OAHU225: App generates swift into Swift/Generated in its builds for {AppBuild.Framework} and {AppBuild.Framework}-tizen,"));
    }
}
