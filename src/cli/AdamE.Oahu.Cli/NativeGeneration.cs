using AdamE.Oahu.Build;

namespace AdamE.Oahu.Cli;

internal static class NativeGeneration
{
    public static void Run(string[] args, Report report)
    {
        if (args.Count(a => a == "--json") > 1)
            throw new Usage("Repeated option --json.");
        var (request, errors) = NativeCommandLine.Read(args.Where(a => a != "--json").ToArray(),
            Environment.CurrentDirectory, defaultSwiftModule: "Screens");
        if (request is null)
            throw new Usage(string.Join("\n", errors.Select(e => e.Message.Replace(NativeCommandLine.Usage,
                "oahu generate native --help", StringComparison.Ordinal))));

        var result = NativePipeline.Run(request, NativeEmitters.All);
        foreach (var issue in result.Diagnostics)
        {
            if (issue.Severity == NativeSeverity.Warning)
                report.Warn(issue.Id, issue.Message, issue.Assembly);
            else
                report.Error(issue.Id, issue.Message, issue.Assembly);
        }
        if (result.ExitCode == 1)
            report.Error("OAHU217", "Generated sources are out of date.", fix: GenerateCommand(request));
        report.Lines.AddRange(result.Lines);
        if (!request.Check)
            foreach (var file in result.Changes)
                report.Lines.Add($"{file.Change} {NativeDiagnostic.OneLine(file.Path)}");
        report.Data["generation"] = new
        {
            request.Check,
            files = result.ExitCode == 2 ? null : result.Changes.ToArray(),
            current = result.ExitCode == 2 ? (bool?)null : result.ExitCode == 0,
            assemblies = request.Assemblies.ToArray(),
            outputs = request.Languages.Select(l => new { l.Language, l.Folder, l.Options, l.PreviewsFolder }),
            lines = result.Lines.ToArray()
        };
    }

    // Expand response files so even a --check nested inside one is omitted from the repair.
    private static string GenerateCommand(PipelineRequest request)
    {
        var parts = new List<string> { "dotnet tool run oahu generate native" };
        void Add(string key, string value) => parts.Add($"{key} {Inspection.Quote(value)}");
        foreach (var file in request.Assemblies)
            Add("--assembly", file);
        foreach (var file in request.References)
            Add("--reference", file);
        foreach (var file in request.Previews)
            Add("--previews", file);
        foreach (var language in request.Languages)
        {
            Add($"--{language.Language}-out", language.Folder);
            foreach (var (key, value) in language.Options)
                Add($"--{language.Language}-{key}", value);
            if (language.PreviewsFolder is { } folder)
                Add($"--{language.Language}-previews-out", folder);
        }
        return string.Join(" ", parts);
    }
}
