using System.Reflection;

namespace AdamE.Oahu.Cli;

/// <summary>A mistake in the command line, or a selection that names no project or more than one: exit code 2.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>
/// An option of a command: its name, the placeholder of its value or null when it takes none, what it does, whether
/// the command needs it, and the one platform it applies to, if it applies to one only.
/// </summary>
internal sealed record Option(string Name, string? Value, string Description, bool Required = false, string? Platform = null);

/// <summary>A command: its name, what it does, an example of its arguments, its options and the code that runs it.</summary>
internal sealed record Command(string Name, string Description, string Example, Option[] Options, Action<Arguments, Report> Run)
{
    /// <summary>The command's help: its usage line, one line for each option, and an example.</summary>
    public string Help()
    {
        var usage = string.Join(" ", Options.Select(o =>
        {
            var text = o.Value is null ? o.Name : $"{o.Name} {o.Value}";
            return o.Required ? text : $"[{text}]";
        }));
        var width = Options.Max(o => o.Name.Length);
        var lines = Options.Select(o => $"  {o.Name.PadRight(width)}  {o.Description}");
        return string.Join("\n", [Description, "", $"Usage: oahu {Name} {usage} [--json]", "", .. lines, "", $"Example: oahu {Name} {Example}"]);
    }
}

/// <summary>The options a command line gave, by name. An option without a value has an empty one.</summary>
internal sealed class Arguments(Dictionary<string, string> values)
{
    /// <summary>The value given for an option, or null when the command line does not have the option.</summary>
    public string? this[string name] => values.GetValueOrDefault(name);

    /// <summary>Whether the command line has the option.</summary>
    public bool Has(string name) => values.ContainsKey(name);

    /// <summary>Reads a command's arguments, and refuses what the command does not define.</summary>
    public static Arguments Parse(Command command, string[] arguments)
    {
        var values = new Dictionary<string, string>();
        for (var i = 0; i < arguments.Length; i++)
        {
            var name = arguments[i];
            var option = command.Options.FirstOrDefault(o => o.Name == name)
                ?? throw new UsageException($"Unexpected argument '{name}'. Run oahu {command.Name} --help.");
            var value = "";
            if (option.Value is not null)
            {
                if (++i == arguments.Length || arguments[i].StartsWith('-') || string.IsNullOrWhiteSpace(arguments[i]))
                    throw new UsageException($"{name} needs a value: {name} {option.Value}.");
                value = arguments[i];
            }

            if (!values.TryAdd(name, value))
                throw new UsageException($"{name} is given more than once.");
        }

        if (values.TryGetValue("--platform", out var platform) && !Program.Platforms.Contains(platform))
            throw new UsageException($"Choose --platform {string.Join(" or ", Program.Platforms)}.");
        foreach (var option in command.Options)
        {
            if (option.Required && !values.ContainsKey(option.Name))
                throw new UsageException($"{command.Name} needs {option.Name} {option.Value}.");
            if (option.Platform is not null && values.ContainsKey(option.Name) && platform != option.Platform)
                throw new UsageException($"{option.Name} applies to --platform {option.Platform} only.");
        }

        return new(values);
    }
}

/// <summary>The <c>oahu</c> command-line tool.</summary>
internal static class Program
{
    /// <summary>The platforms an app can be set up for, as <c>--platform</c> names them.</summary>
    internal static readonly string[] Platforms = ["ios", "android"];

    private static readonly Command[] Commands =
    [
        new("init", "Sets up Oahu in one existing iOS or Android app.", "--project MyApp.iOS --platform ios --dry-run",
            [
                new("--platform", "ios|android", "The platform of the app to set up.", Required: true),
                new("--project", "<path>", "The app's project, or a solution or folder that holds it. Default: the current folder."),
                new("--framework", "<tfm>", "The target framework to read, when the project has several for the platform."),
                new("--contracts", "<project>", "The project of the contracts. Default: <App>.Contracts beside the app, if there."),
                new("--shared", "<project>", "The project of the shared code. Default: <App>.Shared beside the app, if there."),
                new("--previews", "<project>", "The project of the preview fixtures. Default: <App>.Previews beside the app, if there."),
                new("--kotlin-package", "<name>", "The Kotlin package of the screens. Default: the application ID.", Platform: "android"),
                new("--dry-run", null, "Lists the changes and writes nothing."),
            ],
            Initialization.Run),
    ];

    /// <summary>
    /// The tool's version. It is also the version of the Oahu packages the tool sets an app up with: the tool is
    /// packed with them, under the same version.
    /// </summary>
    internal static string Version { get; } = typeof(Program).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Runs one command. Returns 0 when it succeeded, 1 when it failed and 2 when the command line is wrong.</summary>
    public static int Main(string[] args)
    {
        var json = args.Contains("--json");
        args = [.. args.Where(a => a != "--json")];
        var report = new Report();
        var name = "help";
        int exit;
        try
        {
            if (args is ["--version"])
            {
                name = "version";
                report.Data["version"] = Version;
                report.Lines.Add(Version);
            }
            else if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                Show(report, args.Length > 1 ? Find(args[1]).Help() : Overview());
            }
            else
            {
                // A word that is no command is still what was asked for, and the report says so.
                name = args[0];
                var command = Find(args[0]);
                if (args.Any(a => a is "--help" or "-h"))
                {
                    Show(report, command.Help());
                }
                else
                {
                    var arguments = Arguments.Parse(command, args[1..]);
                    report.Project = Path.GetFullPath(arguments["--project"] ?? ".");
                    command.Run(arguments, report);
                }
            }

            exit = report.HasErrors ? 1 : 0;
        }
        catch (UsageException e)
        {
            report.Error(Report.Usage, e.Message);
            exit = 2;
        }
        catch (Exception e)
        {
            report.Error(Report.Failed, e.Message);
            exit = 1;
        }

        report.Print(name, json);
        return exit;
    }

    private static Command Find(string name) => Commands.FirstOrDefault(c => c.Name == name)
        ?? throw new UsageException($"Unknown command '{name}'. Run oahu --help.");

    private static void Show(Report report, string help)
    {
        report.Data["help"] = help;
        report.Lines.Add(help);
    }

    private static string Overview()
    {
        var commands = Commands.Select(c => $"  {c.Name,-10} {c.Description}");
        return string.Join("\n",
        [
            "Usage: oahu <command> [options]",
            "",
            .. commands,
            "",
            "  --version  Prints the tool's version, which is the Oahu version it sets an app up with.",
            "  --help     Shows this help. oahu <command> --help describes one command.",
            "  --json     Prints one JSON document in place of text.",
        ]);
    }
}
