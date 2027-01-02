using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The .NET build runs Gradle on every build, and Gradle decides what is up to date: from real Gradle runs of an app
/// whose module bundles, in its stand-in AAR, a sibling project's jar, the jars of an included build inside the root and
/// of one outside it, and a file that a class of <c>buildSrc</c> writes. Each edit of one of them changes the AAR; an edit
/// of a build that the app's build does not include changes nothing, and every task but the hand-back is up to date.
/// And why a .NET build's folder in the module's <c>src</c> is refused: Gradle builds what is there into the module.
/// </summary>
/// <remarks>
/// Gradle 9.9.2 from the Gradle user home's wrapper distributions, run <c>--offline --no-daemon</c> in a Gradle user home
/// of the tests' own, as <see cref="GradleBuildFolderTests"/> runs it; a machine without it skips them. The module
/// applies a stand-in for <c>com.android.library</c>, the Java library plugin under that id.
/// </remarks>
public sealed class GradleUpToDateTests : IClassFixture<GradleBuildFolderTests.RealGradle>
{
    private readonly GradleBuildFolderTests.RealGradle _gradle;

    public GradleUpToDateTests(GradleBuildFolderTests.RealGradle gradle)
    {
        Assert.SkipUnless(gradle.Launcher is not null, gradle.Missing);
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The test's wrapper is a shell script.");
        _gradle = gradle;
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\n"));
    }

    private static string Java(string package, string type, string text) =>
        $"package {package};\npublic class {type} {{ public static String text() {{ return \"{text}\"; }} }}\n";

    [Fact]
    public void Each_build_runs_Gradle_and_the_AAR_changes_only_with_what_the_module_builds_from()
    {
        using var app = new AppBuild(
            // No contracts, so this AAR needs no classes.jar or screen providers.
            contract: "",
            folder: "oahu-gradle-up-to-date-",
            appItems: """<OahuGradleModule Include="Android/Screens" Package="com.example.screens" />""");
        var android = Path.Combine(app.Root, "App", "Android");
        var outside = Path.Combine(app.Root, "outside");
        var record = Path.Combine(app.Root, "gradle-runs.txt");
        var repository = Path.Combine(app.Root, "maven repo");
        Directory.CreateDirectory(repository);
        Write(Path.Combine(android, "fake-android", "META-INF", "gradle-plugins", "com.android.library.properties"),
            "implementation-class=org.gradle.api.plugins.JavaLibraryPlugin\n");
        Write(Path.Combine(android, "settings.gradle.kts"), """
            includeBuild("lib")
            includeBuild("../../outside")
            include(":Screens", ":other")
            """);
        Write(Path.Combine(android, "gradlew"), _gradle.Wrapper(record));
        Write(Path.Combine(android, "buildSrc", "build.gradle.kts"), "plugins { java }\n");
        var buildSrc = Path.Combine(android, "buildSrc", "src", "main", "java", "marker", "Marker.java");
        Write(buildSrc, Java("marker", "Marker", "one"));
        Write(Path.Combine(android, "other", "build.gradle.kts"), "plugins { `java-library` }\n");
        var sibling = Path.Combine(android, "other", "src", "main", "java", "other", "Other.java");
        Write(sibling, Java("other", "Other", "one"));
        Write(Path.Combine(android, "lib", "settings.gradle.kts"), "rootProject.name = \"lib\"\ninclude(\"core\")\n");
        Write(Path.Combine(android, "lib", "core", "build.gradle.kts"), "plugins { `java-library` }\ngroup = \"com.example\"\n");
        var included = Path.Combine(android, "lib", "core", "src", "main", "java", "core", "Core.java");
        Write(included, Java("core", "Core", "one"));
        // The included builds' projects are named apart, and none of their root projects has tasks: every build of the
        // run shares the work folder's project cache, where tasks of one path in two builds, as :compileJava of buildSrc
        // and of another build's root project, overwrite each other's history and run again on every run.
        Write(Path.Combine(outside, "settings.gradle.kts"), "rootProject.name = \"outside\"\ninclude(\"api\")\n");
        Write(Path.Combine(outside, "api", "build.gradle.kts"), "plugins { `java-library` }\ngroup = \"com.example\"\n");
        var includedOutside = Path.Combine(outside, "api", "src", "main", "java", "outside", "Outside.java");
        Write(includedOutside, Java("outside", "Outside", "one"));
        // A build under the root that the app's build does not include.
        Write(Path.Combine(android, "unused", "settings.gradle.kts"), "rootProject.name = \"unused\"\n");
        Write(Path.Combine(android, "unused", "build.gradle.kts"), "plugins { `java-library` }\n");
        var unused = Path.Combine(android, "unused", "src", "main", "java", "unused", "Unused.java");
        Write(unused, Java("unused", "Unused", "one"));
        var manifest = Path.Combine(android, "Screens", "aar", "AndroidManifest.xml");
        Write(manifest, """<manifest package="com.example.screens" />""");
        Write(Path.Combine(android, "Screens", "build.gradle.kts"), """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            configurations.create("debugRuntimeClasspath")
            tasks.register("compileDebugKotlin")
            dependencies {
                "implementation"(project(":other"))
                "implementation"("com.example:core:1.0")
                "implementation"("com.example:api:1.0")
            }
            val markerTask = tasks.register("marker") {
                val text = marker.Marker.text()
                val file = layout.buildDirectory.file("marker.txt")
                inputs.property("text", text)
                outputs.file(file)
                doLast { file.get().asFile.writeText(text) }
            }
            tasks.register<Zip>("bundleDebugAar") {
                from("aar")
                from(configurations["runtimeClasspath"])
                from(markerTask)
                archiveFileName.set("Screens-debug.aar")
                destinationDirectory.set(layout.buildDirectory.dir("outputs/aar"))
            }
            """);
        app.Build("-t:Restore").Succeeded();
        var work = Path.Combine(app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu", "gradle");
        var aar = Path.Combine(work, "module.aar");
        var log = Path.Combine(work, "gradle.log");
        int Runs() => File.Exists(record) ? File.ReadAllLines(record).Length : 0;
        string Hash() => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(aar)));
        void Build()
        {
            var run = app.MSBuild(
                "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
                $"-p:OahuAndroidMavenRepository={repository}", "-p:OahuAndroidVersion=1.2.3", $"-p:AndroidSdkDirectory={app.Root}",
                "-clp:NoSummary");
            Assert.True(run.ExitCode == 0, run.Output + (File.Exists(log) ? File.ReadAllText(log) : ""));
        }

        // The tasks of the run that did work: every task Gradle printed with no outcome after its name, as up to date.
        string[] Ran() =>
        [
            .. File.ReadAllLines(log).Select(line => Regex.Match(line, @"^> Task (\S+)$")).Where(match => match.Success)
                .Select(match => match.Groups[1].Value),
        ];

        Build();
        Assert.Equal(1, Runs());
        var hash = Hash();
        var earlier = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(aar, earlier);

        Build();
        Assert.Equal(2, Runs());
        Assert.Equal([":Screens:oahuHandBack"], Ran());
        Assert.Equal(earlier, File.GetLastWriteTimeUtc(aar));

        // An edit of a build the app's build does not include: Gradle runs, and nothing is out of date.
        Write(unused, Java("unused", "Unused", "two"));
        Build();
        Assert.Equal(3, Runs());
        Assert.Equal([":Screens:oahuHandBack"], Ran());
        Assert.Equal(earlier, File.GetLastWriteTimeUtc(aar));
        Assert.Equal(hash, Hash());

        // Each edit of what the module builds from changes the AAR.
        var runs = 3;
        foreach (var (path, text) in new[]
        {
            (manifest, """<manifest package="com.example.screens.changed" />"""),
            (sibling, Java("other", "Other", "two")),
            (included, Java("core", "Core", "two")),
            (includedOutside, Java("outside", "Outside", "two")),
            (buildSrc, Java("marker", "Marker", "two")),
        })
        {
            Write(path, text);
            Build();
            Assert.Equal(++runs, Runs());
            var changed = Hash();
            Assert.True(changed != hash, $"The AAR did not change after an edit of {path}.");
            hash = changed;
        }
    }

    // A .NET output folder in the module's resources: Gradle, run without the .NET build's check, packages what the .NET
    // build wrote there into the module's jar; the .NET build refuses the folder as OAHU262 and runs no Gradle.
    [Fact]
    public void A_dotnet_folder_in_the_modules_resources_would_be_packaged_and_the_build_stops_before_Gradle()
    {
        using var app = new AppBuild(
            folder: "oahu-gradle-resources-",
            appItems: """<OahuGradleModule Include="Android/Screens" Package="com.example.screens" />""");
        var android = Path.Combine(app.Root, "App", "Android");
        var module = Path.Combine(android, "Screens");
        var record = Path.Combine(app.Root, "gradle-runs.txt");
        var repository = Path.Combine(app.Root, "maven repo");
        Directory.CreateDirectory(repository);
        Write(Path.Combine(android, "fake-android", "META-INF", "gradle-plugins", "com.android.library.properties"),
            "implementation-class=org.gradle.api.plugins.JavaLibraryPlugin\n");
        Write(Path.Combine(android, "settings.gradle.kts"), "include(\":Screens\")\n");
        Write(Path.Combine(android, "gradlew"), _gradle.Wrapper(record));
        Write(Path.Combine(module, "build.gradle.kts"), """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            """);
        // What an earlier .NET build with OutputPath in the module's resources wrote there.
        Write(Path.Combine(module, "src", "main", "resources", "bin", "App.dll"), "a .NET assembly");
        app.Build("-t:Restore").Succeeded();
        var work = Path.Combine(app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu", "gradle") + Path.DirectorySeparatorChar;

        var (exitCode, output) = _gradle.Run(android, new Dictionary<string, string>
        {
            ["OAHU_GRADLE_ROOT"] = android,
            ["OAHU_GRADLE_WORK"] = work,
            ["OAHU_GRADLE_MODULE"] = ":Screens",
            ["OAHU_GRADLE_MODULE_FOLDER"] = module,
            ["OAHU_GRADLE_VARIANT"] = "debug",
            ["OAHU_GRADLE_ARTIFACT"] = "com.example:screens:1.0",
        },
        [
            "--console=plain", "--init-script", AppBuild.Beside("BuildTargets", "oahu-gradle.init.gradle.kts"),
            "--project-cache-dir", Path.Combine(work, "project-cache"), ":Screens:jar",
        ]);
        Assert.True(exitCode == 0, output);
        using (var jar = System.IO.Compression.ZipFile.OpenRead(Path.Combine(work, "build", "projects", "Screens", "libs", "Screens.jar")))
            Assert.Contains("bin/App.dll", jar.Entries.Select(entry => entry.FullName));

        var run = app.MSBuild(
            "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
            $"-p:OahuAndroidMavenRepository={repository}", "-p:OahuAndroidVersion=1.2.3", $"-p:AndroidSdkDirectory={app.Root}",
            "-p:OutputPath=Android/Screens/src/main/resources/bin/", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU262: The OutputPath ", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(record));
    }
}
