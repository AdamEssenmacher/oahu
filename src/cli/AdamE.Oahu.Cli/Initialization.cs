using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Versioning;

namespace AdamE.Oahu.Cli;

internal sealed record SetupState(int SchemaVersion, string Platform, string Framework, string Version,
    string? Contracts, string? Shared, string? Previews, string? KotlinPackage, bool RaiseMinimum);

internal sealed record SetupChange(string Path, [property: JsonIgnore] byte[]? Original,
    [property: JsonIgnore] byte[] Content, bool Executable)
{
    public string Change => Original is null ? "create" : "update";
}

internal sealed partial class Initialization(Host host, Options options)
{
    private readonly Dictionary<string, string> arguments = options.Setup!;
    private readonly List<SetupChange> changes = [];
    private readonly List<string> nextSteps = [];
    private readonly string name = Path.GetFileNameWithoutExtension(host.Project);
    private string Folder => $".oahu/{name}/{host.Platform}";
    private string StatePath => Full($"{Folder}/setup.json");
    private string PropsPath => Full($"{Folder}/Oahu.props");
    private string Full(string path) => Path.GetFullPath(path, host.DirectoryName);
    private string Relative(string path) => Path.GetRelativePath(host.DirectoryName, path).Replace('\\', '/');
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static void Run(Options options, Report report)
    {
        if (!options.DryRun)
            throw new Usage("This planning build requires init --dry-run.");
        var hosts = Inspection.Select(options, report);
        if (report.Failed)
            return;
        if (hosts.Count != 1)
            throw new Usage("Choose one application with --project and --framework.");
        var host = hosts.Single();
        report.Project = host.Project;
        try
        {
            new Initialization(host, options).Plan(report);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or
            JsonException or System.Xml.XmlException or DecoderFallbackException)
        {
            report.Error("OAHUCLI038", e.Message, host.Project, host.Framework);
        }
    }

    private void Plan(Report report)
    {
        if (!Regex.IsMatch(name, @"\A[\p{L}0-9_. -]+\z") || !Regex.IsMatch(host.Framework, @"\A[a-zA-Z0-9_.-]+\z"))
            throw new Usage("Use a project name and target framework without MSBuild metacharacters.");
        var previous = File.Exists(StatePath) ? JsonSerializer.Deserialize<SetupState>(File.ReadAllBytes(StatePath), Json)
            ?? throw new InvalidDataException("Empty setup state.") : null;
        if (previous is not null && (previous.SchemaVersion != 1 || previous.Platform != host.Platform || previous.Framework != host.Framework))
            throw new InvalidDataException("The recorded setup belongs to another platform, framework or schema.");
        if (!host.Enabled || host.Modules.Length > 1)
            throw new InvalidDataException("Enable native generation and select a host with at most one screen module.");
        var evaluation = Inspection.Evaluate(host.Project, "Debug", host.Framework);
        var properties = evaluation.GetProperty("Properties");
        bool central = properties.GetProperty("ManagePackageVersionsCentrally").GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
        var pins = evaluation.GetProperty("Items").GetProperty("PackageVersion").EnumerateArray()
            .ToLookup(i => i.GetProperty("Identity").GetString()!, i => i.TryGetProperty("Version", out var v) ? v.GetString() : null, StringComparer.OrdinalIgnoreCase);
        string? requested = arguments.GetValueOrDefault("--version") ?? host.OahuVersion ??
            pins["AdamE.Oahu.Build"].FirstOrDefault() ?? host.RequestedPackages.GetValueOrDefault("AdamE.Oahu.Build") ?? previous?.Version;
        if (!NuGetVersion.TryParse(requested, out var version))
            throw new Usage("Supply an exact --version for the OAHU runtime or set OahuVersion in the application.");
        if (host.OahuVersion is not null && !version.Equals(NuGetVersion.Parse(host.OahuVersion)))
            throw new InvalidDataException("Update the application's existing OahuVersion before selecting another version.");

        int minimum = host.Platform == "ios" ? 17 : 28;
        bool below = !int.TryParse(host.MinimumOS?.Split('.')[0], out int major) || major < minimum;
        bool raise = previous?.RaiseMinimum == true || below;
        if (below)
        {
            if (!options.DryRun && !arguments.ContainsKey("--raise-minimum"))
                throw new Usage($"Review the deployment change and pass --raise-minimum to require {host.Platform} {minimum}.");
            report.Warn("OAHUCLI031", $"Setup raises SupportedOSPlatformVersion from {host.MinimumOS ?? "unset"} to {minimum}.0. Apply with --raise-minimum.");
        }

        var contracts = ReferencePath("Contracts", previous?.Contracts);
        var shared = ReferencePath("Shared", previous?.Shared);
        var previews = ReferencePath("Previews", previous?.Previews);
        var refs = new[] { contracts, shared, previews }.OfType<string>().ToArray();
        if (refs.Distinct(StringComparer.OrdinalIgnoreCase).Count() != refs.Length)
            throw new Usage("Choose distinct Contracts, Shared and Previews projects.");
        string? package = arguments.GetValueOrDefault("--kotlin-package") ?? previous?.KotlinPackage;
        if (host.Platform != "android" && package is not null)
            throw new Usage("--kotlin-package applies only to Android.");
        var state = new SetupState(1, host.Platform, host.Framework, version.ToNormalizedString(),
            contracts, shared, previews, package, raise);

        var packages = new Dictionary<string, string>
        {
            ["AdamE.Oahu.Build"] = state.Version,
            [host.Platform == "ios" ? "AdamE.Oahu.iOS" : "AdamE.Oahu.Android"] = state.Version
        };
        var propertiesGroup = new XElement("PropertyGroup");
        if (raise)
            propertiesGroup.Add(new XElement("SupportedOSPlatformVersion", $"{minimum}.0"));
        var items = new XElement("ItemGroup");
        AddReference(items, contracts, false);
        AddReference(items, shared, false);
        AddReference(items, previews, true);

        var centralItems = new XElement("ItemGroup", new XAttribute("Label", "Oahu.Init"));
        foreach (var (id, pin) in packages)
        {
            if (central)
            {
                var existing = pins[id].ToArray();
                if (existing.Length == 0)
                    centralItems.Add(new XElement("PackageVersion", new XAttribute("Include", id), new XAttribute("Version", pin)));
                else if (existing.Length != 1 || !SameVersion(existing[0], pin))
                    throw new InvalidDataException($"Review the existing central version for {id}. Expected {pin}.");
            }
            if (host.PackageReferences.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                if (host.RequestedPackages.TryGetValue(id, out var value) && value.Length > 0 && !SameVersion(value, pin))
                    throw new InvalidDataException($"Review the existing {id} reference. Expected {pin}.");
                continue;
            }
            items.Add(new XElement("PackageReference", new XAttribute("Include", id),
                central ? null : new XAttribute("Version", pin), id == "AdamE.Oahu.Build" ? new XAttribute("PrivateAssets", "all") : null));
        }
        if (centralItems.HasElements)
        {
            string? path = properties.GetProperty("DirectoryPackagesPropsPath").GetString();
            if (string.IsNullOrEmpty(path))
                throw new InvalidDataException("Central package management requires an existing Directory.Packages.props.");
            Append(Full(path), centralItems);
        }
        var props = new XElement("Project", propertiesGroup.HasElements ? propertiesGroup : null, items);
        FileChange(PropsPath, Utf8.GetBytes(props + "\n"));
        var import = new XElement("Import", new XAttribute("Project", Relative(PropsPath)),
            new XAttribute("Condition", $"'$(TargetFramework)' == '{host.Framework}'"));
        Append(host.Project, import);
        FileChange(StatePath, Utf8.GetBytes(JsonSerializer.Serialize(state, Json) + "\n"));
        nextSteps.Add($"dotnet restore {Inspection.Quote(host.Project)}");
        report.Data["init"] = new { options.DryRun, state, central, changes, nextSteps };
        report.Lines.Add($"{host.Project} ({host.Framework})  OAHU {state.Version}");
        foreach (var change in changes)
            report.Lines.Add($"  {change.Change}  {change.Path}");
        if (changes.Count == 0)
            report.Lines.Add("Setup is current.");
        foreach (var step in nextSteps)
            report.Lines.Add($"  {step}");
    }

    private static bool SameVersion(string? value, string expected) =>
        NuGetVersion.TryParse(value, out var actual) && actual.Equals(NuGetVersion.Parse(expected));

    private string? ReferencePath(string role, string? saved)
    {
        var input = arguments.GetValueOrDefault("--" + role.ToLowerInvariant());
        string stem = Regex.Replace(name, @"\.(ios|android)$", "", RegexOptions.IgnoreCase);
        var path = input is not null ? Path.GetFullPath(input) : saved is not null ? Full(saved) :
            Full($"../{stem}.{role}/{stem}.{role}.csproj");
        if (input is null && saved is null && !File.Exists(path))
            return null;
        var selected = Projects.Find(path);
        if (selected.FromSolution || selected.Files.Single().Equals(host.Project, StringComparison.OrdinalIgnoreCase))
            throw new Usage($"Select a separate {role} project.");
        var relative = Relative(selected.Files.Single());
        if (relative.IndexOfAny([';', '*', '?', '$', '%', '@', '\'', '#']) >= 0)
            throw new Usage($"Unsupported MSBuild path: {relative}.");
        return relative;
    }

    private void AddReference(XElement items, string? path, bool preview)
    {
        if (path is null)
            return;
        var existing = host.References.FirstOrDefault(r => r.Path == Full(path));
        if (existing is not null)
        {
            if (existing.Preview != preview || existing.ReferenceOutputAssembly == preview)
                throw new InvalidDataException($"Conflicting project reference to {path}.");
            return;
        }
        items.Add(new XElement("ProjectReference", new XAttribute("Include", path),
            preview ? new XAttribute("OahuPreview", true) : null,
            preview ? new XAttribute("ReferenceOutputAssembly", false) : null,
            preview ? new XAttribute("Condition", "'$(Configuration)' == 'Debug'") : null));
    }

    private void Append(string path, XElement element)
    {
        var text = Utf8.GetString(File.ReadAllBytes(path));
        var root = XElement.Parse(text.TrimStart('\uFEFF'), LoadOptions.PreserveWhitespace);
        if (root.Name != "Project" || root.IsEmpty)
            throw new InvalidDataException($"Expected a nonempty SDK-style Project in {path}.");
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        int end = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (end < 0)
            throw new InvalidDataException($"Missing closing Project in {path}.");
        var insertion = "  " + element.ToString().ReplaceLineEndings(newline + "  ") + newline;
        FileChange(path, Utf8.GetBytes(text.Insert(end, insertion)));
    }

    private void FileChange(string path, byte[] content)
    {
        var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (original is null || !original.AsSpan().SequenceEqual(content))
            changes.Add(new(path, original, content, false));
    }
}
