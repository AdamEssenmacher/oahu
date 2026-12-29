using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal sealed record GradleInsight(string Module, string Configuration, string? Selected, string? Output);
internal sealed record AndroidTrace(string Project, string Artifact, Binding[] Bindings, string[] InferredPackages,
    string? LastBuild, string? EvidenceState, List<GradleInsight> Gradle);

internal static class AndroidWhy
{
    public static void Trace(Host host, Evidence evidence, string query, bool maven,
        List<DependencyTrace> paths, List<AndroidTrace> results, Report report)
    {
        var bindings = Bindings.Read(evidence);
        var artifacts = maven ? [query] : bindings.Entries
            .Where(b => b.Package.Equals(query, StringComparison.OrdinalIgnoreCase))
            .Select(b => b.Artifact).Distinct().ToArray();
        if (artifacts.Length == 0 && !query.StartsWith("Xamarin.", StringComparison.OrdinalIgnoreCase))
            return;
        foreach (var problem in bindings.Problems)
            report.Warn("OAHUCLI032", problem, host.Assets, host.Framework);
        var traced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var artifact in artifacts)
        {
            var exact = bindings.Entries.Where(b => b.Artifact == artifact).ToArray();
            // An AAR name suggests a binding but gives no reliable upstream version.
            var inferred = evidence.Graphs.SelectMany(g => g.Libraries.Values)
                .Where(p => p.Type == "package" && p.Archives.Any(f =>
                    Path.GetFileName(f) == artifact.Replace(':', '.') + ".aar"))
                .Select(p => p.Id).Except(exact.Select(b => b.Package), StringComparer.OrdinalIgnoreCase).ToArray();
            var native = evidence.Native;
            var last = native?.Dependencies.GetValueOrDefault(artifact);
            report.Lines.Add($"{host.Project}  {artifact}  last build {last ?? "unknown"} ({native?.State ?? "unavailable"})");
            foreach (var binding in exact)
                report.Lines.Add($"  {binding.Package} {binding.PackageVersion} binds {artifact}:{binding.Version}");
            foreach (var id in inferred)
                report.Lines.Add($"  Possible binding from archive name: {id}");
            if (maven)
                foreach (var id in exact.Select(b => b.Package).Concat(inferred).Where(traced.Add))
                    DependencyWhy.Trace(host, evidence, id, paths, report);
            if (maven && exact.Length + inferred.Length == 0)
                report.Warn("OAHUCLI033", $"No NuGet binding found for {artifact}.", host.Assets, host.Framework);
            var insights = new List<GradleInsight>();
            results.Add(new(host.Project, artifact, exact, inferred, last, native?.State, insights));
            if (host.Modules.Length == 0)
                report.Warn("OAHUCLI034", "No configured Gradle module.", host.Project, host.Framework);
            foreach (var module in host.Modules)
                insights.Add(Insight(host, module, artifact, report));
        }
    }

    private static GradleInsight Insight(Host host, Module module, string artifact, Report report)
    {
        string configuration = host.Configuration.Equals("Debug", StringComparison.OrdinalIgnoreCase)
            ? "debugRuntimeClasspath" : "releaseRuntimeClasspath";
        GradleInsight Unavailable(string message, string? detail = null)
        {
            report.Warn("OAHUCLI034", $"{artifact}: {message}", module.Path, host.Framework,
                $"dotnet build {Inspection.Quote(host.Project)} -f {host.Framework} -c {host.Configuration}");
            return new(module.Path, configuration, null, detail);
        }

        var root = NativeEvidence.GradleRoot(module.Path);
        if (root is null)
            return Unavailable("Gradle settings are missing.");
        var relative = Path.GetRelativePath(root, module.Path);
        var task = relative == "." ? ":dependencyInsight" :
            ":" + relative.Replace(Path.DirectorySeparatorChar, ':') + ":dependencyInsight";
        if (!Regex.IsMatch(task, @"\A(:[A-Za-z0-9_.-]+)+\z"))
            return Unavailable("Unsupported Gradle module path.");
        var wrapper = Path.Combine(root, OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew");
        if (!File.Exists(wrapper))
            return Unavailable("Gradle wrapper is missing.");
        string[] args = ["--offline", "--no-configuration-cache", "--console=plain", task,
            "--configuration", configuration, "--dependency", artifact, "--single-path"];
        // Only validated task and coordinate tokens enter cmd. Run the local wrapper by relative name.
        var result = OperatingSystem.IsWindows()
            ? Tools.Gradle(root, "cmd.exe", ["/d", "/v:off", "/c", @".\gradlew.bat", .. args])
            : Tools.Gradle(root, wrapper, args);
        if (result.ExitCode != 0)
            return Unavailable("Gradle dependencyInsight failed. " +
                string.Join(" ", result.Text.Split('\n').Where(s => s.StartsWith("> ", StringComparison.Ordinal)).Take(3)), result.Text);
        // Gradle also matches substrings. Only accept an exact coordinate at the top of a result.
        var selected = result.Output.Split('\n').FirstOrDefault(line =>
            line.StartsWith(artifact + ":", StringComparison.Ordinal) && !line.Contains("FAILED", StringComparison.Ordinal));
        if (selected is null)
            return Unavailable($"No exact selection in {configuration}.", result.Output);
        var version = selected.Split(" -> ")[^1].Split(':')[^1].Split(' ')[0].Trim();
        report.Lines.Add(result.Output.Trim());
        return new(module.Path, configuration, version, result.Output);
    }
}
