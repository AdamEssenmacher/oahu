using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace AdamE.Oahu.Cli;

internal sealed record Binding(string Artifact, string Version, string Package, string PackageVersion, string[] Targets);

internal sealed record Bindings(List<Binding> Entries, List<string> Problems)
{
    // Binding releases may have an extra version component. Use their declared upstream coordinates.
    private static readonly Regex Coordinate = new(@"\Aartifact_versioned=([A-Za-z0-9_.-]+:[A-Za-z0-9_.-]+):([A-Za-z0-9_.+-]+)\z");

    public static Bindings Read(Evidence evidence, string[]? ignored = null)
    {
        var result = new Bindings([], []);
        var packages = evidence.Graphs.SelectMany(graph => graph.Libraries.Values
            .Where(p => p.Type == "package" && p.Id.StartsWith("Xamarin.", StringComparison.OrdinalIgnoreCase))
            .Select(p => (p.Id, p.Version, Target: graph.Name))).GroupBy(p => (p.Id, p.Version));
        foreach (var package in packages)
        {
            var (id, version) = package.Key;
            if (ignored?.Contains(id, StringComparer.OrdinalIgnoreCase) == true)
                continue;
            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9_.-]+\z"))
                continue;
            var name = id.ToLowerInvariant();
            var path = evidence.Folders.Select(root => Path.Combine(root, name, version.ToLowerInvariant(), name + ".nuspec"))
                .FirstOrDefault(File.Exists);
            if (path is null)
            {
                result.Problems.Add($"Missing package metadata for {id} {version}.");
                continue;
            }
            try
            {
                var tags = XDocument.Load(path).Descendants().FirstOrDefault(node => node.Name.LocalName == "tags")?.Value ?? "";
                foreach (var tag in tags.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!tag.StartsWith("artifact_versioned=", StringComparison.Ordinal))
                        continue;
                    var match = Coordinate.Match(tag);
                    if (!match.Success)
                        result.Problems.Add($"Invalid Maven coordinate in {id} {version}.");
                    else
                        result.Entries.Add(new(match.Groups[1].Value, match.Groups[2].Value, id, version,
                            package.Select(p => p.Target).ToArray()));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
            {
                result.Problems.Add($"Cannot read {id} {version}. {e.Message}");
            }
        }
        return result;
    }
}
