using System.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The report of what took part in a Gradle run, which the init script writes as <c>report/current.txt</c> in the work
/// folder, from real Gradle runs of plain Gradle builds: Gradle 9.9.2, the version Oahu supports, from the Gradle user
/// home's wrapper distributions, where the repository's wrappers put it. A machine without it skips them. The module
/// applies a stand-in for <c>com.android.library</c>, the Java library plugin under that id, which the init script
/// requires of the module, so that no build needs the Android plugin or a download.
/// </summary>
/// <remarks>
/// The builds run in a Gradle user home of the tests' own, with their daemon, which <see cref="RealGradle"/> stops when
/// the tests end, so that no script of the machine's own user home takes part and nothing is left running.
/// </remarks>
public sealed class GradleReportTests : IClassFixture<GradleReportTests.RealGradle>, IDisposable
{
    private readonly RealGradle _gradle;
    private readonly string _folder;

    public GradleReportTests(RealGradle gradle)
    {
        Assert.SkipUnless(gradle.Launcher is not null, gradle.Missing);
        _gradle = gradle;
        _folder = Directory.CreateTempSubdirectory("oahu-gradle-report-").FullName;
        Root = Path.Combine(AppBuild.Real(_folder), "android app");
        Work = Path.Combine(AppBuild.Real(_folder), "work") + Path.DirectorySeparatorChar;
        Write("fake-android/META-INF/gradle-plugins/com.android.library.properties",
            "implementation-class=org.gradle.api.plugins.JavaLibraryPlugin\n");
        Write("module/build.gradle.kts", """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            dependencies { "implementation"(project(":sibling")) }
            """);
        Write("sibling/build.gradle.kts", "plugins { `java-library` }\n");
        Write("other/build.gradle.kts", "plugins { `java-library` }\n");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // The daemon still holds a file. The folder is the system's temporary one.
        }
    }

    /// <summary>The main build's root, which holds its settings script.</summary>
    private string Root { get; }

    /// <summary>The work folder, outside the root, as the targets give it: with a separator at its end.</summary>
    private string Work { get; }

    private string Report => Path.Combine(Work, "report", "current.txt");

    private string InRoot(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    private string InWork(string path) => Path.Combine(Work, path.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(InRoot(path))!);
        File.WriteAllText(InRoot(path), text);
    }

    private string Header => $"oahu-gradle-report\t1\nuser-home\t{_gradle.UserHome}";

    private static string Project(string mark, string folder, string script) =>
        $"project\t{mark}\t{folder}\t{Path.Combine(folder, script)}";

    // The report's text with \n between lines, as the init script writes it on every system.
    private string ReportText() => File.ReadAllText(Report);

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    /// <summary>
    /// Runs Gradle on a task, by default the module's compile task, which also compiles the sibling it depends on.
    /// </summary>
    private (int ExitCode, string Output) Gradle(bool configurationCache = false, string task = ":module:compileJava", string[]? arguments = null) =>
        _gradle.Run(Root, new Dictionary<string, string>
        {
            ["OAHU_GRADLE_ROOT"] = Root,
            ["OAHU_GRADLE_WORK"] = Work,
            ["OAHU_GRADLE_MODULE"] = ":module",
            ["OAHU_GRADLE_MODULE_FOLDER"] = InRoot("module"),
            ["OAHU_GRADLE_VARIANT"] = "debug",
            ["OAHU_GRADLE_ARTIFACT"] = "com.example:module:1.0",
        },
        [
            "--offline", "--console=plain", "--init-script", AppBuild.Beside("BuildTargets", "oahu-gradle.init.gradle.kts"),
            "--project-cache-dir", InWork("project-cache"), .. configurationCache ? new[] { "--configuration-cache" } : [],
            .. arguments ?? [], task,
        ]);

    private string Succeeded(bool configurationCache = false, string task = ":module:compileJava", string[]? arguments = null)
    {
        var (exitCode, output) = Gradle(configurationCache, task, arguments);
        Assert.True(exitCode == 0, output);
        return output;
    }

    // The root project has no script, and is still a project whose build folder Oahu moves. The module and the sibling it
    // depends on have tasks in the graph, and the other project none.
    [Fact]
    public void The_main_build_alone_reports_each_project_and_whether_it_had_tasks()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");

        Succeeded();

        Assert.Equal(
            Lines(
                Header,
                $"build\t{Root}",
                Project("no-tasks", Root, "build.gradle"),
                Project("tasks", InRoot("module"), "build.gradle.kts"),
                Project("no-tasks", InRoot("other"), "build.gradle.kts"),
                Project("tasks", InRoot("sibling"), "build.gradle.kts")),
            ReportText());
        Assert.False(File.Exists(Path.Combine(Work, "report", "next.txt")));
    }

    // The report holds no build folder, and reads none: a project that sets its own in a hook of its own, and finalizes it
    // on the first read, builds as it would without the report, which has its line.
    [Fact]
    public void A_project_that_sets_its_build_folder_in_its_own_late_hook_builds_and_is_reported()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Write("other/build.gradle.kts", """
            layout.buildDirectory.finalizeValueOnRead()
            gradle.projectsEvaluated { layout.buildDirectory.set(file("out")) }
            """);

        Succeeded();

        Assert.Contains(Project("no-tasks", InRoot("other"), "build.gradle.kts") + "\n", ReportText());
    }

    // Configure on demand evaluates only the projects the tasks asked for need, some only as the task graph is built, as
    // :other here, which the module's task depends on by its path: each is reported, and a project whose script never ran
    // is not.
    [Fact]
    public void With_configure_on_demand_each_project_that_was_evaluated_is_reported_and_no_other()
    {
        Write("gradle.properties", "org.gradle.configureondemand=true\n");
        Write("settings.gradle.kts", """include("module", "sibling", "other", "extra")""" + "\n");
        Write("module/build.gradle.kts", """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            dependencies { "implementation"(project(":sibling")) }
            tasks.named("compileJava") { dependsOn(":other:jar") }
            """);
        Write("extra/build.gradle.kts", "plugins { `java-library` }\n");

        Succeeded();

        Assert.Equal(
            Lines(
                Header,
                $"build\t{Root}",
                Project("no-tasks", Root, "build.gradle"),
                Project("tasks", InRoot("module"), "build.gradle.kts"),
                Project("tasks", InRoot("other"), "build.gradle.kts"),
                Project("tasks", InRoot("sibling"), "build.gradle.kts")),
            ReportText());
    }

    // An included build whose project the module depends on, a plugin build whose settings plugin the settings apply, one
    // that nothing uses, which only evaluates its settings, and buildSrc: each is a build of its own, after the main one.
    [Fact]
    public void Every_build_of_the_run_is_reported_with_its_projects()
    {
        Write("settings.gradle.kts", """
            pluginManagement {
                includeBuild("plugins")
                includeBuild("unused")
            }
            plugins { id("example.settings") }
            includeBuild("lib")
            include("module", "sibling", "other")
            """);
        Write("module/build.gradle.kts", """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            dependencies { "implementation"(project(":sibling")); "implementation"("com.example:core:1.0") }
            """);
        Write("plugins/settings.gradle.kts", "rootProject.name = \"plugins\"\n");
        Write("plugins/build.gradle.kts", """
            plugins { `java-gradle-plugin` }
            gradlePlugin { plugins { create("settings") { id = "example.settings"; implementationClass = "example.SettingsPlugin" } } }
            """);
        Write("plugins/src/main/java/example/SettingsPlugin.java", """
            package example;
            public class SettingsPlugin implements org.gradle.api.Plugin<org.gradle.api.initialization.Settings> {
                public void apply(org.gradle.api.initialization.Settings settings) { }
            }
            """);
        Write("unused/settings.gradle.kts", "rootProject.name = \"unused\"\n");
        Write("lib/settings.gradle.kts", "rootProject.name = \"lib\"\ninclude(\"core\")\n");
        Write("lib/core/build.gradle.kts", "plugins { `java-library` }\ngroup = \"com.example\"\nversion = \"1.0\"\n");
        Write("buildSrc/build.gradle.kts", "\n");

        Succeeded();

        Assert.Equal(
            Lines(
                Header,
                $"build\t{Root}",
                Project("no-tasks", Root, "build.gradle"),
                Project("tasks", InRoot("module"), "build.gradle.kts"),
                Project("no-tasks", InRoot("other"), "build.gradle.kts"),
                Project("tasks", InRoot("sibling"), "build.gradle.kts"),
                $"build\t{InRoot("buildSrc")}",
                Project("tasks", InRoot("buildSrc"), "build.gradle.kts"),
                $"build\t{InRoot("lib")}",
                Project("no-tasks", InRoot("lib"), "build.gradle"),
                Project("tasks", InRoot("lib/core"), "build.gradle.kts"),
                $"build\t{InRoot("plugins")}",
                Project("tasks", InRoot("plugins"), "build.gradle.kts"),
                $"build\t{InRoot("unused")}"),
            ReportText());
    }

    // A hit runs no script of the build, the init script's included, but runs the report's task with the text its entry
    // stored: the same text, so the task is up to date and leaves the file, which an old write time shows was not written
    // again. A settings script that changed is a miss, whose report has the build it now includes.
    [Fact]
    public void With_the_configuration_cache_a_hit_leaves_the_report_and_a_miss_writes_it_again()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Write("lib/settings.gradle.kts", "rootProject.name = \"lib\"\n");

        Assert.Contains("Configuration cache entry stored.", Succeeded(configurationCache: true), StringComparison.Ordinal);
        var stored = File.ReadAllBytes(Report);
        var old = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Report, old);

        Assert.Contains("Configuration cache entry reused.", Succeeded(configurationCache: true), StringComparison.Ordinal);
        Assert.Equal(stored, File.ReadAllBytes(Report));
        Assert.Equal(old, File.GetLastWriteTimeUtc(Report));
        Assert.DoesNotContain($"build\t{InRoot("lib")}\n", ReportText());

        Write("settings.gradle.kts", """includeBuild("lib")""" + "\n" + """include("module", "sibling", "other")""" + "\n");
        Assert.Contains("Configuration cache entry stored.", Succeeded(configurationCache: true), StringComparison.Ordinal);
        Assert.Contains($"build\t{InRoot("lib")}\n" + Project("no-tasks", InRoot("lib"), "build.gradle") + "\n", ReportText());
    }

    // The settings script lists the root's folders, which the configuration cache takes as an input: a new folder is a
    // miss, and the report has its project.
    [Fact]
    public void A_folder_that_a_settings_script_includes_by_listing_is_reported_once_it_appears()
    {
        Write("settings.gradle.kts", """
            rootDir.listFiles()!!.filter { File(it, "build.gradle.kts").isFile }.map { it.name }.sorted().forEach { include(it) }
            """);
        Succeeded(configurationCache: true);
        Assert.DoesNotContain(InRoot("extra"), ReportText());

        Write("extra/build.gradle.kts", "plugins { `java-library` }\n");
        Succeeded(configurationCache: true);

        Assert.Contains(Project("no-tasks", InRoot("extra"), "build.gradle.kts") + "\n", ReportText());
    }

    // The report is written once the task graph is ready, which a failed configuration never reaches.
    [Fact]
    public void A_run_that_fails_while_configuring_leaves_the_last_report()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Succeeded();
        var last = File.ReadAllBytes(Report);
        var old = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Report, old);

        Write("other/build.gradle.kts", "plugins { `java-library` }\nthrow GradleException(\"The script fails.\")\n");
        var (exitCode, output) = Gradle();

        Assert.True(exitCode != 0, output);
        Assert.Contains("The script fails.", output, StringComparison.Ordinal);
        Assert.Equal(last, File.ReadAllBytes(Report));
        Assert.Equal(old, File.GetLastWriteTimeUtc(Report));
    }

    // The task that writes the report is the main build's root project's, and is no task of it for the report.
    [Fact]
    public void The_root_project_has_no_tasks_when_only_the_modules_task_was_asked_for()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");

        Assert.Contains("> Task :oahuReport", Succeeded(), StringComparison.Ordinal);

        Assert.Contains(Project("no-tasks", Root, "build.gradle") + "\n", ReportText());
    }

    // Gradle keeps two entries for one key: the settings include lib, then not, then again, which reuses the first entry and
    // runs no script. Its task writes the report of the run that stored it, with lib, and not the last run's.
    [Fact]
    public void With_two_entries_per_key_a_hit_writes_the_report_its_entry_stored()
    {
        Write("gradle.properties", "org.gradle.configuration-cache.entries-per-key=2\n");
        Write("lib/settings.gradle.kts", "rootProject.name = \"lib\"\n");
        var withLib = """includeBuild("lib")""" + "\n" + """include("module", "sibling", "other")""" + "\n";
        var lib = $"build\t{InRoot("lib")}\n";

        Write("settings.gradle.kts", withLib);
        Succeeded(configurationCache: true);
        Assert.Contains(lib, ReportText());
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Succeeded(configurationCache: true);
        Assert.DoesNotContain(lib, ReportText());
        Write("settings.gradle.kts", withLib);

        Assert.Contains("Configuration cache entry reused.", Succeeded(configurationCache: true), StringComparison.Ordinal);
        Assert.Contains(lib, ReportText());
    }

    // Two tasks asked for are two keys of one cache folder, with one entry each: each hit writes its own entry's marks.
    [Fact]
    public void A_hit_writes_the_marks_of_its_own_entry_and_not_of_the_last_run()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        var module = Project("tasks", InRoot("module"), "build.gradle.kts") + "\n";
        var other = Project("tasks", InRoot("other"), "build.gradle.kts") + "\n";
        Succeeded(configurationCache: true);
        Succeeded(configurationCache: true, task: ":other:compileJava");

        Assert.Contains("Configuration cache entry reused.", Succeeded(configurationCache: true), StringComparison.Ordinal);
        Assert.Contains(module, ReportText());
        Assert.DoesNotContain(other, ReportText());

        Assert.Contains("Configuration cache entry reused.", Succeeded(configurationCache: true, task: ":other:compileJava"), StringComparison.Ordinal);
        Assert.Contains(other, ReportText());
        Assert.DoesNotContain(module, ReportText());
    }

    // A project's build folder set from a variable that is not set has no value, and one whose value fails to compute
    // throws on a read: the run needs neither, and the report reads neither, so each run succeeds and writes its own
    // report, which the extra project it now includes shows.
    [Fact]
    public void A_build_folder_with_no_value_neither_fails_the_run_nor_stops_the_report()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Succeeded();

        Write("settings.gradle.kts", """include("module", "sibling", "other", "extra")""" + "\n");
        Write("extra/build.gradle.kts", "\n");
        Write("other/build.gradle.kts",
            """layout.buildDirectory.set(layout.projectDirectory.dir(providers.environmentVariable("OAHU_TEST_NOT_SET")))""" + "\n");
        Succeeded();

        Assert.Contains(Project("no-tasks", InRoot("extra"), "build.gradle.kts") + "\n", ReportText());
        Assert.Contains(Project("no-tasks", InRoot("other"), "build.gradle.kts") + "\n", ReportText());
    }

    // The same for a build folder whose value throws when computed: the Gradle property it reads is given to the first run
    // only.
    [Fact]
    public void A_build_folder_whose_value_throws_neither_fails_the_run_nor_stops_the_report()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Write("other/build.gradle.kts", """
            layout.buildDirectory.set(providers.provider {
                layout.projectDirectory.dir(providers.gradleProperty("otherOutput").get())
            })
            """);
        Succeeded(arguments: ["-PotherOutput=out"]);
        Assert.Contains(Project("no-tasks", InRoot("other"), "build.gradle.kts") + "\n", ReportText());

        Write("settings.gradle.kts", """include("module", "sibling", "other", "extra")""" + "\n");
        Write("extra/build.gradle.kts", "\n");
        Succeeded();

        Assert.Contains(Project("no-tasks", InRoot("extra"), "build.gradle.kts") + "\n", ReportText());
        Assert.Contains(Project("no-tasks", InRoot("other"), "build.gradle.kts") + "\n", ReportText());
    }

    // The report's task runs after the tasks asked for, and not once one of them failed: the last report stays. With
    // --parallel the order is Gradle's choice, so that case is not pinned.
    [Fact]
    public void A_run_whose_task_fails_after_configuring_leaves_the_last_report()
    {
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Succeeded();
        var last = File.ReadAllBytes(Report);

        Write("settings.gradle.kts", """include("module", "sibling", "other", "extra")""" + "\n");
        Write("extra/build.gradle.kts", "\n");
        Write("module/src/main/java/Broken.java", "class Broken { int x = ; }\n");
        var (exitCode, output) = Gradle();

        Assert.True(exitCode != 0, output);
        Assert.Contains("Task :module:compileJava FAILED", output, StringComparison.Ordinal);
        Assert.DoesNotContain("> Task :oahuReport", output, StringComparison.Ordinal);
        Assert.Equal(last, File.ReadAllBytes(Report));
    }

    // A tab in a project's folder would split its line into more fields than it has: no report is better than a misread.
    [Fact]
    public void A_folder_whose_path_holds_a_tab_leaves_no_report()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows allows no tab in a file name.");
        Write("settings.gradle.kts", """include("module", "sibling", "other")""" + "\n");
        Succeeded();
        Assert.True(File.Exists(Report));

        Write("settings.gradle.kts", """
            include("module", "sibling", "other")
            project(":other").projectDir = file("tab\tfolder")
            """);
        Write("tab\tfolder/build.gradle.kts", "plugins { `java-library` }\n");
        Succeeded();

        Assert.False(File.Exists(Report));
    }

    /// <summary>
    /// Gradle 9.9.2 from the wrapper distributions of the Gradle user home, <c>GRADLE_USER_HOME</c> or <c>~/.gradle</c>,
    /// and a user home of the tests' own for its runs, whose daemon stops when the tests end.
    /// </summary>
    public sealed class RealGradle : IDisposable
    {
        private const string Version = "9.9.2";

        public RealGradle()
        {
            var home = Environment.GetEnvironmentVariable("GRADLE_USER_HOME") is { Length: > 0 } set
                ? set
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gradle");
            var distributions = Path.Combine(home, "wrapper", "dists", $"gradle-{Version}-bin");
            Missing = $"Gradle {Version} is not in {distributions}: run the repository's wrapper, src/android/gradlew, once to download it.";
            // The wrapper writes the .ok file once the distribution is whole.
            Launcher = Directory.Exists(distributions)
                ? Directory.EnumerateDirectories(distributions)
                    .Where(folder => File.Exists(Path.Combine(folder, $"gradle-{Version}-bin.zip.ok")))
                    .Select(folder => Path.Combine(folder, $"gradle-{Version}", "bin", OperatingSystem.IsWindows() ? "gradle.bat" : "gradle"))
                    .FirstOrDefault(File.Exists)
                : null;
            if (Launcher is null)
                return;

            UserHome = AppBuild.Real(Directory.CreateTempSubdirectory("oahu-gradle-home-").FullName);
            // A daemon that outlives a test run that was stopped stops by itself after a minute.
            File.WriteAllText(Path.Combine(UserHome, "gradle.properties"), "org.gradle.daemon.idletimeout=60000\n");
        }

        /// <summary>Gradle's launcher, <c>bin/gradle</c>, or null where the distribution is not there.</summary>
        internal string? Launcher { get; }

        /// <summary>Why the tests skip where the distribution is not there.</summary>
        internal string Missing { get; }

        /// <summary>The tests' own Gradle user home.</summary>
        internal string UserHome { get; } = "";

        /// <summary>Runs Gradle in a folder, with the variables given over the test's own.</summary>
        internal (int ExitCode, string Output) Run(string folder, Dictionary<string, string> variables, string[] arguments)
        {
            var start = new ProcessStartInfo(Launcher!)
            {
                WorkingDirectory = folder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            start.Environment["GRADLE_USER_HOME"] = UserHome;
            foreach (var (name, value) in variables)
                start.Environment[name] = value;

            using var run = Process.Start(start)!;
            var output = run.StandardOutput.ReadToEndAsync();
            var errors = run.StandardError.ReadToEndAsync();
            if (!run.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                run.Kill(entireProcessTree: true);
                throw new TimeoutException($"Gradle {string.Join(' ', arguments)} did not end in five minutes.");
            }

            return (run.ExitCode, output.Result + errors.Result);
        }

        public void Dispose()
        {
            if (Launcher is null)
                return;
            Run(UserHome, [], ["--stop"]);
            // A daemon that was told to stop can still write into the home for a moment, as it takes itself out of the
            // daemon registry: the folder is deleted until it stays gone. It is the system's temporary one, so after ten
            // seconds what is left stays.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    Directory.Delete(UserHome, recursive: true);
                }
                catch (DirectoryNotFoundException)
                {
                    // Gone already.
                }
                catch (IOException)
                {
                    // A file the daemon still writes.
                }

                Thread.Sleep(TimeSpan.FromMilliseconds(500));
                if (!Directory.Exists(UserHome))
                    return;
            }
        }
    }
}
