using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal sealed record PreviewRequest(Host Host, Fixture Fixture, Options Options, string Work, string Image, string Log)
{
    public Module Module => Host.Modules.Single();

    public void Write(string name, string content)
    {
        var path = Path.Combine(Work, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || File.ReadAllText(path) != content)
            File.WriteAllText(path, content);
    }

    public string Execute(string directory, string tool, params string[] args)
    {
        var result = Tools.Run(directory, 600, tool, args);
        // Avoid putting the user's full simulator inventory in a successful build log.
        if (result.ExitCode != 0 || args is not ["simctl", "list", ..])
            File.AppendAllText(Log, $"{tool} {string.Join(' ', args)}\n{result.Text}\n");
        if (result.ExitCode == 0)
            return result.Output;
        var errors = result.Text.Split('\n').Where(s => s.Contains("error:", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("e: ", StringComparison.Ordinal) || s.Contains("Exception:", StringComparison.Ordinal) ||
            s.StartsWith("> ", StringComparison.Ordinal) && !s.StartsWith("> Task ", StringComparison.Ordinal)).Take(8);
        var detail = string.Join("\n", errors);
        if (detail.Length == 0)
            detail = string.Join("\n", result.Text.Split('\n').TakeLast(6));
        throw new InvalidOperationException($"{tool} failed. {detail}");
    }
}

internal static partial class PreviewRun
{
    // A platform provides its preparation targets and a renderer that writes a PNG and metrics in the work folder.
    private sealed record Renderer(string Prepare, Func<PreviewRequest, object> Render);
    static partial void RegisterApple(Dictionary<string, Renderer> renderers, List<Action> cleanup);
    static partial void RegisterAndroid(Dictionary<string, Renderer> renderers);

    public static void Run(Options options, Report report)
    {
        var renderers = new Dictionary<string, Renderer>();
        var cleanup = new List<Action>();
        RegisterApple(renderers, cleanup);
        RegisterAndroid(renderers);
        bool all = options.Id is null;
        var hosts = Inspection.Select(options, report);
        if (report.Failed && (!all || hosts.Count == 0))
            return;
        if ((options.Device is not null || options.Shutdown) && hosts.All(h => h.Platform != "ios"))
            throw new Usage("--device and --shutdown apply only to iOS.");
        var renders = new List<object>();
        report.Data["renders"] = renders;
        var matches = new List<(Host Host, Fixture Fixture, Renderer Renderer)>();
        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var host in hosts)
        {
            if (!host.Enabled || !host.PreviewsEnabled || !host.References.Any(r => r.Preview))
                continue;
            if (!renderers.TryGetValue(host.Platform, out var renderer))
            {
                if (options.Platforms.Length == 0 && hosts.Any(h => renderers.ContainsKey(h.Platform)))
                    report.Warn("OAHUCLI025", $"Skipping {host.Platform}. This build lacks its renderer.", host.Project, host.Framework);
                else
                    report.Error("OAHUCLI025", $"This build has no {host.Platform} renderer.", host.Project, host.Framework);
                continue;
            }
            List<string> args = ["build", host.Project, "-f", host.Framework, "-c", "Debug",
                "-t:OahuGenerateNative;" + renderer.Prepare, "-tl:off", "--nologo"];
            if (options.NoRestore)
                args.Add("--no-restore");
            var build = Tools.Run(host.DirectoryName, 600, "dotnet", args.ToArray());
            if (build.ExitCode != 0)
            {
                bool found = false;
                foreach (var line in build.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                             .Distinct(StringComparer.Ordinal))
                    found |= Guidance.BuildLine(report, host, line) is not null;
                if (!found)
                    report.Error("OAHUCLI025", build.Text, host.Project, host.Framework, Guidance.ForHost("doctor", host));
                continue;
            }
            foreach (var fixture in PreviewList.Read(host, report))
            {
                ids.Add(fixture.Id);
                if (all || fixture.Id == options.Id)
                    matches.Add((host, fixture, renderer));
            }
        }
        if (report.Failed && !all)
            return;
        if (matches.Count == 0 && !report.Failed)
            Guidance.MissingPreview(report, options, ids);
        if (!all && matches.Count > 1 && options.Output is not null)
            throw new Usage("--out needs one matching host. Select --project, --platform or --framework.");
        var assets = new List<PreviewAsset>();
        string[] appearances = options.Appearance == "both" ? ["light", "dark"] : [options.Appearance];
        try
        {
            foreach (var (host, fixture, renderer) in matches)
                foreach (var appearance in appearances)
                    Render(host, fixture, renderer, options with { Appearance = appearance }, report, renders, assets);
        }
        finally
        {
            foreach (var release in cleanup)
            {
                try
                {
                    release();
                }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    report.Error("OAHUCLI025", $"Simulator cleanup failed. {e.Message}");
                }
            }
        }
        if (all)
        {
            int planned = matches.Count * appearances.Length;
            report.Data["summary"] = new { planned, succeeded = renders.Count, failed = planned - renders.Count };
            report.Lines.Add($"Rendered {renders.Count} of {planned} previews.");
            if (options.Output is not null)
                new PreviewBatch(1, !report.Failed, assets).Save(options.Output, report);
        }
    }

    private static void Render(Host host, Fixture fixture, Renderer renderer, Options options,
        Report report, List<object> renders, List<PreviewAsset> assets)
    {
        var work = Path.Combine(host.Work, "preview-run", host.Platform);
        bool all = options.Id is null;
        string stem = all ? PreviewBatch.Stem(fixture, options.Appearance, report.Project!) : "render";
        string log = Path.Combine(work, stem + ".log");
        string path = Path.Combine(work, "output.png");
        var request = new PreviewRequest(host, fixture, options, work, path, log);
        try
        {
            Directory.CreateDirectory(work);
            using var gate = new FileStream(Path.Combine(work, "render.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            File.WriteAllText(log, "");
            File.Delete(path);
            File.Delete(path + ".json");
            if (!Regex.IsMatch(fixture.Model, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
                throw new InvalidDataException("Invalid generated model name.");
            var device = renderer.Render(request);
            var bytes = File.ReadAllBytes(path);
            var (width, height) = PreviewBatch.ReadDimensions(bytes);
            using var metrics = JsonDocument.Parse(File.ReadAllText(path + ".json"));
            double scale = metrics.RootElement.GetProperty("scale").GetDouble();
            if (width <= 0 || height <= 0 || !double.IsFinite(scale) || scale <= 0)
                throw new InvalidDataException("Invalid preview dimensions.");
            if (metrics.RootElement.GetProperty("blank").GetBoolean())
                report.Warn("OAHUCLI027", $"{fixture.Id} ({options.Appearance}) appears to be a single colour.", fixture.Catalog, host.Framework);

            string folder = Path.Combine(work, "renders", options.Appearance);
            string output;
            if (all)
                output = Path.GetFullPath(Path.Combine(options.Output ?? folder, stem + ".png"));
            else
            {
                var name = Regex.Replace(fixture.Id, @"[^a-zA-Z0-9_.-]", "_");
                if (name.Length > 120 || name != fixture.Id)
                    name = name[..Math.Min(100, name.Length)] + "-" + Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fixture.Id)))[..12];
                output = Path.GetFullPath(options.Output ?? Path.Combine(folder, name + ".png"));
            }
            PreviewBatch.WriteFile(output, bytes);
            if (all)
                assets.Add(new(fixture.Id, fixture.Title, fixture.Contract, fixture.Source,
                    Path.GetFileNameWithoutExtension(host.Project), host.Platform, host.Framework,
                    options.Appearance, Path.GetFileName(output), width, height, scale));
            renders.Add(new
            {
                fixture,
                options.Appearance,
                device,
                width,
                height,
                scale,
                points = new { width = width / scale, height = height / scale },
                screenshot = output,
                log
            });
            report.Lines.Add($"{host.Platform}  {fixture.Id}  {options.Appearance}  {width}x{height}  {output}");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException or KeyNotFoundException or FormatException)
        {
            bool missing = e.Message.Contains(fixture.Model + "Screen", StringComparison.Ordinal) &&
                (e.Message.Contains("cannot find", StringComparison.OrdinalIgnoreCase) ||
                 e.Message.Contains("unresolved reference", StringComparison.OrdinalIgnoreCase));
            var fix = missing ? $"Implement {fixture.Model}Screen in {host.Modules.Single().Path}." :
                host.Platform == "ios" && e.Message.Contains("simulator", StringComparison.OrdinalIgnoreCase)
                    ? "xcrun simctl list devices available" : Guidance.ForHost("doctor", host);
            report.Error(missing ? "OAHUCLI026" : "OAHUCLI025", $"{fixture.Id} ({options.Appearance}): {e.Message}", log, host.Framework, fix);
        }
    }
}
