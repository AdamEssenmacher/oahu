namespace AdamE.Oahu.Cli;

/// <summary>The C# projects a path selects, and whether the path was a solution.</summary>
internal sealed record Projects(string[] Files, bool FromSolution)
{
    /// <summary>
    /// Finds the projects a path names: a project file is itself, a solution is its C# projects, and a folder is the
    /// one solution in it or, when it has none, the one project in it. A project file's path comes back spelled as the
    /// disk has it.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="option">The option that gave the path, for a message.</param>
    public static Projects Find(string path, string option = "--project")
    {
        if (Directory.Exists(path))
        {
            var files = Directory.GetFiles(path);
            var choices = files.Where(IsSolution).ToArray();
            if (choices.Length == 0)
                choices = [.. files.Where(IsProject)];
            if (choices.Length != 1)
            {
                throw new UsageException($"{option} takes one project or solution, and the folder {path} has " +
                    (choices.Length == 0 ? "none." : $"{string.Join(", ", choices.Select(Path.GetFileName).Order())}. Name one of them."));
            }

            path = choices[0];
        }

        if (!File.Exists(path))
            throw new UsageException($"{option} names {path}, and no project or solution is there.");
        if (IsProject(path))
            return new([OnDisk(path)], false);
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

    /// <summary>
    /// The path with each folder and file name spelled as the disk has it. On a disk that ignores letter case, a path
    /// typed in another case names the same file, and a path written into a project from it would name no file on a
    /// disk that does not.
    /// </summary>
    internal static string OnDisk(string path)
    {
        path = Path.GetFullPath(path);
        var result = Path.GetPathRoot(path)!;
        foreach (var name in path[result.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string?[] entries = [];
            try
            {
                entries = [.. Directory.EnumerateFileSystemEntries(result, name, IgnoringCase).Select(Path.GetFileName)];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A folder that cannot be listed keeps the name as typed.
            }

            // Where letter case matters, two entries can differ by it alone, and the one typed is then the one meant.
            result = Path.Combine(result, entries.Contains(name) || entries.Length != 1 ? name : entries[0]!);
        }

        return result;
    }

    private static readonly EnumerationOptions IgnoringCase = new() { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 };

    private static bool IsProject(string path) => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    private static bool IsSolution(string path) => Path.GetExtension(path).ToLowerInvariant() is ".slnx" or ".sln";
}
