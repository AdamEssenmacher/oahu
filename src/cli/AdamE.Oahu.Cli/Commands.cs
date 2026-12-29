using AdamE.Oahu.Build;

namespace AdamE.Oahu.Cli;

internal sealed record Option(string Name, string? Value = null, bool Required = false,
    string? Group = null, string? Platform = null, string? Requires = null)
{
    public string Syntax => Value is null ? Name : $"{Name} {Value}";
}

internal sealed record Command(string Name, string Description, string Example, Option[] Parameters,
    Action<Options, Report>? Run, string? Notes = null, Action<string[], Report>? Raw = null)
{
    public void Execute(string[] args, Report report)
    {
        if (Raw is not null)
            Raw(args[1..], report);
        else
        {
            var options = Options.Parse(this, args);
            report.Project = Path.GetFullPath(options.Project ?? ".");
            Run!(options, report);
        }
    }

    public void Validate(Dictionary<string, string> values, List<string> platforms)
    {
        var groups = new HashSet<string>();
        foreach (var option in Parameters)
        {
            if (!values.ContainsKey(option.Name))
            {
                if (option.Required)
                    throw new Usage($"{Name} requires {option.Syntax}.");
                continue;
            }
            if (option.Group is { } group && !groups.Add(group))
                throw new Usage("Choose one of " + string.Join(", ", Parameters.Where(o => o.Group == group).Select(o => o.Name)) + ".");
            if (option.Requires is { } required && !values.ContainsKey(required))
                throw new Usage($"{option.Name} requires {required}.");
            if (option.Platform is { } platform && platforms.Count > 0 && !platforms.Contains(platform))
                throw new Usage($"{option.Name} requires --platform {platform}.");
        }
    }

    public string Help()
    {
        // The generator owns response-file expansion, repeatable arguments and language pairs.
        string syntax = Name == "generate native" ? NativeCommandLine.CliArguments :
            string.Join(" ", Parameters.GroupBy(o => o.Group ?? o.Name).Select(group =>
            {
                var text = string.Join(" | ", group.Select(o => o.Syntax));
                if (group.Key == "fixture")
                    return $"(<id> | {text})";
                return group.First().Required ? text : $"[{text}]";
            }));
        var rules = Parameters.SelectMany(o => new[]
        {
            o.Platform is null ? null : $"{o.Name} applies to {o.Platform}.",
            o.Requires is null ? null : $"{o.Name} requires {o.Requires}."
        }).Append(Notes).OfType<string>();
        return string.Join("\n", new[] { Description, $"Usage: oahu {Name} {syntax} [--json]" }
            .Concat(rules).Append($"Example: oahu {Name} {Example}"));
    }
}

internal static class Commands
{
    internal static readonly string[] Platforms = ["ios", "android"];
    private static readonly Option Project = new("--project", "<project, solution or folder>");
    private static readonly Option Framework = new("--framework", "<tfm>");
    private static readonly Option Platform = new("--platform", string.Join("|", Platforms));
    private static readonly Option Configuration = new("--configuration", "<name>");
    private static readonly Option[] Selection = [Project, Platform, Framework, Configuration];
    private static readonly Option[] Render = [
        Project, Platform with { Value = "<platform> ..." }, Framework, Configuration,
        new("--appearance", "light|dark|both"), new("--device", "<name or UDID>", Platform: "ios"),
        new("--shutdown", Platform: "ios"), new("--no-restore")
    ];

    private static readonly Command[] All = [
        new("doctor", "Check host configuration and prerequisites.", "--platform android", Selection, Doctor.Run),
        new("inspect", "Read evaluated host settings and existing build outputs.", "--project MyApp.slnx", Selection, Inspection.Run),
        new("init", "Configure OAHU integration for one existing application.", "--project MyApp.iOS --platform ios --version <version> --dry-run",
            [Project, Platform with { Required = true }, Framework, new("--version", "<OAHU version>"),
             new("--contracts", "<project>"), new("--shared", "<project>"), new("--previews", "<project>"),
             new("--kotlin-package", "<name>", Platform: "android"), new("--raise-minimum"),
             new("--agent-instructions", Group: "guide"), new("--no-agent-instructions", Group: "guide"), new("--dry-run")],
            Initialization.Run, "Review the dry run before applying changes. Supply --version if the app has no OAHU version pin."),
        new("versions", "Show declared and restored OAHU packages, runtimes and native dependencies.", "--check",
            [.. Selection, new("--check", Group: "mode"), new("--why", "<package|group:artifact>", Group: "mode"),
             new("--align-android", Group: "mode", Platform: "android"), new("--dry-run", Requires: "--align-android")],
            RunVersions),
        new("generate", "Generate native models for one host.", "--platform ios --check",
            [.. Selection, new("--check"), new("--no-restore")], Generation.Run,
            "--check compares without rewriting sources. --no-restore uses existing assets. See also oahu generate native --help."),
        new("generate native", "Generate Swift or Kotlin directly from compiled contract assemblies.",
            "--assembly MyApp.Contracts.dll --swift-out Generated/Swift", [],
            null, "Choose one or both languages. The Swift module defaults to Screens. Use dedicated output directories.",
            Raw: NativeGeneration.Run),
        new("preview list", "List captured preview fixtures and their generated catalogs.", "--platform ios", Selection, PreviewList.Run),
        new("preview run", "Render one Debug fixture or all fixtures.", "--all --appearance both --out previews",
            [new("--all", Group: "fixture"), .. Render, new("--out", "<file.png|directory>")], PreviewRun.Run,
            "Multiple platforms and --appearance both require --all."),
        new("preview gallery", "Build a standalone HTML gallery from fresh renders or a saved batch.", "--from previews",
            [.. Render, new("--out", "<directory|file.html>"), new("--from", "<directory|previews.json>")], PreviewGallery.Run,
            "Use --from with only --out and --json to skip rendering.")
    ];

    private static void RunVersions(Options options, Report report)
    {
        if (options.AlignAndroid)
            AndroidAlignment.Run(options, report);
        else if (options.Why is not null)
            DependencyWhy.Run(options, report);
        else
            Versions.Run(options, report);
    }

    public static Command Find(string name) => All.FirstOrDefault(c => c.Name == name)
        ?? throw new Usage($"Unknown command '{name}'. Run oahu --help.");

    public static string[] Normalize(string[] args)
    {
        int start = args is ["help", ..] ? 1 : 0;
        if (args.Length > start + 1 && !args[start + 1].StartsWith('-') &&
            All.Any(c => c.Name.StartsWith(args[start] + " ", StringComparison.Ordinal)))
            return [.. args[..start], args[start] + " " + args[start + 1], .. args[(start + 2)..]];
        return args;
    }

    public static string Help(string? topic)
    {
        if (topic is null)
            return "Usage: oahu <command> [options]\n" +
                string.Join("\n", All.Select(c => $"  {c.Name,-16} {c.Description}")) +
                "\n  --version    Print tool version\n  --help       Show help";
        var children = All.Where(c => c.Name.StartsWith(topic + " ", StringComparison.Ordinal)).ToArray();
        return children.Length > 0 && !All.Any(c => c.Name == topic)
            ? string.Join("\n\n", children.Select(c => c.Help())) : Find(topic).Help();
    }
}
