using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Cli.Tests;

/// <summary>
/// <c>oahu init</c>, run as a program on stand-in apps: what it writes into the project file and beside it, what a
/// second run adds, and what it refuses without writing anything.
/// </summary>
public sealed class InitTests
{
    private const string Usage = "OAHUCLI003";
    private const string MinimumVersion = "OAHUCLI004";
    private const string OahuVersion = "OAHUCLI005";
    private const string Conflict = "OAHUCLI006";
    private const string Framework = "OAHUCLI007";

    private static readonly string V = Workspace.Version;

    private static readonly string[] SwiftStarter =
    [
        "create Shop.iOS/Screens/Package.swift",
        "create Shop.iOS/Screens/Sources/Screens/Screens.swift",
        "create Shop.iOS/Screens/.gitignore",
    ];

    private static string[] Ios(Workspace app, params string[] more) => ["init", "--platform", "ios", "--project", app.At("Shop.iOS"), .. more];

    private static string[] Android(Workspace app, params string[] more) => ["init", "--platform", "android", "--project", app.At("Shop.Android"), .. more];

    private static int Count(string text, string part) => Regex.Matches(text, Regex.Escape(part)).Count;

    [Fact]
    public void A_dry_run_lists_the_changes_and_writes_nothing_and_a_run_makes_the_same_changes()
    {
        using var app = new Workspace();
        var project = app.Ios();
        app.Library("Shop.Contracts");
        app.Library("Shop.Shared");
        app.Library("Shop.Previews");
        var original = File.ReadAllText(project);
        var before = app.Snapshot();

        var planned = app.Tool(0, Ios(app, "--dry-run"));

        Assert.Equal(before, app.Snapshot());
        Assert.True(planned.Init.GetProperty("dryRun").GetBoolean());
        Assert.Equal(V, planned.Init.GetProperty("version").GetString());
        Assert.Equal([.. SwiftStarter, "update Shop.iOS/Shop.iOS.csproj"], app.Changes(planned));

        var made = app.Tool(0, Ios(app));

        Assert.False(made.Init.GetProperty("dryRun").GetBoolean());
        Assert.Equal(app.Changes(planned), app.Changes(made));
        Assert.Equal(
            original.Replace("</Project>", $"""
                    <ItemGroup>
                        <ProjectReference Include="../Shop.Contracts/Shop.Contracts.csproj" />
                        <ProjectReference Include="../Shop.Shared/Shop.Shared.csproj" />
                        <ProjectReference Include="../Shop.Previews/Shop.Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" Condition="'$(Configuration)' == 'Debug'" />
                        <PackageReference Include="AdamE.Oahu.iOS" Version="{V}" />
                        <PackageReference Include="AdamE.Oahu.Build" Version="{V}" PrivateAssets="all" />
                        <OahuSwiftPackage Include="Screens" />
                    </ItemGroup>
                </Project>
                """),
            File.ReadAllText(project));
        Assert.Contains("OahuSwiftUI", app.Read("Shop.iOS/Screens/Package.swift"));
        Assert.Equal(".build/\n.swiftpm/\n.oahu/\nSources/Screens/Generated/\n", app.Read("Shop.iOS/Screens/.gitignore"));
        Assert.Contains("For each contract", app.Read("Shop.iOS/Screens/Sources/Screens/Screens.swift"));
    }

    [Fact]
    public void A_second_run_changes_nothing_and_keeps_what_the_app_did_with_the_starter()
    {
        using var app = new Workspace();
        app.Ios();
        app.Library("Shop.Contracts");
        app.Tool(0, Ios(app));
        File.AppendAllText(app.At("Shop.iOS/Screens/Package.swift"), "// the app's own dependency\n");
        File.Delete(app.At("Shop.iOS/Screens/Sources/Screens/Screens.swift"));
        var before = app.Snapshot();

        var again = app.Tool(0, Ios(app));

        Assert.Empty(app.Changes(again));
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_project_added_later_is_all_that_a_second_run_adds()
    {
        using var app = new Workspace();
        var project = app.Ios();
        app.Tool(0, Ios(app));
        app.Library("Shop.Previews");
        app.Library("Models");

        var again = app.Tool(0, Ios(app, "--contracts", app.At("Models")));

        Assert.Equal(["update Shop.iOS/Shop.iOS.csproj"], app.Changes(again));
        var text = File.ReadAllText(project);
        Assert.Equal(2, Count(text, "<ItemGroup>"));
        Assert.Equal(1, Count(text, "AdamE.Oahu.Build"));
        Assert.Contains("""<ProjectReference Include="../Models/Models.csproj" />""", text);
        Assert.Contains("""<ProjectReference Include="../Shop.Previews/Shop.Previews.csproj" OahuPreview="true" """, text);
        Assert.Empty(app.Changes(app.Tool(0, Ios(app))));
    }

    [Fact]
    public void A_run_that_stopped_before_the_project_file_is_finished_by_the_next_one()
    {
        using var app = new Workspace();
        var project = app.Ios();
        var original = File.ReadAllText(project);
        app.Tool(0, Ios(app));
        File.WriteAllText(project, original);

        var again = app.Tool(0, Ios(app));

        Assert.Equal(["update Shop.iOS/Shop.iOS.csproj"], app.Changes(again));
        Assert.Contains("""<OahuSwiftPackage Include="Screens" />""", File.ReadAllText(project));
    }

    [Theory]
    [InlineData("iOS", "16.4", "Oahu needs iOS 17.0 or later, and the app's SupportedOSPlatformVersion is 16.4.", "<SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>")]
    [InlineData("Android", "27", "Oahu needs Android 9 (API 28) or later, and the app's SupportedOSPlatformVersion is 27.", "<SupportedOSPlatformVersion>28</SupportedOSPlatformVersion>")]
    public void An_app_that_supports_a_system_older_than_Oahu_does_is_refused_and_told_the_setting(string platform, string minimum, string found, string fix)
    {
        using var app = new Workspace();
        app.App($"Shop.{platform}/Shop.{platform}.csproj", platform, minimum, "<ApplicationId>com.example.shop</ApplicationId>");
        var before = app.Snapshot();
        string[] arguments = ["init", "--platform", platform.ToLowerInvariant(), "--project", app.At($"Shop.{platform}")];

        foreach (var run in new[] { app.Tool(1, [.. arguments, "--dry-run"]), app.Tool(1, arguments) })
        {
            Assert.Equal([MinimumVersion], run.Codes);
            Assert.StartsWith(found, run.Message);
            Assert.Contains(fix, run.Message);
            Assert.Equal("failed", run.Json.GetProperty("outcome").GetString());
        }

        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void An_app_with_the_tools_version_in_OahuVersion_gets_references_to_the_property()
    {
        using var app = new Workspace();
        var project = app.Ios($"<OahuVersion>{V.ToUpperInvariant()}</OahuVersion>");

        app.Tool(0, Ios(app));

        var text = File.ReadAllText(project);
        Assert.Contains("""<PackageReference Include="AdamE.Oahu.iOS" Version="$(OahuVersion)" />""", text);
        Assert.Contains("""<PackageReference Include="AdamE.Oahu.Build" Version="$(OahuVersion)" PrivateAssets="all" />""", text);
        Assert.Empty(app.Changes(app.Tool(0, Ios(app))));
    }

    [Theory]
    [InlineData("<OahuVersion>9.9.9</OahuVersion>", "", "Its OahuVersion is 9.9.9")]
    [InlineData("", """<ItemGroup><PackageReference Include="AdamE.Oahu.iOS" Version="9.9.9" /></ItemGroup>""", "It references AdamE.Oahu.iOS 9.9.9")]
    [InlineData("", """<ItemGroup><PackageReference Include="AdamE.Oahu.Build" Version="[9.9.9,)" /></ItemGroup>""", "It references AdamE.Oahu.Build [9.9.9,)")]
    [InlineData("", """<ItemGroup><PackageReference Include="AdamE.Oahu" Version="9.9.9" /></ItemGroup>""", "It references AdamE.Oahu 9.9.9")]
    [InlineData("", """<ItemGroup><PackageReference Include="adame.oahu.testing" Version="9.9.9" /></ItemGroup>""", "It references adame.oahu.testing 9.9.9")]
    public void An_app_on_another_Oahu_version_than_the_tools_is_refused(string properties, string items, string found)
    {
        using var app = new Workspace();
        app.Ios(properties, items);
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([OahuVersion], run.Codes);
        Assert.StartsWith(found, run.Message);
        Assert.Contains($"Oahu {V}", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_package_referenced_twice_is_refused_when_either_reference_is_of_another_version(bool otherFirst)
    {
        using var app = new Workspace();
        var other = """<PackageReference Include="AdamE.Oahu.Build" Version="9.9.9" />""";
        var tools = $"""<PackageReference Include="adame.oahu.build" Version="{V}" />""";
        app.Ios(items: $"<ItemGroup>{(otherFirst ? other + tools : tools + other)}</ItemGroup>");
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app, "--dry-run"));

        Assert.Equal([OahuVersion], run.Codes);
        Assert.StartsWith("It references AdamE.Oahu.Build 9.9.9", run.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, app.Snapshot());
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "")]
    [InlineData(true, """<PackageReference Include="AdamE.Oahu.Build" />""")]
    [InlineData(false, """<PackageReference Include="AdamE.Oahu.Build" />""")]
    public void A_package_with_two_central_versions_is_refused_when_either_is_another_version(bool otherFirst, string reference)
    {
        using var app = new Workspace();
        app.Ios(items: $"<ItemGroup>{reference}</ItemGroup>");
        var other = """<PackageVersion Include="AdamE.Oahu.Build" Version="9.9.9" />""";
        var tools = $"""<PackageVersion Include="AdamE.Oahu.Build" Version="{V}" />""";
        app.Write("Directory.Packages.props", $"""
            <Project>
                <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                </PropertyGroup>
                <ItemGroup>
                    {(otherFirst ? other + tools : tools + other)}
                </ItemGroup>
            </Project>
            """);
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app, "--dry-run"));

        Assert.Equal([OahuVersion], run.Codes);
        Assert.StartsWith(reference.Length > 0 ? "It references AdamE.Oahu.Build 9.9.9" : "Its central version of AdamE.Oahu.Build is 9.9.9", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_reference_with_no_version_does_not_take_a_central_version_the_app_does_not_use()
    {
        using var app = new Workspace();
        app.Ios(items: $"""
            <ItemGroup>
                <PackageReference Include="AdamE.Oahu.Build" />
                <PackageVersion Include="AdamE.Oahu.Build" Version="{V}" />
            </ItemGroup>
            """);

        var run = app.Tool(1, Ios(app, "--dry-run"));

        Assert.Equal([OahuVersion], run.Codes);
        Assert.StartsWith("It references AdamE.Oahu.Build with no version", run.Message);
    }

    [Fact]
    public void A_package_whose_name_only_begins_as_Oahus_do_is_the_apps_own_business()
    {
        using var app = new Workspace();
        app.Ios(items: """<ItemGroup><PackageReference Include="AdamE.OahuExtras" Version="9.9.9" /></ItemGroup>""");

        app.Tool(0, Ios(app, "--dry-run"));
    }

    [Fact]
    public void The_app_is_read_as_it_is_in_Debug_and_what_it_keeps_for_Release_alone_is_not()
    {
        using var app = new Workspace();
        var project = app.Ios(
            """<SupportedOSPlatformVersion Condition="'$(Configuration)' == 'Release'">16.0</SupportedOSPlatformVersion>""",
            """<ItemGroup Condition="'$(Configuration)' == 'Release'"><PackageReference Include="AdamE.Oahu.Build" Version="9.9.9" /></ItemGroup>""");

        // An environment that sets the configuration, as some build machines do, does not change what is read.
        app.Environment["Configuration"] = "Release";

        app.Tool(0, Ios(app));

        Assert.Equal(2, Count(File.ReadAllText(project), "AdamE.Oahu.Build"));
    }

    [Fact]
    public void An_app_for_a_NET_version_older_than_Oahus_packages_is_refused()
    {
        using var app = new Workspace();
        app.Ios("<TargetFramework>net10.0</TargetFramework>");
        var before = app.Snapshot();

        foreach (var run in new[] { app.Tool(1, Ios(app, "--dry-run")), app.Tool(1, Ios(app)) })
        {
            Assert.Equal([Framework], run.Codes);
            Assert.StartsWith($"Oahu {V} needs .NET 11 or later, and the app targets net10.0. Move the app to net11.0-ios or later", run.Message);
        }

        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void An_app_whose_output_type_is_written_in_small_letters_is_an_app()
    {
        using var app = new Workspace();
        app.Ios("<OutputType>exe</OutputType>");

        app.Tool(0, Ios(app, "--dry-run"));
    }

    [Fact]
    public void A_reference_to_the_tools_version_written_as_an_exact_range_is_left_alone()
    {
        using var app = new Workspace();
        var project = app.Ios(items: $"""<ItemGroup><PackageReference Include="AdamE.Oahu.Build" Version="[{V}]" PrivateAssets="all" /></ItemGroup>""");

        app.Tool(0, Ios(app));

        Assert.Equal(1, Count(File.ReadAllText(project), "AdamE.Oahu.Build"));
    }

    [Fact]
    public void Central_versions_get_the_missing_versions_and_references_without_one()
    {
        using var app = new Workspace();
        var project = app.Ios();
        var central = app.Write("Directory.Packages.props", $"""
            <Project>
                <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                </PropertyGroup>
                <ItemGroup>
                    <PackageVersion Include="AdamE.Oahu.Build" Version="{V}" />
                </ItemGroup>
            </Project>

            """);

        var made = app.Tool(0, Ios(app));

        Assert.Equal([.. SwiftStarter, "update Directory.Packages.props", "update Shop.iOS/Shop.iOS.csproj"], app.Changes(made));
        var versions = File.ReadAllText(central);
        Assert.Contains($"""
                <ItemGroup>
                    <PackageVersion Include="AdamE.Oahu.iOS" Version="{V}" />
                </ItemGroup>
            </Project>
            """, versions);
        Assert.Equal(1, Count(versions, "AdamE.Oahu.Build"));
        var text = File.ReadAllText(project);
        Assert.Contains("""<PackageReference Include="AdamE.Oahu.iOS" />""", text);
        Assert.Contains("""<PackageReference Include="AdamE.Oahu.Build" PrivateAssets="all" />""", text);
        Assert.Empty(app.Changes(app.Tool(0, Ios(app))));
    }

    [Fact]
    public void A_central_version_of_an_Oahu_package_other_than_the_tools_is_refused()
    {
        using var app = new Workspace();
        app.Ios();
        app.Write("Directory.Packages.props", """
            <Project>
                <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                </PropertyGroup>
                <ItemGroup>
                    <PackageVersion Include="AdamE.Oahu.Build" Version="9.9.9" />
                </ItemGroup>
            </Project>
            """);
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([OahuVersion], run.Codes);
        Assert.StartsWith("Its central version of AdamE.Oahu.Build is 9.9.9", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_Swift_package_the_app_declares_is_kept_and_no_starter_is_written()
    {
        using var app = new Workspace();
        app.Ios(items: """<ItemGroup><OahuSwiftPackage Include="Native/Views" /></ItemGroup>""");
        app.Write("Shop.iOS/Native/Views/Package.swift", "// the app's own\n");

        var made = app.Tool(0, Ios(app));

        Assert.Equal(["update Shop.iOS/Shop.iOS.csproj"], app.Changes(made));
        Assert.DoesNotContain("OahuSwiftPackage Include=\"Screens\"", app.Read("Shop.iOS/Shop.iOS.csproj"));
        Assert.False(Directory.Exists(app.At("Shop.iOS/Screens")));
    }

    [Fact]
    public void A_declared_Swift_package_without_a_manifest_is_refused()
    {
        using var app = new Workspace();
        app.Ios(items: """<ItemGroup><OahuSwiftPackage Include="Native/Views" /></ItemGroup>""");
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains("has no Package.swift", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_file_of_the_apps_own_where_a_starter_file_goes_is_not_written_over()
    {
        using var app = new Workspace();
        app.Ios();
        app.Write("Shop.iOS/Screens/Package.swift", "// the app's own\n");
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains("<OahuSwiftPackage Include=", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_file_of_the_apps_own_where_a_starter_folder_goes_is_a_conflict_and_nothing_is_written()
    {
        using var app = new Workspace();
        app.Ios();
        app.Write("Shop.iOS/Screens/Sources", "the app's own\n");
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([Conflict], run.Codes);
        Assert.StartsWith(app.At(Path.Combine("Shop.iOS", "Screens", "Sources")) + " is already there", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_project_reference_of_the_wrong_kind_is_refused()
    {
        using var app = new Workspace();
        app.Ios(items: """<ItemGroup><ProjectReference Include="../Shop.Previews/Shop.Previews.csproj" /></ItemGroup>""");
        app.Library("Shop.Previews");
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains("not as the preview project", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_project_referenced_twice_is_refused_when_either_reference_is_of_the_wrong_kind(bool wrongFirst)
    {
        using var app = new Workspace();
        var wrong = """<ProjectReference Include="../Shop.Previews/Shop.Previews.csproj" />""";
        var right = """<ProjectReference Include="../Shop.Previews/Shop.Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" />""";
        app.Ios(items: $"<ItemGroup>{(wrongFirst ? wrong + right : right + wrong)}</ItemGroup>");
        app.Library("Shop.Previews");
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains("not as the preview project", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_project_file_that_is_not_UTF_8_is_refused()
    {
        using var app = new Workspace();
        var project = app.Ios();
        File.WriteAllText(project, File.ReadAllText(project), Encoding.Unicode);
        var before = app.Snapshot();

        var run = app.Tool(1, Ios(app));

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains("not UTF-8", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void An_Android_app_gets_a_Gradle_build_of_its_own_with_the_wrapper_and_the_bindings()
    {
        using var app = new Workspace();
        var project = app.Android();
        app.Write("Shop.Android/settings.gradle", "// the app's own build\n");

        var made = app.Tool(0, Android(app));

        Assert.Equal(
            [
                "create Shop.Android/OahuAndroid/build.gradle.kts",
                "create Shop.Android/OahuAndroid/gradle.properties",
                "create Shop.Android/OahuAndroid/gradle/libs.versions.toml",
                "create Shop.Android/OahuAndroid/gradle/wrapper/gradle-wrapper.jar",
                "create Shop.Android/OahuAndroid/gradle/wrapper/gradle-wrapper.properties",
                "create Shop.Android/OahuAndroid/gradlew",
                "create Shop.Android/OahuAndroid/gradlew.bat",
                "create Shop.Android/OahuAndroid/settings.gradle.kts",
                "create Shop.Android/OahuAndroid/Screens/build.gradle.kts",
                "create Shop.Android/OahuAndroid/Screens/src/main/kotlin/Screens.kt",
                "create Shop.Android/OahuAndroid/.gitignore",
                "update Shop.Android/Shop.Android.csproj",
            ],
            app.Changes(made));
        Assert.Equal("PK"u8.ToArray(), File.ReadAllBytes(app.At("Shop.Android/OahuAndroid/gradle/wrapper/gradle-wrapper.jar"))[..2]);
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(app.At("Shop.Android/OahuAndroid/gradlew")).HasFlag(UnixFileMode.UserExecute));
        Assert.Contains("include(\":Screens\")", app.Read("Shop.Android/OahuAndroid/settings.gradle.kts"));
        Assert.Contains("namespace = \"com.example.shop\"", app.Read("Shop.Android/OahuAndroid/Screens/build.gradle.kts"));
        Assert.StartsWith("package com.example.shop\n", app.Read("Shop.Android/OahuAndroid/Screens/src/main/kotlin/Screens.kt"));
        Assert.Equal("// the app's own build\n", app.Read("Shop.Android/settings.gradle"));
        var ignored = app.Read("Shop.Android/OahuAndroid/.gitignore").Split('\n');
        Assert.Contains("Screens/src/main/kotlin/generated/", ignored);
        Assert.Contains("Screens/src/debug/kotlin/generated/", ignored);
        Assert.Contains("oahu.local.properties", ignored);

        // The module's script is the tool's own text, and the catalog beside it is the reference app's: every entry
        // the script names has to be in it.
        var entries = new HashSet<string>();
        var section = "";
        foreach (var line in app.Read("Shop.Android/OahuAndroid/gradle/libs.versions.toml").Split('\n'))
        {
            if (line.StartsWith('['))
                section = line.Trim() == "[plugins]" ? "plugins." : line.Trim() == "[libraries]" ? "" : "-";
            else if (section != "-" && Regex.Match(line, @"^([A-Za-z0-9_-]+)\s*=") is { Success: true } entry)
                entries.Add(section + Regex.Replace(entry.Groups[1].Value, "[-_]", "."));
        }

        var used = Regex.Matches(app.Read("Shop.Android/OahuAndroid/Screens/build.gradle.kts"), @"\blibs\.([A-Za-z0-9.]+)").Select(match => match.Groups[1].Value).ToArray();
        Assert.True(used.Length >= 9, "The module's script names the catalog's entries.");
        Assert.All(used, name => Assert.Contains(name, entries));
        var text = File.ReadAllText(project);
        Assert.Contains($"""<PackageReference Include="AdamE.Oahu.Android" Version="{V}" />""", text);
        Assert.Matches("""<PackageReference Include="Xamarin\.AndroidX\.Activity\.Compose" Version="\d+(\.\d+)+" />""", text);
        Assert.Matches("""<PackageReference Include="Xamarin\.AndroidX\.Compose\.Material3" Version="\d+(\.\d+)+" />""", text);
        Assert.Contains("""<OahuGradleModule Include="OahuAndroid/Screens" Package="com.example.shop" />""", text);
        Assert.Empty(app.Changes(app.Tool(0, Android(app))));
    }

    [Fact]
    public void The_Kotlin_package_is_the_one_named()
    {
        using var app = new Workspace();
        var project = app.Android(properties: "");

        app.Tool(0, Android(app, "--kotlin-package", "org.example.screens"));

        Assert.Contains("Package=\"org.example.screens\"", File.ReadAllText(project));
        Assert.Contains("namespace = \"org.example.screens\"", app.Read("Shop.Android/OahuAndroid/Screens/build.gradle.kts"));
    }

    [Theory]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "no_dot")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "demo.class")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "a.3x")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "a..b")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "kotlin.screens")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "androidx.shop")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "Com.AdamEssenmacher.Oahu.shop")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "com.example.__")]
    [InlineData("<ApplicationId>com.example.shop</ApplicationId>", "com.example.Aux")]
    [InlineData("", null)]
    [InlineData("<ApplicationId>com.example.my-shop</ApplicationId>", null)]
    [InlineData("<ApplicationId>android.shop</ApplicationId>", null)]
    public void A_Kotlin_package_that_cannot_be_one_is_a_usage_error(string properties, string? named)
    {
        using var app = new Workspace();
        app.Android(properties);
        var before = app.Snapshot();

        var run = app.Tool(2, Android(app, named is null ? [] : ["--kotlin-package", named]));

        Assert.Equal([Usage], run.Codes);
        Assert.Contains("--kotlin-package", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Theory]
    [InlineData("com.example.shop")]
    [InlineData("org.Example_1._shop")]
    [InlineData("com.auxiliary.com10")]
    [InlineData("kotlinish.javas")]
    [InlineData("com.adamessenmacher.oahuapp")]
    public void A_package_of_the_apps_own_is_taken(string package) => Assert.Null(Initialization.PackageProblem(package));

    [Fact]
    public void A_Gradle_module_the_app_declares_is_kept_and_gets_no_starter_and_no_bindings()
    {
        using var app = new Workspace();
        var project = app.Android(items: """<ItemGroup><OahuGradleModule Include="Native/Screens" Package="org.mine" /></ItemGroup>""");
        app.Write("Shop.Android/Native/settings.gradle.kts", "include(\":Screens\")\n");
        app.Write("Shop.Android/Native/Screens/build.gradle", "// the app's own\n");

        var made = app.Tool(0, Android(app));

        Assert.Equal(["update Shop.Android/Shop.Android.csproj"], app.Changes(made));
        Assert.DoesNotContain("Xamarin.", File.ReadAllText(project));
        Assert.False(Directory.Exists(app.At("Shop.Android/OahuAndroid")));

        var renamed = app.Tool(1, Android(app, "--kotlin-package", "org.other"));

        Assert.Equal([Conflict], renamed.Codes);
        Assert.Contains("org.mine", renamed.Message);
    }

    [Fact]
    public void A_declared_Gradle_module_with_no_Kotlin_package_is_refused()
    {
        using var app = new Workspace();
        app.Android(items: """<ItemGroup><OahuGradleModule Include="Native/Screens" /></ItemGroup>""");
        app.Write("Shop.Android/Native/settings.gradle.kts", "include(\":Screens\")\n");
        app.Write("Shop.Android/Native/Screens/build.gradle.kts", "// the app's own\n");
        var before = app.Snapshot();

        foreach (var run in new[] { app.Tool(1, Android(app)), app.Tool(1, Android(app, "--kotlin-package", "org.mine")) })
        {
            Assert.Equal([Conflict], run.Codes);
            Assert.Contains("with no Kotlin package", run.Message);
            Assert.Contains("Package=\"<kotlin.package>\"", run.Message);
        }

        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_declared_Gradle_module_in_no_Gradle_build_is_refused()
    {
        using var app = new Workspace();
        app.Android(items: """<ItemGroup><OahuGradleModule Include="Native/Screens" Package="org.mine" /></ItemGroup>""");
        app.Write("Shop.Android/Native/Screens/build.gradle.kts", "// the app's own\n");
        var before = app.Snapshot();

        var run = app.Tool(1, Android(app));

        Assert.Equal([Conflict], run.Codes);
        Assert.Contains("settings.gradle", run.Message);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_project_for_both_platforms_gets_one_group_for_each_that_the_other_does_not_read()
    {
        using var app = new Workspace();
        var project = app.Write("Shop/Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net11.0-ios;net11.0-android</TargetFrameworks>
                <OutputType>Exe</OutputType>
                <SupportedOSPlatformVersion>28</SupportedOSPlatformVersion>
                <ApplicationId>com.example.shop</ApplicationId>
              </PropertyGroup>
            </Project>
            """);
        string[] ios = ["init", "--platform", "ios", "--project", project];
        string[] android = ["init", "--platform", "android", "--project", project];

        app.Tool(0, ios);
        app.Tool(0, android);

        var text = File.ReadAllText(project);
        Assert.Contains("""  <ItemGroup Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'ios'">""", text);
        Assert.Contains("""  <ItemGroup Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'android'">""", text);
        Assert.Equal(2, Count(text, "AdamE.Oahu.Build"));
        Assert.Equal(["AdamE.Oahu.iOS", "AdamE.Oahu.Build"], app.Items(project, "net11.0-ios", "PackageReference").Where(id => id.StartsWith("AdamE.")));
        Assert.Empty(app.Items(project, "net11.0-ios", "OahuGradleModule"));
        Assert.Empty(app.Changes(app.Tool(0, ios)));
        Assert.Empty(app.Changes(app.Tool(0, android)));
    }

    [Fact]
    public void Of_two_frameworks_for_one_platform_the_group_reaches_only_the_one_chosen()
    {
        using var app = new Workspace();
        var project = app.Write("Shop/Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net11.0-ios;net10.0-ios</TargetFrameworks>
                <OutputType>Exe</OutputType>
                <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
              </PropertyGroup>
            </Project>
            """);
        string[] init = ["init", "--platform", "ios", "--project", project];

        Assert.Equal([Usage], app.Tool(2, init).Codes);
        Assert.Equal($"{project} has no target framework net12.0-ios. It has net11.0-ios, net10.0-ios.", app.Tool(2, [.. init, "--framework", "net12.0-ios"]).Message);
        Assert.Equal([Framework], app.Tool(1, [.. init, "--framework", "net10.0-ios"]).Codes);
        app.Tool(0, [.. init, "--framework", "net11.0-ios"]);

        Assert.Contains("""  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0-ios'">""", File.ReadAllText(project));
        Assert.Equal(["Screens"], app.Items(project, "net11.0-ios", "OahuSwiftPackage"));
        Assert.Empty(app.Items(project, "net10.0-ios", "OahuSwiftPackage"));
        Assert.Empty(app.Changes(app.Tool(0, [.. init, "--framework", "net11.0-ios"])));
    }

    [Fact]
    public void An_app_beside_a_library_for_the_same_platform_gets_a_group_the_library_does_not_read()
    {
        using var app = new Workspace();
        var project = app.Write("Shop/Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net11.0-ios;net10.0-ios</TargetFrameworks>
                <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
              </PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == 'net11.0-ios'">
                <OutputType>Exe</OutputType>
              </PropertyGroup>
            </Project>
            """);
        string[] init = ["init", "--platform", "ios", "--project", project];

        // The app is the only one, so no framework has to be named. The library's framework is one init would
        // refuse, and the group must not reach it.
        app.Tool(0, init);

        Assert.Contains("""  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0-ios'">""", File.ReadAllText(project));
        Assert.Equal(["Screens"], app.Items(project, "net11.0-ios", "OahuSwiftPackage"));
        Assert.Empty(app.Items(project, "net10.0-ios", "OahuSwiftPackage"));
        Assert.DoesNotContain(app.Items(project, "net10.0-ios", "PackageReference"), id => id.StartsWith("AdamE."));
        Assert.Empty(app.Changes(app.Tool(0, init)));
    }

    [Fact]
    public void A_framework_whose_name_does_not_give_the_platform_is_named_itself()
    {
        using var app = new Workspace();
        var project = app.Write("Shop/Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net11.0;net10.0</TargetFrameworks>
                <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
              </PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == 'net11.0'">
                <TargetPlatformIdentifier>iOS</TargetPlatformIdentifier>
                <OutputType>Exe</OutputType>
              </PropertyGroup>
            </Project>
            """);
        string[] init = ["init", "--platform", "ios", "--project", project];

        app.Tool(0, init);

        // A condition on the platform reads the framework's name, which here has none: it would reach nothing.
        Assert.Contains("""  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0'">""", File.ReadAllText(project));
        Assert.Equal(["Screens"], app.Items(project, "net11.0", "OahuSwiftPackage"));
        Assert.Empty(app.Items(project, "net10.0", "OahuSwiftPackage"));
        Assert.Empty(app.Changes(app.Tool(0, init)));
    }

    [Fact]
    public void With_a_framework_named_no_other_is_read_and_the_group_is_for_that_one()
    {
        using var app = new Workspace();
        var project = app.Write("Shop/Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net11.0-ios;net11.0-android</TargetFrameworks>
                <OutputType>Exe</OutputType>
                <SupportedOSPlatformVersion>28</SupportedOSPlatformVersion>
              </PropertyGroup>
              <Import Project="Missing.targets" Condition="'$(TargetFramework)' == 'net11.0-android'" />
            </Project>
            """);
        string[] init = ["init", "--platform", "ios", "--project", project];
        var before = app.Snapshot();

        var all = app.Tool(1, init);

        Assert.Equal(["OAHUCLI002"], all.Codes);
        Assert.StartsWith("MSBuild could not evaluate the project for net11.0-android. To set up one target framework without reading the others, name it with --framework.", all.Message);
        Assert.Equal(before, app.Snapshot());

        app.Tool(0, [.. init, "--framework", "NET11.0-iOS"]);

        Assert.Contains("""  <ItemGroup Condition="'$(TargetFramework)' == 'net11.0-ios'">""", File.ReadAllText(project));
        Assert.Equal(["Screens"], app.Items(project, "net11.0-ios", "OahuSwiftPackage"));
        Assert.Empty(app.Changes(app.Tool(0, [.. init, "--framework", "net11.0-ios"])));
    }

    [Fact]
    public void Metadata_is_read_whatever_the_letter_case_of_its_name()
    {
        using var app = new Workspace();
        var project = app.Ios(items: $"""
            <ItemGroup>
                <PackageReference Include="AdamE.Oahu.Build" version="{V}" privateassets="all" />
                <ProjectReference Include="../Shop.Previews/Shop.Previews.csproj" oahupreview="true" referenceoutputassembly="false" />
            </ItemGroup>
            """);
        app.Library("Shop.Previews");

        app.Tool(0, Ios(app));

        var text = File.ReadAllText(project);
        Assert.Equal(1, Count(text, "AdamE.Oahu.Build"));
        Assert.Equal(1, Count(text, "Shop.Previews.csproj"));
    }

    [Fact]
    public void A_version_override_in_small_letters_is_the_version_the_reference_asks_for()
    {
        using var app = new Workspace();
        app.Ios(items: """<ItemGroup><PackageReference Include="AdamE.Oahu.Build" versionoverride="9.9.9" /></ItemGroup>""");
        app.Write("Directory.Packages.props", $"""
            <Project>
                <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                </PropertyGroup>
                <ItemGroup>
                    <PackageVersion Include="AdamE.Oahu.Build" Version="{V}" />
                </ItemGroup>
            </Project>
            """);

        var run = app.Tool(1, Ios(app, "--dry-run"));

        Assert.Equal([OahuVersion], run.Codes);
        Assert.StartsWith("It references AdamE.Oahu.Build 9.9.9", run.Message);
    }

    [Fact]
    public void With_no_project_named_the_app_is_the_one_of_the_platform_in_the_current_folders_solution()
    {
        using var app = new Workspace();
        var project = app.Ios();
        app.Android();
        app.Library("Shop.Contracts");
        app.Write("Shop.slnx", """
            <Solution>
              <Project Path="Shop.iOS/Shop.iOS.csproj" />
              <Project Path="Shop.Android/Shop.Android.csproj" />
              <Project Path="Shop.Contracts/Shop.Contracts.csproj" />
            </Solution>
            """);

        var made = app.Tool(0, "init", "--platform", "ios");

        Assert.EndsWith("Shop.iOS.csproj", made.Json.GetProperty("project").GetString());
        Assert.Contains("AdamE.Oahu.iOS", File.ReadAllText(project));
        Assert.DoesNotContain("AdamE.Oahu", app.Read("Shop.Android/Shop.Android.csproj"));
    }

    [Theory]
    [InlineData("--platform")]
    [InlineData("--platform", "windows")]
    [InlineData("--platform", "ios", "--platform", "ios")]
    [InlineData("--platform", "ios", "--kotlin-package", "a.b")]
    [InlineData("--platform", "ios", "--force")]
    [InlineData("--platform", "ios", "--contracts", "Missing")]
    [InlineData("--platform", "ios", "--contracts", "../Shop.Contracts", "--shared", "../Shop.Contracts")]
    [InlineData("--platform", "ios", "--contracts", ".")]
    [InlineData("--platform", "android")]
    [InlineData("--platform", "ios", "--framework", "net10.0-ios")]
    public void A_command_line_that_is_wrong_or_selects_no_app_is_a_usage_error_and_writes_nothing(params string[] arguments)
    {
        using var app = new Workspace();
        app.Ios();
        app.Library("Shop.Contracts");
        var before = app.Snapshot();

        // The relative paths above are read from the app's folder, as from a shell there.
        var run = app.ToolIn("Shop.iOS", 2, ["init", .. arguments]);

        Assert.Equal([Usage], run.Codes);
        Assert.Equal(before, app.Snapshot());
    }

    [Fact]
    public void A_library_is_not_an_app_to_set_up()
    {
        using var app = new Workspace();
        app.App("Shop.iOS/Shop.iOS.csproj", "iOS", "17.0", "<OutputType>Library</OutputType>");

        var run = app.Tool(2, Ios(app));

        Assert.Equal([Usage], run.Codes);
        Assert.StartsWith("No iOS app is at ", run.Message);
    }

    [Fact]
    public void The_version_and_the_help_are_printed()
    {
        using var app = new Workspace();

        Assert.Equal(V, app.Tool(0, "--version").Json.GetProperty("data").GetProperty("version").GetString());
        Assert.Contains("init", app.Tool(0, "--help").Json.GetProperty("data").GetProperty("help").GetString());
        Assert.Contains("--dry-run", app.Tool(0, "init", "--help").Json.GetProperty("data").GetProperty("help").GetString());
        var unknown = app.Tool(2, "frobnicate");
        Assert.Equal([Usage], unknown.Codes);
        Assert.Equal("frobnicate", unknown.Json.GetProperty("command").GetString());
    }
}
