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
/// It writes what an app set up by hand from the guides has: the references to the Oahu packages and to the app's contracts,
/// shared code and preview fixtures, as one item group at the end of the project file, and a starter native module
/// for the screens when the app declares none. Everything it writes belongs to the app from then on. It keeps no
/// record of its own: what is already set up is read from the project, so a second run adds only what is missing.
/// </para>
/// <para>
/// The Oahu version is the tool's own (<see cref="Program.Version"/>). An app that already uses another version is
/// refused, because the starter files are the ones tested with this version.
/// </para>
/// <para>
/// The app is read once: as MSBuild evaluates it in Debug for the one target framework chosen, as
/// <c>dotnet add package</c> reads a project. In a project of several target frameworks, the item group's condition
/// lets through only what was read. What the project keeps under a condition that this evaluation does not meet, such
/// as a reference for Release alone, is not read, and bringing it in line is left to the app.
/// </para>
/// <para>
/// The whole change is planned before any file is written, and an app that cannot be set up as it stands has nothing
/// written. A failure while writing, such as a full disk, leaves the files written before it, and the report lists
/// them. The starter files are written before the project file, so such a run leaves the project file as it was, and
/// running it again finishes the job. On Android the project is not quite as it was until then: the Android SDK
/// takes the starter's Gradle wrapper, a .jar in the project's folder, for a library of the app.
/// </para>
/// </remarks>
internal sealed partial class Initialization
{
    // The Oahu packages of this version have assets for this .NET version alone, which a later .NET reads too.
    private const int NetVersion = 11;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Host _host;
    private readonly Arguments _arguments;
    private readonly List<XElement> _references = [];
    private readonly List<XElement> _packages = [];
    private readonly List<XElement> _pins = [];
    private readonly List<FileChange> _changes = [];
    private readonly List<string> _next = [];
    private readonly HashSet<string> _starter = new(StringComparer.OrdinalIgnoreCase);
    private XElement? _module;
    private int _written;

    private Initialization(Host host, Arguments arguments)
    {
        _host = host;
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

        var setup = new Initialization(hosts[0], arguments);
        report.Project = setup._host.Project;
        try
        {
            setup.Plan();
        }
        catch (Exception e) when (e is SetupException or InvalidDataException)
        {
            report.Error((e as SetupException)?.Code ?? Report.Conflict, e.Message, setup._host.Project, setup._host.Framework);
            return;
        }

        var dryRun = arguments.Has("--dry-run");
        object Data(IEnumerable<FileChange> changes, IEnumerable<string> next) => new
        {
            dryRun,
            version = Program.Version,
            changes = changes.Select(change => new { change.Path, change.Change }).ToArray(),
            nextSteps = next.ToArray(),
        };
        if (!dryRun)
        {
            try
            {
                setup.Write();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The report names the file and lists what was written, so that a reader, or a script, can tell this
                // run from one that wrote nothing.
                var failed = setup._changes[setup._written].Path;
                report.Data["init"] = Data(setup._changes.Take(setup._written), []);
                report.Error(Report.Failed,
                    $"{failed} could not be written. {e.Message} " +
                    (setup._written == 0 ? "No file was written." : $"The files written before it stay ({setup._written}).") +
                    " Fix the cause, then run init again to finish.",
                    failed, setup._host.Framework);
                if (setup._written > 0)
                {
                    report.Lines.Add("Written before the failure:");
                    report.Lines.AddRange(setup._changes.Take(setup._written).Select(change => $"  {change.Change}  {change.Path}"));
                }

                return;
            }
        }

        report.Data["init"] = Data(setup._changes, setup._next);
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
        Check();

        // A project that an option names has that role alone: the naming convention does not give it another too.
        string[] roles = ["Contracts", "Shared", "Previews"];
        var named = roles.Where(role => _arguments["--" + role.ToLowerInvariant()] is not null).ToDictionary(role => role, role => Sibling(role)!);
        if (named.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != named.Count)
            throw new UsageException("--contracts, --shared and --previews name three different projects.");
        string? Role(string role) => named.TryGetValue(role, out var given) ? given
            : Sibling(role) is { } found && !named.Values.Contains(found, StringComparer.OrdinalIgnoreCase) ? found : null;
        var contracts = Role("Contracts");
        var shared = Role("Shared");
        var previews = Role("Previews");
        Reference(contracts, preview: false);
        Reference(shared, preview: false);
        Reference(previews, preview: true);

        Package(Ios ? "AdamE.Oahu.iOS" : "AdamE.Oahu.Android", Program.Version, oahu: true);
        Package("AdamE.Oahu.Build", Program.Version, oahu: true);

        // Any other Oahu package the app references with no version gets its central version too, or NuGet has none
        // for it.
        foreach (var other in _host.Packages.Where(package => IsOahu(package.Key)))
            Package(other.Key, Program.Version, oahu: true);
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
            // In a project of several target frameworks the group must reach the one that was read and checked, and
            // no other. It names the platform, so that a move to a later .NET keeps the group, only when that is the
            // same thing: every framework was read, no other one is for the platform, whether an app's or a
            // library's, and the framework's own name gives the platform, which is all the condition can read.
            // Otherwise it names the framework.
            var platformIsThisOne = _arguments["--framework"] is null && !_host.SharesPlatform &&
                Regex.IsMatch(_host.Framework, $@"\Anet\d+\.\d+-{_host.Platform}[\d.]*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            Edit(_host.Project, items, !_host.MultiTargeted ? null
                : platformIsThisOne ? $"$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == '{_host.Platform}'"
                : $"'$(TargetFramework)' == '{_host.Framework}'");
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

    // What the app has to be for the Oahu packages of the tool's version to work in it.
    private void Check()
    {
        if (!Version.TryParse(_host.NetVersion?.TrimStart('v', 'V'), out var net) || net.Major < NetVersion)
        {
            throw new SetupException(Report.Framework,
                $"Oahu {Program.Version} needs .NET {NetVersion} or later, and the app targets {_host.Framework}. Move the app to net{NetVersion}.0-{_host.Platform} or later, then run init again.");
        }

        if (!_host.Generates)
            throw Conflict($"The app turns native code generation off with {(Ios ? "OahuSwift" : "OahuKotlin")}. Remove that setting, then run init again.");
        if (_host.OahuVersion is { } version && !Same(version, Program.Version))
            throw OtherVersion($"Its OahuVersion is {version}");

        // Every Oahu package is released at one version and the platform package brings in the core one, so a
        // reference of the app's own to any of them at another version is a second Oahu version in the app. A package
        // referenced twice is checked for each reference, whichever of them a restore would take.
        foreach (var package in _host.Packages.Where(package => IsOahu(package.Key)).OrderBy(package => package.Key, StringComparer.OrdinalIgnoreCase))
        {
            // With central versions, a reference whose version is not there yet gets it with the others.
            if (package.FirstOrDefault(asked => !Same(asked, Program.Version) && !(_host.CentralVersions && asked.Length == 0)) is { } other)
                throw OtherVersion($"It references {package.Key} {(other.Length > 0 ? other : "with no version")}");
        }

        foreach (var central in _host.Pins.Where(central => _host.CentralVersions && IsOahu(central.Key)).OrderBy(central => central.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (central.FirstOrDefault(pin => !Same(pin, Program.Version)) is { } pin)
                throw OtherVersion(pin.Length > 0 ? $"Its central version of {central.Key} is {pin}" : $"Its central version of {central.Key} has no version");
        }

        var (floor, needed, value) = Ios ? (17, "iOS 17.0", "17.0") : (28, "Android 9 (API 28)", "28");
        if (int.TryParse(_host.MinimumVersion?.Split('.')[0], out var major) && major >= floor)
            return;
        // An app that states no minimum gets the SDK's newest version from MSBuild, so "not set" is rare.
        throw new SetupException(Report.MinimumVersion,
            $"Oahu needs {needed} or later, and the app's SupportedOSPlatformVersion is {_host.MinimumVersion ?? "not set"}. Set <SupportedOSPlatformVersion>{value}</SupportedOSPlatformVersion> in the project, then run init again.");
    }

    // The project of a role: the one the command line names or, with none named, the one beside the app that follows
    // the naming convention, such as Shop.Contracts beside Shop.iOS. Null when there is neither.
    private string? Sibling(string role)
    {
        var option = "--" + role.ToLowerInvariant();
        var given = _arguments[option];
        var stem = Regex.Replace(_host.Name, @"\.(ios|android)\z", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var path = given is null ? Path.GetFullPath($"../{stem}.{role}/{stem}.{role}.csproj", _host.Folder) : Path.GetFullPath(given);
        if (given is null && !File.Exists(path))
            return null;
        var found = Projects.Find(path, option);
        if (found.FromSolution)
            throw new UsageException($"{option} takes a project, and {path} is a solution.");
        if (found.Files[0].Equals(_host.Project, StringComparison.OrdinalIgnoreCase))
            throw new UsageException($"{option} takes a project other than the app's own.");
        return found.Files[0];
    }

    private void Reference(string? path, bool preview)
    {
        if (path is null)
            return;
        Reference[] existing = [.. _host.References.Where(reference => reference.Path.Equals(path, StringComparison.OrdinalIgnoreCase))];
        if (existing.Length > 0)
        {
            // A preview project runs at build time only: the app must not load its assembly. A project referenced
            // twice has to be of the right kind in each reference.
            if (existing.Any(reference => reference.Preview != preview || reference.ReferencesAssembly == preview))
            {
                throw Conflict($"The app already references {path}, but not as {(preview ? "the preview project" : "an ordinary project")}. " +
                    (preview ? "Give the reference OahuPreview=\"true\" and ReferenceOutputAssembly=\"false\"" : "Remove OahuPreview and ReferenceOutputAssembly from the reference") + ", then run init again.");
            }

            return;
        }

        // Only a reference that has to be written is refused for its path: one the app wrote by hand, with the
        // characters escaped as MSBuild wants them, was found above.
        if (Relative(path).IndexOfAny([';', '*', '?', '$', '%', '@']) >= 0)
            throw new UsageException($"The path from the app to {path} holds a character MSBuild reads as its own syntax. Reference the project by hand, with each such character written as MSBuild escapes it (@ is %40), then run init again.");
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
        var referenced = _host.Packages.Contains(id);
        var pinned = _host.Pins.Contains(id) || _pins.Any(pin => pin.Attribute("Include")!.Value.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (_host.CentralVersions && !pinned && (!referenced || _host.Packages[id].Any(asked => asked.Length == 0)))
            _pins.Add(new XElement("PackageVersion", new XAttribute("Include", id), new XAttribute("Version", version)));
        if (referenced)
            return;

        var reference = new XElement("PackageReference", new XAttribute("Include", id));
        if (!_host.CentralVersions)
            reference.Add(new XAttribute("Version", oahu && _host.OahuVersion is not null ? "$(OahuVersion)" : version));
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
        _starter.Add(path);

        // A folder of the starter that is already there in another letter case would take the files on a disk that
        // ignores case, while the project names the folder as init spells it, which another disk cannot resolve.
        var disk = Projects.OnDisk(path);
        var tail = path.Length - _host.Folder.Length;
        if (disk.Length == path.Length && !disk[^tail..].Equals(path[^tail..], StringComparison.Ordinal))
        {
            // Only the name that differs is known to be there: what init would write inside it may not be.
            var differs = _host.Folder.Length + disk.AsSpan(_host.Folder.Length).CommonPrefixLength(path.AsSpan(_host.Folder.Length));
            var end = path.IndexOf(Path.DirectorySeparatorChar, differs) is var next and >= 0 ? next : path.Length;
            throw Conflict($"{disk[..end]} is already there, spelled in another letter case than the {path[..end]} init writes. Rename it, or to use a native module of your own declare it in the project with {declaration}, then run init again.");
        }

        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
            return;
        var own = File.Exists(path) || Directory.Exists(path) ? path : null;
        for (var folder = Path.GetDirectoryName(path); own is null && folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
            own = File.Exists(folder) ? folder : null;
        if (own is not null)
            throw Conflict($"{own} is already there, and it is not the starter file init writes at {path}. To use a native module of your own, declare it in the project with {declaration}, then run init again.");
        _changes.Add(new(path, content, executable));
    }

    // The starter is written for the build's defaults. An app that gives the build a setting of its own for the
    // module's name or for where the generated files go has a module in mind that the starter is not.
    private void NoModuleSettings(string declaration)
    {
        if (_host.ModuleSettings is [var setting, ..])
            throw Conflict($"The app sets {setting}, and the starter init writes is for the build's own value of it. Remove the setting, or declare a native module of your own in the project with {declaration}, then run init again.");
    }

    private void Seed(string relative, string content, string declaration) => Seed(relative, Utf8.GetBytes(content + "\n"), declaration);

    private void Edit(string path, IEnumerable<XElement> items, string? condition)
    {
        if (new FileInfo(path).LinkTarget is not null)
            throw Conflict($"{path} is a symbolic link, and init writes to ordinary files only.");

        // The write replaces the file, which a file's own read-only mark stops on Windows alone. It is refused here,
        // before anything is written, so that every system answers the same.
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            throw Conflict($"{path} is read-only, and init does not write over a read-only file. Make it writable, then run init again.");
        string text;
        try
        {
            text = Utf8.GetString(File.ReadAllBytes(path));
        }
        catch (DecoderFallbackException)
        {
            throw Conflict($"{path} is not UTF-8 text, and init edits UTF-8 files only. Save it as UTF-8, or add the settings by hand.");
        }

        _changes.Add(new(path, Utf8.GetBytes(ProjectFile.Add(path, text, items, condition)), Executable: false));
    }

    // Writes the planned files in order, each through a temporary file beside it, so a file is either the old one or
    // the whole new one.
    // Whether a file is one that Write made and a stopped run left behind.
    private static bool IsTemporary(string file) => Regex.IsMatch(Path.GetFileName(file), @"\.[0-9a-f]{32}\.tmp\z", RegexOptions.CultureInvariant);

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
                _written++;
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

    private static SetupException OtherVersion(string found) => new(Report.OahuVersion,
        $"{found}, and this tool sets an app up with Oahu {Program.Version}: the tool's version is the Oahu version. Use the tool of the app's version, or move the app to {Program.Version} first.");
}
