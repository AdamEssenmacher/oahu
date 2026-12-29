using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using NuGet.Versioning;

namespace AdamE.Oahu.Cli;

internal sealed record Library(string Id, string Version, string Type, Dictionary<string, string> Dependencies, string[] Archives);
internal sealed record RestoreTarget(string Name, Dictionary<string, Library> Libraries, Dictionary<string, string> Roots);

internal sealed record Evidence(string Restore, string? Reason, string[] Packages, string[] Captures,
    bool NativeOutputExists, NativeEvidence? Native, [property: JsonIgnore] RestoreTarget[] Graphs,
    [property: JsonIgnore] string[] Folders)
{
    public string[] RestoreTargets => Graphs.Select(g => g.Name).ToArray();

    public static Evidence Read(Host host)
    {
        var captures = Directory.Exists(host.CaptureFolder)
            ? Directory.GetFiles(host.CaptureFolder, "*.json").Order(StringComparer.Ordinal).ToArray() : [];
        var native = NativeEvidence.Read(host);
        Evidence Result(string state, string? reason, RestoreTarget[]? targets = null, string[]? folders = null)
        {
            var graphs = targets ?? [];
            var packages = graphs.SelectMany(g => g.Libraries.Values)
                .Where(p => p.Type == "package" && p.Id.StartsWith("AdamE.Oahu", StringComparison.OrdinalIgnoreCase))
                .Select(p => $"{p.Id}/{p.Version}").Distinct().Order(StringComparer.Ordinal).ToArray();
            return new(state, reason, packages, captures, File.Exists(host.NativeOutput), native, graphs, folders ?? []);
        }

        if (!File.Exists(host.Assets))
            return Result("missing", "No assets file.");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(host.Assets));
            var root = document.RootElement;
            var project = root.GetProperty("project");
            var restore = project.GetProperty("restore");
            var path = restore.GetProperty("projectPath").GetString();
            if (path is null || Path.GetRelativePath(host.DirectoryName, path) != Path.GetFileName(host.Project))
                return Result("stale", "Assets belong to another project.");
            var frameworks = project.GetProperty("frameworks").EnumerateObject()
                .Where(f => f.Name.Equals(host.Framework, StringComparison.OrdinalIgnoreCase) ||
                    f.Value.TryGetProperty("targetAlias", out var alias) &&
                    string.Equals(alias.GetString(), host.Framework, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (frameworks.Length != 1)
                return Result(frameworks.Length == 0 ? "stale" : "ambiguous", "Expected one matching restored framework.");
            var framework = frameworks[0];
            var requested = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var explicitReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (framework.Value.TryGetProperty("dependencies", out var direct))
                foreach (var dependency in direct.EnumerateObject())
                {
                    requested.Add(dependency.Name, dependency.Value.GetProperty("version").GetString()!);
                    if (!dependency.Value.TryGetProperty("autoReferenced", out var auto) || !auto.GetBoolean())
                        explicitReferences.Add(dependency.Name);
                }

            var targets = new List<RestoreTarget>();
            var references = new HashSet<string>(StringComparer.Ordinal);
            if (restore.TryGetProperty("frameworks", out var restored) &&
                restored.TryGetProperty(framework.Name, out var settings) && settings.TryGetProperty("projectReferences", out var refs))
                foreach (var reference in refs.EnumerateObject())
                    references.Add(Path.GetFullPath(reference.Name, host.DirectoryName));

            foreach (var target in root.GetProperty("targets").EnumerateObject())
            {
                if (!target.Name.Split('/')[0].Equals(framework.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                var libraries = new Dictionary<string, Library>(StringComparer.OrdinalIgnoreCase);
                var roots = new Dictionary<string, string>(requested, StringComparer.OrdinalIgnoreCase);
                foreach (var item in target.Value.EnumerateObject())
                {
                    var parts = item.Name.Split('/');
                    if (parts.Length != 2 || !NuGetVersion.TryParse(parts[1], out _))
                        return Result("unreadable", $"Invalid library {item.Name}.");
                    var type = item.Value.GetProperty("type").GetString()!;
                    var edges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (item.Value.TryGetProperty("dependencies", out var dependencies))
                        foreach (var edge in dependencies.EnumerateObject())
                            edges.Add(edge.Name, edge.Value.GetString()!);
                    string[] archives = [];
                    if (host.Platform == "android" && root.TryGetProperty("libraries", out var files) &&
                        files.TryGetProperty(item.Name, out var info) && info.TryGetProperty("files", out var entries))
                        archives = entries.EnumerateArray().Select(f => f.GetString()!)
                            .Where(f => f.EndsWith(".aar", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (!libraries.TryAdd(parts[0], new(parts[0], parts[1], type, edges, archives)))
                        return Result("ambiguous", $"Multiple versions of {parts[0]} in {target.Name}.");
                    if (type == "project" && root.GetProperty("libraries").GetProperty(item.Name)
                        .TryGetProperty("path", out var location) &&
                        references.Contains(Path.GetFullPath(location.GetString()!.Replace('\\', '/'), host.DirectoryName)))
                        roots[parts[0]] = "project";
                }
                targets.Add(new(target.Name, libraries, roots));
            }
            if (targets.Count == 0 || host.RuntimeIdentifier is { } rid &&
                !targets.Any(t => t.Name.Equals($"{framework.Name}/{rid}", StringComparison.OrdinalIgnoreCase)))
                return Result("stale", "No assets for the selected framework or runtime identifier.");
            if (targets.DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Count() != targets.Count)
                return Result("ambiguous", "Duplicate restore target.");

            string? reason = explicitReferences.Except(host.PackageReferences, StringComparer.OrdinalIgnoreCase).Any()
                ? "Restore includes a reference no longer declared by the project." : null;
            foreach (var (id, version) in host.RequestedPackages)
            {
                if (!requested.TryGetValue(id, out var recorded) ||
                    !VersionRange.TryParse(recorded, out var previous) ||
                    version.Length > 0 && (!VersionRange.TryParse(version, out var range) || !range.Equals(previous)) ||
                    targets.Any(t => !t.Libraries.TryGetValue(id, out var library) ||
                        !previous.Satisfies(NuGetVersion.Parse(library.Version))))
                {
                    reason = $"Restore does not match the reference to {id} {version}.";
                    break;
                }
            }
            if (root.TryGetProperty("logs", out var logs) && logs.EnumerateArray().Any(l =>
                l.GetProperty("level").GetString()?.Equals("error", StringComparison.OrdinalIgnoreCase) == true))
                reason = "The previous restore failed.";
            if (host.RestoreInputs.Any(input => File.GetLastWriteTimeUtc(input) > File.GetLastWriteTimeUtc(host.Assets)))
                reason ??= "Project or imported version settings are newer than restore.";
            string[] folders = root.TryGetProperty("packageFolders", out var locations)
                ? locations.EnumerateObject().Select(p => p.Name).ToArray() : [];
            return Result(reason is null ? "present" : "stale", reason, targets.ToArray(), folders);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or
            KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return Result("unreadable", e.Message);
        }
    }
}

internal sealed record NativeEvidence(string State, string Path, Dictionary<string, string> Dependencies)
{
    public static string? GradleRoot(string module)
    {
        for (var folder = new DirectoryInfo(module); folder is not null; folder = folder.Parent)
            if (File.Exists(System.IO.Path.Combine(folder.FullName, "settings.gradle.kts")) ||
                File.Exists(System.IO.Path.Combine(folder.FullName, "settings.gradle")))
                return folder.FullName;
        return null;
    }

    // The build hands off one POM per configuration, framework and RID. Never borrow a sibling's output.
    public static NativeEvidence? Read(Host host)
    {
        if (host.Platform != "android" || !host.Enabled || host.Modules.Length == 0)
            return null;
        string path = System.IO.Path.ChangeExtension(host.NativeOutput, ".pom");
        if (host.Modules.Length != 1)
            return new("ambiguous", path, []);
        if (!File.Exists(path))
            return new("missing", path, []);
        try
        {
            var pom = XDocument.Load(path).Root;
            if (pom?.Name.LocalName != "project")
                return new("unreadable", path, []);
            var ns = pom.Name.Namespace;
            var versions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in pom.Element(ns + "dependencies")?.Elements(ns + "dependency") ?? [])
            {
                var group = entry.Element(ns + "groupId")?.Value;
                var artifact = entry.Element(ns + "artifactId")?.Value;
                var version = entry.Element(ns + "version")?.Value;
                if (string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(artifact) || string.IsNullOrWhiteSpace(version))
                    return new("unreadable", path, []);
                if (!versions.TryAdd($"{group}:{artifact}", version))
                    return new("ambiguous", path, []);
            }
            var module = host.Modules[0].Path;
            var root = GradleRoot(module) ?? host.DirectoryName;
            string[] inputs = ["settings.gradle", "settings.gradle.kts", "gradle/libs.versions.toml", "gradle.properties",
                "build.gradle", "build.gradle.kts", "oahu-host-versions.gradle", "gradle.lockfile"];
            // MSBuild preserves module.pom's timestamp when Gradle returns unchanged bytes.
            // Only a successful hand-back in this exact build folder can refresh that evidence.
            var stamp = File.GetLastWriteTimeUtc(path);
            var log = System.IO.Path.Combine(host.Work, "gradle", "gradle.log");
            if (File.Exists(log) && File.GetLastWriteTimeUtc(log) > stamp)
            {
                bool returned = false;
                bool succeeded = false;
                foreach (string line in File.ReadLines(log))
                {
                    returned |= line.StartsWith("> Task ", StringComparison.Ordinal) &&
                        line.EndsWith(":oahuHandBack", StringComparison.Ordinal);
                    succeeded |= line.StartsWith("BUILD SUCCESSFUL", StringComparison.Ordinal);
                }
                if (!returned || !succeeded)
                    return new("stale", path, versions);
                stamp = File.GetLastWriteTimeUtc(log);
            }
            var stale = new[] { module, root }.SelectMany(folder => inputs.Select(i => System.IO.Path.Combine(folder, i)))
                .Concat(host.RestoreInputs).Any(i => File.GetLastWriteTimeUtc(i) > stamp);
            return new(stale ? "stale" : "present", path, versions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
        {
            return new("unreadable", path, []);
        }
    }
}
