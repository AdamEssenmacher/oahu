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
            report.Error("OAHU217", "Generated sources are out of date. Run the same command without --check.");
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
}
