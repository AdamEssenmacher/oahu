using System.Text;
using System.Text.Json.Serialization;

namespace AdamE.Oahu.Cli;

internal sealed record Constraint(string Artifact, string Version, string[] Packages);
internal sealed record AlignmentPlan(string Module, Constraint[] Constraints, string[] IgnoredPackages);
internal sealed record GradleEdit(string Path, [property: JsonIgnore] byte[]? Original, [property: JsonIgnore] byte[] Updated)
{
    public string Change => Original is null ? "create" : "update";

    public void Apply()
    {
        var staging = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(staging, Updated);
            if (Original is not null)
            {
                if (!File.ReadAllBytes(Path).AsSpan().SequenceEqual(Original))
                    throw new IOException($"File changed during alignment: {Path}.");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(staging, File.GetUnixFileMode(Path));
            }
            File.Move(staging, Path, overwrite: Original is not null);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}

internal static class AndroidAlignment
{
    public static void Run(Options options, Report report)
    {
        var hosts = Inspection.Select(options, report).Where(h => h.Platform == "android").ToArray();
        if (report.Failed)
            return;
        if (hosts.Length == 0)
            throw new Usage("Select an Android host for --align-android.");
        var plans = new List<AlignmentPlan>();
        var edits = new List<GradleEdit>();
        report.Data["alignment"] = new { options.DryRun, modules = plans, changes = edits };
        var inputs = new List<(Host Host, Bindings Bindings)>();
        foreach (var host in hosts)
        {
            var evidence = Evidence.Read(host);
            if (!host.Enabled || host.Modules.Length == 0)
                report.Error("OAHUCLI004", "Configure an enabled OahuGradleModule.", host.Project, host.Framework);
            if (evidence.Restore != "present")
            {
                report.Error("OAHUCLI005", $"Restore evidence is {evidence.Restore}. {evidence.Reason}", host.Project,
                    host.Framework, $"dotnet restore {Inspection.Quote(host.Project)}");
                continue;
            }
            var bindings = Bindings.Read(evidence, host.IgnoredBindings);
            foreach (var problem in bindings.Problems)
                report.Error("OAHUCLI032", problem, host.Assets, host.Framework);
            inputs.Add((host, bindings));
        }
        if (report.Failed)
            return;

        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var modules = inputs.SelectMany(i => i.Host.Modules.Select(m => (m.Path, i.Host, i.Bindings)))
            .GroupBy(m => m.Path, comparer).OrderBy(m => m.Key, comparer);
        foreach (var module in modules)
        {
            var constraints = new List<Constraint>();
            var ignored = module.SelectMany(m => m.Host.IgnoredBindings).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var group in module.SelectMany(m => m.Bindings.Entries).GroupBy(b => b.Artifact)
                .OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var versions = group.Select(b => b.Version).Distinct().ToArray();
                if (versions.Length > 1 || group.Any(b => ignored.Contains(b.Package, StringComparer.OrdinalIgnoreCase)))
                {
                    string detail = string.Join(", ", group.Select(b =>
                        $"{b.Package} {b.PackageVersion} ({string.Join(", ", b.Targets)}) -> {b.Version}"));
                    report.Error("OAHUCLI035", $"Conflicting host requirements for {group.Key}: {detail}. Check versions and exclusions.", module.Key);
                    continue;
                }
                var sources = group.Select(b => $"{b.Package} {b.PackageVersion}").Distinct().Order(StringComparer.Ordinal).ToArray();
                constraints.Add(new(group.Key, versions.Single(), sources));
            }
            plans.Add(new(module.Key, constraints.ToArray(), ignored));
            report.Lines.Add($"{module.Key}  {constraints.Count} Maven constraints");
        }
        if (report.Failed)
            return;

        // Preflight every module before the first write, including in a solution with shared modules.
        foreach (var plan in plans)
        {
            try
            {
                GradleScripts.Plan(plan, edits, report);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
            {
                report.Error("OAHUCLI036", e.Message, plan.Module);
            }
        }
        if (report.Failed)
            return;
        foreach (var edit in edits)
        {
            report.Lines.Add($"{(options.DryRun ? "Would " : "")}{edit.Change}  {edit.Path}");
            if (options.DryRun)
                continue;
            try
            {
                edit.Apply();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                report.Error("OAHUCLI036", e.Message, edit.Path, fix: "Review earlier changes before retrying alignment.");
                return;
            }
        }
        if (edits.Count == 0)
            report.Lines.Add("Android constraints are current.");
        else if (!options.DryRun)
            report.Lines.Add("Rebuild the Android host to refresh Gradle evidence.");
    }
}
