using System.Text;
using System.Text.RegularExpressions;
using AdamE.Oahu.Build;

namespace AdamE.Oahu.Cli;

internal static class Generation
{
    // The build package owns the folders, file comparisons and the definition of "current".
    private static readonly Regex Difference = new(@"^\s*(?:swift|kotlin|kotlinpreviews): (missing|changed|stale) (.+)$");
    private static readonly Regex Diagnostic = new(@"\b(error|warning) ([A-Z]+\d+)\s*:\s*(.+)$");

    public static void Run(Options options, Report report)
    {
        var hosts = Inspection.Select(options, report);
        if (report.Failed)
            return;
        if (hosts.Count != 1)
            throw new Usage("Choose one host with --project, --platform or --framework. Found " +
                string.Join(", ", hosts.Select(h => $"{h.Project} ({h.Framework})")) + ".");
        var host = hosts.Single();
        report.Project = host.Project;
        if (!host.Enabled || host.Modules.Length != 1)
        {
            report.Error("OAHUCLI004", "Enable native generation and configure one OahuGradleModule or OahuSwiftPackage.",
                host.Project, host.Framework);
            return;
        }

        var target = options.Check ? "OahuCheckNative" : "OahuGenerateNative";
        List<string> args = ["build", host.Project, "-f", host.Framework, "-c", host.Configuration,
            "-t:" + target, "-p:OahuReportNativeChanges=true", "-tl:off", "--nologo"];
        if (options.NoRestore)
            args.Add("--no-restore");
        var result = Tools.Run(host.DirectoryName, 600, "dotnet", args.ToArray());
        var files = new List<NativeChange>();
        var reported = new List<NativeChange>();
        int? expected = null;
        bool invalid = false;
        bool stale = false;
        bool foundError = false;
        string generate = $"dotnet build {Inspection.Quote(host.Project)} -f {host.Framework} -c {host.Configuration} -t:OahuGenerateNative";
        foreach (var line in result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Distinct(StringComparer.Ordinal))
        {
            if (line.StartsWith("oahu-change-v1 ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ');
                if (expected.HasValue)
                    invalid = true;
                else if (parts is [_, "end", var count] && int.TryParse(count, out int total))
                    expected = total;
                else if (parts is [_, "create" or "update" or "remove", var encoded] &&
                         DecodePath(encoded) is { } path)
                    reported.Add(new NativeChange(path, parts[1]));
                else
                    invalid = true;
            }
            else if (options.Check && Difference.Match(line) is { Success: true } diff)
            {
                var change = diff.Groups[1].Value switch
                {
                    "missing" => "create",
                    "changed" => "update",
                    _ => "remove"
                };
                files.Add(new NativeChange(diff.Groups[2].Value, change));
                report.Lines.Add(line);
            }
            else if (Diagnostic.Match(line) is { Success: true } diagnostic)
            {
                string code = diagnostic.Groups[2].Value;
                string? docs = code.StartsWith("OAHU", StringComparison.Ordinal)
                    ? "https://github.com/AdamEssenmacher/oahu/blob/main/docs/diagnostics.md" : null;
                if (diagnostic.Groups[1].Value == "error")
                {
                    foundError = true;
                    stale |= code == "OAHU217";
                    report.Error(code, line, host.Project, host.Framework, code == "OAHU217" ? generate : null, docs);
                }
                else
                    report.Warn(code, line, host.Project, host.Framework, docs: docs);
            }
        }

        bool success = result.ExitCode == 0 && !foundError;
        if (!success && !foundError)
            report.Error("OAHUCLI017", result.Text.Length > 0 ? result.Text : $"dotnet build exited {result.ExitCode}.",
                host.Project, host.Framework);
        bool complete = !invalid && expected == reported.Count;
        if (success && !options.Check && complete)
            foreach (var file in reported)
                report.Lines.Add($"{file.Change} {NativeDiagnostic.OneLine(file.Path)}");
        report.Data["generation"] = new
        {
            host.Platform,
            host.Framework,
            host.Configuration,
            target,
            options.Check,
            current = success ? true : stale ? false : (bool?)null,
            // A pre-report build still describes check differences, but cannot confirm writes.
            files = !success && !stale ? null : complete ? reported : options.Check ? files : null
        };
        if (success)
            report.Lines.Add($"{host.Project} ({host.Framework}): " +
                (options.Check ? "native sources are current." : $"generated native sources in {host.Modules.Single().Generated}."));
    }

    private static string? DecodePath(string encoded)
    {
        var bytes = new byte[encoded.Length];
        if (!Convert.TryFromBase64String(encoded, bytes, out var length))
            return null;
        var path = Encoding.UTF8.GetString(bytes, 0, length);
        return Path.IsPathFullyQualified(path) ? path : null;
    }
}
