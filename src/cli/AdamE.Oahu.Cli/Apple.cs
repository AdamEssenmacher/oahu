using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal static class Apple
{
    public static void Check(Health health)
    {
        var minimum = new Version(17, 0);
        if (health.Host is { } host)
        {
            if (Version.TryParse(host.MinimumOS, out var deployment))
                minimum = deployment;
            health.Verify("build", "deployment target", deployment is not null && minimum.Major >= 17,
                $"iOS {host.MinimumOS ?? "(unset)"}. OAHU requires 17.0 or later.", "OAHUCLI014");
            foreach (var module in host.Modules)
            {
                var manifest = Path.Combine(module.Path, "Package.swift");
                health.Verify("build", "Swift package", File.Exists(manifest),
                    File.Exists(manifest) ? manifest : $"Missing {manifest}.", "OAHUCLI014");
            }
        }
        if (!OperatingSystem.IsMacOS())
        {
            health.Verify("build", "Xcode", false, "Local iOS builds require macOS and Xcode.", "OAHUCLI015");
            return;
        }
        var directory = health.DirectoryName;
        var selected = Tools.Run(directory, 15, "xcode-select", "-p");
        health.Verify("build", "developer directory", selected.ExitCode == 0, selected.Text, "OAHUCLI015");
        var xcode = Tools.Run(directory, 30, "xcodebuild", "-version");
        var version = Regex.Match(xcode.Output, @"Xcode (\d+\.\d+(?:\.\d+)?)").Groups[1].Value;
        health.Verify("build", "Xcode", xcode.ExitCode == 0 && version.Length > 0, xcode.Text, "OAHUCLI015");
        if (Version.TryParse(health.Host?.RecommendedXcode, out var required) && Version.TryParse(version, out var actual))
        {
            bool matches = required.Major == actual.Major && required.Minor == actual.Minor;
            health.Verify("build", "workload compatibility", matches,
                $"The iOS workload recommends Xcode {required}. Selected {actual}.", "OAHUCLI015", optional: actual > required);
        }

        var sdk = Tools.Run(directory, 20, "xcrun", "--sdk", "iphoneos", "--show-sdk-version");
        health.Verify("build", "iOS SDK", sdk.ExitCode == 0, sdk.Text, "OAHUCLI015");
        var list = Tools.Run(directory, 30, "xcrun", "simctl", "list", "devices", "available", "--json");
        if (list.ExitCode == 0)
        {
            try
            {
                var devices = Simulators(list.Output, minimum);
                health.Verify("run", "iOS simulator", devices.Booted > 0, devices.Booted > 0
                    ? $"{devices.Booted} booted" : devices.Available == 0
                    ? $"Install an iOS {minimum} or later simulator runtime and create a device."
                    : $"{devices.Available} available. Boot a simulator to run the app.",
                    "OAHUCLI016", optional: true);
                return;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
            {
                health.Verify("run", "iOS simulator", false, e.Message, "OAHUCLI016", optional: true);
                return;
            }
        }
        health.Verify("run", "iOS simulator", false, list.Text, "OAHUCLI016", optional: true);
    }

    private static (int Available, int Booted) Simulators(string json, Version minimum)
    {
        using var doc = JsonDocument.Parse(json);
        int available = 0, booted = 0;
        foreach (var runtime in doc.RootElement.GetProperty("devices").EnumerateObject())
        {
            var match = Regex.Match(runtime.Name, @"\.iOS-(\d+(?:-\d+)+)$");
            if (!Version.TryParse(match.Groups[1].Value.Replace('-', '.'), out var version) || version < minimum)
                continue;
            foreach (var device in runtime.Value.EnumerateArray())
            {
                available++;
                if (device.GetProperty("state").GetString() == "Booted")
                    booted++;
            }
        }
        return (available, booted);
    }
}
