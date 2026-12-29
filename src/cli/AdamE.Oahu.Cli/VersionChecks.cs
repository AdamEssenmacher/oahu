using NuGet.Versioning;

namespace AdamE.Oahu.Cli;

internal static class VersionChecks
{
    private static string Normalize(string version) => NuGetVersion.TryParse(version, out var parsed)
        ? parsed.ToNormalizedString() : version;

    public static bool Consistent(Host host, Evidence evidence) => evidence.Packages.Length > 0 &&
        evidence.Packages.Select(p => p.Split('/')[1]).Concat(new[] { host.OahuVersion, host.RuntimeVersion }.OfType<string>())
            .Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;

    internal static string ExplainVersions(Host host, Evidence evidence)
    {
        var expected = host.OahuVersion ?? host.RuntimeVersion;
        var different = evidence.Packages.FirstOrDefault(p => expected is not null &&
            !Normalize(p.Split('/')[1]).Equals(Normalize(expected), StringComparison.OrdinalIgnoreCase));
        return different is null ? Guidance.ForHost("versions", host) : Guidance.Why(host, different.Split('/')[0]);
    }

    // Both callers use restored bindings and the last Gradle build. Never run Gradle as part of diagnosis.
    internal static IEnumerable<(string Code, string Message, string Fix)> AndroidIssues(Host host, Evidence evidence, RuntimeVersion runtime)
    {
        if (evidence.Restore != "present" || evidence.Native is not { State: "present" } native)
            yield break;
        var bindings = Bindings.Read(evidence, host.IgnoredBindings);
        foreach (var problem in bindings.Problems)
            yield return ("OAHUCLI032", problem, Guidance.Restore(host));
        var byArtifact = bindings.Entries.ToLookup(b => b.Artifact);
        foreach (var (artifact, selected) in native.Dependencies)
        {
            if (artifact is "com.adamessenmacher.oahu:oahu-compose" or "com.adamessenmacher.oahu:oahu-runtime" &&
                selected != runtime.Version)
                yield return ("OAHUCLI007", $"Gradle resolved {artifact} {selected} but the runtime is {runtime.Version}.",
                    Guidance.Why(host, artifact));
            foreach (var binding in byArtifact[artifact].Where(b => b.Version != selected))
            {
                bool canAlign = host.Enabled && host.Modules.Length > 0 && bindings.Problems.Count == 0 &&
                    byArtifact[artifact].All(b => b.Version == binding.Version);
                yield return ("OAHUCLI032",
                    $"Gradle resolved {artifact} {selected} but {binding.Package} {binding.PackageVersion} carries {binding.Version}.",
                    canAlign ? Guidance.ForHost("versions", host) + " --align-android --dry-run" : Guidance.Why(host, binding.Package));
            }
        }
    }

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
            string restore = Guidance.Restore(host);
            if (evidence.Restore != "present")
            {
                Error("OAHUCLI005", $"Restore evidence is {evidence.Restore}. {evidence.Reason}", restore);
                continue;
            }
            foreach (var id in new[] { "AdamE.Oahu", "AdamE.Oahu.Build", host.Platform == "ios" ? "AdamE.Oahu.iOS" : "AdamE.Oahu.Android" })
                if (evidence.Graphs.Any(graph => !graph.Libraries.TryGetValue(id, out var library) || library.Type != "package"))
                    Error("OAHUCLI006", $"Missing {id} in one or more restore targets.", restore);
            if (!Consistent(host, evidence))
                Error("OAHUCLI007", $"OahuVersion {host.OahuVersion ?? "(unset)"}, runtime {runtime.Version ?? "(unknown)"}, resolved {string.Join(", ", evidence.Packages)}.",
                    ExplainVersions(host, evidence));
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
                    Guidance.Build(host));
                continue;
            }
            foreach (var issue in AndroidIssues(host, evidence, runtime))
                Error(issue.Code, issue.Message, issue.Fix);
        }
        report.Data["consistent"] = !report.Failed;
        if (!report.Failed)
            report.Lines.Add("OAHU version checks passed.");
    }
}
