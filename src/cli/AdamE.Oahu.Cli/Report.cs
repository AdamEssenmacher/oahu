using System.Text.Json;

namespace AdamE.Oahu.Cli;

/// <summary>
/// One thing a command found wrong: its ID, whether it is an error or a warning, the message, and where they apply the
/// project and target framework it is about and a page that explains it.
/// </summary>
internal sealed record Diagnostic(string Code, string Severity, string Message, string? Path, string? TargetFramework, string Docs);

/// <summary>
/// What one run of the tool has to say: the lines a person reads, the data a script reads, and the diagnostics. It is
/// printed once, when the command has finished, as text or as one JSON document.
/// </summary>
internal sealed class Report
{
    /// <summary>The tool failed in a way no other ID covers, such as a file it could not write.</summary>
    internal const string Failed = "OAHUCLI001";

    /// <summary>MSBuild could not evaluate a project.</summary>
    internal const string Evaluation = "OAHUCLI002";

    /// <summary>The command line is wrong, or it selects no project or more than one.</summary>
    internal const string Usage = "OAHUCLI003";

    /// <summary>The app supports an operating system version older than Oahu does.</summary>
    internal const string MinimumVersion = "OAHUCLI004";

    /// <summary>The app already uses another Oahu version than the tool's.</summary>
    internal const string OahuVersion = "OAHUCLI005";

    /// <summary>A file or a setting the app already has is in the way of what the tool would write.</summary>
    internal const string Conflict = "OAHUCLI006";

    /// <summary>The app targets a .NET version older than the one the Oahu packages are built for.</summary>
    internal const string Framework = "OAHUCLI007";

    private const string Guide = "https://github.com/AdamEssenmacher/oahu/blob/main/docs/cli.md#diagnostics";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly List<Diagnostic> _diagnostics = [];

    /// <summary>The project, solution or folder the command was pointed at, as an absolute path.</summary>
    public string? Project { get; set; }

    /// <summary>The command's results by name, for the JSON document.</summary>
    public Dictionary<string, object> Data { get; } = [];

    /// <summary>The command's results as lines of text.</summary>
    public List<string> Lines { get; } = [];

    /// <summary>Whether any error was reported.</summary>
    public bool HasErrors => _diagnostics.Any(d => d.Severity == "error");

    /// <summary>Reports an error: the command fails.</summary>
    public void Error(string code, string message, string? path = null, string? framework = null) =>
        _diagnostics.Add(new(code, "error", message, path, framework, Guide));

    /// <summary>Reports a warning: the command still succeeds.</summary>
    public void Warn(string code, string message, string? path = null, string? framework = null) =>
        _diagnostics.Add(new(code, "warning", message, path, framework, Guide));

    /// <summary>
    /// Prints the report. As JSON it is one document on standard output, whatever happened. As text the lines go to
    /// standard output and the diagnostics to standard error.
    /// </summary>
    public void Print(string command, bool json)
    {
        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                command,
                Project,
                outcome = HasErrors ? "failed" : _diagnostics.Count > 0 ? "warning" : "ok",
                Data,
                diagnostics = _diagnostics,
            }, Json));
            return;
        }

        foreach (var line in Lines)
            Console.Out.WriteLine(line);
        foreach (var diagnostic in _diagnostics)
        {
            var where = diagnostic.Path is null ? "" : diagnostic.Path + ": ";
            Console.Error.WriteLine($"{where}{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
        }
    }
}
