using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal static class Guidance
{
    private const string Docs = "https://github.com/AdamEssenmacher/oahu/blob/main/docs/";
    private static readonly Regex BuildIssue = new(@"\b(error|warning) ([A-Z]+\d+)\s*:\s*(.+)$");

    internal static string? Documentation(string code) => code switch
    {
        "OAHUCLI008" or "OAHUCLI023" or "OAHUCLI024" or "OAHUCLI025" or "OAHUCLI026" or "OAHUCLI027" or "OAHUCLI028"
            => Docs + "previews.md",
        "OAHUCLI004" or "OAHUCLI005" or "OAHUCLI006" or "OAHUCLI017" => Docs + "diagnostics.md",
        "NU1100" or "NU1101" or "NU1102" or "NU1107" or "NU1301" or "NU1605"
            => "https://learn.microsoft.com/nuget/reference/errors-and-warnings/" + code.ToLowerInvariant(),
        _ when code.StartsWith("OAHU", StringComparison.Ordinal) && !code.StartsWith("OAHUCLI", StringComparison.Ordinal)
            => Docs + "diagnostics.md",
        _ => null
    };

    internal static string ForHost(string command, Host host) =>
        $"dotnet tool run oahu {command} --project {Inspection.Quote(host.Project)}" +
        $" --framework {Inspection.Quote(host.Framework)} --configuration {Inspection.Quote(host.Configuration)}";

    internal static string? Adoption(Host host)
    {
        if (!host.Application || !host.Enabled || host.Modules.Length != 0 ||
            host.PackageReferences.Contains("AdamE.Oahu.Build", StringComparer.OrdinalIgnoreCase))
            return null;
        var version = NuGet.Versioning.NuGetVersion.TryParse(host.OahuVersion, out _)
            ? "" : OperatingSystem.IsWindows() ? " --version \"$env:OAHU_VERSION\"" : " --version \"$OAHU_VERSION\"";
        return $"dotnet tool run oahu init --project {Inspection.Quote(host.Project)} --framework {Inspection.Quote(host.Framework)}" +
            $" --platform {host.Platform}{version} --dry-run";
    }

    internal static string Build(Host host) =>
        $"dotnet build {Inspection.Quote(host.Project)} -f {Inspection.Quote(host.Framework)} -c {Inspection.Quote(host.Configuration)}";

    internal static string Why(Host host, string id) =>
        $"{ForHost("versions", host)} --why {Inspection.Quote(id)}";

    internal static string Restore(Host host) =>
        $"dotnet restore {Inspection.Quote(host.Project)} {Inspection.Quote("-p:Configuration=" + host.Configuration)}";

    // Return the error code so callers can distinguish failed validation from a stale check.
    internal static string? BuildLine(Report report, Host host, string line)
    {
        var match = BuildIssue.Match(line);
        if (!match.Success)
            return null;
        string code = match.Groups[2].Value;
        string? advice = code switch
        {
            "NU1100" or "NU1101" or "NU1102" => "Check the requested version, enabled feeds and package source mapping.",
            "NU1301" => "Check connectivity and access to the named package source.",
            "NU1605" => "Compare the direct package pin with the higher version required by the dependency chain.",
            "NU1107" => "Choose a version compatible with both dependency chains and check central package pins.",
            "MSB4057" when line.Contains("Oahu", StringComparison.Ordinal) =>
                "Check that the host references AdamE.Oahu.Build and restore its targets.",
            _ => null
        };
        string? fix = code switch
        {
            "OAHU217" => ForHost("generate", host),
            "NETSDK1004" or "NETSDK1005" or "NETSDK1047" or "MSB4019" => Restore(host),
            "NETSDK1147" => $"dotnet workload restore {Inspection.Quote(host.Project)}",
            "MSB4057" or "OAHU215" => ForHost("doctor", host),
            _ when advice is not null => Restore(host) + " --verbosity detailed",
            _ => null
        };
        if (code is "NU1605" or "NU1107")
        {
            var package = Regex.Match(line, @"(?:package downgrade:|conflict detected for)\s+([A-Za-z0-9_][A-Za-z0-9_.-]*)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Groups[1].Value.TrimEnd('.');
            if (package.Length > 0 && Evidence.Read(host) is { Restore: "present" } evidence &&
                evidence.Graphs.Any(g => g.Libraries.TryGetValue(package, out var item) && item.Type == "package"))
                fix = Why(host, package);
        }
        var message = advice is null ? line : $"{line}\n{advice}";
        if (match.Groups[1].Value == "warning")
        {
            report.Warn(code, message, host.Project, host.Framework, fix);
            return null;
        }
        report.Error(code, message, host.Project, host.Framework, fix);
        return code;
    }

    internal static void MissingPreview(Report report, Options options, SortedSet<string> ids)
    {
        string selection = options.Project is null ? "" : " --project " + Inspection.Quote(Path.GetFullPath(options.Project));
        if (options.Framework is { } framework)
            selection += " --framework " + Inspection.Quote(framework);
        if (options.Platforms is [var platform])
            selection += " --platform " + Inspection.Quote(platform);
        var fix = "dotnet tool run oahu preview list" + selection;
        var message = ids.Count == 0 ? "No previews configured." : $"Available IDs: {string.Join(", ", ids.Take(12))}.";
        if (options.Id is { } id)
        {
            message = $"Unknown preview '{id}'. {message}";
            if (Closest(id, ids) is { } suggestion)
            {
                message = $"Unknown preview '{id}'. Did you mean '{suggestion}'?";
                fix = "dotnet tool run oahu preview run" + selection + " --appearance " + options.Appearance +
                    (options.Device is null ? "" : " --device " + Inspection.Quote(options.Device)) +
                    (options.Shutdown ? " --shutdown" : "") + (options.NoRestore ? " --no-restore" : "") +
                    " -- " + Inspection.Quote(suggestion);
            }
        }
        report.Error("OAHUCLI024", message, fix: fix);
    }

    // Only suggest a unique close match. Cap work for arbitrary IDs in capture files.
    private static string? Closest(string input, IEnumerable<string> ids)
    {
        if (input.Length > 256)
            return null;
        string? match = null;
        int best = Math.Clamp(input.Length / 4, 1, 3) + 1;
        var row = new int[input.Length + 1];
        foreach (var id in ids)
        {
            if (Math.Abs(id.Length - input.Length) > best)
                continue;
            for (int i = 0; i < row.Length; i++)
                row[i] = i;
            foreach (char c in id)
            {
                int previous = row[0]++;
                for (int i = 1; i < row.Length; i++)
                {
                    int replace = previous + (char.ToUpperInvariant(input[i - 1]) == char.ToUpperInvariant(c) ? 0 : 1);
                    previous = row[i];
                    row[i] = Math.Min(replace, 1 + Math.Min(row[i - 1], row[i]));
                }
            }
            if (row[^1] < best)
            {
                match = id;
                best = row[^1];
            }
            else if (row[^1] == best)
                match = null;
        }
        return match;
    }
}
