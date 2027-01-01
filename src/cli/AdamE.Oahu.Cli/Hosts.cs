using System.Text.Json;

namespace AdamE.Oahu.Cli;

/// <summary>
/// A project the host references: its absolute path, whether it is the preview project, and whether its assembly is
/// referenced, which a preview project's is not.
/// </summary>
internal sealed record Reference(string Path, bool Preview, bool ReferencesAssembly);

/// <summary>
/// The native module a host declares for its screens: the absolute path of its Swift package or Gradle module, and on
/// Android the Kotlin package declared with it.
/// </summary>
internal sealed record NativeModule(string Path, string? Package);

/// <summary>
/// One iOS or Android project under one target framework, as MSBuild evaluates it in one configuration: what
/// <c>init</c> reads before it plans a change. Nothing is restored or built to make one.
/// </summary>
/// <param name="Project">The project file's absolute path.</param>
/// <param name="Configuration">The configuration evaluated, <c>Debug</c> or <c>Release</c>.</param>
/// <param name="Framework">The target framework evaluated.</param>
/// <param name="NetVersion">The .NET version of the target framework, such as <c>v11.0</c>.</param>
/// <param name="Platform"><c>ios</c> or <c>android</c>.</param>
/// <param name="MultiTargeted">Whether the project has more than one target framework.</param>
/// <param name="PlatformShared">Whether another target framework of the project is for the same platform.</param>
/// <param name="Application">Whether the project builds an app, and not a library.</param>
/// <param name="MinimumVersion">The oldest operating system version the app supports, or null when it states none.</param>
/// <param name="OahuVersion">The <c>OahuVersion</c> property, or null when the app sets none.</param>
/// <param name="ApplicationId">The app's identifier, or null when it states none.</param>
/// <param name="Generates">Whether the app leaves native code generation on.</param>
/// <param name="CentralVersions">Whether the app's package versions are managed centrally.</param>
/// <param name="CentralFile">The <c>Directory.Packages.props</c> MSBuild found for the app, or null when it found none.</param>
/// <param name="References">The projects the app references.</param>
/// <param name="Modules">The native modules the app declares.</param>
/// <param name="Packages">Each package the app references itself, with the version it asks for, empty if it gives none.</param>
/// <param name="Pins">Each package with a central version, with that version.</param>
internal sealed record Host(string Project, string Configuration, string Framework, string? NetVersion, string Platform,
    bool MultiTargeted, bool PlatformShared, bool Application, string? MinimumVersion, string? OahuVersion, string? ApplicationId,
    bool Generates, bool CentralVersions, string? CentralFile,
    Reference[] References, NativeModule[] Modules, Dictionary<string, string> Packages, Dictionary<string, string> Pins)
{
    /// <summary>The folder of the project file.</summary>
    public string Folder => Path.GetDirectoryName(Project)!;

    /// <summary>The project file's name without its extension.</summary>
    public string Name => Path.GetFileNameWithoutExtension(Project);
}

/// <summary>Reads iOS and Android projects through MSBuild's evaluation.</summary>
internal static class Hosts
{
    private const string Debug = "Debug";

    private const string Properties = "TargetFramework,TargetFrameworks,TargetFrameworkVersion,TargetPlatformIdentifier,OutputType,AndroidApplication," +
        "SupportedOSPlatformVersion,OahuVersion,ApplicationId,OahuSwift,OahuKotlin,ManagePackageVersionsCentrally,DirectoryPackagesPropsPath";

    private const string Items = "ProjectReference,PackageReference,PackageVersion,OahuSwiftPackage,OahuGradleModule";

    /// <summary>
    /// The iOS and Android projects the command line selects, one for each target framework that <c>--platform</c>
    /// and <c>--framework</c> leave, as they are in Debug. A project MSBuild cannot evaluate is an error when it was
    /// named itself, and a warning when it came from a solution, which can hold projects this machine has no workload
    /// for.
    /// </summary>
    public static List<Host> Select(Arguments arguments, Report report)
    {
        var projects = Projects.Find(report.Project!);
        var hosts = new List<Host>();
        foreach (var file in projects.Files)
        {
            try
            {
                var outer = Evaluate(file, null, Debug);
                var frameworks = Property(outer, "TargetFrameworks")?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
                Host?[] read = frameworks.Length == 0
                    ? [Read(file, outer, Debug, multiTargeted: false)]
                    : [.. frameworks.Select(framework => Read(file, Evaluate(file, framework, Debug), Debug, frameworks.Length > 1))];
                var found = read.OfType<Host>().ToList();
                hosts.AddRange(found
                    .Select(host => host with { PlatformShared = found.Count(other => other.Platform == host.Platform) > 1 })
                    .Where(Selected));
            }
            catch (InvalidDataException e)
            {
                if (projects.FromSolution)
                    report.Warn(Report.Evaluation, e.Message, file);
                else
                    report.Error(Report.Evaluation, e.Message, file);
            }
        }

        return hosts;

        bool Selected(Host host) => (arguments["--platform"] is not { } platform || platform == host.Platform) &&
            (arguments["--framework"] is not { } framework || framework.Equals(host.Framework, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The same project under the same target framework as MSBuild evaluates it in another configuration. An item
    /// with a condition on the configuration is in one of the two only.
    /// </summary>
    /// <exception cref="InvalidDataException">MSBuild cannot evaluate the project in that configuration.</exception>
    public static Host In(Host host, string configuration) =>
        Read(host.Project, Evaluate(host.Project, host.Framework, configuration), configuration, host.MultiTargeted) is { } other && other.Platform == host.Platform
            ? other with { PlatformShared = host.PlatformShared }
            : throw new InvalidDataException($"MSBuild does not evaluate the project for the same platform in {configuration} as in {host.Configuration}.");

    // One evaluation: the properties and items above as MSBuild's JSON, for the project's only target framework, for
    // the one named, or, with none named, for the outer project of several.
    private static JsonElement Evaluate(string project, string? framework, string configuration)
    {
        List<string> arguments = ["msbuild", project, "-nologo", "-tl:off", "-p:Configuration=" + configuration, "-getProperty:" + Properties, "-getItem:" + Items];
        if (framework is { Length: > 0 })
            arguments.Add("-p:TargetFramework=" + framework);
        var result = Tools.Run(Path.GetDirectoryName(project)!, 120, "dotnet", [.. arguments]);
        var start = result.Output.IndexOf('{');
        var end = result.Output.LastIndexOf('}');
        if (result.ExitCode != 0 || start < 0 || end < start)
            throw new InvalidDataException($"MSBuild could not evaluate the project. {result.Text}");
        try
        {
            using var json = JsonDocument.Parse(result.Output[start..(end + 1)]);
            return json.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new InvalidDataException($"MSBuild could not evaluate the project. {result.Text}");
        }
    }

    private static string? Property(JsonElement evaluation, string name) =>
        evaluation.GetProperty("Properties").GetProperty(name).GetString() is { Length: > 0 } value ? value : null;

    private static Host? Read(string project, JsonElement evaluation, string configuration, bool multiTargeted)
    {
        var platform = Property(evaluation, "TargetPlatformIdentifier")?.ToLowerInvariant();
        if (platform is not ("ios" or "android"))
            return null;

        string? Value(string name) => Property(evaluation, name);
        IEnumerable<JsonElement> Items(string name) => evaluation.GetProperty("Items").GetProperty(name).EnumerateArray();
        static string Metadata(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
        static bool Is(string value, string expected) => value.Equals(expected, StringComparison.OrdinalIgnoreCase);

        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items("PackageVersion"))
            pins[Metadata(item, "Identity")] = Metadata(item, "Version");

        // The version a reference asks for is its own, or with central versions its override or the central one.
        var packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items("PackageReference").Where(item => !Is(Metadata(item, "IsImplicitlyDefined"), "true")))
        {
            var id = Metadata(item, "Identity");
            var own = Metadata(item, "VersionOverride") is { Length: > 0 } over ? over : Metadata(item, "Version");
            packages[id] = own.Length > 0 ? own : pins.GetValueOrDefault(id, "");
        }

        var ios = platform == "ios";
        var output = Value("OutputType") ?? "";
        return new(project, configuration, Value("TargetFramework") ?? "", Value("TargetFrameworkVersion"), platform, multiTargeted, PlatformShared: false,
            // MSBuild compares the output type without regard to letter case. The Android SDK can report Library for an
            // app, which it marks with AndroidApplication.
            Is(output, "Exe") || Is(output, "WinExe") || Is(Value("AndroidApplication") ?? "", "true"),
            Value("SupportedOSPlatformVersion"), Value("OahuVersion"), Value("ApplicationId"),
            !Is(Value(ios ? "OahuSwift" : "OahuKotlin") ?? "", "false"),
            Is(Value("ManagePackageVersionsCentrally") ?? "", "true"), Value("DirectoryPackagesPropsPath"),
            [.. Items("ProjectReference").Select(item => new Reference(Metadata(item, "FullPath"), Is(Metadata(item, "OahuPreview"), "true"), !Is(Metadata(item, "ReferenceOutputAssembly"), "false")))],
            [.. Items(ios ? "OahuSwiftPackage" : "OahuGradleModule").Select(item => new NativeModule(Path.TrimEndingDirectorySeparator(Metadata(item, "FullPath")), ios ? null : Metadata(item, "Package")))],
            packages, pins);
    }
}
