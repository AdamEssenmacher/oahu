namespace AdamE.Oahu.Cli;

internal sealed record DependencyStep(string Id, string Version, string Requested, string Type);
internal sealed record DependencyTrace(string Project, string Target, DependencyStep[] Path);

internal static class DependencyWhy
{
    public static void Run(Options options, Report report)
    {
        string query = options.Why!;
        report.Data["query"] = query;
        var traces = new List<DependencyTrace>();
        report.Data["paths"] = traces;
        var hosts = Inspection.Select(options, report);
        bool maven = query.Contains(':');
        if (maven && !report.Failed && hosts.All(h => h.Platform != "android"))
            throw new Usage("Select an Android host to trace a Maven dependency.");
        var android = new List<AndroidTrace>();
        report.Data["android"] = android;
        foreach (var host in hosts.Where(h => !maven || h.Platform == "android"))
        {
            var evidence = Evidence.Read(host);
            if (evidence.Restore != "present")
                report.Warn("OAHUCLI005", $"Restore evidence is {evidence.Restore}. {evidence.Reason}", host.Project,
                    host.Framework, $"dotnet restore {Inspection.Quote(host.Project)}");
            if (!maven)
                Trace(host, evidence, query, traces, report);
            if (host.Platform == "android")
                AndroidWhy.Trace(host, evidence, query, maven, traces, android, report);
        }
        if (traces.Count == 0 && android.Count == 0 && !report.Failed)
            report.Warn("OAHUCLI033", $"No managed dependency path to '{query}' in the selected assets.");
    }

    internal static void Trace(Host host, Evidence evidence, string id, List<DependencyTrace> traces, Report report)
    {
        foreach (var graph in evidence.Graphs)
        {
            if (!graph.Libraries.TryGetValue(id, out var library) || library.Type != "package")
                continue;
            var path = ShortestPath(graph, library.Id);
            if (path.Length == 0)
            {
                report.Warn("OAHUCLI033", $"{library.Id} is restored in {graph.Name} but is unreachable from the recorded roots.",
                    host.Assets, host.Framework);
                continue;
            }
            traces.Add(new(host.Project, graph.Name, path));
            report.Lines.Add($"{host.Project} ({graph.Name})");
            foreach (var step in path)
                report.Lines.Add($"  -> {step.Id} {step.Version}  (requested {step.Requested})");
        }
    }

    private static DependencyStep[] ShortestPath(RestoreTarget graph, string id)
    {
        // Visit each library once. Stable tie breaking avoids paths that depend on JSON property order.
        var previous = new Dictionary<string, (string? Parent, string Range)>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Library>();
        void Enqueue(string? parent, Dictionary<string, string> edges)
        {
            foreach (var edge in edges.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                if (graph.Libraries.TryGetValue(edge.Key, out var child) && previous.TryAdd(child.Id, (parent, edge.Value)))
                    queue.Enqueue(child);
        }

        Enqueue(null, graph.Roots);
        while (queue.TryDequeue(out var current))
        {
            if (current.Id == id)
            {
                var path = new Stack<DependencyStep>();
                for (string? key = id; key is not null; key = previous[key].Parent)
                {
                    var library = graph.Libraries[key];
                    path.Push(new(library.Id, library.Version, previous[key].Range, library.Type));
                }
                return path.ToArray();
            }
            Enqueue(current.Id, current.Dependencies);
        }
        return [];
    }
}
