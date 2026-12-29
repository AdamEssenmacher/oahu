namespace AdamE.Oahu.Cli;

internal sealed record PackageVersion(string Id, string Version, string[] Targets);
internal sealed record RuntimeVersion(string? Version, string Source, string? Folder, bool Available);

internal sealed record VersionReport(Host Host, Evidence Evidence, PackageVersion[] Packages, RuntimeVersion Runtime)
{
    public static VersionReport Read(Host host)
    {
        var evidence = Evidence.Read(host);
        var packages = evidence.Graphs.SelectMany(g => g.Libraries.Values
            .Where(p => p.Type == "package" && (p.Id.Equals("AdamE.Oahu", StringComparison.OrdinalIgnoreCase)
                || p.Id.StartsWith("AdamE.Oahu.", StringComparison.OrdinalIgnoreCase)))
            .Select(p => (p.Id, p.Version, Target: g.Name)))
            .GroupBy(p => (p.Id, p.Version)).OrderBy(g => g.Key.Id, StringComparer.Ordinal)
            .Select(g => new PackageVersion(g.Key.Id, g.Key.Version, g.Select(p => p.Target).ToArray())).ToArray();
        var folder = host.RuntimeFolder;
        var version = host.RuntimeVersion;
        var source = version is null ? "unknown" : "OahuAndroidVersion";
        bool available = Directory.Exists(folder);
        if (host.Platform == "android" && folder is not null && version is not null)
        {
            bool HasArtifact(string name, string extension) =>
                File.Exists(Path.Combine(folder, "com", "adamessenmacher", "oahu", name, version, $"{name}-{version}.{extension}"));
            available = HasArtifact("oahu-runtime", "jar") && HasArtifact("oahu-compose", "aar");
        }
        if (host.Platform == "ios" && folder is not null)
        {
            available = new[] { "OahuRuntime", "OahuSwiftUI" }.All(name =>
                File.Exists(Path.Combine(folder, name + ".xcframework", "Info.plist")));
            // A custom Swift runtime can be outside the restored package. Never guess its version.
            foreach (var package in packages.Where(p => p.Id.Equals("AdamE.Oahu.iOS", StringComparison.OrdinalIgnoreCase)))
                if (evidence.Folders.Any(root => Path.GetRelativePath(
                    Path.Combine(root, "adame.oahu.ios", package.Version, "xcframeworks"), folder) == "."))
                {
                    version = package.Version;
                    source = "AdamE.Oahu.iOS package";
                }
        }
        return new(host, evidence, packages, new(version, source, folder, available));
    }
}

internal static class Versions
{
    public static void Run(Options options, Report report)
    {
        var targets = Inspection.Select(options, report).Select(VersionReport.Read).ToList();
        report.Data["targets"] = targets;
        if (options.Check)
            VersionChecks.Validate(targets, report);
        foreach (var target in targets)
        {
            var host = target.Host;
            var evidence = target.Evidence;
            report.Lines.Add($"{host.Project} ({host.Framework}, {host.Configuration})");
            report.Lines.Add($"  SDK {host.Sdk}  Minimum OS {host.MinimumOS ?? "unknown"}  OahuVersion {host.OahuVersion ?? "unset"}");
            report.Lines.Add($"  Restore {evidence.Restore}  {host.Assets}");
            if (!options.Check && evidence.Restore != "present")
                report.Warn("OAHUCLI005", $"Restore evidence is {evidence.Restore}. {evidence.Reason}", host.Project,
                    host.Framework, $"dotnet restore {Inspection.Quote(host.Project)}");
            foreach (var (id, version) in host.RequestedPackages.OrderBy(p => p.Key, StringComparer.Ordinal))
                report.Lines.Add($"  Requested  {id} {version}");
            foreach (var package in target.Packages)
                report.Lines.Add($"  Resolved   {package.Id} {package.Version}  [{string.Join(", ", package.Targets)}]");
            var runtime = target.Runtime;
            report.Lines.Add($"  Runtime    {runtime.Version ?? "unknown"} ({runtime.Source})  {runtime.Folder ?? "unset"}");
            if (evidence.Native is { } native)
            {
                report.Lines.Add($"  Gradle     {native.State}  {native.Path}");
                foreach (var (id, version) in native.Dependencies.OrderBy(d => d.Key, StringComparer.Ordinal))
                    report.Lines.Add($"    {id} {version}");
                if (!options.Check && native.State != "present")
                    report.Warn("OAHUCLI030", $"Gradle evidence is {native.State}.", native.Path, host.Framework,
                        $"dotnet build {Inspection.Quote(host.Project)} -f {host.Framework} -c {host.Configuration}");
            }
        }
    }
}
