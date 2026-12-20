using System.Diagnostics;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// Gradle 9.9.2 from the Gradle user home's wrapper distributions, and a Gradle user home of the tests' own, which is
/// deleted when the tests end: the class fixture of the tests that run real Gradle offline with no daemon, as
/// <see cref="GradleBuildFolderTests"/> and <see cref="GradleInputsTests"/>.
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
        if (Launcher is not null)
            UserHome = AppBuild.Real(Directory.CreateTempSubdirectory("oahu-gradle-home-").FullName);
    }

    /// <summary>Gradle's launcher, <c>bin/gradle</c>, or null where the distribution is not there.</summary>
    internal string? Launcher { get; }

    /// <summary>Why the tests skip where the distribution is not there.</summary>
    internal string Missing { get; }

    /// <summary>The tests' own Gradle user home.</summary>
    internal string UserHome { get; } = "";

    // The JDK of the test run's environment, which the .NET build's JAVA_HOME would otherwise replace.
    private static readonly string? Java = Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } java ? java : null;

    /// <summary>Runs Gradle offline and with no daemon in a folder, with the variables given over the test's own.</summary>
    internal (int ExitCode, string Output) Run(string folder, Dictionary<string, string> variables, string[] arguments)
    {
        var start = new ProcessStartInfo(Launcher!)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "--offline", "--no-daemon" }.Concat(arguments))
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

    /// <summary>
    /// A shell wrapper, as the targets run gradlew, that adds a line to <paramref name="record"/> and runs this Gradle
    /// offline, with no daemon, in the tests' user home, and with the test run's JDK.
    /// </summary>
    internal string Wrapper(string record)
    {
        static string Quoted(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        return $"""
            #!/bin/sh
            echo run >> {Quoted(record)}
            {(Java is null ? "unset JAVA_HOME" : $"export JAVA_HOME={Quoted(Java)}")}
            export GRADLE_USER_HOME={Quoted(UserHome)}
            exec {Quoted(Launcher!)} --offline --no-daemon "$@"

            """.ReplaceLineEndings("\n");
    }

    public void Dispose()
    {
        if (Launcher is null)
            return;
        try
        {
            Directory.Delete(UserHome, recursive: true);
        }
        catch (IOException)
        {
            // A Gradle that was still ending holds a file. The folder is the system's temporary one.
        }
    }
}
