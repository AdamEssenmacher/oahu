using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The Gradle build of the app's module, with a stand-in for the app's Gradle wrapper, <see cref="GradleStub"/>, and the
/// Android platform given, as in <see cref="KotlinLanguageTests"/>: <c>OahuBuildGradleModule</c> runs alone, with the
/// properties an Android build has by then. The module is <c>Android/Screens</c>, in a Gradle build at <c>Android</c>.
/// </summary>
/// <remarks>
/// The folder's name holds a space, an ampersand, an apostrophe, a dollar sign and an é, which every path the targets
/// give the wrapper holds, and which must reach it intact.
/// </remarks>
public sealed class GradleModuleBuildTests : IDisposable
{
    private readonly AppBuild _app;
    private readonly GradleStub _gradle;

    public GradleModuleBuildTests()
    {
        _app = new AppBuild(
            folder: "oahu-gradle R&D'é$-",
            appProperties: """
                <Module Condition="'$(Module)' == ''">Android/Screens</Module>
                <Package Condition="'$(Package)' == ''">com.example.screens</Package>
                <IntermediateOutputPath Condition="'$(ObjOfEachConfiguration)' == 'true'">tmpobj/$(Configuration)/</IntermediateOutputPath>
                """,
            appItems: """
                <OahuGradleModule Include="$(Module)" Package="$(Package)" />
                <OahuGradleInput Include="Shared/**" />
                """);
        Directory.CreateDirectory(Module);
        File.WriteAllText(Path.Combine(Module, "build.gradle.kts"), "plugins { }\n");
        Directory.CreateDirectory(Repository);
        _gradle = new GradleStub(Android, Path.Combine(_app.Root, "gradle-stub"));

        // The environment names no JDK or Android SDK, so the build's own reach Gradle.
        foreach (var name in new[] { "JAVA_HOME", "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            _app.Variables[name] = "";
        _app.Build("-t:Restore").Succeeded();
    }

    public void Dispose() => _app.Dispose();

    private static readonly char S = Path.DirectorySeparatorChar;

    private string Android => Path.Combine(_app.Root, "App", "Android");

    private string Module => Path.Combine(Android, "Screens");

    private string Repository => Path.Combine(_app.Root, "maven repo");

    private string Jdk => Path.Combine(_app.Root, "jdk");

    private string Sdk => Path.Combine(_app.Root, "android sdk");

    private string Work(string configuration = "Debug") =>
        Path.Combine(_app.Root, "App", "obj", configuration, AppBuild.Framework, "oahu", "gradle") + S;

    // The work folder of a Debug build with the properties given: in the IntermediateOutputPath one of them names, or
    // in obj.
    private string WorkOf(string[] properties) =>
        properties.Where(property => property.StartsWith("-p:IntermediateOutputPath=", StringComparison.Ordinal))
            .Select(property => Path.GetFullPath(Path.Combine(_app.Root, "App", property.Split('=', 2)[1], "oahu", "gradle")) + S)
            .SingleOrDefault() ?? Work();

    // The target with an Android build's properties, and those given after them.
    private BuildRun Build(params string[] properties) => _app.MSBuild(
    [
        "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
        $"-p:OahuAndroidMavenRepository={Repository}", "-p:OahuAndroidVersion=1.2.3", $"-p:JavaSdkDirectory={Jdk}",
        $"-p:AndroidSdkDirectory={Sdk}", "-clp:NoSummary", .. properties,
    ]);

    // The same, of the project at the path given, from the folder that holds the projects.
    private BuildRun BuildAt(string project, params string[] properties) => _app.Run(
    [
        "msbuild", project, "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
        $"-p:OahuAndroidMavenRepository={Repository}", "-p:OahuAndroidVersion=1.2.3", $"-p:JavaSdkDirectory={Jdk}",
        $"-p:AndroidSdkDirectory={Sdk}", "-clp:NoSummary", .. properties,
    ]);

    private BuildRun Refused(params string[] properties)
    {
        var run = Build(properties);
        Assert.NotEqual(0, run.ExitCode);
        return run;
    }

    // The JSON that -getItem prints, read alone: the output may hold the build's messages before it.
    private static JsonDocument Json(string output)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(output[output.IndexOf('{', StringComparison.Ordinal)..]);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowMultipleValues = true });
        return JsonDocument.ParseValue(ref reader);
    }

    // The Android libraries after the target: path, Bind, JavaArtifact and Manifest of each.
    private string[] Libraries(params string[] properties)
    {
        var run = Build([.. properties, "-getItem:AndroidLibrary"]).Succeeded();
        using var json = Json(run.Output);
        return
        [
            .. json.RootElement.GetProperty("Items").GetProperty("AndroidLibrary").EnumerateArray().Select(item =>
                string.Join(' ', new[] { "Identity", "Bind", "JavaArtifact", "Manifest" }.Select(name => item.TryGetProperty(name, out var value) ? value.GetString() : "-"))),
        ];
    }

    [Fact]
    public void A_build_runs_the_wrappers_task_with_every_path_in_the_environment_and_adds_the_AAR()
    {
        Assert.Equal(
            [$"{Work()}module.aar false oahu.gradle.module:Screens:0 {Work()}module.pom"],
            Libraries());

        Assert.Single(_gradle.Runs);
        Assert.Equal(
            [
                "--console=plain", "--init-script", Path.Combine(AppContext.BaseDirectory, "BuildTargets", "oahu-gradle.init.gradle.kts"),
                "--project-cache-dir", $"{Work()}project-cache", $"-Pkotlin.project.persistent.dir={Work()}kotlin", ":Screens:oahuHandBack",
            ],
            _gradle.LastArguments);
        Assert.Equal(Android, _gradle.Last("cwd"));
        Assert.Equal(Android + S, _gradle.Last("OAHU_GRADLE_ROOT"));
        Assert.Equal(Work(), _gradle.Last("OAHU_GRADLE_WORK"));
        Assert.Equal(":Screens", _gradle.Last("OAHU_GRADLE_MODULE"));
        Assert.Equal("debug", _gradle.Last("OAHU_GRADLE_VARIANT"));
        Assert.Equal("oahu.gradle.module:Screens:0", _gradle.Last("OAHU_GRADLE_ARTIFACT"));
        Assert.Equal(Jdk, _gradle.Last("JAVA_HOME"));
        Assert.Equal(Sdk, _gradle.Last("ANDROID_HOME"));
        Assert.Equal(GradleStub.Pom, File.ReadAllText($"{Work()}module.pom"));
        Assert.False(Directory.Exists($"{Work()}staged"));
    }

    // The Android SDK's default items, as its AutoImport.props adds them from the project's folder, and a stand-in for
    // the SDK's target that reads the Android libraries, which the targets run before.
    private void SdkDefaults(string projectItems = "")
    {
        Directory.CreateDirectory(Path.Combine(_app.Root, "App", "sdk"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "sdk", "AutoImport.props"), """
            <Project>
              <ItemGroup>
                <AndroidLibrary Include="**/*.jar;**/*.aar" Exclude="$(DefaultItemExcludes);$(DefaultExcludesInProjectFolder)" />
                <AndroidJavaSource Include="**/*.java" Exclude="$(DefaultItemExcludes);$(DefaultExcludesInProjectFolder)" />
                <ProguardConfiguration Include="**/proguard-rules.pro" Exclude="$(DefaultItemExcludes);$(DefaultExcludesInProjectFolder)" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <Import Project="sdk/AutoImport.props" />
              <ItemGroup>{projectItems}</ItemGroup>
              <Target Name="_CategorizeAndroidLibraries" />
            </Project>
            """);
    }

    private void Files(params string[] files)
    {
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_app.Root, "App", file))!);
            File.WriteAllText(Path.Combine(_app.Root, "App", file), "");
        }
    }

    // Each item's path from the project's folder, and its Bind, of the types given, after the SDK read the libraries.
    private string[] Items(string[] types, params string[] properties) => ItemsAt(Path.Combine(_app.Root, "App"), types, properties);

    // The items of the project in the folder given, by their paths in it.
    private string[] ItemsAt(string folder, string[] types, params string[] properties)
    {
        var run = BuildAt(
            Path.Combine(folder, "App.csproj"), ["-t:_CategorizeAndroidLibraries", .. properties, .. types.Select(type => $"-getItem:{type}")]).Succeeded();
        using var json = Json(run.Output);
        var project = folder + S;
        return
        [
            .. types.SelectMany(type => json.RootElement.GetProperty("Items").TryGetProperty(type, out var items)
                ? items.EnumerateArray().Select(item => item.GetProperty("FullPath").GetString()!.Replace(project, "", StringComparison.Ordinal).Replace('\\', '/')
                    + (item.TryGetProperty("Bind", out var bind) ? $" Bind={bind.GetString()}" : ""))
                : []).Order(StringComparer.Ordinal),
        ];
    }

    private static readonly string[] Types = ["AndroidLibrary", "AndroidJavaSource", "ProguardConfiguration"];

    // A module in a folder of its own: every default item of its folder, and of its build's gradle, buildSrc, build
    // and .gradle folders, is the Gradle build's. An item the project writes itself stays, once, wherever it is.
    [Fact]
    public void The_SDKs_default_items_of_the_Gradle_build_are_not_the_apps_and_the_projects_own_stay()
    {
        Files(
            "Android/gradle/wrapper/gradle-wrapper.jar", "Android/Screens/build/outputs/aar/Screens-debug.aar", "Android/Screens/proguard-rules.pro",
            "Android/Screens/src/main/java/A.java", "Android/Screens/libs/vendor.aar", "Android/buildSrc/build/libs/b.jar", "Kept/kept.aar",
            "Java/Helper.java");
        SdkDefaults("""<AndroidLibrary Include="Android/Screens/libs/vendor.aar" Bind="false" />""");

        Assert.Equal(
            ["Android/Screens/libs/vendor.aar Bind=false", "Java/Helper.java", "Kept/kept.aar", $"obj/Debug/{AppBuild.Framework}/oahu/gradle/module.aar Bind=false"],
            Items(Types));
    }

    // A project reached through a link, as the system's temporary folder is on macOS, and by its own path: the paths
    // the SDK's items have and those the targets make follow one rule, so the Gradle build's items go and the
    // project's own stay either way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Through_a_link_or_not_the_Gradle_builds_items_are_not_the_apps_and_the_projects_own_stay(bool linked)
    {
        Files("Android/gradle/wrapper/gradle-wrapper.jar", "Android/Screens/libs/vendor.aar", "Kept/kept.aar");
        SdkDefaults("""<AndroidLibrary Include="Android/Screens/libs/vendor.aar" Bind="false" />""");
        var folder = Path.Combine(_app.Root, "App");
        var link = Path.Combine(Path.GetTempPath(), $"oahu-link-{Guid.NewGuid():N}");
        if (linked)
        {
            // The link alone is skipped where the system does not let the test make one, as on Windows without the
            // right to; the case by the project's own path runs everywhere.
            try
            {
                Directory.CreateSymbolicLink(link, _app.Root);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("This system does not let the test make a symbolic link.");
            }
        }

        try
        {
            Assert.Equal(
                ["Android/Screens/libs/vendor.aar Bind=false", "Kept/kept.aar", $"obj/Debug/{AppBuild.Framework}/oahu/gradle/module.aar Bind=false"],
                ItemsAt(linked ? Path.Combine(link, "App") : folder, ["AndroidLibrary"]));
        }
        finally
        {
            if (linked)
                Directory.Delete(link);
        }
    }

    // A module that is the project's folder, in a build of one project: of the module only its src, libs, build and
    // .gradle folders are Gradle's, and the project's own Java, libraries and rules stay the app's. Its Gradle path is
    // the root's, ":".
    [Fact]
    public void A_module_that_is_the_projects_folder_leaves_the_projects_own_Java_and_libraries_to_it()
    {
        var gradle = new GradleStub(Path.Combine(_app.Root, "App"), Path.Combine(_app.Root, "gradle-stub-app"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "build.gradle.kts"), "plugins { }\n");
        Files(
            "gradle/wrapper/gradle-wrapper.jar", "build/outputs/aar/App-debug.aar", "src/main/java/A.java", "libs/vendor.aar", "Java/Helper.java",
            "Libraries/kept.aar", "proguard-rules.pro");
        SdkDefaults();

        Assert.Equal(
            ["Java/Helper.java", "Libraries/kept.aar", $"obj/Debug/{AppBuild.Framework}/oahu/gradle/module.aar Bind=false", "proguard-rules.pro"],
            Items(Types, "-p:Module=."));
        Assert.Equal(":", gradle.Last("OAHU_GRADLE_MODULE"));
        Assert.Equal(":oahuHandBack", gradle.LastArguments[^1]);
        Assert.Empty(_gradle.Runs);
    }

    // The Gradle root is the project's folder, which holds the module and another project of the build that Android
    // Studio built: every default item of the other project's folder is Gradle's too, and the project's own stay.
    [Fact]
    public void The_SDKs_default_items_of_another_project_of_the_build_in_the_projects_folder_are_not_the_apps()
    {
        _ = new GradleStub(Path.Combine(_app.Root, "App"), Path.Combine(_app.Root, "gradle-stub-app"));
        Files(
            "Screens/build.gradle.kts", "Screens/libs/vendor.aar", "app/build.gradle", "app/build/outputs/aar/app-debug.aar", "app/libs/other.jar",
            "app/src/main/java/B.java", "app/proguard-rules.pro", "build.gradle.kts", "libs/own.jar", "Java/Helper.java");
        SdkDefaults();

        Assert.Equal(
            ["Java/Helper.java", "libs/own.jar", $"obj/Debug/{AppBuild.Framework}/oahu/gradle/module.aar Bind=false"],
            Items(Types, "-p:Module=Screens"));
    }

    // Two other projects whose folders differ only in case, where the file system tells case: each folder's items go.
    [Fact]
    public void Other_projects_whose_folders_differ_only_by_case_each_lose_their_default_items()
    {
        _ = new GradleStub(Path.Combine(_app.Root, "App"), Path.Combine(_app.Root, "gradle-stub-app"));
        Files("Screens/build.gradle.kts", "Other/build.gradle", "Other/libs/one.jar", "libs/own.jar");
        Assert.SkipUnless(
            !Directory.Exists(Path.Combine(_app.Root, "App", "other")),
            "This file system does not tell Other from other, so the two are one folder.");
        Files("other/build.gradle", "other/libs/two.jar");
        SdkDefaults();

        Assert.Equal(
            ["libs/own.jar", $"obj/Debug/{AppBuild.Framework}/oahu/gradle/module.aar Bind=false"],
            Items(["AndroidLibrary"], "-p:Module=Screens"));
    }

    // Foo.kt and FOO.kt are two files where the file system tells case, and each is an input of its own.
    [Fact]
    public void Inputs_whose_paths_differ_only_by_case_are_each_an_input()
    {
        var source = Path.Combine(Module, "src");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "Foo.kt"), "lower");
        File.WriteAllText(Path.Combine(source, "FOO.kt"), "upper");
        Assert.SkipUnless(
            File.ReadAllText(Path.Combine(source, "Foo.kt")) == "lower",
            "This file system does not tell Foo.kt from FOO.kt, so the two are one file.");

        Build().Succeeded();
        File.WriteAllText(Path.Combine(source, "FOO.kt"), "upper, edited");
        Build().Succeeded();

        var inputs = File.ReadAllLines($"{Work()}inputs.txt");
        Assert.Contains(inputs, line => line.StartsWith(Path.Combine(source, "Foo.kt") + "|", StringComparison.Ordinal));
        Assert.Contains(inputs, line => line.StartsWith(Path.Combine(source, "FOO.kt") + "|", StringComparison.Ordinal));
        Assert.Equal(2, _gradle.Runs.Count);
    }

    // The Gradle build is there whatever OahuKotlin says, and the SDK would bind its wrapper's jar.
    [Fact]
    public void With_Kotlin_off_the_Gradle_builds_items_are_still_not_the_apps_and_no_Gradle_runs()
    {
        Files("Android/gradle/wrapper/gradle-wrapper.jar", "Kept/kept.aar");
        SdkDefaults();

        Assert.Equal(["Kept/kept.aar"], Items(["AndroidLibrary"], "-p:OahuKotlin=false"));
        Assert.Empty(_gradle.Runs);
    }

    // A build for one system that lacks the other's wrapper script.
    [Fact]
    public void A_build_without_the_other_systems_wrapper_script_builds()
    {
        File.Delete(Path.Combine(Android, OperatingSystem.IsWindows() ? "gradlew" : "gradlew.bat"));

        Build().Succeeded();

        Assert.Single(_gradle.Runs);
    }

    [Fact]
    public void A_Release_build_builds_the_release_variant_in_a_folder_of_its_own()
    {
        Build().Succeeded();
        Build("-p:Configuration=Release").Succeeded();

        Assert.Equal(2, _gradle.Runs.Count);
        Assert.Equal("release", _gradle.Last("OAHU_GRADLE_VARIANT"));
        Assert.Equal(Work("Release"), _gradle.Last("OAHU_GRADLE_WORK"));
        Assert.True(File.Exists($"{Work()}module.aar"));
        Assert.True(File.Exists($"{Work("Release")}module.aar"));
    }

    [Fact]
    public void The_environments_JDK_and_Android_SDK_are_Gradles_when_it_names_them()
    {
        _app.Variables["JAVA_HOME"] = "/the environment's jdk";
        _app.Variables["ANDROID_SDK_ROOT"] = "/the environment's sdk";

        Build().Succeeded();

        Assert.Equal("/the environment's jdk", _gradle.Last("JAVA_HOME"));
        // Gradle's Android plugin reads ANDROID_SDK_ROOT itself, so the build sets no ANDROID_HOME beside it.
        Assert.Equal("", _gradle.Last("ANDROID_HOME"));
    }

    [Fact]
    public void A_build_with_nothing_changed_runs_no_Gradle_and_still_adds_the_AAR()
    {
        Build().Succeeded();
        File.SetLastWriteTimeUtc(Path.Combine(Module, "build.gradle.kts"), DateTime.UtcNow.AddMinutes(1));

        Assert.Single(Libraries());
        Assert.Single(_gradle.Runs);
    }

    // A module that is the project's folder holds the project's bin and obj, and the work folder, with the list of inputs
    // and the stamp, in obj or, with an IntermediateOutputPath outside it, beside it: none is an input, so builds with
    // nothing else changed run Gradle once. So is an OutputPath or IntermediateOutputPath moved into the module, where
    // the .NET build writes its assemblies and APK (#995). A source of the module is still an input with either moved.
    [Theory]
    [InlineData("bin/a", false)]
    [InlineData("tmpobj/oahu/gradle/a", false, "-p:IntermediateOutputPath=tmpobj/")]
    [InlineData("tmpobj/App.dll", false, "-p:IntermediateOutputPath=tmpobj/")]
    [InlineData("src/main/kotlin/Screen.kt", true, "-p:IntermediateOutputPath=tmpobj/")]
    [InlineData("out/App.dll", false, "-p:OutputPath=out/")]
    [InlineData("out/com.example.app-Signed.apk", false, "-p:OutputPath=out/")]
    [InlineData("src/main/kotlin/Screen.kt", true, "-p:OutputPath=out/")]
    public void A_module_that_is_the_projects_folder_reruns_Gradle_only_for_a_change_outside_its_bin_obj_and_work_folder(string file, bool reruns, params string[] properties)
    {
        var gradle = new GradleStub(Path.Combine(_app.Root, "App"), Path.Combine(_app.Root, "gradle-stub-app"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "build.gradle.kts"), "plugins { }\n");
        Build(["-p:Module=.", .. properties]).Succeeded();
        var path = Path.Combine(_app.Root, "App", file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "one");
        Build(["-p:Module=.", .. properties]).Succeeded();
        Build(["-p:Module=.", .. properties]).Succeeded();

        Assert.Equal(":", gradle.Last("OAHU_GRADLE_MODULE"));
        Assert.Equal(WorkOf(properties), gradle.Last("OAHU_GRADLE_WORK"));
        Assert.Equal(reruns ? 2 : 1, gradle.Runs.Count);
    }

    // Each a change of one kind of input, by content, which reruns Gradle; and files that tools write, which do not.
    // build-logic is a build of its own in the root, as pluginManagement { includeBuild("build-logic") } includes, and
    // its project convention has a package named build. With groovy, the root's settings script and build-logic's
    // scripts are Groovy's.
    [Theory]
    [InlineData("Screens/build.gradle.kts", true)]
    [InlineData("Screens/src/main/kotlin/Screen.kt", true)]
    [InlineData("gradle.properties", true)]
    [InlineData("gradle/libs.versions.toml", true)]
    [InlineData("buildSrc/build.gradle.kts", true)]
    [InlineData("build-logic/convention/src/main/kotlin/Plugin.kt", true)]
    [InlineData("build-logic/convention/src/main/kotlin/build/Plugin.kt", true)]
    [InlineData("../Shared/input.txt", true)]
    [InlineData("Screens/build/outputs/a.aar", false)]
    [InlineData("Screens/.gradle/a", false)]
    [InlineData("Screens/.kotlin/a", false)]
    [InlineData("Screens/.idea/a.xml", false)]
    [InlineData("buildSrc/build/a", false)]
    [InlineData("build-logic/convention/build/a", false)]
    [InlineData("build-logic/.gradle/a", false)]
    [InlineData("build-logic/.kotlin/a", false)]
    [InlineData("build-logic/.DS_Store", false)]
    [InlineData("build-logic/convention/src/main/kotlin/.DS_Store", false)]
    [InlineData("build-logic/.git/HEAD", false)]
    [InlineData("build/a", false)]
    [InlineData("Other/b.kt", false)]
    [InlineData("build-logic/convention/src/main/kotlin/Plugin.kt", true, true)]
    [InlineData("build-logic/convention/build/a", false, true)]
    [InlineData("Other/b.kt", false, true)]
    public void A_changed_input_reruns_Gradle_and_a_tools_file_does_not(string file, bool reruns, bool groovy = false)
    {
        var script = groovy ? ".gradle" : ".gradle.kts";
        if (groovy)
            File.Move(Path.Combine(Android, "settings.gradle.kts"), Path.Combine(Android, "settings.gradle"));
        Directory.CreateDirectory(Path.Combine(Android, "build-logic", "convention"));
        File.WriteAllText(Path.Combine(Android, "build-logic", $"settings{script}"), "include(\"convention\")\n");
        File.WriteAllText(Path.Combine(Android, "build-logic", "convention", $"build{script}"), groovy ? "plugins { id 'groovy-gradle-plugin' }\n" : "plugins { `kotlin-dsl` }\n");
        var path = Path.GetFullPath(Path.Combine(Android, file));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "one");
        Build().Succeeded();

        File.WriteAllText(path, "two");
        Build().Succeeded();

        Assert.Equal(reruns ? 2 : 1, _gradle.Runs.Count);
    }

    // The Gradle root above the project's folder, as a repository's, where the SDK's default excludes reach only the
    // project's folder: a build under the root, as build-logic, is an input, but the search for other builds still
    // skips a folder under the root whose name starts with a dot, the project's obj, and an output folder moved out of
    // bin, so a build in one is no input.
    [Theory]
    [InlineData("build-logic", true)]
    [InlineData(".cache/build-logic", false)]
    [InlineData("App/obj/build-logic", false)]
    [InlineData("App/out/build-logic", false, "-p:OutputPath=out/")]
    public void With_the_root_above_the_projects_folder_a_build_under_it_is_an_input_and_one_in_a_folder_the_search_skips_is_not(string folder, bool reruns, params string[] properties)
    {
        File.Delete(Path.Combine(Android, "settings.gradle.kts"));
        var gradle = new GradleStub(_app.Root, Path.Combine(_app.Root, "gradle-stub-root"));
        var build = Path.Combine(_app.Root, folder);
        Directory.CreateDirectory(build);
        File.WriteAllText(Path.Combine(build, "settings.gradle.kts"), "");
        File.WriteAllText(Path.Combine(build, "Plugin.kt"), "one");
        Build(properties).Succeeded();

        File.WriteAllText(Path.Combine(build, "Plugin.kt"), "two");
        Build(properties).Succeeded();

        Assert.Equal(_app.Root + S, gradle.Last("OAHU_GRADLE_ROOT"));
        Assert.Equal(reruns ? 2 : 1, gradle.Runs.Count);
    }

    // The Gradle root above the project's folder, with the module beside it, and a settings script in the project's
    // folder, which makes that folder another build under the root: the project's obj and bin, and the work folder, in
    // obj or, with an IntermediateOutputPath outside it, beside it, where Gradle writes too, are no inputs of that build,
    // so builds with nothing changed run Gradle once, and a change of another file of the build reruns it.
    [Theory]
    [InlineData("App/src/main/kotlin/Plugin.kt", true)]
    [InlineData("App/obj/a", false)]
    [InlineData("App/bin/a", false)]
    [InlineData("App/src/main/kotlin/Plugin.kt", true, "-p:IntermediateOutputPath=tmpobj/")]
    [InlineData("App/tmpobj/oahu/gradle/build/Screens/a", false, "-p:IntermediateOutputPath=tmpobj/")]
    [InlineData("App/tmpobj/App.dll", false, "-p:IntermediateOutputPath=tmpobj/")]
    [InlineData("App/out/App.dll", false, "-p:OutputPath=out/")]
    [InlineData("App/src/main/kotlin/Plugin.kt", true, "-p:OutputPath=out/")]
    public void With_the_projects_folder_a_build_under_the_root_Gradle_reruns_only_for_a_change_outside_its_bin_obj_and_work_folder(string file, bool reruns, params string[] properties)
    {
        File.Delete(Path.Combine(Android, "settings.gradle.kts"));
        var gradle = new GradleStub(_app.Root, Path.Combine(_app.Root, "gradle-stub-root"));
        Directory.CreateDirectory(Path.Combine(_app.Root, "Screens"));
        File.WriteAllText(Path.Combine(_app.Root, "Screens", "build.gradle.kts"), "plugins { }\n");
        File.WriteAllText(Path.Combine(_app.Root, "App", "settings.gradle.kts"), "");
        var path = Path.Combine(_app.Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "one");
        Build(["-p:Module=../Screens", .. properties]).Succeeded();
        Build(["-p:Module=../Screens", .. properties]).Succeeded();
        Build(["-p:Module=../Screens", .. properties]).Succeeded();
        Assert.Single(gradle.Runs);

        File.WriteAllText(path, "two");
        Build(["-p:Module=../Screens", .. properties]).Succeeded();

        Assert.Equal(_app.Root + S, gradle.Last("OAHU_GRADLE_ROOT"));
        Assert.Equal(":Screens", gradle.Last("OAHU_GRADLE_MODULE"));
        Assert.Equal(WorkOf(properties), gradle.Last("OAHU_GRADLE_WORK"));
        Assert.Equal(reruns ? 2 : 1, gradle.Runs.Count);
    }

    // A folder of the .NET build's own that is or holds the module, as the Gradle build's folder: it is no input, so
    // leaving it out would leave out the module's sources too, and the build would keep an AAR built from older ones
    // (#996). So the build stops before Gradle, and names the property and both folders. A base folder moved there is
    // restored there first, as a project that sets one in Directory.Build.props is.
    [Theory]
    [InlineData("BaseIntermediateOutputPath", "Android/", "Android")]
    [InlineData("BaseOutputPath", "Android/", "Android")]
    [InlineData("IntermediateOutputPath", "Android/", "Android")]
    [InlineData("OutputPath", "Android/", "Android")]
    [InlineData("OutputPath", "Android/Screens/", "Android/Screens")]
    [InlineData("OutputPath", "./", "")]
    public void A_dotnet_folder_that_is_or_holds_the_module_is_an_error(string name, string value, string folder)
    {
        _app.MSBuild("-t:Restore", $"-p:{name}={value}").Succeeded();

        var run = Refused($"-p:{name}={value}");

        var path = Path.GetFullPath(Path.Combine(_app.Root, "App", folder)).TrimEnd(S) + S;
        Assert.Contains(
            $"error OAHU262: The {name} {path} is or holds the Gradle module {Module}{S}, compared ignoring letter case: the .NET build's own folders are no inputs of the Gradle build, so a change there would not rebuild the module's AAR. Move one of the two folders.",
            run.Output, StringComparison.Ordinal);
        Assert.Empty(_gradle.Runs);
    }

    // The root's gradle folder and buildSrc are inputs whole, a .NET folder in them too: an output folder in one of
    // them, or one that is one of them, is not refused and hides none of its files, so an edit there reruns Gradle.
    // A .NET folder can hold either without holding the module only by being that folder.
    [Theory]
    [InlineData("Android/buildSrc/src/main/kotlin/", "buildSrc/src/main/kotlin/Plugin.kt")]
    [InlineData("Android/gradle/wrapper/", "gradle/wrapper/gradle-wrapper.properties")]
    [InlineData("Android/buildSrc/", "buildSrc/build.gradle.kts")]
    [InlineData("Android/gradle/", "gradle/libs.versions.toml")]
    public void An_output_folder_in_or_at_the_roots_gradle_folder_or_buildSrc_hides_none_of_its_files(string folder, string file)
    {
        var path = Path.Combine(Android, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "one");
        Build($"-p:OutputPath={folder}").Succeeded();

        File.WriteAllText(path, "two");
        Build($"-p:OutputPath={folder}").Succeeded();

        Assert.Equal(2, _gradle.Runs.Count);
    }

    // A folder of the .NET build's own that is, holds or is in the module's src or libs folder: inside the module a
    // .NET folder is allowed, but these two hold what Gradle reads, and src/main/ would hide src/main/kotlin though it
    // neither is nor holds src. One in the previews folder, which is in src by default, is in src too. (One in the
    // generated folder there is refused first by the generator, as OAHU204, as the .NET build has written to it.)
    [Theory]
    [InlineData("BaseIntermediateOutputPath", "Android/Screens/src/", "src")]
    [InlineData("BaseOutputPath", "Android/Screens/src/", "src")]
    [InlineData("IntermediateOutputPath", "Android/Screens/src/", "src")]
    [InlineData("OutputPath", "Android/Screens/src/", "src")]
    [InlineData("OutputPath", "Android/Screens/src/main/", "src")]
    [InlineData("IntermediateOutputPath", "Android/Screens/src/debug/kotlin/generated/obj/", "src")]
    [InlineData("OutputPath", "Android/Screens/libs/", "libs")]
    [InlineData("OutputPath", "Android/Screens/libs/x/", "libs")]
    public void A_dotnet_folder_that_is_holds_or_is_in_the_modules_src_or_libs_is_an_error(string name, string value, string folder)
    {
        _app.MSBuild("-t:Restore", $"-p:{name}={value}").Succeeded();

        var run = Refused($"-p:{name}={value}");

        var path = Path.GetFullPath(Path.Combine(_app.Root, "App", value)).TrimEnd(S) + S;
        Assert.Contains(
            $"error OAHU262: The {name} {path} is, holds or is in the Gradle module's {folder} folder {Module}{S}{folder}{S}, compared ignoring letter case: the .NET build's own folders are no inputs of the Gradle build, so a change there would not rebuild the module's AAR. Move one of the two folders.",
            run.Output, StringComparison.Ordinal);
        Assert.Empty(_gradle.Runs);
    }

    // A .NET folder inside the module but outside its src and libs is allowed, and is no input: what the .NET build
    // writes there reruns no Gradle, and a source of the module, or a library of its libs, still does.
    [Theory]
    [InlineData("out/App.dll", false)]
    [InlineData("src/main/kotlin/Screen.kt", true)]
    [InlineData("libs/vendor.jar", true)]
    public void A_dotnet_folder_inside_the_module_outside_src_and_libs_is_no_input_and_the_modules_files_still_are(string file, bool reruns)
    {
        var path = Path.Combine(Module, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "one");
        Build("-p:OutputPath=Android/Screens/out/").Succeeded();
        Build("-p:OutputPath=Android/Screens/out/").Succeeded();
        Assert.Single(_gradle.Runs);

        File.WriteAllText(path, "two");
        Build("-p:OutputPath=Android/Screens/out/").Succeeded();

        Assert.Equal(reruns ? 2 : 1, _gradle.Runs.Count);
    }

    // A folder that differs from the module's parent only in letter case holds the module as MSBuild matches the glob
    // that leaves it out, which ignores case on every system. On a file system that tells case apart, as Linux's,
    // android/ and Android/ are two folders, and the build refuses them all the same, as android/** would hide the
    // module's files.
    [Fact]
    public void A_folder_that_differs_from_one_that_holds_the_module_only_by_case_is_an_error()
    {
        var run = Refused("-p:OutputPath=android/");

        Assert.Contains($"error OAHU262: The OutputPath {Path.Combine(_app.Root, "App", "android")}{S} is or holds the Gradle module {Module}{S}, compared ignoring letter case: ", run.Output, StringComparison.Ordinal);
        Assert.Empty(_gradle.Runs);
    }

    // A folder beside the module's parent whose name starts with that folder's name, or is the start of it, holds no
    // part of the module: paths are compared with their trailing separator. It is no input, and a source of the
    // module still is.
    [Theory]
    [InlineData("-p:OutputPath=AndroidOut/")]
    [InlineData("-p:IntermediateOutputPath=Andro/")]
    public void A_folder_beside_the_modules_parent_whose_name_shares_its_start_does_not_hold_the_module(string property)
    {
        var path = Path.Combine(Module, "src", "main", "kotlin", "Screen.kt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "one");
        Build(property).Succeeded();
        Build(property).Succeeded();
        Assert.Single(_gradle.Runs);

        File.WriteAllText(path, "two");
        Build(property).Succeeded();

        Assert.Equal(2, _gradle.Runs.Count);
    }

    // A base intermediate folder moved into the module is left out whole, every configuration's folder in it, so
    // builds that alternate Debug and Release run Gradle once each (#993). An IntermediateOutputPath of each
    // configuration's own there, as the project sets it with $(Configuration), is left out only for that
    // configuration's build, so each build hashes the other's work folder, which its last run changed, and reruns
    // Gradle.
    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 4)]
    public void Builds_that_alternate_two_configurations_with_a_moved_intermediate_folder(bool moveBase, int runs)
    {
        var gradle = new GradleStub(Path.Combine(_app.Root, "App"), Path.Combine(_app.Root, "gradle-stub-app"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "build.gradle.kts"), "plugins { }\n");
        string[] Properties(string configuration) => moveBase
            ? ["-p:Module=.", $"-p:Configuration={configuration}", "-p:BaseIntermediateOutputPath=tmpobj/"]
            : ["-p:Module=.", $"-p:Configuration={configuration}", "-p:ObjOfEachConfiguration=true"];
        if (moveBase)
            _app.MSBuild("-t:Restore", "-p:BaseIntermediateOutputPath=tmpobj/").Succeeded();

        foreach (var configuration in new[] { "Debug", "Release", "Debug", "Release" })
            Build(Properties(configuration)).Succeeded();

        Assert.Equal(Path.Combine(_app.Root, "App", "tmpobj", "Release", AppBuild.Framework, "oahu", "gradle") + S, gradle.Last("OAHU_GRADLE_WORK"));
        Assert.Equal(runs, gradle.Runs.Count);
    }

    // The generated Kotlin in a folder of the moved intermediate folder, in a module that is the project's folder: the
    // folder is left out of the module's files, and is still an input of its own, so a changed contract reruns Gradle.
    [Fact]
    public void Generated_Kotlin_in_a_moved_intermediate_folder_is_still_an_input()
    {
        string[] properties = ["-p:Module=.", "-p:IntermediateOutputPath=tmpobj/", "-p:OahuKotlinGeneratedFolder=tmpobj/kotlin"];
        var gradle = new GradleStub(Path.Combine(_app.Root, "App"), Path.Combine(_app.Root, "gradle-stub-app"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "build.gradle.kts"), "plugins { }\n");
        Build(properties).Succeeded();
        Build(properties).Succeeded();
        Assert.Single(gradle.Runs);
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(_app.Root, "App", "tmpobj", "kotlin"), "*.kt", SearchOption.AllDirectories));

        _app.WriteContract(AppBuild.Counter.Replace("void Increment();", "void Increment();\n    void Reset();", StringComparison.Ordinal));
        Build(properties).Succeeded();

        Assert.Equal(2, gradle.Runs.Count);
    }

    // The generated Kotlin in its default folder, in the module's src, which no .NET folder overlaps: the build
    // builds, and the folder is an input.
    [Fact]
    public void A_changed_contract_reruns_Gradle_as_the_generated_Kotlin_changed()
    {
        Build().Succeeded();
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(Module, "src", "main", "kotlin", "generated"), "*.kt", SearchOption.AllDirectories));
        _app.WriteContract(AppBuild.Counter.Replace("void Increment();", "void Increment();\n    void Reset();", StringComparison.Ordinal));

        Build().Succeeded();

        Assert.Equal(2, _gradle.Runs.Count);
    }

    [Fact]
    public void A_new_runtime_version_reruns_Gradle_and_is_written_for_the_settings_script()
    {
        Build().Succeeded();

        Build("-p:OahuAndroidVersion=1.2.4").Succeeded();

        Assert.Equal(2, _gradle.Runs.Count);
        Assert.Contains("oahu.version=1.2.4", File.ReadAllLines(Path.Combine(Android, "oahu.local.properties")));
    }

    // A properties file reads a backslash as an escape, so a Windows path's are doubled.
    [Fact]
    public void The_local_properties_name_the_repository_and_version_and_are_rewritten_only_when_they_change()
    {
        Build().Succeeded();
        var properties = Path.Combine(Android, "oahu.local.properties");
        var written = File.GetLastWriteTimeUtc(properties);

        Assert.Equal(
            [
                "# Written by AdamE.Oahu.Build on each build of the app, for settings.gradle.kts: do not edit, and leave it out of source control.",
                $"oahu.repository={(Repository + S).Replace("\\", "\\\\", StringComparison.Ordinal)}",
                "oahu.version=1.2.3",
            ],
            File.ReadAllLines(properties));
        Thread.Sleep(50);
        Build().Succeeded();
        Assert.Equal(written, File.GetLastWriteTimeUtc(properties));
    }

    [Fact]
    public void A_failed_run_leaves_nothing_a_later_build_takes_as_current()
    {
        Build().Succeeded();
        File.WriteAllText(Path.Combine(Module, "build.gradle.kts"), "plugins { id(\"x\") }\n");
        _gradle.Mode("fail");

        var failed = Refused();

        Assert.Contains($"error OAHU228: Gradle could not build the module :Screens of {Android}{S} into its AAR. Its log is {Work()}gradle.log.", failed.Output, StringComparison.Ordinal);
        Assert.True(File.Exists($"{Work()}gradle.log"));
        _gradle.Mode(null);
        Build().Succeeded();
        Assert.Equal(3, _gradle.Runs.Count);
    }

    // The stamp holds the hash of what the run handed back, so an AAR that something else wrote since, newer than every
    // input, is not taken as the module's.
    [Fact]
    public void An_AAR_replaced_after_the_run_reruns_Gradle()
    {
        Build().Succeeded();
        File.WriteAllText($"{Work()}module.aar", "another build's");

        Build().Succeeded();

        Assert.Equal(2, _gradle.Runs.Count);
        Assert.NotEqual("another build's", File.ReadAllText($"{Work()}module.aar"));
    }

    [Fact]
    public void Each_Kotlin_error_is_an_error_at_its_file_line_and_column_once_and_then_one_names_the_log()
    {
        var screen = Path.Combine(Module, "src", "main", "kotlin", "Screen's file.kt");
        var other = Path.Combine(Module, "src", "main", "kotlin", "Other.kt");
        // As the Kotlin compiler prints them, a file's URI, which encodes the folder's space and é, and is file:///C:/… on
        // Windows. One error is of a path without the URI's form, as an older compiler printed it.
        string Uri(string path) => new Uri(path).AbsoluteUri;
        _gradle.Mode("fail", $"""
            > Task :Screens:compileDebugKotlin FAILED
            e: {Uri(screen)}:12:5 Unresolved reference 'count'; did you mean (Count)? 100%
            e: {other}:3:1 Expecting a top level declaration
            e: {Uri(screen)}:12:5 Unresolved reference 'count'; did you mean (Count)? 100%
            w: {Uri(other)}:1:1 A warning, not an error
            FAILURE: Build failed with an exception.
            """);

        var run = Refused();

        var expectedScreen = OperatingSystem.IsWindows() ? screen.Replace('\\', '/') : screen;
        Assert.Single(Regex.Matches(run.Output, Regex.Escape($"{expectedScreen}(12,5): error : Unresolved reference 'count'; did you mean (Count)? 100%")));
        Assert.Single(Regex.Matches(run.Output, Regex.Escape($"{other}(3,1): error : Expecting a top level declaration")));
        Assert.Equal(3, Regex.Matches(run.Output, ": error ").Count);
        Assert.Contains("error OAHU228: ", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("A warning", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_of_the_init_script_is_an_error_with_its_text()
    {
        _gradle.Mode("fail", """
            * What went wrong:
            Execution failed for task ':Screens:oahuHandBack'.
            > oahu-error: The module :Screens depends on project :core of the same Gradle build.
            """);

        var run = Refused();

        Assert.Single(Regex.Matches(run.Output, Regex.Escape("App.csproj : error : The module :Screens depends on project :core of the same Gradle build.")));
        Assert.Contains("error OAHU228: ", run.Output, StringComparison.Ordinal);
    }

    // A failure with no error of the compiler's or the init script's, as of a dependency that no repository has: the
    // error gives Gradle's own account of it, so that the log need not be opened.
    [Fact]
    public void A_failure_of_no_Kotlin_error_gives_what_Gradle_says_went_wrong()
    {
        _gradle.Mode("fail", """
            FAILURE: Build failed with an exception.

            * What went wrong:
            Could not resolve all files for configuration ':Screens:debugRuntimeClasspath'.
            > Could not find com.example:missing:1.0.
              Required by:
                  project ':Screens'

            * Try:
            > Run with --stacktrace option to get the stack trace.
            """);

        var run = Refused();

        Assert.Single(Regex.Matches(run.Output, Regex.Escape(
            $"error OAHU228: Gradle could not build the module :Screens of {Android}{S} into its AAR. Gradle says: Could not resolve all files for configuration ':Screens:debugRuntimeClasspath'. > Could not find com.example:missing:1.0. Required by: project ':Screens' Its log is {Work()}gradle.log.")));
        Assert.Single(Regex.Matches(run.Output, ": error "));
    }

    [Fact]
    public void A_run_that_hands_back_nothing_is_an_error()
    {
        _gradle.Mode("nothing");

        var run = Refused();

        Assert.Contains($"error OAHU228: Gradle built the module :Screens and handed back no module.aar and module.pom in {Work()}staged{S}.", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists($"{Work()}built.txt"));
    }

    // The generator's error stops the build before Gradle, and the AAR an earlier build made stays.
    [Fact]
    public void A_generation_error_stops_the_build_before_Gradle_and_leaves_the_last_AAR()
    {
        Build().Succeeded();
        // A package the generator refuses, OAHU205.
        var run = Refused("-p:Package=kotlin.app");

        Assert.Contains("error OAHU205: ", run.Output, StringComparison.Ordinal);
        Assert.Contains("error OAHU215: ", run.Output, StringComparison.Ordinal);
        Assert.Single(_gradle.Runs);
        Assert.True(File.Exists($"{Work()}module.aar"));
    }

    [Fact]
    public void A_design_time_build_runs_no_Gradle_and_adds_no_AAR()
    {
        var run = Build("-p:DesignTimeBuild=true", "-getItem:AndroidLibrary").Succeeded();

        Assert.Empty(_gradle.Runs);
        Assert.DoesNotContain("module.aar", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Clean_deletes_the_work_folder()
    {
        Build().Succeeded();

        Build("-t:Clean").Succeeded();

        Assert.False(Directory.Exists(Work()));
        Build().Succeeded();
        Assert.Equal(2, _gradle.Runs.Count);
    }

    // The nearest settings script, of either kind, is the root, and the module's path is its folder's from there.
    [Fact]
    public void The_nearest_settings_script_is_the_root_and_the_modules_path_is_its_folders()
    {
        File.WriteAllText(Path.Combine(_app.Root, "App", "settings.gradle.kts"), "");
        var nested = Path.Combine(Android, "features", "home screens");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "build.gradle.kts"), "");
        File.Move(Path.Combine(Android, "settings.gradle.kts"), Path.Combine(Android, "settings.gradle"));

        Build("-p:Module=Android/features/home screens").Succeeded();

        Assert.Equal(":features:home screens", _gradle.Last("OAHU_GRADLE_MODULE"));
        Assert.Equal(":features:home screens:oahuHandBack", _gradle.LastArguments[^1]);
        Assert.Equal("oahu.gradle.module:home screens:0", _gradle.Last("OAHU_GRADLE_ARTIFACT"));
    }

    [Fact]
    public void ModulePath_names_the_modules_Gradle_path()
    {
        using var app = new AppBuild(appItems: """<OahuGradleModule Include="Android/Screens" Package="com.example.screens" ModulePath=":app-screens" />""");
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Android", "Screens"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Android", "Screens", "build.gradle.kts"), "");
        var gradle = new GradleStub(Path.Combine(app.Root, "App", "Android"), Path.Combine(app.Root, "gradle-stub"));

        app.MSBuild(
            "-restore", "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
            $"-p:OahuAndroidMavenRepository={app.Root}", "-p:OahuAndroidVersion=1.2.3").Succeeded();

        Assert.Equal(":app-screens:oahuHandBack", gradle.LastArguments[^1]);
    }

    // A path written as Gradle's relative one is from the root, as every other is. The init script gets the module's
    // folder too, and refuses a project of another folder.
    [Fact]
    public void A_ModulePath_without_its_leading_colon_is_from_the_root_and_the_init_script_gets_the_modules_folder()
    {
        using var app = new AppBuild(appItems: """<OahuGradleModule Include="Android/Screens" Package="com.example.screens" ModulePath="app-screens" />""");
        Directory.CreateDirectory(Path.Combine(app.Root, "App", "Android", "Screens"));
        File.WriteAllText(Path.Combine(app.Root, "App", "Android", "Screens", "build.gradle.kts"), "");
        var gradle = new GradleStub(Path.Combine(app.Root, "App", "Android"), Path.Combine(app.Root, "gradle-stub"));

        app.MSBuild(
            "-restore", "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
            $"-p:OahuAndroidMavenRepository={app.Root}", "-p:OahuAndroidVersion=1.2.3").Succeeded();

        Assert.Equal(":app-screens", gradle.Last("OAHU_GRADLE_MODULE"));
        Assert.Equal(":app-screens:oahuHandBack", gradle.LastArguments[^1]);
        Assert.Equal(Path.Combine(app.Root, "App", "Android", "Screens") + S, gradle.Last("OAHU_GRADLE_MODULE_FOLDER"));
    }

    [Fact]
    public void A_module_in_no_Gradle_build_is_an_error()
    {
        File.Delete(Path.Combine(Android, "settings.gradle.kts"));

        var run = Refused();

        Assert.Contains($"error OAHU226: The Gradle module {Module}{S} is in no Gradle build: there is no settings.gradle.kts or settings.gradle in its folder or any folder above it.", run.Output, StringComparison.Ordinal);
        Assert.Empty(_gradle.Runs);
    }

    [Fact]
    public void A_Gradle_build_without_its_wrapper_is_an_error()
    {
        var wrapper = OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew";
        File.Delete(Path.Combine(Android, wrapper));

        var run = Refused();

        Assert.Contains($"error OAHU226: The Gradle build {Android}{S} has no Gradle wrapper, {wrapper}: Oahu builds the module with the build's own wrapper, and downloads no Gradle itself.", run.Output, StringComparison.Ordinal);
    }

    // A relative repository is from the project's folder, as every path of the project is, in the check, in the
    // settings script's properties and in the stamp, whatever folder the build runs in: the tests run it from the root.
    [Fact]
    public void A_relative_repository_is_from_the_projects_folder()
    {
        Build("-p:OahuAndroidMavenRepository=../maven repo").Succeeded();

        Assert.Contains($"oahu.repository={(Repository + S).Replace("\\", "\\\\", StringComparison.Ordinal)}", File.ReadAllLines(Path.Combine(Android, "oahu.local.properties")));
        Assert.Contains($"runtime|1.2.3 {Repository}{S}", File.ReadAllLines($"{Work()}inputs.txt"));
        Build().Succeeded();
        Assert.Single(_gradle.Runs);

        var run = Refused("-p:OahuAndroidMavenRepository=../no repo");
        Assert.Contains($"error OAHU227: AdamE.Oahu.Android's Maven repository {Path.Combine(_app.Root, "no repo")}{S} does not exist.", run.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-p:OahuAndroidMavenRepository=")]
    [InlineData("-p:OahuAndroidVersion=")]
    public void A_build_without_the_Android_packages_repository_is_an_error(string property)
    {
        var run = Refused(property);

        Assert.Contains("error OAHU227: AdamE.Oahu.Android's Maven repository is not set,", run.Output, StringComparison.Ordinal);
        Assert.Empty(_gradle.Runs);
    }

    [Fact]
    public void An_app_for_an_Android_before_the_runtimes_minimum_is_an_error()
    {
        var run = Refused("-p:SupportedOSPlatformVersion=26");

        Assert.Contains("error OAHU221: The app supports Android 26, and the Oahu runtime needs API level 28 or later.", run.Output, StringComparison.Ordinal);
        Assert.Empty(_gradle.Runs);
    }
}
