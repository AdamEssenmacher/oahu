using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal sealed record GuideSettings(string Hash, string Link, Dictionary<string, Pointer> Pointers);
internal sealed record Pointer(bool Created, bool AddedNewline);

internal sealed partial class Initialization
{
    partial void ConfigureAgents(ref SetupState state)
    {
        var previous = state.Guide;
        if (previous is null && !arguments.ContainsKey("--agent-instructions"))
            return;
        bool remove = arguments.ContainsKey("--no-agent-instructions");
        var root = RepositoryRoot();
        var guide = Full($"{Folder}/AGENTS.md");
        CheckPath(guide);
        var link = string.Join("/", Path.GetRelativePath(root, guide).Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
        if (previous is not null && (previous.Link != link || previous.Pointers is null))
            throw new InvalidDataException("Repository layout or guide settings changed. Review the existing OAHU pointers before continuing.");
        if (File.Exists(guide))
        {
            var original = File.ReadAllBytes(guide);
            if (previous?.Hash != Hash(original))
                throw new InvalidDataException($"Preserving an unrecognized or edited guide at {guide}.");
            if (remove)
                changes.Add(new(guide, original, null, false));
        }
        var content = Utf8.GetBytes(Guide(state));
        if (!remove)
            FileChange(guide, content);

        var pointers = new Dictionary<string, Pointer>();
        var line = $"- Follow the [OAHU guide for {name} ({(host.Platform == "ios" ? "iOS" : "Android")})]({link}). <!-- oahu-init:{link} -->";
        bool agents = File.Exists(Path.Combine(root, "AGENTS.md"));
        bool claude = File.Exists(Path.Combine(root, "CLAUDE.md"));
        foreach (string file in new[] { "AGENTS.md", "CLAUDE.md" })
        {
            var prior = previous?.Pointers.GetValueOrDefault(file);
            string path = Path.Combine(root, file);
            bool exists = File.Exists(path);
            if (remove && prior is null)
                continue;
            if (!exists && (remove || (prior is null && (file == "CLAUDE.md" || claude))))
                continue;
            CheckPath(path);
            string text = exists ? Utf8.GetString(File.ReadAllBytes(path)) : "";
            if (text.Contains('\0'))
                throw new InvalidDataException($"Expected a UTF-8 text file at {path}.");
            if (file == "CLAUDE.md" && prior is null && agents &&
                text.Split('\n').Any(l => l.Trim() == "@AGENTS.md"))
                continue;
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = text.Split('\n').Where(l => l.Contains($"<!-- oahu-init:{link} -->", StringComparison.Ordinal)).ToArray();
            if (lines.Length > 0)
            {
                if (prior is null || lines.Length > 1 || lines[0].TrimEnd('\r') != line)
                    throw new InvalidDataException($"Preserving an unrecognized or edited OAHU pointer in {path}.");
                if (remove)
                {
                    int start = text.IndexOf(line, StringComparison.Ordinal);
                    int end = text.IndexOf('\n', start);
                    string rest = text.Remove(start, (end < 0 ? text.Length : end + 1) - start);
                    if (prior.AddedNewline && start == rest.Length && rest.EndsWith(newline, StringComparison.Ordinal))
                        rest = rest[..^newline.Length];
                    if (prior.Created && rest.Length == 0)
                        changes.Add(new(path, File.ReadAllBytes(path), null, false));
                    else
                        FileChange(path, Utf8.GetBytes(rest));
                }
                else
                    pointers[file] = prior;
            }
            else if (!remove)
            {
                bool append = text.Length > 0 && !text.EndsWith('\n');
                pointers[file] = new(!exists, append);
                FileChange(path, Utf8.GetBytes(text + (append ? newline : "") + line + newline));
            }
        }
        state = state with { Guide = remove ? null : new(Hash(content), link, pointers) };
    }

    private string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(host.DirectoryName); dir is not null; dir = dir.Parent)
        {
            string git = Path.Combine(dir.FullName, ".git");
            if (File.Exists(git) || Directory.Exists(git))
                return dir.FullName;
        }
        return host.DirectoryName;
    }

    private string Guide(SetupState state)
    {
        string project = Inspection.Quote(Path.GetFileName(host.Project));
        string cli = "dotnet tool run oahu";
        string selection = $"--project {project} --framework {Inspection.Quote(host.Framework)}";
        string screens = host.Modules.Length == 1 ? Relative(host.Modules[0].Path) : state.Scaffold!;
        var lines = new List<string>
        {
            $"# OAHU guidance for {name}",
            "",
            $"This application targets {host.Framework} and uses OAHU {state.Version}. Paths and commands are relative to the host project directory.",
            "",
            "Keep contracts separate from view model implementations. Change the C# contract first and regenerate the native model before editing screens.",
            "Leave generated sources, the OAHU settings import and this managed guide to their generators.",
            ""
        };
        if (state.Contracts is not null)
            lines.Add($"- Contracts live in `{state.Contracts}`.");
        if (state.Shared is not null)
            lines.Add($"- Implementations live in `{state.Shared}`.");
        if (state.Previews is not null)
            lines.Add($"- Add `[OahuPreview]` fixtures in `{state.Previews}` and use Debug for preview commands.");
        lines.Add($"- Native screen sources live in `{screens}`.");
        lines.Add(host.Platform == "ios"
            ? "- Implement a SwiftUI view named `<Model>Screen` with a model property. Present the container's ViewController."
            : $"- Implement a `<Model>Screen` composable with a model parameter in `{state.KotlinPackage}`. Mount the container's View.");
        lines.Add("- Retain the container for the lifetime of the screen and dispose it on teardown.");
        lines.AddRange(["", "## Verify changes", "", "```sh",
            $"{cli} inspect {selection} --json", $"{cli} doctor {selection}", $"{cli} generate {selection} --json",
            $"{cli} generate {selection} --check --no-restore",
            $"dotnet build {project} -f {Inspection.Quote(host.Framework)}", $"{cli} versions {selection} --check"]);
        if (state.Previews is not null)
            lines.AddRange([$"{cli} preview list {selection}",
                $"{cli} preview gallery {selection} --appearance both" + (host.Platform == "ios" ? " --shutdown" : "")]);
        var tests = Regex.Replace(name, @"\.(ios|android)$", "", RegexOptions.IgnoreCase) + ".Tests";
        if (File.Exists(Full($"../{tests}/{tests}.csproj")))
            lines.Add($"dotnet test --project {Inspection.Quote($"../{tests}/{tests}.csproj")}");
        lines.AddRange(["```", "",
            "Review `data.generation.files` for changed paths and `diagnostics` for suggested fixes. A null file list means no report was available.",
            $"Trace package dependencies with `{cli} versions {selection} --why <package>`."]);
        if (host.Platform == "android")
            lines.Add($"Review `{cli} versions {selection} --align-android --dry-run` before changing Gradle constraints.");
        if (state.Previews is not null)
            lines.Add($"Render a listed fixture with `{cli} preview run <id> {selection}`.");
        lines.AddRange(["", "Review the [OAHU guides](https://github.com/AdamEssenmacher/oahu/tree/main/docs) for the public APIs.", ""]);
        return string.Join("\n", lines);
    }
}
