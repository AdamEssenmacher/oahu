using System.Text;
using System.Text.Json;

namespace AdamE.Oahu.Cli;

internal sealed record Fixture(string Id, string Title, string Contract, string Source, string Platform,
    string Framework, string Project, string Catalog, int Line, string Model);

internal static class PreviewList
{
    public static void Run(Options options, Report report)
    {
        var fixtures = new List<Fixture>();
        foreach (var host in Inspection.Select(options, report))
            fixtures.AddRange(Read(host, report));
        report.Data["previews"] = fixtures;
        if (fixtures.Count == 0 && !report.Failed)
            report.Lines.Add("No captured previews found.");
        foreach (var f in fixtures)
            report.Lines.Add($"{f.Platform}  {f.Id}  {f.Title}  {f.Contract}  {f.Source}\n  {f.Catalog}:{f.Line}");
    }

    // Captures supply IDs and C# metadata. Only expose fixtures the current catalog can actually render.
    public static List<Fixture> Read(Host host, Report report)
    {
        var fixtures = new List<Fixture>();
        var fix = $"dotnet tool run oahu generate --project {Inspection.Quote(host.Project)} --framework {host.Framework} --configuration {host.Configuration}";
        if (!host.Enabled || !host.PreviewsEnabled || !host.References.Any(r => r.Preview))
            return fixtures;
        if (host.Modules.Length != 1 || !Directory.Exists(host.CaptureFolder))
        {
            report.Warn("OAHUCLI023", "No preview captures. Generate native sources first.", host.Project, host.Framework, fix);
            return fixtures;
        }

        var module = host.Modules.Single();
        bool swift = host.Platform == "ios";
        var folder = swift ? module.Generated : module.Previews!;
        var files = Directory.GetFiles(host.CaptureFolder, "*.json").Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0)
            report.Warn("OAHUCLI023", "Empty capture folder. Generate native sources first.", host.Project, host.Framework, fix);
        var catalogs = new Dictionary<string, (string Path, int Line, string Model)>(StringComparer.Ordinal);
        if (Directory.Exists(folder))
        {
            var search = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var path in Directory.EnumerateFiles(folder, swift ? "*Previews.swift" : "*Previews.kt", search))
            {
                var model = Path.GetFileNameWithoutExtension(path)[..^"Previews".Length];
                int lineNumber = 0;
                foreach (var raw in File.ReadLines(path))
                {
                    lineNumber++;
                    var line = raw.Trim();
                    int first = line.IndexOf('"');
                    if (first < 1 || (swift ? !line.StartsWith("case ", StringComparison.Ordinal) || !line[..first].EndsWith(" = ", StringComparison.Ordinal)
                        : line[first - 1] != '(' || !line.EndsWith("),", StringComparison.Ordinal)))
                        continue;
                    int end = first + 1;
                    for (; end < line.Length && line[end] != '"'; end++)
                        if (line[end] == '\\')
                            end++;
                    if (end < line.Length)
                        catalogs[line[first..(end + 1)]] = (path, lineNumber, model);
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                if (doc.RootElement.GetProperty("version").GetInt32() != 1)
                    throw new InvalidDataException("Unsupported preview capture version.");
                foreach (var item in doc.RootElement.GetProperty("previews").EnumerateArray())
                {
                    string id = Required(item, "id");
                    if (!catalogs.TryGetValue(Literal(id, swift), out var location))
                    {
                        report.Warn("OAHUCLI023", $"Missing catalog entry for '{id}'. Refresh generated sources.",
                            file, host.Framework, fix);
                        continue;
                    }
                    if (!seen.Add(id))
                        throw new InvalidDataException($"Duplicate preview ID '{id}'.");
                    fixtures.Add(new(id, Required(item, "title"), Required(item.GetProperty("contract"), "name"),
                        Required(item, "source"), host.Platform, host.Framework, host.Project,
                        location.Path, location.Line, location.Model));
                }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or KeyNotFoundException or
                                          InvalidOperationException or IOException or FormatException)
            {
                report.Error("OAHUCLI023", $"Cannot read preview capture: {e.Message}", file, host.Framework, fix);
            }
        }
        return fixtures.OrderBy(f => f.Id, StringComparer.Ordinal).ToList();
    }

    private static string Required(JsonElement item, string name) =>
        item.GetProperty(name).GetString() ?? throw new InvalidDataException($"Missing {name}.");

    // Match the generator's escaped representation without parsing arbitrary Swift or Kotlin expressions.
    internal static string Literal(string value, bool swift)
    {
        var text = new StringBuilder("\"");
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value is '\\' or '"' || (!swift && rune.Value == '$'))
                text.Append('\\').Append((char)rune.Value);
            else if (rune.Value is >= 32 and < 127)
                text.Append((char)rune.Value);
            else if (swift)
                text.Append($"\\u{{{rune.Value:X}}}");
            else
                foreach (char c in rune.ToString())
                    text.Append($"\\u{(int)c:X4}");
        }
        return text.Append('"').ToString();
    }
}
