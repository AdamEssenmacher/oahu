using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal static class Android
{
    public static void Check(Health health)
    {
        var host = health.Host;
        string? Locate(string? path) => string.IsNullOrWhiteSpace(path) ? null :
            Path.GetFullPath(path.Replace('\\', '/'), health.DirectoryName);
        var java = Locate(host?.JavaSdk ?? Environment.GetEnvironmentVariable("JAVA_HOME"));
        var executable = java is null ? "javac" : Path.Combine(java, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
        var compiler = Tools.Run(health.DirectoryName, 15, executable, "-version");
        var match = Regex.Match(compiler.Text, @"javac (\d+)");
        bool jdk = compiler.ExitCode == 0 && int.TryParse(match.Groups[1].Value, out var major) && major >= 21;
        health.Verify("build", "JDK", jdk, jdk ? compiler.Text :
            $"Set JAVA_HOME to JDK 21. {compiler.Text}", "OAHUCLI010");

        var sdk = Locate(host?.AndroidSdk ?? Environment.GetEnvironmentVariable("ANDROID_HOME") ??
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"));
        if (sdk is null)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            sdk = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk")
                : Path.Combine(home, OperatingSystem.IsMacOS() ? "Library/Android/sdk" : "Android/Sdk");
        }

        var level = host?.TargetVersion ?? "37.0";
        var jar = Path.Combine(sdk, "platforms", "android-" + level, "android.jar");
        if (level.EndsWith(".0", StringComparison.Ordinal) && !File.Exists(jar))
        {
            var legacy = Path.Combine(sdk, "platforms", "android-" + level[..^2], "android.jar");
            if (File.Exists(legacy))
                jar = legacy;
        }
        health.Verify("build", "Android SDK", File.Exists(jar), File.Exists(jar) ? jar :
            $"Missing {jar}. Check ANDROID_HOME.", "OAHUCLI011", $"sdkmanager \"platforms;android-{level}\"");
        var buildTools = Path.Combine(sdk, "build-tools", "36.0.0", OperatingSystem.IsWindows() ? "aapt2.exe" : "aapt2");
        health.Verify("build", "Build Tools", File.Exists(buildTools), File.Exists(buildTools) ? buildTools :
            $"Missing {buildTools}.", "OAHUCLI011", "sdkmanager \"build-tools;36.0.0\"");
        if (host is not null)
        {
            if (Version.TryParse(host.MinimumOS, out var minimum))
                health.Verify("build", "minimum API", minimum.Major >= 28,
                    $"API {minimum.Major}, OAHU requires 28 or later.", "OAHUCLI011");
            foreach (var module in host.Modules)
                Gradle(health, module);
        }

        var adb = Path.Combine(sdk, "platform-tools", OperatingSystem.IsWindows() ? "adb.exe" : "adb");
        var devices = Tools.Run(health.DirectoryName, 15, adb, "devices");
        int count = Regex.Matches(devices.Output, @"(?m)^\S+[ \t]+device[ \t]*\r?$").Count;
        health.Verify("run", "ADB", devices.ExitCode == 0 && count > 0,
            devices.ExitCode != 0 ? devices.Text : count > 0 ? $"{count} connected device(s)" :
            "Start an emulator or connect an authorized Android device.", "OAHUCLI012", optional: true);
    }

    private static void Gradle(Health health, Module module)
    {
        health.Verify("build", "Kotlin package", !string.IsNullOrWhiteSpace(module.Name),
            module.Name.Length == 0 ? "Set Package on OahuGradleModule." : module.Name, "OAHUCLI013");
        static bool Script(string folder, string name) => File.Exists(Path.Combine(folder, name + ".gradle.kts")) ||
            File.Exists(Path.Combine(folder, name + ".gradle"));
        bool script = Script(module.Path, "build");
        health.Verify("build", "Gradle module", script, script ? module.Path :
            $"Missing build.gradle.kts or build.gradle under {module.Path}.", "OAHUCLI013");
        var root = new DirectoryInfo(module.Path);
        while (root is not null && !Script(root.FullName, "settings"))
            root = root.Parent;
        if (root is null)
        {
            health.Verify("build", "Gradle settings", false, $"No settings.gradle.kts or settings.gradle above {module.Path}.", "OAHUCLI013");
            return;
        }
        var launcher = Path.Combine(root.FullName, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew");
        var wrapper = Path.Combine(root.FullName, "gradle", "wrapper", "gradle-wrapper");
        foreach (var path in new[] { launcher, wrapper + ".jar", wrapper + ".properties" })
            health.Verify("build", "Gradle wrapper", File.Exists(path), File.Exists(path) ? path : $"Missing {path}.", "OAHUCLI013");
        if (!OperatingSystem.IsWindows() && File.Exists(launcher))
        {
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            health.Verify("build", "Gradle permissions", (File.GetUnixFileMode(launcher) & execute) != 0,
                launcher, "OAHUCLI013", $"chmod +x {Inspection.Quote(launcher)}");
        }
        if (File.Exists(wrapper + ".properties"))
        {
            var url = File.ReadLines(wrapper + ".properties").FirstOrDefault(l => l.StartsWith("distributionUrl=", StringComparison.Ordinal));
            var versionText = Regex.Match(url ?? "", @"gradle-(\d+\.\d+(?:\.\d+)?)-").Groups[1].Value;
            bool supported = Version.TryParse(versionText, out var version) && version >= new Version(9, 9, 2);
            health.Verify("build", "Gradle version", supported, supported ? versionText :
                "Verify the wrapper uses Gradle 9.9.2 or later.", "OAHUCLI013", optional: true);
        }
    }
}
