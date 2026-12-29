using NuGet.Versioning;

namespace AdamE.Oahu.Cli;

internal static class VersionChecks
{
    private static string Normalize(string version) => NuGetVersion.TryParse(version, out var parsed)
        ? parsed.ToNormalizedString() : version;

    public static bool Consistent(Host host, Evidence evidence) => evidence.Packages.Length > 0 &&
        evidence.Packages.Select(p => p.Split('/')[1]).Concat(new[] { host.OahuVersion, host.RuntimeVersion }.OfType<string>())
            .Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;

    public static void Validate(List<VersionReport> targets, Report report)
    {
        var versions = targets.SelectMany(t => t.Packages).Select(p => Normalize(p.Version))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (versions.Length > 1)
            report.Error("OAHUCLI007", $"Selected hosts resolved multiple OAHU versions: {string.Join(", ", versions)}.");
        foreach (var (host, evidence, _, runtime) in targets)
        {
            void Error(string code, string message, string? fix = null) =>
                report.Error(code, message, host.Project, host.Framework, fix);
            string restore = $"dotnet restore {Inspection.Quote(host.Project)}";
            if (evidence.Restore != "present")
            {
                Error("OAHUCLI005", $"Restore evidence is {evidence.Restore}. {evidence.Reason}", restore);
                continue;
            }
            foreach (var id in new[] { "AdamE.Oahu", "AdamE.Oahu.Build", host.Platform == "ios" ? "AdamE.Oahu.iOS" : "AdamE.Oahu.Android" })
                if (evidence.Graphs.Any(graph => !graph.Libraries.TryGetValue(id, out var library) || library.Type != "package"))
                    Error("OAHUCLI006", $"Missing {id} in one or more restore targets.", restore);
            if (!Consistent(host, evidence))
                Error("OAHUCLI007", $"OahuVersion {host.OahuVersion ?? "(unset)"}, runtime {runtime.Version ?? "(unknown)"}, resolved {string.Join(", ", evidence.Packages)}.");
            int minimum = host.Platform == "ios" ? 17 : 28;
            if (!int.TryParse(host.MinimumOS?.Split('.')[0], out int deployment) || deployment < minimum)
                Error("OAHUCLI031", $"Set SupportedOSPlatformVersion to at least {minimum} for {host.Platform}.");
            if (!host.Enabled)
                continue;
            if (!runtime.Available || runtime.Version is null)
                Error("OAHUCLI006", $"Cannot verify native runtime at {runtime.Folder ?? "(unset)"}.", restore);
            if (evidence.Native is not { } native)
                continue;
            if (native.State != "present")
            {
                Error("OAHUCLI030", $"Gradle evidence is {native.State}.",
                    $"dotnet build {Inspection.Quote(host.Project)} -f {host.Framework} -c {host.Configuration}");
                continue;
            }
            var bindings = Bindings.Read(evidence, host.IgnoredBindings);
            foreach (var problem in bindings.Problems)
                Error("OAHUCLI032", problem, restore);
            foreach (var (artifact, selected) in native.Dependencies)
            {
                if (artifact is "com.adamessenmacher.oahu:oahu-compose" or "com.adamessenmacher.oahu:oahu-runtime" &&
                    selected != runtime.Version)
                    Error("OAHUCLI007", $"Gradle resolved {artifact} {selected} but the runtime is {runtime.Version}.");
                foreach (var binding in bindings.Entries.Where(b => b.Artifact == artifact && b.Version != selected))
                    Error("OAHUCLI032", $"Gradle resolved {artifact} {selected} but {binding.Package} {binding.PackageVersion} carries {binding.Version}.");
            }
        }
        report.Data["consistent"] = !report.Failed;
        if (!report.Failed)
            report.Lines.Add("OAHU version checks passed.");
    }
}
