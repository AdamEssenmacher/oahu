using Xunit;

namespace AdamE.Oahu.Cli.Tests;

/// <summary>
/// What <c>oahu init</c> tells its reader: the text a person sees, the next steps, the warnings of a solution, and the
/// messages of the refusals that name what to do.
/// </summary>
public sealed class InitReportTests
{
    private const string Evaluation = "OAHUCLI002";
    private const string Usage = "OAHUCLI003";
    private const string Conflict = "OAHUCLI006";

    private static readonly string V = Workspace.Version;

    private static string[] Steps(Run run) => [.. run.Init.GetProperty("nextSteps").EnumerateArray().Select(step => step.GetString()!)];

    [Fact]
    public void A_person_sees_the_plan_the_changes_and_the_next_steps_as_text()
    {
        using var app = new Workspace();
        var project = app.Ios();
        var manifest = app.At(Path.Combine("Shop.iOS", "Screens", "Package.swift"));

        var (planned, plannedErrors) = app.Text(0, app.InitIos("--dry-run"));

        Assert.StartsWith($"{project} (net11.0), Oahu {V}", planned);
        Assert.Contains("Dry run. These files would change, and none was written:", planned);
        Assert.Contains($"  create  {manifest}", planned);
        Assert.Contains($"  update  {project}", planned);
        Assert.Contains("Next:", planned);
        Assert.Contains("  Reference the project that holds your contracts: run init again with --contracts <project>.", planned);
        Assert.Equal("", plannedErrors);
        Assert.False(File.Exists(manifest));

        var (made, _) = app.Text(0, app.InitIos());

        Assert.Contains("Changed:", made);
        Assert.Contains($"  create  {manifest}", made);
        Assert.DoesNotContain("Dry run", made);

        var (again, _) = app.Text(0, app.InitIos());

        Assert.Contains("Oahu is already set up. Nothing to change.", again);
        Assert.DoesNotContain("Next:", again);
    }

    [Fact]
    public void A_refusal_is_one_line_on_standard_error_with_the_project_the_ID_and_the_message()
    {
        using var app = new Workspace();
        var project = app.App("Shop.iOS/Shop.iOS.csproj", "iOS", "16.0");

        var (output, error) = app.Text(1, app.InitIos());

        Assert.Equal("", output);
        Assert.StartsWith($"{project}: error OAHUCLI004: Oahu needs iOS 17.0 or later", error);
        Assert.Single(error.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void The_next_steps_ask_for_the_contracts_project_only_when_none_is_referenced()
    {
        using var app = new Workspace();
        app.Ios();
        app.Android();

        var without = Steps(app.Tool(0, app.InitIos()));

        Assert.Equal(3, without.Length);
        Assert.StartsWith("Reference the project that holds your contracts", without[0]);
        Assert.StartsWith("Write a SwiftUI view for each contract", without[1]);
        Assert.EndsWith("docs/cli.md#after-init", without[2]);

        app.Library("Shop.Contracts");
        var with = Steps(app.Tool(0, app.InitAndroid()));

        Assert.Equal(2, with.Length);
        Assert.StartsWith("Write a composable for each contract", with[0]);
        Assert.Empty(Steps(app.Tool(0, app.InitAndroid())));
    }

    [Fact]
    public void A_solutions_project_that_cannot_be_read_is_a_warning_and_the_app_is_still_set_up()
    {
        using var app = new Workspace();
        app.Ios();
        app.Write("Broken/Broken.csproj", """<Project Sdk="Microsoft.NET.Sdk"><Import Project="Missing.targets" /></Project>""");
        app.Write("Shop.slnx", """
            <Solution>
              <Project Path="Broken/Broken.csproj" />
              <Project Path="Gone/Gone.csproj" />
              <Project Path="Shop.iOS/Shop.iOS.csproj" />
            </Solution>
            """);

        var run = app.Tool(0, "init", "--platform", "ios");

        Assert.Equal("warning", run.Json.GetProperty("outcome").GetString());
        Assert.Equal([Evaluation, Evaluation], run.Codes);
        var diagnostics = run.Json.GetProperty("diagnostics").EnumerateArray().ToArray();
        Assert.All(diagnostics, diagnostic => Assert.Equal("warning", diagnostic.GetProperty("severity").GetString()));
        Assert.Contains("Missing.targets", diagnostics[0].GetProperty("message").GetString());
        Assert.Equal("The solution lists this project file, and it does not exist.", diagnostics[1].GetProperty("message").GetString());
        Assert.EndsWith("Gone.csproj", diagnostics[1].GetProperty("path").GetString());
        Assert.Contains("AdamE.Oahu.iOS", app.Read("Shop.iOS/Shop.iOS.csproj"));
    }

    [Fact]
    public void A_project_named_for_one_role_is_not_also_taken_for_another_by_its_name()
    {
        using var app = new Workspace();
        var project = app.Ios();
        app.Library("Shop.Shared");

        app.Tool(0, app.InitIos("--contracts", app.At("Shop.Shared")));

        var text = File.ReadAllText(project);
        Assert.Contains("""<ProjectReference Include="../Shop.Shared/Shop.Shared.csproj" />""", text);
        Assert.Single(text.Split("Shop.Shared.csproj")[1..]);
        Assert.Empty(app.Changes(app.Tool(0, app.InitIos("--contracts", app.At("Shop.Shared")))));
    }

    [Fact]
    public void A_reference_with_no_central_version_yet_gets_the_version_and_is_not_repeated()
    {
        using var app = new Workspace();
        var project = app.Ios(items: """<ItemGroup><PackageReference Include="AdamE.Oahu.Build" PrivateAssets="all" /></ItemGroup>""");
        var central = app.Write("Directory.Packages.props", """
            <Project>
                <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                </PropertyGroup>
            </Project>
            """);

        app.Tool(0, app.InitIos());

        var versions = File.ReadAllText(central);
        Assert.Contains($"""<PackageVersion Include="AdamE.Oahu.iOS" Version="{V}" />""", versions);
        Assert.Contains($"""<PackageVersion Include="AdamE.Oahu.Build" Version="{V}" />""", versions);
        Assert.Single(File.ReadAllText(project).Split("AdamE.Oahu.Build")[1..]);
        Assert.Empty(app.Changes(app.Tool(0, app.InitIos())));
    }

    [Theory]
    [InlineData("<OahuSwift>false</OahuSwift>", "", "The app turns native code generation off with OahuSwift.")]
    public void A_setting_of_the_apps_that_is_in_the_way_is_a_conflict(string properties, string items, string message)
    {
        using var app = new Workspace();
        app.Ios(properties, items);
        var before = app.Snapshot();

        var run = app.Tool(1, app.InitIos());

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains(message, run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void Central_versions_kept_in_a_file_of_another_name_are_not_added_to()
    {
        using var app = new Workspace();
        app.Ios();
        app.Write("Directory.Build.props", """
            <Project>
                <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                    <DirectoryPackagesPropsPath>$(MSBuildThisFileDirectory)Versions.props</DirectoryPackagesPropsPath>
                </PropertyGroup>
            </Project>
            """);
        app.Write("Versions.props", "<Project />");
        var before = app.Snapshot();

        var run = app.Tool(1, app.InitIos());

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains("init found no Directory.Packages.props above it to add to.", run.Message);
        Assert.Contains($"AdamE.Oahu.iOS {V}", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void Versions_are_central_only_when_NuGet_reads_a_central_file()
    {
        using var app = new Workspace();
        var project = app.Ios(items: """<ItemGroup><PackageReference Include="AdamE.Oahu.Build" /></ItemGroup>""");

        // The property alone, with no Directory.Packages.props, leaves NuGet reading versions from the references,
        // and a PackageVersion item anywhere is nothing to it.
        app.Write("Directory.Build.props", $"""
            <Project>
                <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                </PropertyGroup>
                <ItemGroup>
                    <PackageVersion Include="AdamE.Oahu.Build" Version="{V}" />
                </ItemGroup>
            </Project>
            """);

        var refused = app.Tool(1, app.InitIos());

        Assert.StartsWith("It references AdamE.Oahu.Build with no version", refused.Message);

        app.Ios();
        app.Tool(0, app.InitIos());

        Assert.Contains($"""<PackageReference Include="AdamE.Oahu.iOS" Version="{V}" />""", File.ReadAllText(project));
        Assert.Empty(app.Changes(app.Tool(0, app.InitIos())));
    }

    [Fact]
    public void A_solutions_project_with_one_framework_that_cannot_be_read_still_counts_for_its_others()
    {
        using var app = new Workspace();
        app.Ios();
        var multi = app.Write("Shop.Multi/Shop.Multi.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net11.0-ios;net11.0-android</TargetFrameworks>
                <OutputType>Exe</OutputType>
                <SupportedOSPlatformVersion>28</SupportedOSPlatformVersion>
              </PropertyGroup>
              <Import Project="Missing.targets" Condition="'$(TargetFramework)' == 'net11.0-android'" />
            </Project>
            """);
        app.Write("Shop.slnx", """
            <Solution>
              <Project Path="Shop.iOS/Shop.iOS.csproj" />
              <Project Path="Shop.Multi/Shop.Multi.csproj" />
            </Solution>
            """);
        var before = app.Snapshot();

        // Two iOS apps, though the second one's Android framework cannot be read.
        var both = app.Tool(2, "init", "--platform", "ios");

        Assert.Equal([Evaluation, Usage], both.Codes);
        Assert.Contains("More than one app matches", both.Json.GetProperty("diagnostics")[1].GetProperty("message").GetString());
        Assert.Equal(before, app.Snapshot());

        // The framework that was not read may be for the same platform, so the group names the one that was.
        app.Write("Shop.slnx", """<Solution><Project Path="Shop.Multi/Shop.Multi.csproj" /></Solution>""");
        var run = app.Tool(0, "init", "--platform", "ios");

        Assert.Equal("warning", run.Json.GetProperty("outcome").GetString());
        Assert.Contains("""<ItemGroup Condition="'$(TargetFramework)' == 'net11.0-ios'">""", File.ReadAllText(multi));
    }

    [Fact]
    public void A_project_that_states_one_framework_is_read_for_that_one_whatever_list_it_also_has()
    {
        using var app = new Workspace();
        app.Write("Directory.Build.props", "<Project><PropertyGroup><TargetFrameworks>net11.0-ios;net11.0-android</TargetFrameworks></PropertyGroup></Project>");
        var project = app.Write("Shop/Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0-android</TargetFramework>
                <OutputType>Exe</OutputType>
                <SupportedOSPlatformVersion>28</SupportedOSPlatformVersion>
                <ApplicationId>com.example.shop</ApplicationId>
              </PropertyGroup>
            </Project>
            """);

        Assert.Equal([Usage], app.Tool(2, "init", "--platform", "ios", "--project", project, "--dry-run").Codes);
        app.Tool(0, "init", "--platform", "android", "--project", project);

        Assert.Contains("\n  <ItemGroup>\n", File.ReadAllText(project));
        Assert.Contains("AdamE.Oahu.Android", File.ReadAllText(project));
    }

    [Fact]
    public void A_central_version_with_no_version_is_told_as_that()
    {
        using var app = new Workspace();
        app.Ios();
        app.Write("Directory.Packages.props", """
            <Project>
                <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                <ItemGroup><PackageVersion Include="AdamE.Oahu.Build" /></ItemGroup>
            </Project>
            """);

        Assert.StartsWith("Its central version of AdamE.Oahu.Build has no version, and", app.Tool(1, app.InitIos("--dry-run")).Message);
    }

    [Fact]
    public void A_reference_marked_as_implicitly_defined_is_a_reference_all_the_same()
    {
        using var app = new Workspace();
        var project = app.Ios(items: """<ItemGroup><PackageReference Include="AdamE.Oahu.Build" Version="9.9.9" IsImplicitlyDefined="true" /></ItemGroup>""");

        Assert.StartsWith("It references AdamE.Oahu.Build 9.9.9", app.Tool(1, app.InitIos("--dry-run")).Message);

        app.Ios(items: $"""<ItemGroup><PackageReference Include="AdamE.Oahu.Build" Version="{V}" IsImplicitlyDefined="true" /></ItemGroup>""");
        app.Tool(0, app.InitIos());

        Assert.Single(File.ReadAllText(project).Split("AdamE.Oahu.Build")[1..]);
    }

    [Theory]
    [InlineData("ios", """<OahuSwiftPackage Include="Native/Views" />""")]
    [InlineData("ios", """<OahuSwiftPackage Include="One" /><OahuSwiftPackage Include="Two" />""")]
    [InlineData("android", """<OahuGradleModule Include="Native/Screens" Package="org.mine" />""")]
    [InlineData("android", """<OahuGradleModule Include="Native/Screens" />""")]
    public void A_declared_native_module_is_the_apps_own_and_nothing_about_it_is_checked(string platform, string declaration)
    {
        using var app = new Workspace();
        var ios = platform == "ios";
        var project = ios ? app.Ios(items: $"<ItemGroup>{declaration}</ItemGroup>") : app.Android(items: $"<ItemGroup>{declaration}</ItemGroup>");

        // Nothing of the module is on disk. The build says what is wrong with it; init writes no starter beside it.
        var run = app.Tool(0, ios ? app.InitIos() : app.InitAndroid());

        Assert.Equal([$"update {Path.GetRelativePath(app.Root, project).Replace('\\', '/')}"], app.Changes(run));
        Assert.Empty(run.Codes);
        Assert.False(Directory.Exists(app.At("Shop.iOS/Screens")));
        Assert.False(Directory.Exists(app.At("Shop.Android/OahuAndroid")));
        Assert.DoesNotContain("Xamarin.", File.ReadAllText(project));
    }

    [Fact]
    public void Another_Oahu_package_referenced_with_no_version_gets_its_central_version_too()
    {
        using var app = new Workspace();
        app.Ios(items: """<ItemGroup><PackageReference Include="AdamE.Oahu" /><PackageReference Include="AdamE.Oahu.Build" /></ItemGroup>""");
        var central = app.Write("Directory.Packages.props", """
            <Project>
                <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
            </Project>
            """);

        app.Tool(0, app.InitIos());

        var versions = File.ReadAllText(central);
        foreach (var id in new[] { "AdamE.Oahu", "AdamE.Oahu.iOS", "AdamE.Oahu.Build" })
            Assert.Single(versions.Split($"""<PackageVersion Include="{id}" Version="{V}" />""")[1..]);
        Assert.Empty(app.Changes(app.Tool(0, app.InitIos())));
    }

    [Theory]
    [InlineData("ios", "<OahuSwiftModule>ShopViews</OahuSwiftModule>", "OahuSwiftModule")]
    [InlineData("ios", "<OahuSwiftGeneratedFolder>Made</OahuSwiftGeneratedFolder>", "OahuSwiftGeneratedFolder")]
    [InlineData("android", "<OahuKotlinGeneratedFolder>Made</OahuKotlinGeneratedFolder>", "OahuKotlinGeneratedFolder")]
    [InlineData("android", "<OahuKotlinPreviewsFolder>Made</OahuKotlinPreviewsFolder>", "OahuKotlinPreviewsFolder")]
    public void A_setting_that_shapes_the_native_module_is_in_the_way_of_the_starter_alone(string platform, string property, string name)
    {
        using var app = new Workspace();
        var ios = platform == "ios";
        string Project(string items) => ios ? app.Ios(property, items) : app.Android("<ApplicationId>com.example.shop</ApplicationId>" + property, items);
        Project("");
        var before = app.Snapshot();

        var run = app.Tool(1, ios ? app.InitIos() : app.InitAndroid());

        Assert.Equal([Conflict], run.Codes);
        Assert.StartsWith($"The app sets {name}, and", run.Message);
        Assert.Equal(before, app.Snapshot());

        // With a module of the app's own declared, the setting is the app's business.
        Project(ios ? """<ItemGroup><OahuSwiftPackage Include="Native" /></ItemGroup>""" : """<ItemGroup><OahuGradleModule Include="Native" Package="org.mine" /></ItemGroup>""");
        app.Tool(0, ios ? app.InitIos() : app.InitAndroid());
    }

    [Theory]
    [InlineData("OahuAndroid/Screens/settings.gradle.kts")]
    [InlineData("OahuAndroid/Screens/settings.gradle")]
    [InlineData("OahuAndroid/buildSrc/build.gradle.kts")]
    public void A_file_of_the_apps_own_in_the_Gradle_starters_folder_is_in_the_way(string file)
    {
        using var app = new Workspace();
        app.Android();
        var own = app.Write("Shop.Android/" + file, "// the app's own\n");
        var before = app.Snapshot();

        var run = app.Tool(1, app.InitAndroid());

        Assert.Equal([Conflict], run.Codes);
        Assert.StartsWith(own + " is already there", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_temporary_file_a_stopped_run_left_in_the_Gradle_starters_folder_is_not_in_the_way()
    {
        using var app = new Workspace();
        app.Android();
        app.Write("Shop.Android/OahuAndroid/build.gradle.kts.0123456789abcdef0123456789abcdef.tmp", "half");

        app.Tool(0, app.InitAndroid());

        Assert.Empty(app.Changes(app.Tool(0, app.InitAndroid())));
    }

    [Fact]
    public void A_Swift_manifest_for_one_Swift_version_is_in_the_way_of_the_starter()
    {
        using var app = new Workspace();
        app.Ios();
        var own = app.Write("Shop.iOS/Screens/Package@swift-6.swift", "// the app's own\n");
        var before = app.Snapshot();

        var run = app.Tool(1, app.InitIos());

        Assert.Equal([Conflict], run.Codes);
        Assert.StartsWith(own + " is already there", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_starter_folder_already_there_in_another_letter_case_is_in_the_way()
    {
        using var app = new Workspace();
        app.Android();
        Directory.CreateDirectory(app.At("Shop.Android/oahuandroid/screens"));
        Assert.SkipUnless(Directory.Exists(app.At("Shop.Android/OahuAndroid/Screens")), "This disk tells letter case apart.");
        var before = app.Snapshot();

        var run = app.Tool(1, app.InitAndroid());

        Assert.Equal([Conflict], run.Codes);
        Assert.StartsWith($"{app.At("Shop.Android/oahuandroid")} is already there, spelled in another letter case than the {app.At("Shop.Android/OahuAndroid")} init writes.", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_reference_written_by_hand_lifts_the_refusal_of_a_path_MSBuild_would_misread()
    {
        using var app = new Workspace();
        var project = app.App("Shop@Home.iOS/Shop@Home.iOS.csproj", "iOS", "17.0");
        app.Library("Shop@Home.Contracts");
        string[] init = ["init", "--platform", "ios", "--project", project];

        var refused = app.Tool(2, [.. init, "--dry-run"]);

        Assert.Equal([Usage], refused.Codes);
        Assert.Contains("Reference the project by hand", refused.Message);
        Assert.Contains("%40", refused.Message);

        app.App("Shop@Home.iOS/Shop@Home.iOS.csproj", "iOS", "17.0",
            items: """<ItemGroup><ProjectReference Include="../Shop%40Home.Contracts/Shop%40Home.Contracts.csproj" /></ItemGroup>""");
        var run = app.Tool(0, init);

        Assert.Single(File.ReadAllText(project).Split("Contracts.csproj")[1..]);
        Assert.DoesNotContain(Steps(run), step => step.StartsWith("Reference the project that holds your contracts"));
    }

    [Fact]
    public void An_Android_app_that_reports_a_library_as_its_output_is_still_an_app()
    {
        using var app = new Workspace();
        app.Android("<ApplicationId>com.example.shop</ApplicationId><OutputType>Library</OutputType><AndroidApplication>true</AndroidApplication>");

        app.Tool(0, app.InitAndroid("--dry-run"));
    }

    [Fact]
    public void A_role_option_that_names_no_single_project_says_which_option()
    {
        using var app = new Workspace();
        app.Ios();
        app.Library("Lib;One");
        Directory.CreateDirectory(app.At("Empty"));
        var before = app.Snapshot();

        Assert.Equal($"--contracts takes one project or solution, and the folder {app.At("Empty")} has none.", app.Tool(2, app.InitIos("--contracts", app.At("Empty"))).Message);
        Assert.Equal($"--shared names {app.At("Missing")}, and no project or solution is there.", app.Tool(2, app.InitIos("--shared", app.At("Missing"))).Message);
        var syntax = app.Tool(2, app.InitIos("--previews", app.At("Lib;One")));

        Assert.Equal([Usage], syntax.Codes);
        Assert.Contains("holds a character MSBuild reads as its own syntax", syntax.Message);
        Assert.Equal(before, app.Snapshot());
    }
}
