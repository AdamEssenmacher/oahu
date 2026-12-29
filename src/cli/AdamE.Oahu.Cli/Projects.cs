namespace AdamE.Oahu.Cli;

internal sealed record Projects(string[] Files, bool FromSolution)
{
    public static Projects Find(string path)
    {
        if (Directory.Exists(path))
        {
            var files = Directory.GetFiles(path);
            var choices = files.Where(Solution).ToArray();
            if (choices.Length == 0)
                choices = files.Where(Project).ToArray();
            if (choices.Length != 1)
                throw new Usage($"Select one project or solution in {path} with --project. " +
                    (choices.Length == 0 ? "None found." : $"Found {string.Join(", ", choices.Select(Path.GetFileName))}."));
            path = choices[0];
        }
        if (!File.Exists(path))
            throw new Usage($"Project or solution does not exist: {path}");
        if (Project(path))
            return new([path], false);
        if (!Solution(path))
            throw new Usage($"Expected a .csproj, .sln or .slnx: {path}");
        var directory = Path.GetDirectoryName(path)!;
        var result = Tools.Run(directory, 30, "dotnet", "sln", path, "list");
        if (result.ExitCode != 0)
            throw new Usage(result.Text);
        var projects = result.Output.Split('\n', StringSplitOptions.TrimEntries)
            .Where(Project).Select(p => Path.GetFullPath(p.Replace('\\', '/'), directory)).Distinct().ToArray();
        if (projects.Length == 0)
            throw new Usage($"No C# projects found in {path}.");
        return new(projects, true);
    }

    private static bool Project(string path) => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);
    private static bool Solution(string path) => Path.GetExtension(path).ToLowerInvariant() is ".slnx" or ".sln";
}
