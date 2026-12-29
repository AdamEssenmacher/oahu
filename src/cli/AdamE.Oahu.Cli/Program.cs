using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal sealed class Usage(string message) : Exception(message);

internal sealed record Options(string Command, string? Project, string[] Platforms, string? Framework,
    string Configuration, bool Check, bool NoRestore, string? Id, string Appearance, string? Output, string? Device, bool Shutdown, string? From,
    string? Why, bool AlignAndroid, bool DryRun, Dictionary<string, string>? Setup = null)
{
    private static readonly Dictionary<string, string> Commands = new()
    {
        ["preview gallery"] = "Build a standalone HTML gallery from fresh renders or a saved batch.",
        ["preview run"] = "Render one Debug fixture to a PNG or all fixtures to a directory.",
        ["preview list"] = "List captured preview fixtures and their generated catalogs.",
        ["generate native"] = "Generate Swift or Kotlin directly from compiled contract assemblies.",
        ["generate"] = "Generate native models for one host. --check checks sources without rewriting them. --no-restore uses existing assets.",
        ["doctor"] = "Check host configuration and prerequisites. Use --platform ios or android before creating an app.",
        ["versions"] = "Show declared and restored OAHU packages, runtimes and native dependencies.",
        ["init"] = "Configure OAHU integration for one existing host.",
        ["inspect"] = "Read evaluated host settings and existing build outputs.",
    };

    public static string Help(string? command = null)
    {
        if (command is null)
            return "Usage: oahu <command> [options]\n" +
                string.Join("\n", Commands.Select(pair => $"  {pair.Key,-16} {pair.Value}")) +
                "\n  --version    Print tool version\n  --help       Show help";
        if (command == "preview")
            return string.Join("\n", Commands.Keys.Where(k => k.StartsWith("preview ", StringComparison.Ordinal)).Select(Help));
        if (!Commands.TryGetValue(command, out var description))
            throw new Usage($"Unknown command '{command}'. Run oahu --help.");
        if (command == "init")
            return $"{description}\nUsage: oahu init --platform ios|android [--project <project, solution or folder>] " +
                "[--framework <tfm>] [--version <OAHU version>] [--contracts <project>] [--shared <project>] " +
                "[--previews <project>] [--kotlin-package <name>] [--raise-minimum] [--agent-instructions | --no-agent-instructions] [--dry-run] [--json]";
        if (command == "generate native")
            return description + "\nUsage: oahu generate native --assembly <dll>... [--reference <dll>...] [--previews <capture.json>...]" +
                "\n       [--swift-out <directory> [--swift-module <name>]] [--kotlin-out <directory> --kotlin-package <name> [--kotlin-previews-out <directory>]]" +
                "\n       [--check] [@file.rsp] [--json]\nChoose one or both languages. The Swift module defaults to Screens. Use dedicated output directories.";
        string usage = command == "preview run" ? "preview run (<id> | --all)" : command;
        bool gallery = command == "preview gallery";
        string output = gallery ? "directory|file.html" : "file.png|directory";
        return $"{description}\nUsage: oahu {usage} [--project <project, solution or folder>] " +
            (command == "preview run" || gallery ? "[--platform <platform> ...] " : "[--platform <platform>] ") +
            "[--framework <tfm>] [--configuration <name>] [--json]" +
            (command == "preview run" || gallery ? $" [--out <{output}>] [--appearance light|dark|both] [--device <name or UDID>] [--shutdown] [--no-restore]" : "") +
            (gallery ? "\n       oahu preview gallery --from <directory|previews.json> [--out <directory|file.html>] [--json]" : "") +
            (command == "versions" ? " [--check | --why <package|group:artifact> | --align-android [--dry-run]]" : "") +
            (command == "generate" ? " [--check] [--no-restore]\nSee also oahu generate native --help." : "");
    }

    public static Options Parse(string[] args)
    {
        var command = args[0];
        if (!Commands.ContainsKey(command))
            throw new Usage($"Unknown command '{command}'. Run oahu --help.");
        bool gallery = command == "preview gallery";
        bool init = command == "init";
        bool run = command == "preview run";
        bool render = gallery || run;
        bool batch = gallery || run && args.TakeWhile(a => a != "--").Contains("--all");
        string? id = null;
        var platforms = new List<string>();
        var values = new Dictionary<string, string>();
        for (int i = 1; i < args.Length; i++)
        {
            var key = args[i];
            if (run && id is null && (!key.StartsWith('-') || key == "--"))
            {
                if (key == "--" && ++i == args.Length)
                    throw new Usage("Expected a preview ID after --.");
                id = args[i];
                continue;
            }
            if (values.ContainsKey(key))
                throw new Usage($"Repeated option {key}.");
            if (key == "--json" || (init && key is "--raise-minimum" or "--dry-run" or "--agent-instructions" or "--no-agent-instructions") || (command == "versions" && key is "--check" or "--align-android" or "--dry-run") || (run && key == "--all") ||
                (render && key is "--shutdown" or "--no-restore") || (command == "generate" && key is "--check" or "--no-restore"))
                values.Add(key, "");
            else if ((init && key is "--version" or "--contracts" or "--shared" or "--previews" or "--kotlin-package") ||
                     (command == "versions" && key == "--why") || (gallery && key == "--from") || (render && key is "--appearance" or "--out" or "--device") ||
                     key is "--project" or "--platform" or "--framework" or "--configuration")
            {
                if (++i == args.Length || args[i].StartsWith('-') || string.IsNullOrWhiteSpace(args[i]))
                    throw new Usage($"{key} requires a value.");
                if (key == "--why" && !Regex.IsMatch(args[i], @"\A[A-Za-z0-9_][A-Za-z0-9_.-]*(?::[A-Za-z0-9_][A-Za-z0-9_.-]*)?\z"))
                    throw new Usage("Expected a NuGet package ID or Maven group:artifact.");
                if (key is not ("--contracts" or "--shared" or "--previews" or "--version" or "--project" or "--out" or "--device" or "--from" or "--why") && !Regex.IsMatch(args[i], @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z"))
                    throw new Usage($"Invalid value for {key}: {args[i]}.");
                values.Add(key, args[i]);
                if (key == "--platform")
                {
                    platforms.Add(args[i].ToLowerInvariant());
                    // Keep a positional ID after --platform unambiguous for single renders.
                    if (batch)
                    {
                        while (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                            platforms.Add(args[++i].ToLowerInvariant());
                        if (platforms.Distinct().Count() != platforms.Count)
                            throw new Usage("Choose each platform once.");
                    }
                }
            }
            else
                throw new Usage($"Unexpected argument '{key}'. Run oahu {command} --help.");
        }
        bool align = values.ContainsKey("--align-android");
        bool dryRun = values.ContainsKey("--dry-run");
        if (values.Keys.Count(k => k is "--check" or "--why" or "--align-android") > 1)
            throw new Usage("Choose one of --check, --why or --align-android.");
        if (init && (platforms.Count != 1 || platforms[0] is not ("ios" or "android")))
            throw new Usage("Choose one explicit --platform ios or android for init.");
        if (values.ContainsKey("--agent-instructions") && values.ContainsKey("--no-agent-instructions"))
            throw new Usage("Choose either --agent-instructions or --no-agent-instructions.");
        if (init && values.ContainsKey("--configuration"))
            throw new Usage("init configures the selected target for every build configuration.");
        if (dryRun && !align && !init)
            throw new Usage("--dry-run requires --align-android.");
        if (align && platforms.Any(p => p != "android"))
            throw new Usage("--align-android requires an Android host.");
        if (values.ContainsKey("--from") && values.Keys.Any(k => k is not ("--from" or "--out" or "--json")))
            throw new Usage("--from reads a saved batch. Only --out and --json can be combined with it.");
        if (run && (batch ? id is not null : string.IsNullOrWhiteSpace(id)))
            throw new Usage("Supply either one fixture ID from oahu preview list or --all.");
        var appearance = values.GetValueOrDefault("--appearance", "light");
        if (appearance is not ("dark" or "light") && !(batch && appearance == "both"))
            throw new Usage("Choose --appearance light or dark. Batch renders also accept both.");
        if (render && !values.GetValueOrDefault("--configuration", "Debug").Equals("Debug", StringComparison.OrdinalIgnoreCase))
            throw new Usage("Native preview catalogs require Debug.");
        var output = values.GetValueOrDefault("--out");
        if (run && output is not null)
        {
            bool png = output.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            if (batch && (png || File.Exists(output)))
                throw new Usage("--all requires an output directory.");
            if (!batch && !png)
                throw new Usage("--out requires a PNG path.");
        }
        return new(command, values.GetValueOrDefault("--project"), platforms.ToArray(),
            values.GetValueOrDefault("--framework"), render ? "Debug" : values.GetValueOrDefault("--configuration", "Debug"),
            values.ContainsKey("--check"), values.ContainsKey("--no-restore"), id, appearance, output,
            values.GetValueOrDefault("--device"), values.ContainsKey("--shutdown"), values.GetValueOrDefault("--from"),
            values.GetValueOrDefault("--why"), align, dryRun, init ? values : null);
    }
}

internal static class Program
{
    private static string Version => typeof(Program).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public static int Main(string[] args)
    {
        if (args is ["--", ..])
            args = args[1..];
        if (args is ["preview", var action, ..] && !action.StartsWith('-'))
            args = ["preview " + action, .. args[2..]];
        if (args is ["help", "preview", var sub, ..] && !sub.StartsWith('-'))
            args = ["help", "preview " + sub, .. args[3..]];
        if (args is ["generate", "native", ..])
            args = ["generate native", .. args[2..]];
        if (args is ["help", "generate", "native", ..])
            args = ["help", "generate native", .. args[3..]];
        bool json = args.Contains("--json");
        var report = new Report();
        var command = args.FirstOrDefault() ?? "help";
        int exit;
        try
        {
            if (args is ["--version"] or ["--version", "--json"])
                report.Show("version", Version);
            else if (args.Length == 0 || args is ["help", ..] or ["--help", ..] or ["-h", ..] ||
                     args.Skip(1).TakeWhile(a => a != "--").Any(a => a is "-h" or "--help"))
            {
                var topic = command == "help" ? args.Skip(1).FirstOrDefault(a => !a.StartsWith('-')) :
                    command.StartsWith('-') ? null : command;
                report.Show("help", Options.Help(topic));
            }
            else if (command == "generate native")
                NativeGeneration.Run(args[1..], report);
            else
            {
                var options = Options.Parse(args);
                report.Project = Path.GetFullPath(options.Project ?? ".");
                switch (options.Command)
                {
                    case "preview gallery": PreviewGallery.Run(options, report); break;
                    case "preview run": PreviewRun.Run(options, report); break;
                    case "preview list": PreviewList.Run(options, report); break;
                    case "versions" when options.AlignAndroid: AndroidAlignment.Run(options, report); break;
                    case "versions" when options.Why is not null: DependencyWhy.Run(options, report); break;
                    case "versions": Versions.Run(options, report); break;
                    case "init": Initialization.Run(options, report); break;
                    case "inspect": Inspection.Run(options, report); break;
                    case "doctor": Doctor.Run(options, report); break;
                    case "generate": Generation.Run(options, report); break;
                    default: throw new Usage("Run oahu --help.");
                }
            }
            exit = report.Failed ? 1 : 0;
        }
        catch (Usage error)
        {
            report.Error("OAHUCLI022", error.Message, fix: "dotnet tool run oahu -- --help");
            exit = 2;
        }
        catch (Exception error)
        {
            report.Error("OAHUCLI001", error.Message);
            exit = 1;
        }
        report.Print(command, json);
        return exit;
    }
}

internal sealed record Diagnostic(string Code, string Severity, string Message, string? Path,
    string? TargetFramework, string? Fix, string? Docs);

internal sealed class Report
{
    public string? Project { get; set; }
    public Dictionary<string, object> Data { get; } = new();
    public List<string> Lines { get; } = [];
    private readonly List<Diagnostic> diagnostics = [];
    public bool Failed => diagnostics.Any(d => d.Severity == "error");

    public void Show(string key, string value)
    {
        Data[key] = value;
        Lines.Add(value);
    }

    public void Error(string code, string message, string? path = null, string? framework = null,
        string? fix = null, string? docs = null) =>
        diagnostics.Add(new(code, "error", message, path, framework, fix, docs ?? Guidance.Documentation(code)));

    public void Warn(string code, string message, string? path = null, string? framework = null,
        string? fix = null, string? docs = null) =>
        diagnostics.Add(new(code, "warning", message, path, framework, fix, docs ?? Guidance.Documentation(code)));

    public void Print(string command, bool json)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                command,
                Project,
                outcome = Failed ? "failed" : diagnostics.Count > 0 ? "warning" : "ok",
                Data,
                diagnostics
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
            return;
        }
        foreach (var line in Lines)
            Console.WriteLine(line);
        foreach (var d in diagnostics)
        {
            var where = d.Path is null ? "" : $"{d.Path} ";
            Console.Error.WriteLine($"{where}{d.Severity} {d.Code}: {d.Message}");
            if (d.Fix is not null)
                Console.Error.WriteLine($"  Try: {d.Fix}");
            if (d.Docs is not null)
                Console.Error.WriteLine($"  See: {d.Docs}");
        }
    }
}
