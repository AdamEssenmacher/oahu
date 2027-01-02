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
/// One iOS or Android project under one target framework, as MSBuild evaluates it in Debug: what <c>init</c> reads
/// before it plans a change. Nothing is restored or built to make one.
/// </summary>
/// <remarks>
/// This one evaluation is all that is read, as with <c>dotnet add package</c>. An item or a property that the project
/// keeps under a condition this evaluation does not meet, such as one for Release, is not seen.
/// </remarks>
/// <param name="Project">The project file's absolute path.</param>
/// <param name="Framework">The target framework evaluated.</param>
/// <param name="NetVersion">The .NET version of the target framework, such as <c>v11.0</c>.</param>
/// <param name="Platform"><c>ios</c> or <c>android</c>.</param>
/// <param name="MultiTargeted">Whether the project has more than one target framework.</param>
/// <param name="Application">Whether the project builds an app, and not a library.</param>
/// <param name="MinimumVersion">The oldest operating system version the app supports, or null when it states none.</param>
/// <param name="OahuVersion">The <c>OahuVersion</c> property, or null when the app sets none.</param>
/// <param name="ApplicationId">The app's identifier, or null when it states none.</param>
/// <param name="Generates">Whether the app leaves native code generation on.</param>
/// <param name="CentralVersions">Whether the app's package versions are managed centrally.</param>
/// <param name="CentralFile">The <c>Directory.Packages.props</c> MSBuild found for the app, or null when it found none.</param>
/// <param name="References">The projects the app references.</param>
/// <param name="Modules">The native modules the app declares.</param>
/// <param name="Packages">
/// Each package the app references, with the version every reference to it asks for. A project can reference a package
/// more than once, and each reference is kept. With central versions, a reference that gives no version asks for the
/// central one, or for each of them when the package has several. A version is empty when there is none at all.
/// </param>
/// <param name="Pins">Each package with a central version, with every version the project gives it.</param>
internal sealed record Host(string Project, string Framework, string? NetVersion, string Platform, bool MultiTargeted,
    bool Application, string? MinimumVersion, string? OahuVersion, string? ApplicationId, bool Generates, bool CentralVersions,
    string? CentralFile,
    Reference[] References, NativeModule[] Modules, ILookup<string, string> Packages, ILookup<string, string> Pins)
{
    /// <summary>
    /// Whether another target framework of the project, an app's or a library's, is or may be for the same platform:
    /// one that MSBuild could not evaluate may be. It is known only when every target framework was read, which is
    /// when no one was named.
    /// </summary>
    public bool SharesPlatform { get; init; }

    /// <summary>
    /// The settings the app gives the build that shape its native module: its name or where its generated files go.
    /// The starter module is written for the build's defaults.
    /// </summary>
    public string[] ModuleSettings { get; init; } = [];

    /// <summary>The folder of the project file.</summary>
    public string Folder => Path.GetDirectoryName(Project)!;

    /// <summary>The project file's name without its extension.</summary>
    public string Name => Path.GetFileNameWithoutExtension(Project);
}

/// <summary>Reads iOS and Android projects through MSBuild's evaluation.</summary>
internal static class Hosts
{
    private const string Properties = "TargetFramework,TargetFrameworks,TargetFrameworkVersion,TargetPlatformIdentifier,OutputType,AndroidApplication," +
        "SupportedOSPlatformVersion,OahuVersion,ApplicationId,OahuSwift,OahuKotlin,ManagePackageVersionsCentrally,CentralPackageVersionsFileImported," +
        "DirectoryPackagesPropsPath," + SwiftSettings + "," + KotlinSettings;

    // The build's settings that shape the native module, as AdamE.Oahu.Build.targets reads them.
    private const string SwiftSettings = "OahuSwiftModule,OahuSwiftGeneratedFolder";

    private const string KotlinSettings = "OahuKotlinGeneratedFolder,OahuKotlinPreviewsFolder";

    private const string Items = "ProjectReference,PackageReference,PackageVersion,OahuSwiftPackage,OahuGradleModule";

    /// <summary>
    /// The iOS and Android projects the command line selects, one for each target framework that <c>--platform</c>
    /// and <c>--framework</c> leave. A project MSBuild cannot evaluate is an error when it was named itself, and a
    /// warning when it came from a solution, which can hold projects this machine has no workload for. In a solution
    /// that goes for one target framework of a project too: the project's others are still read.
    /// </summary>
    /// <remarks>
    /// With <c>--framework</c>, that target framework alone is evaluated, so that another one MSBuild cannot evaluate
    /// is nothing to the one chosen. Without it, every target framework is, to find the ones of the platform.
    /// </remarks>
    public static List<Host> Select(Arguments arguments, Report report)
    {
        var projects = Projects.Find(report.Project!);
        var hosts = new List<Host>();
        foreach (var file in projects.Files)
        {
            try
            {
                if (!File.Exists(file))
                    throw new InvalidDataException("The solution lists this project file, and it does not exist.");
                var outer = Evaluate(file, null);
                // A project that states a target framework itself builds for that one, whatever list it also has,
                // as one gets from a Directory.Build.props: the .NET SDK reads the list only when there is no one.
                string[] frameworks = Property(outer, "TargetFramework") is not null ? [] : [.. (Property(outer, "TargetFrameworks") ?? "")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];
                var chosen = arguments["--framework"];
                string[] own = frameworks.Length > 0 ? frameworks : [Property(outer, "TargetFramework") ?? ""];
                if (chosen is not null && !projects.FromSolution && !own.Contains(chosen, StringComparer.OrdinalIgnoreCase))
                    throw new UsageException($"{file} has no target framework {chosen}. It has {string.Join(", ", own)}.");
                var unread = false;
                Host? One(string framework)
                {
                    try
                    {
                        return Read(file, Evaluate(file, framework, hint: chosen is null && frameworks.Length > 1), frameworks.Length > 1);
                    }
                    catch (InvalidDataException e) when (projects.FromSolution)
                    {
                        // The project's other target frameworks are still read: one of them can be the app asked for,
                        // or a second app that makes the choice ambiguous.
                        report.Warn(Report.Evaluation, e.Message, file);
                        unread = true;
                        return null;
                    }
                }

                Host?[] all = frameworks.Length == 0
                    ? [Read(file, outer, multiTargeted: false)]
                    : [.. frameworks.Where(framework => chosen is null || framework.Equals(chosen, StringComparison.OrdinalIgnoreCase)).Select(One)];
                Host[] read = [.. all.OfType<Host>()];
                hosts.AddRange(read.Select(host => host with { SharesPlatform = unread || read.Count(other => other.Platform == host.Platform) > 1 }).Where(Selected));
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

    // One evaluation: the properties and items above as MSBuild's JSON, for the project's only target framework, for
    // the one named, or, with none named, for the outer project of several. A failure's message can hint at reading
    // one target framework alone.
    private static JsonElement Evaluate(string project, string? framework, bool hint = false)
    {
        var failed = $"MSBuild could not evaluate the project{(framework is null ? "" : $" for {framework}")}." +
            (hint ? " To set up one target framework without reading the others, name it with --framework." : "");
        List<string> arguments = ["msbuild", project, "-nologo", "-tl:off", "-p:Configuration=Debug", "-getProperty:" + Properties, "-getItem:" + Items];
        if (framework is not null)
            arguments.Add("-p:TargetFramework=" + framework);
        var result = Tools.Run(Path.GetDirectoryName(project)!, 120, "dotnet", [.. arguments]);
        var start = result.Output.IndexOf('{');
        var end = result.Output.LastIndexOf('}');
        if (result.ExitCode != 0 || start < 0 || end < start)
            throw new InvalidDataException($"{failed} {result.Text}");
        try
        {
            using var json = JsonDocument.Parse(result.Output[start..(end + 1)]);
            return json.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new InvalidDataException($"{failed} {result.Text}");
        }
    }

    private static string? Property(JsonElement evaluation, string name) =>
        evaluation.GetProperty("Properties").GetProperty(name).GetString() is { Length: > 0 } value ? value : null;

    private static Host? Read(string project, JsonElement evaluation, bool multiTargeted)
    {
        var platform = Property(evaluation, "TargetPlatformIdentifier")?.ToLowerInvariant();
        if (platform is not ("ios" or "android"))
            return null;

        string? Value(string name) => Property(evaluation, name);
        IEnumerable<JsonElement> Items(string name) => evaluation.GetProperty("Items").GetProperty(name).EnumerateArray();

        // MSBuild reads a metadata name without regard to letter case, and its JSON keeps the project's spelling.
        static string Metadata(JsonElement item, string name) =>
            item.EnumerateObject().FirstOrDefault(metadata => metadata.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } found
                ? found.Value.GetString()!
                : "";

        static bool Is(string value, string expected) => value.Equals(expected, StringComparison.OrdinalIgnoreCase);

        // A project can give a package more than one reference or central version, and MSBuild keeps each. So does
        // this: which of them a restore takes is not for init to guess.
        // NuGet manages versions centrally when the property says so and a Directory.Packages.props was imported.
        var central = Is(Value("ManagePackageVersionsCentrally") ?? "", "true") && Is(Value("CentralPackageVersionsFileImported") ?? "", "true");
        var pins = Items("PackageVersion").ToLookup(item => Metadata(item, "Identity"), item => Metadata(item, "Version"), StringComparer.OrdinalIgnoreCase);

        // The version a reference asks for is its own or its override. With central versions, one that gives neither
        // asks for the central one, or for each of them when the package has several. A reference marked as
        // implicitly defined, as an SDK's are, takes no central version.
        var packages = Items("PackageReference")
            .SelectMany(item =>
            {
                var id = Metadata(item, "Identity");
                var own = Metadata(item, "VersionOverride") is { Length: > 0 } over ? over : Metadata(item, "Version");
                var takesCentral = central && !Is(Metadata(item, "IsImplicitlyDefined"), "true") && pins.Contains(id);
                string[] asked = own.Length > 0 || !takesCentral ? [own] : [.. pins[id]];
                return asked.Select(version => (id, version));
            })
            .ToLookup(reference => reference.id, reference => reference.version, StringComparer.OrdinalIgnoreCase);

        var ios = platform == "ios";
        var output = Value("OutputType") ?? "";
        return new(project, Value("TargetFramework") ?? "", Value("TargetFrameworkVersion"), platform, multiTargeted,
            // MSBuild compares the output type without regard to letter case. The Android SDK can report Library for an
            // app, which it marks with AndroidApplication.
            Is(output, "Exe") || Is(output, "WinExe") || Is(Value("AndroidApplication") ?? "", "true"),
            Value("SupportedOSPlatformVersion"), Value("OahuVersion"), Value("ApplicationId"),
            !Is(Value(ios ? "OahuSwift" : "OahuKotlin") ?? "", "false"),
            central, Value("DirectoryPackagesPropsPath"),
            [.. Items("ProjectReference").Select(item => new Reference(Metadata(item, "FullPath"), Is(Metadata(item, "OahuPreview"), "true"), !Is(Metadata(item, "ReferenceOutputAssembly"), "false")))],
            [.. Items(ios ? "OahuSwiftPackage" : "OahuGradleModule").Select(item => new NativeModule(Path.TrimEndingDirectorySeparator(Metadata(item, "FullPath")), ios ? null : Metadata(item, "Package")))],
            packages, pins)
        {
            ModuleSettings = [.. (ios ? SwiftSettings : KotlinSettings).Split(',').Where(name => Value(name) is not null)],
        };
    }
}
