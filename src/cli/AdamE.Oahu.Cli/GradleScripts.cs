using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace AdamE.Oahu.Cli;

internal static class GradleScripts
{
    private const string FileName = "oahu-host-versions.gradle";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static void Plan(AlignmentPlan plan, List<GradleEdit> edits, Report report)
    {
        string module = plan.Module;
        var builds = new[] { "build.gradle.kts", "build.gradle" }.Select(n => Path.Combine(module, n)).Where(File.Exists).ToArray();
        if (builds.Length != 1)
            throw new InvalidDataException("Expected exactly one build.gradle.kts or build.gradle.");
        string build = builds.Single();
        string script = Path.Combine(module, FileName);
        if (new DirectoryInfo(module).LinkTarget is not null || new FileInfo(build).LinkTarget is not null ||
            new FileInfo(script).LinkTarget is not null || Directory.Exists(script))
            throw new InvalidDataException("Expected a regular module directory and Gradle files without links.");

        var original = File.ReadAllBytes(build);
        string text = Utf8.GetString(original);
        bool kotlin = build.EndsWith(".kts", StringComparison.Ordinal);
        string apply = kotlin ? $"apply(from = \"{FileName}\")" : $"apply from: '{FileName}'";
        bool exists = File.Exists(script);
        if (plan.Constraints.Length == 0 && !exists && !text.Contains(FileName, StringComparison.Ordinal))
        {
            report.Warn("OAHUCLI032", "No binding metadata supplied Maven constraints.", module);
            return;
        }

        var generated = Generate(plan.Constraints);
        var previous = exists ? File.ReadAllBytes(script) : null;
        var old = previous is null ? null : Utf8.GetString(previous).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (old is not null && old != WithHeader(old[(old.IndexOf('\n') + 1)..]))
            throw new InvalidDataException($"Preserving unrecognized or locally edited {FileName}. Review the file before replacing it.");
        if (old != generated)
            edits.Add(new(script, previous, Utf8.GetBytes(generated)));

        if (text.Contains(FileName, StringComparison.Ordinal))
        {
            // Refuse indirect or duplicate references rather than guess where arbitrary Gradle code applies a script.
            var literal = kotlin ? "\"oahu-host-versions\\.gradle\"" : """(?:"oahu-host-versions\.gradle"|'oahu-host-versions\.gradle')""";
            string argument = $@"(?:{literal}|file\s*\(\s*{literal}\s*\))";
            string pattern = kotlin ? $@"^\s*apply\s*\(\s*from\s*=\s*{argument}\s*\)\s*;?\s*$"
                : $@"^\s*apply\s+from\s*:\s*{argument}\s*;?\s*$";
            var lines = text.TrimStart('\uFEFF').Split('\n').Where(l => l.Contains(FileName, StringComparison.Ordinal)).ToArray();
            var prefix = text[..text.IndexOf(FileName, StringComparison.Ordinal)];
            if (lines.Length != 1 || !Regex.IsMatch(lines[0], pattern) ||
                InsideCommentOrString(prefix[..(prefix.LastIndexOf('\n') + 1)]))
                throw new InvalidDataException($"Review the existing reference to {FileName} in {build}. Use one line: {apply}");
        }
        else
        {
            string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var separator = text.Length == 0 || text.EndsWith('\n') ? "" : newline;
            edits.Add(new(build, original, Utf8.GetBytes(text + separator + apply + newline)));
        }
        WarnLocks(plan, report);
    }

    // Skip quoted globs such as "**/*Previews.kt" when looking for a commented-out apply.
    private static bool InsideCommentOrString(string text)
    {
        string? quote = null;
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            var rest = text.AsSpan(i);
            if (quote is not null)
            {
                if (text[i] == '\\')
                    i++;
                else if (rest.StartsWith(quote, StringComparison.Ordinal))
                {
                    i += quote.Length - 1;
                    quote = null;
                }
            }
            else if (rest.StartsWith("/*", StringComparison.Ordinal))
            {
                depth++;
                i++;
            }
            else if (depth > 0)
            {
                if (rest.StartsWith("*/", StringComparison.Ordinal))
                {
                    depth--;
                    i++;
                }
            }
            else if (rest.StartsWith("//", StringComparison.Ordinal))
            {
                i = text.IndexOf('\n', i);
                if (i < 0)
                    break;
            }
            else if (text[i] is '"' or '\'')
            {
                string triple = new(text[i], 3);
                quote = rest.StartsWith(triple, StringComparison.Ordinal) ? triple : text[i].ToString();
                i += quote.Length - 1;
            }
        }
        return depth > 0 || quote is not null;
    }

    private static string WithHeader(string body) =>
        $"// Generated by oahu versions --align-android. SHA256 {Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(body)))}\n{body}";

    private static string Generate(Constraint[] constraints)
    {
        var lines = new List<string>
        {
            "// These minimum versions apply only to dependencies already in the graph.",
            "if (configurations.findByName('implementation') == null) {",
            "    logger.warn('OAHU needs an implementation configuration. Apply this script after the Android plugin.')",
            "    return",
            "}",
            "dependencies {",
            "    constraints {"
        };
        foreach (var constraint in constraints)
        {
            string packages = string.Join(", ", constraint.Packages);
            lines.Add($"        implementation('{constraint.Artifact}:{constraint.Version}') {{ because 'Bound by {packages}' }}");
        }
        lines.Add("    }");
        lines.Add("}");
        return WithHeader(string.Join("\n", lines) + "\n");
    }

    private static void WarnLocks(AlignmentPlan plan, Report report)
    {
        var locks = new List<string> { Path.Combine(plan.Module, "gradle.lockfile") };
        var legacy = Path.Combine(plan.Module, "gradle", "dependency-locks");
        if (Directory.Exists(legacy))
            locks.AddRange(Directory.EnumerateFiles(legacy, "*.lockfile").Where(p =>
                Path.GetFileName(p).Contains("Classpath", StringComparison.OrdinalIgnoreCase)));
        var expected = plan.Constraints.ToDictionary(c => c.Artifact, c => c.Version);
        foreach (var path in locks.Where(File.Exists))
        {
            foreach (var row in File.ReadLines(path))
            {
                var parts = row.Split('=', 2);
                if (parts.Length > 1 && !parts[1].Contains("Classpath", StringComparison.OrdinalIgnoreCase))
                    continue;
                int split = parts[0].LastIndexOf(':');
                if (split <= 0 || !expected.TryGetValue(parts[0][..split], out var minimum))
                    continue;
                string locked = parts[0][(split + 1)..];
                if (locked == minimum || (NuGetVersion.TryParse(locked, out var current) &&
                    NuGetVersion.TryParse(minimum, out var floor) && current >= floor))
                    continue;
                report.Warn("OAHUCLI037", $"Check the lock for {parts[0]} against the constraint {minimum}.", path,
                    fix: "Review Gradle dependency locks and refresh them with --write-locks before rebuilding.");
            }
        }
    }
}
