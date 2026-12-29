using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal sealed class Usage(string message) : Exception(message);

internal sealed record Options(string Command, string? Project, string[] Platforms, string? Framework,
    string Configuration, bool Check, bool NoRestore, string? Id, string Appearance, string? Output, string? Device, bool Shutdown, string? From,
    string? Why, bool AlignAndroid, bool DryRun, Dictionary<string, string>? Setup = null)
{
    public static Options Parse(Command definition, string[] args)
    {
        var command = definition.Name;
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
            var option = definition.Parameters.FirstOrDefault(o => o.Name == key);
            if (option is null && key != "--json")
                throw new Usage($"Unexpected argument '{key}'. Run oahu {command} --help.");
            if (option?.Value is null)
                values.Add(key, "");
            else
            {
                if (++i == args.Length || args[i].StartsWith('-') || string.IsNullOrWhiteSpace(args[i]))
                    throw new Usage($"{key} requires a value.");
                if (key == "--why" && !Regex.IsMatch(args[i], @"\A[A-Za-z0-9_][A-Za-z0-9_.-]*(?::[A-Za-z0-9_][A-Za-z0-9_.-]*)?\z"))
                    throw new Usage("Expected a NuGet package ID or Maven group:artifact.");
                if (key is "--configuration" or "--framework" or "--kotlin-package" or "--appearance" or "--platform" && !Regex.IsMatch(args[i], @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z"))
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
        }
        definition.Validate(values, platforms);
        bool align = values.ContainsKey("--align-android");
        bool dryRun = values.ContainsKey("--dry-run");
        if (platforms.Any(p => !Commands.Platforms.Contains(p)))
            throw new Usage($"Choose --platform {string.Join(" or ", Commands.Platforms)}.");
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
        args = Commands.Normalize(args);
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
                report.Show("help", Commands.Help(topic));
            }
            else
            {
                Commands.Find(command).Execute(args, report);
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
