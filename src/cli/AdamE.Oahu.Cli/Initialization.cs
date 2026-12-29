using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Versioning;

namespace AdamE.Oahu.Cli;

internal sealed record SetupState(int SchemaVersion, string Platform, string Framework, string Version,
    string? Contracts, string? Shared, string? Previews, string? KotlinPackage, bool RaiseMinimum,
    string? PropsHash = null, string? Scaffold = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GuideSettings? Guide = null);

internal sealed record SetupChange(string Path, [property: JsonIgnore] byte[]? Original,
    [property: JsonIgnore] byte[]? Content, bool Executable)
{
    public string Change => Content is null ? "remove" : Original is null ? "create" : "update";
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
        CheckPath(StatePath);
        CheckPath(PropsPath);
        var previous = File.Exists(StatePath) ? JsonSerializer.Deserialize<SetupState>(File.ReadAllBytes(StatePath), Json)
            ?? throw new InvalidDataException("Empty setup state.") : null;
        if (previous is not null && (previous.SchemaVersion != 1 || previous.Platform != host.Platform || previous.Framework != host.Framework))
            throw new InvalidDataException("The recorded setup belongs to another platform, framework or schema.");
        if (File.Exists(PropsPath) && (previous?.PropsHash is null || Hash(File.ReadAllBytes(PropsPath)) != previous.PropsHash))
            throw new InvalidDataException($"Preserving unrecognized or locally edited {PropsPath}. Review the managed file before retrying.");
        if (!host.Enabled || host.Modules.Length > 1)
            throw new InvalidDataException("Enable native generation and select a host with at most one screen module.");
        var evaluation = Inspection.Evaluate(host.Project, "Debug", host.Framework, planning: true);
        var properties = evaluation.GetProperty("Properties");
        bool central = properties.GetProperty("ManagePackageVersionsCentrally").GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
        var pins = evaluation.GetProperty("Items").GetProperty("PackageVersion").EnumerateArray()
            .ToLookup(i => i.GetProperty("Identity").GetString()!, i => i.TryGetProperty("Version", out var v) ? v.GetString() : null, StringComparer.OrdinalIgnoreCase);
        string? requested = arguments.GetValueOrDefault("--version") ?? host.OahuVersion ??
            pins["AdamE.Oahu.Build"].FirstOrDefault() ?? host.RequestedPackages.GetValueOrDefault("AdamE.Oahu.Build") ?? previous?.Version;
        if (!NuGetVersion.TryParse(requested, out var version))
            throw new Usage("Supply an exact --version for the OAHU runtime or set OahuVersion in the application.");
        if (host.OahuVersion is not null && !SameVersion(host.OahuVersion, version.ToNormalizedString()))
            throw new InvalidDataException("Update the application's existing OahuVersion before selecting another version.");

        int minimum = host.Platform == "ios" ? 17 : 28;
        bool below = !int.TryParse(host.MinimumOS?.Split('.')[0], out int major) || major < minimum;
        if (below)
        {
            if (!options.DryRun && previous?.RaiseMinimum != true && !arguments.ContainsKey("--raise-minimum"))
                throw new Usage($"Review the deployment change and pass --raise-minimum to require {host.Platform} {minimum}.");
            if (previous?.RaiseMinimum != true)
                report.Warn("OAHUCLI031", $"Setup raises SupportedOSPlatformVersion from {host.MinimumOS ?? "unset"} to {minimum}.0. Apply with --raise-minimum.");
        }

        var contracts = ReferencePath("Contracts", previous?.Contracts);
        var shared = ReferencePath("Shared", previous?.Shared);
        var previews = ReferencePath("Previews", previous?.Previews);
        var refs = new[] { contracts, shared, previews }.OfType<string>().ToArray();
        if (refs.Distinct(StringComparer.OrdinalIgnoreCase).Count() != refs.Length)
            throw new Usage("Choose distinct Contracts, Shared and Previews projects.");
        string? package = arguments.GetValueOrDefault("--kotlin-package") ?? previous?.KotlinPackage;
        if (previous?.KotlinPackage is not null && package != previous.KotlinPackage)
            throw new InvalidDataException("The Kotlin package is already configured. Preserve its name or migrate the native module explicitly.");
        if (host.Platform != "android" && package is not null)
            throw new Usage("--kotlin-package applies only to Android.");
        var state = new SetupState(1, host.Platform, host.Framework, version.ToNormalizedString(),
            contracts, shared, previews, package, below, Scaffold: previous?.Scaffold, Guide: previous?.Guide);

        var packages = new Dictionary<string, string>
        {
            ["AdamE.Oahu.Build"] = state.Version,
            [host.Platform == "ios" ? "AdamE.Oahu.iOS" : "AdamE.Oahu.Android"] = state.Version
        };
        var propertiesGroup = new XElement("PropertyGroup");
        if (below)
            propertiesGroup.Add(new XElement("SupportedOSPlatformVersion", $"{minimum}.0"));
        var items = new XElement("ItemGroup");
        AddReference(items, contracts, false);
        AddReference(items, shared, false);
        AddReference(items, previews, true);

        if (host.Platform == "ios")
            ConfigureApple(ref state, items, packages);
        if (host.Platform == "android")
            ConfigureAndroid(ref state, items, packages);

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
            if (!IsAncestorFile(Full(path), "Directory.Packages.props"))
                throw new InvalidDataException("Review the nonstandard central package file before adding OAHU versions.");
            Append(Full(path), centralItems);
        }
        var props = new XElement("Project", propertiesGroup.HasElements ? propertiesGroup : null, items);
        var content = Utf8.GetBytes(props + "\n");
        state = state with { PropsHash = Hash(content) };
        FileChange(PropsPath, content);
        var import = new XElement("Import", new XAttribute("Project", Relative(PropsPath)),
            new XAttribute("Condition", $"'$(TargetFramework)' == '{host.Framework}' and '$(OahuInitPlanning)' != 'true'"));
        Append(host.Project, import);
        ConfigureAgents(ref state);
        FileChange(StatePath, Utf8.GetBytes(JsonSerializer.Serialize(state, Json) + "\n"));
        nextSteps.Insert(0, $"dotnet restore {Inspection.Quote(host.Project)}");
        if (!options.DryRun)
            SetupWriter.Apply(changes);
        report.Data["init"] = new { options.DryRun, state, central, changes, nextSteps };
        report.Lines.Add(options.DryRun ? "Dry run. No files written." : "OAHU setup");
        report.Lines.Add($"{host.Project} ({host.Framework})  OAHU {state.Version}");
        foreach (var change in changes)
            report.Lines.Add($"  {change.Change}  {change.Path}");
        if (changes.Count == 0)
            report.Lines.Add("Setup is current.");
        foreach (var step in nextSteps)
            report.Lines.Add($"  {step}");
    }

    partial void ConfigureApple(ref SetupState state, XElement items, Dictionary<string, string> packages);
    partial void ConfigureAndroid(ref SetupState state, XElement items, Dictionary<string, string> packages);
    partial void ConfigureAgents(ref SetupState state);

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private bool IsAncestorFile(string path, string fileName)
    {
        for (var dir = new DirectoryInfo(host.DirectoryName); dir is not null; dir = dir.Parent)
            if (Path.Combine(dir.FullName, fileName) == path)
                return true;
        return false;
    }

    private void CheckPath(string path)
    {
        if (new FileInfo(path).LinkTarget is not null || Directory.Exists(path))
            throw new InvalidDataException($"Expected a regular file at {path}.");
        if (IsAncestorFile(path, Path.GetFileName(path)))
            return;
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(path)!); dir is not null &&
            dir.FullName != host.DirectoryName; dir = dir.Parent)
            if (dir.LinkTarget is not null || File.Exists(dir.FullName))
                throw new InvalidDataException($"Expected an ordinary directory at {dir.FullName}.");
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
        CheckPath(path);
        var text = Utf8.GetString(File.ReadAllBytes(path));
        var root = XElement.Parse(text.TrimStart('\uFEFF'), LoadOptions.PreserveWhitespace);
        if (element.Name == "Import")
        {
            var matches = root.Descendants("Import").Where(i => (string?)i.Attribute("Project") == Relative(PropsPath)).ToArray();
            if (matches.Length == 1 && matches[0].Parent == root && XNode.DeepEquals(matches[0], element))
                return;
            if (matches.Length > 0)
                throw new InvalidDataException("Review the locally modified OAHU import.");
        }
        if (root.Name != "Project" || root.IsEmpty)
            throw new InvalidDataException($"Expected a nonempty SDK-style Project in {path}.");
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        int end = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (end != text.IndexOf("</Project>", StringComparison.Ordinal))
            throw new InvalidDataException($"Ambiguous closing Project in {path}.");
        if (end < 0)
            throw new InvalidDataException($"Missing closing Project in {path}.");
        var insertion = "  " + element.ToString().ReplaceLineEndings(newline + "  ") + newline;
        FileChange(path, Utf8.GetBytes(text.Insert(end, insertion)));
    }

    // Native starter files become app-owned immediately. Restore missing files, never replace edits.
    private void Seed(string relative, byte[] content, bool rerun, bool executable = false)
    {
        string path = Full(relative);
        CheckPath(path);
        if (File.Exists(path))
        {
            if (!rerun && !File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
                throw new InvalidDataException($"Preserving existing {path}. Configure its native module explicitly.");
            return;
        }
        FileChange(path, content, executable);
    }

    private void FileChange(string path, byte[] content, bool executable = false)
    {
        CheckPath(path);
        var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (original is null || !original.AsSpan().SequenceEqual(content))
            changes.Add(new(path, original, content, executable));
    }
}
