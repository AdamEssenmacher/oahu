using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AdamE.Oahu.Cli;

/// <summary>A reason <c>init</c> cannot set the app up as it stands: the diagnostic's ID and its message.</summary>
internal sealed class SetupException(string code, string message) : Exception(message)
{
    /// <summary>The diagnostic's ID.</summary>
    public string Code => code;
}

/// <summary>A file <c>init</c> writes: its absolute path, its new content, and whether it is made executable.</summary>
internal sealed record FileChange(string Path, byte[] Content, bool Executable)
{
    /// <summary><c>update</c> for a file that is there and <c>create</c> for one that is not.</summary>
    public string Change { get; } = File.Exists(Path) ? "update" : "create";
}

/// <summary>
/// The <c>init</c> command: sets up Oahu in one existing iOS or Android app.
/// </summary>
/// <remarks>
/// <para>
/// It writes what an app made from a template has: the references to the Oahu packages and to the app's contracts,
/// shared code and preview fixtures, as one item group at the end of the project file, and a starter native module
/// for the screens when the app declares none. Everything it writes belongs to the app from then on. It keeps no
/// record of its own: what is already set up is read from the project, so a second run adds only what is missing.
/// </para>
/// <para>
/// The Oahu version is the tool's own (<see cref="Program.Version"/>). An app that already uses another version is
/// refused, because the starter files are the ones tested with this version.
/// </para>
/// <para>
/// The item group is read in every configuration and, in a project of several target frameworks, by each framework
/// its condition lets through. So the app is checked in Release as in Debug, what init reads to decide what to write
/// has to be the same in both, and the condition lets through only the framework that was checked.
/// </para>
/// <para>
/// The whole change is planned before any file is written, and an app that cannot be set up as it stands has nothing
/// written. A failure while writing, such as a full disk, leaves the files written before it. The starter files are
/// written before the project file, so such a run leaves a project that still evaluates as before, and running it
/// again finishes the job.
/// </para>
/// </remarks>
internal sealed partial class Initialization
{
    // The Oahu packages of this version have assets for this .NET version alone, which a later .NET reads too.
    private const int NetVersion = 11;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The app in Debug, which decides what is written, and in Release, which has to agree.
    private readonly Host _host;
    private readonly Host _release;
    private readonly Arguments _arguments;
    private readonly List<XElement> _references = [];
    private readonly List<XElement> _packages = [];
    private readonly List<XElement> _pins = [];
    private readonly List<FileChange> _changes = [];
    private readonly List<string> _next = [];
    private XElement? _module;

    private Initialization(Host host, Host release, Arguments arguments)
    {
        _host = host;
        _release = release;
        _arguments = arguments;
    }

    private bool Ios => _host.Platform == "ios";

    /// <summary>Runs the command: selects the one app, plans the change and, unless it is a dry run, writes it.</summary>
    public static void Run(Arguments arguments, Report report)
    {
        var hosts = Hosts.Select(arguments, report).Where(host => host.Application).ToList();
        if (report.HasErrors)
            return;
        if (hosts.Count == 0)
            throw new UsageException($"No {(arguments["--platform"] == "ios" ? "iOS" : "Android")} app is at {report.Project}. Name the app's project with --project.");
        if (hosts.Count > 1)
        {
            throw new UsageException("More than one app matches: " +
                string.Join(", ", hosts.Select(host => $"{Path.GetFileName(host.Project)} ({host.Framework})")) + ". Choose one with --project and --framework.");
        }

        report.Project = hosts[0].Project;
        Host release;
        try
        {
            release = Hosts.In(hosts[0], "Release");
        }
        catch (InvalidDataException e)
        {
            report.Error(Report.Evaluation, e.Message, hosts[0].Project, hosts[0].Framework);
            return;
        }

        var setup = new Initialization(hosts[0], release, arguments);
        try
        {
            setup.Plan();
        }
        catch (Exception e) when (e is SetupException or InvalidDataException or DecoderFallbackException)
        {
            var message = e is DecoderFallbackException ? "A file init would change is not UTF-8 text. " + e.Message : e.Message;
            report.Error((e as SetupException)?.Code ?? Report.Conflict, message, setup._host.Project, setup._host.Framework);
            return;
        }

        var dryRun = arguments.Has("--dry-run");
        if (!dryRun)
            setup.Write();
        report.Data["init"] = new
        {
            dryRun,
            version = Program.Version,
            changes = setup._changes.Select(change => new { change.Path, change.Change }),
            nextSteps = setup._next,
        };
        report.Lines.Add($"{setup._host.Project} ({setup._host.Framework}), Oahu {Program.Version}");
        if (setup._changes.Count == 0)
        {
            report.Lines.Add("Oahu is already set up. Nothing to change.");
            return;
        }

        report.Lines.Add(dryRun ? "Dry run. These files would change, and none was written:" : "Changed:");
        report.Lines.AddRange(setup._changes.Select(change => $"  {change.Change}  {change.Path}"));
        report.Lines.Add("Next:");
        report.Lines.AddRange(setup._next.Select(step => "  " + step));
    }

    // Plans every change, or throws for the first thing in the way. Writes nothing.
    private void Plan()
    {
        Check(_host);
        try
        {
            Check(_release);
        }
        catch (SetupException e)
        {
            throw new SetupException(e.Code, "In the Release configuration: " + e.Message);
        }

        if (_host.CentralVersions != _release.CentralVersions || _host.CentralFile != _release.CentralFile)
            throw Differs("use of central package versions");
        if ((_host.OahuVersion is null) != (_release.OahuVersion is null))
            throw Differs("OahuVersion property");
        if (!_host.Modules.SequenceEqual(_release.Modules))
            throw Differs("native module declaration");
        if (_host.Modules.Length > 1)
            throw Conflict($"The app declares {_host.Modules.Length} native modules, and init sets up an app with one.");

        var contracts = Sibling("Contracts");
        var shared = Sibling("Shared");
        var previews = Sibling("Previews");
        var chosen = new[] { contracts, shared, previews }.OfType<string>().ToArray();
        if (chosen.Distinct(StringComparer.OrdinalIgnoreCase).Count() != chosen.Length)
            throw new UsageException("--contracts, --shared and --previews name three different projects.");
        Reference(contracts, preview: false);
        Reference(shared, preview: false);
        Reference(previews, preview: true);

        Package(Ios ? "AdamE.Oahu.iOS" : "AdamE.Oahu.Android", Program.Version, oahu: true);
        Package("AdamE.Oahu.Build", Program.Version, oahu: true);
        if (Ios)
            SwiftPackage();
        else
            GradleModule();

        if (_pins.Count > 0)
        {
            var file = _host.CentralFile is { } path ? Path.GetFullPath(path, _host.Folder) : null;
            if (file is null || !File.Exists(file) || !IsAbove(file, "Directory.Packages.props"))
            {
                throw Conflict("The app manages package versions centrally, and init found no Directory.Packages.props above it to add to. Add these versions where the app keeps its own, then run init again: " +
                    string.Join(", ", _pins.Select(pin => $"{pin.Attribute("Include")!.Value} {pin.Attribute("Version")!.Value}")) + ".");
            }

            Edit(file, _pins, null);
        }

        List<XElement> items = [.. _references, .. _packages];
        if (_module is not null)
            items.Add(_module);
        if (items.Count > 0)
        {
            // In a project of several target frameworks the group must reach only the one that was checked. That is
            // the platform's only framework, named by its platform so that a move to a later .NET keeps the group, or,
            // when several are for the platform, the one chosen.
            Edit(_host.Project, items, !_host.MultiTargeted ? null
                : _host.PlatformShared ? $"'$(TargetFramework)' == '{_host.Framework}'"
                : $"$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == '{_host.Platform}'");
        }

        if (_changes.Count == 0)
            return;
        if (contracts is null && !_host.References.Any(reference => !reference.Preview))
            _next.Add("Reference the project that holds your contracts: run init again with --contracts <project>.");
        _next.Add(Ios
            ? "Write a SwiftUI view for each contract in the Swift package, then build the app with dotnet build."
            : "Write a composable for each contract in the Gradle module, then build the app with dotnet build.");
        _next.Add("Guide: https://github.com/AdamEssenmacher/oahu/blob/main/docs/cli.md#after-init");
    }

    // What the app has to be, in one configuration, for the Oahu packages of the tool's version to work in it.
    private void Check(Host host)
    {
        if (!Version.TryParse(host.NetVersion?.TrimStart('v', 'V'), out var net) || net.Major < NetVersion)
        {
            throw new SetupException(Report.Framework,
                $"Oahu {Program.Version} needs .NET {NetVersion} or later, and the app targets {host.Framework}. Move the app to net{NetVersion}.0-{host.Platform} or later, then run init again.");
        }

        if (!host.Generates)
            throw Conflict($"The app turns native code generation off with {(Ios ? "OahuSwift" : "OahuKotlin")}. Remove that setting, then run init again.");
        if (host.OahuVersion is { } version && !Same(version, Program.Version))
            throw OtherVersion($"Its OahuVersion is {version}");

        // Every Oahu package is released at one version and the platform package brings in the core one, so a
        // reference of the app's own to any of them at another version is a second Oahu version in the app.
        foreach (var (id, asked) in host.Packages.Where(package => IsOahu(package.Key)).OrderBy(package => package.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!Same(asked, Program.Version))
                throw OtherVersion($"It references {id} {(asked.Length > 0 ? asked : "with no version")}");
        }

        foreach (var (id, pin) in host.Pins.Where(central => host.CentralVersions && IsOahu(central.Key)).OrderBy(central => central.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!Same(pin, Program.Version))
                throw OtherVersion($"Its central version of {id} is {pin}");
        }

        var (floor, needed, value) = Ios ? (17, "iOS 17.0", "17.0") : (28, "Android 9 (API 28)", "28");
        if (int.TryParse(host.MinimumVersion?.Split('.')[0], out var major) && major >= floor)
            return;
        // An app that states no minimum gets the SDK's newest version from MSBuild, so "not set" is rare.
        throw new SetupException(Report.MinimumVersion,
            $"Oahu needs {needed} or later, and the app's SupportedOSPlatformVersion is {host.MinimumVersion ?? "not set"}. Set <SupportedOSPlatformVersion>{value}</SupportedOSPlatformVersion> in the project, then run init again.");
    }

    // The project of a role: the one the command line names or, with none named, the one beside the app that follows
    // the naming convention, such as Shop.Contracts beside Shop.iOS. Null when there is neither.
    private string? Sibling(string role)
    {
        var option = "--" + role.ToLowerInvariant();
        var given = _arguments[option];
        var stem = Regex.Replace(_host.Name, @"\.(ios|android)\z", "", RegexOptions.IgnoreCase);
        var path = given is null ? Path.GetFullPath($"../{stem}.{role}/{stem}.{role}.csproj", _host.Folder) : Path.GetFullPath(given);
        if (given is null && !File.Exists(path))
            return null;
        var found = Projects.Find(path);
        if (found.FromSolution)
            throw new UsageException($"{option} takes a project, and {path} is a solution.");
        if (found.Files[0].Equals(_host.Project, StringComparison.OrdinalIgnoreCase))
            throw new UsageException($"{option} takes a project other than the app's own.");
        if (Relative(found.Files[0]).IndexOfAny([';', '*', '?', '$', '%', '@']) >= 0)
            throw new UsageException($"The path from the app to {found.Files[0]} holds a character MSBuild reads as its own syntax. Reference the project by hand.");
        return found.Files[0];
    }

    private void Reference(string? path, bool preview)
    {
        if (path is null)
            return;
        var existing = _host.References.FirstOrDefault(reference => reference.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

        // The preview project is the exception: its reference is for Debug alone.
        if (!preview && (existing is null) == _release.References.Any(reference => reference.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            throw Differs($"reference to {path}");
        if (existing is not null)
        {
            // A preview project runs at build time only: the app must not load its assembly.
            if (existing.Preview != preview || existing.ReferencesAssembly == preview)
            {
                throw Conflict($"The app already references {path}, but not as {(preview ? "the preview project" : "an ordinary project")}. " +
                    (preview ? "Give the reference OahuPreview=\"true\" and ReferenceOutputAssembly=\"false\"" : "Remove OahuPreview and ReferenceOutputAssembly from the reference") + ", then run init again.");
            }

            return;
        }

        var reference = new XElement("ProjectReference", new XAttribute("Include", Relative(path)));
        if (preview)
            reference.Add(new XAttribute("OahuPreview", "true"), new XAttribute("ReferenceOutputAssembly", "false"), new XAttribute("Condition", "'$(Configuration)' == 'Debug'"));
        _references.Add(reference);
    }

    // A package the app needs. One it already references stays as it is: an Oahu package has then been checked to be
    // of the tool's version. With central versions the version goes beside the app's other ones, unless it is there;
    // otherwise it is written on the reference, as $(OahuVersion) when the app has that property, which has been
    // checked too.
    private void Package(string id, string version, bool oahu)
    {
        if (_host.Packages.ContainsKey(id) != _release.Packages.ContainsKey(id))
            throw Differs($"reference to the package {id}");
        if (_host.Packages.ContainsKey(id))
            return;

        var reference = new XElement("PackageReference", new XAttribute("Include", id));
        if (!_host.CentralVersions)
            reference.Add(new XAttribute("Version", oahu && _host.OahuVersion is not null ? "$(OahuVersion)" : version));
        else if (_host.Pins.ContainsKey(id) != _release.Pins.ContainsKey(id))
            throw Differs($"central version of {id}");
        else if (!_host.Pins.ContainsKey(id))
            _pins.Add(new XElement("PackageVersion", new XAttribute("Include", id), new XAttribute("Version", version)));
        if (id == "AdamE.Oahu.Build")
            reference.Add(new XAttribute("PrivateAssets", "all"));
        _packages.Add(reference);
    }

    // A starter file of the native module. It is planned when nothing is at its path, and passed over when the file is
    // already there with the same content, as after a run that stopped part-way. Anything else at the path, or a file
    // where one of its folders goes, is the app's own, and init does not write over it.
    private void Seed(string relative, byte[] content, string declaration, bool executable = false)
    {
        var path = Path.GetFullPath(relative, _host.Folder);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
            return;
        var own = File.Exists(path) || Directory.Exists(path) ? path : null;
        for (var folder = Path.GetDirectoryName(path); own is null && folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
            own = File.Exists(folder) ? folder : null;
        if (own is not null)
            throw Conflict($"{own} is already there, and it is not the starter file init writes at {path}. To use a native module of your own, declare it in the project with {declaration}, then run init again.");
        _changes.Add(new(path, content, executable));
    }

    private void Seed(string relative, string content, string declaration) => Seed(relative, Utf8.GetBytes(content + "\n"), declaration);

    private void Edit(string path, IEnumerable<XElement> items, string? condition)
    {
        if (new FileInfo(path).LinkTarget is not null)
            throw Conflict($"{path} is a symbolic link, and init writes to ordinary files only.");
        _changes.Add(new(path, Utf8.GetBytes(ProjectFile.Add(path, Utf8.GetString(File.ReadAllBytes(path)), items, condition)), Executable: false));
    }

    // Writes the planned files in order, each through a temporary file beside it, so a file is either the old one or
    // the whole new one.
    private void Write()
    {
        foreach (var change in _changes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(change.Path)!);
            var temporary = change.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, change.Content);
                if (!OperatingSystem.IsWindows())
                {
                    if (File.Exists(change.Path))
                        File.SetUnixFileMode(temporary, File.GetUnixFileMode(change.Path));
                    else if (change.Executable)
                        File.SetUnixFileMode(temporary, File.GetUnixFileMode(temporary) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                }

                File.Move(temporary, change.Path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

    private string Relative(string path) => Path.GetRelativePath(_host.Folder, path).Replace('\\', '/');

    // Whether the file is the one of that name in the app's folder or in a folder above it.
    private bool IsAbove(string file, string name)
    {
        for (var folder = new DirectoryInfo(_host.Folder); folder is not null; folder = folder.Parent)
        {
            if (Path.Combine(folder.FullName, name).Equals(file, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    // Whether a version the app asks for is the given one: as text, whatever the case, and also when written as the
    // exact range [version]. Any other range, or a floating version, is another version.
    private static bool Same(string asked, string version)
    {
        asked = asked.Trim();
        if (asked is ['[', .. var exact, ']'])
            asked = exact.Trim();
        return asked.Equals(version, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOahu(string id) =>
        id.Equals("AdamE.Oahu", StringComparison.OrdinalIgnoreCase) || id.StartsWith("AdamE.Oahu.", StringComparison.OrdinalIgnoreCase);

    private static SetupException Conflict(string message) => new(Report.Conflict, message);

    private static SetupException Differs(string what) => Conflict(
        $"The app's {what} is not the same in Debug and Release. init writes one item group that both read, so what it reads to write it has to be the same in both. Make them the same, or add the item group by hand.");

    private static SetupException OtherVersion(string found) => new(Report.OahuVersion,
        $"{found}, and this tool sets an app up with Oahu {Program.Version}: the tool's version is the Oahu version. Use the tool of the app's version, or move the app to {Program.Version} first.");
}
