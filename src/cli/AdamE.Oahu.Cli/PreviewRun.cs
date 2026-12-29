using System.Buffers.Binary;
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
    static partial void RegisterApple(Dictionary<string, Renderer> renderers);
    static partial void RegisterAndroid(Dictionary<string, Renderer> renderers);

    public static void Run(Options options, Report report)
    {
        var renderers = new Dictionary<string, Renderer>();
        RegisterApple(renderers);
        RegisterAndroid(renderers);
        var hosts = Inspection.Select(options, report);
        if (report.Failed)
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
                if (options.Platform is null && hosts.Any(h => renderers.ContainsKey(h.Platform)))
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
                report.Error("OAHUCLI025", build.Text, host.Project, host.Framework);
                continue;
            }
            foreach (var fixture in PreviewList.Read(host, report))
            {
                ids.Add(fixture.Id);
                if (fixture.Id == options.Id)
                    matches.Add((host, fixture, renderer));
            }
        }
        if (report.Failed)
            return;
        if (matches.Count == 0)
        {
            var hint = ids.Count == 0 ? "No previews configured." : $"Available IDs: {string.Join(", ", ids.Take(12))}.";
            report.Error("OAHUCLI024", $"Unknown preview '{options.Id}'. {hint}", fix: "dotnet tool run oahu preview list");
            return;
        }
        if (matches.Count > 1 && options.Output is not null)
            throw new Usage("--out needs one matching host. Select --project, --platform or --framework.");
        foreach (var (host, fixture, renderer) in matches)
            Render(host, fixture, renderer, options, report, renders);
    }

    private static void Render(Host host, Fixture fixture, Renderer renderer, Options options, Report report, List<object> renders)
    {
        var work = Path.Combine(host.Work, "preview-run", host.Platform);
        Directory.CreateDirectory(work);
        string log = Path.Combine(work, "render.log");
        string path = Path.Combine(work, "output.png");
        var request = new PreviewRequest(host, fixture, options, work, path, log);
        try
        {
            using var gate = new FileStream(Path.Combine(work, "render.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            File.WriteAllText(log, "");
            File.Delete(path);
            File.Delete(path + ".json");
            if (!Regex.IsMatch(fixture.Model, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
                throw new InvalidDataException("Invalid generated model name.");
            var device = renderer.Render(request);
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 24 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("The renderer returned no valid PNG.");
            int width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
            int height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
            using var metrics = JsonDocument.Parse(File.ReadAllText(path + ".json"));
            double scale = metrics.RootElement.GetProperty("scale").GetDouble();
            if (width <= 0 || height <= 0 || !double.IsFinite(scale) || scale <= 0)
                throw new InvalidDataException("Invalid preview dimensions.");
            if (metrics.RootElement.GetProperty("blank").GetBoolean())
                report.Warn("OAHUCLI027", "The preview appears to be a single colour.", fixture.Catalog, host.Framework);

            var name = Regex.Replace(fixture.Id, @"[^a-zA-Z0-9_.-]", "_");
            if (name.Length > 120 || name != fixture.Id)
                name = name[..Math.Min(100, name.Length)] + "-" + Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fixture.Id)))[..12];
            var output = Path.GetFullPath(options.Output ?? Path.Combine(work, "renders", options.Appearance, name + ".png"));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var staging = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(staging, bytes);
                File.Move(staging, output, overwrite: true);
            }
            finally
            {
                File.Delete(staging);
            }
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
            report.Lines.Add($"{host.Platform}  {fixture.Id}  {width}x{height}  {output}");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or JsonException)
        {
            bool missing = e.Message.Contains(fixture.Model + "Screen", StringComparison.Ordinal) &&
                (e.Message.Contains("cannot find", StringComparison.OrdinalIgnoreCase) ||
                 e.Message.Contains("unresolved reference", StringComparison.OrdinalIgnoreCase));
            report.Error(missing ? "OAHUCLI026" : "OAHUCLI025", e.Message, log, host.Framework);
        }
    }
}
