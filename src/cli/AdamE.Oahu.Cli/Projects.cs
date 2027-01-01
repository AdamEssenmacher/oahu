namespace AdamE.Oahu.Cli;

/// <summary>The C# projects a path selects, and whether the path was a solution.</summary>
internal sealed record Projects(string[] Files, bool FromSolution)
{
    /// <summary>
    /// Finds the projects a path names: a project file is itself, a solution is its C# projects, and a folder is the
    /// one solution in it or, when it has none, the one project in it.
    /// </summary>
    public static Projects Find(string path)
    {
        if (Directory.Exists(path))
        {
            var files = Directory.GetFiles(path);
            var choices = files.Where(IsSolution).ToArray();
            if (choices.Length == 0)
                choices = [.. files.Where(IsProject)];
            if (choices.Length != 1)
            {
                throw new UsageException($"Select one project or solution in {path} with --project. " +
                    (choices.Length == 0 ? "It has none." : $"It has {string.Join(", ", choices.Select(Path.GetFileName).Order())}."));
            }

            path = choices[0];
        }

        if (!File.Exists(path))
            throw new UsageException($"There is no project or solution at {path}.");
        if (IsProject(path))
            return new([path], false);
        if (!IsSolution(path))
            throw new UsageException($"{path} is not a .csproj, .sln or .slnx file.");

        var folder = Path.GetDirectoryName(path)!;
        var listed = Tools.Run(folder, 60, "dotnet", "sln", path, "list");
        if (listed.ExitCode != 0)
            throw new UsageException($"dotnet could not read the solution {path}. {listed.Text}");
        var projects = listed.Output.Split('\n', StringSplitOptions.TrimEntries).Where(IsProject)
            .Select(p => Path.GetFullPath(p.Replace('\\', '/'), folder)).Distinct().ToArray();
        return projects.Length > 0 ? new(projects, true) : throw new UsageException($"The solution {path} has no C# project.");
    }

    private static bool IsProject(string path) => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    private static bool IsSolution(string path) => Path.GetExtension(path).ToLowerInvariant() is ".slnx" or ".sln";
}
