using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal static class PreviewGallery
{
    public static void Run(Options options, Report report)
    {
        string? input = options.From is null ? null : Path.GetFullPath(options.From);
        if (input is not null)
        {
            report.Project = null;
            if (Directory.Exists(input))
                input = Path.Combine(input, PreviewBatch.FileName);
        }
        string output = Path.GetFullPath(options.Output ?? (input is null
            ? Path.Combine("artifacts", "oahu", "previews") : Path.GetDirectoryName(input)!));
        bool file = output.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
        if (!file && (File.Exists(output) || output.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            throw new Usage("Choose a directory or an HTML file for --out.");
        string page = file ? output : Path.Combine(output, "index.html");
        if (Directory.Exists(page))
            throw new Usage($"A directory already exists at '{page}'.");

        try
        {
            if (File.Exists(page))
            {
                using var previous = File.OpenText(page);
                if (previous.ReadLine() != "<!doctype html><!-- OAHU preview gallery -->")
                    throw new Usage($"Choose a different --out to preserve '{page}'.");
            }
            if (input is null)
            {
                string folder = file ? Path.ChangeExtension(output, ".previews") : output;
                PreviewRun.Run(options with { Output = folder }, report);
                if (report.Failed)
                    return;
                input = Path.Combine(folder, PreviewBatch.FileName);
            }
            else
                report.Show("manifest", input);

            var batch = JsonSerializer.Deserialize<PreviewBatch>(File.ReadAllBytes(input), JsonSerializerOptions.Web);
            if (batch is not { SchemaVersion: 1, Complete: true, Renders.Count: > 0 })
                throw new InvalidDataException("Expected a complete, nonempty version 1 preview batch.");
            var html = Build(batch, Path.GetDirectoryName(input)!);
            PreviewBatch.WriteFile(page, Encoding.UTF8.GetBytes(html));
            report.Show("gallery", page);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            report.Error("OAHUCLI028", e.Message, input, fix: "Check the batch manifest and PNGs or run preview gallery again without --from.");
        }
    }

    private static string Build(PreviewBatch batch, string directory)
    {
        var contents = new StringBuilder();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in batch.Renders)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Platform) ||
                string.IsNullOrWhiteSpace(item.Host) || string.IsNullOrWhiteSpace(item.Framework) ||
                item.Appearance is not ("light" or "dark") || item.Width <= 0 || item.Height <= 0 || item.Scale <= 0 ||
                !double.IsFinite(item.Scale) || string.IsNullOrEmpty(item.Screenshot) ||
                !Regex.IsMatch(item.Screenshot, @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\.png\z") || !names.Add(item.Screenshot))
                throw new InvalidDataException("Invalid preview entry or duplicate screenshot in the manifest.");
        }

        var groups = batch.Renders.OrderBy(r => r.Id, StringComparer.Ordinal)
            .GroupBy(r => (r.Id, r.Contract, r.Source));
        foreach (var group in groups)
        {
            var first = group.First();
            contents.AppendLine($"""
                <section>
                  <h2>{Encode(first.Title ?? first.Id)}</h2>
                  <p class="identity">{Encode(first.Id)}</p>
                  <div class="grid">
                """);
            foreach (var item in group.OrderBy(r => r.Appearance == "dark").ThenBy(r => r.Platform, StringComparer.Ordinal)
                .ThenBy(r => r.Host, StringComparer.Ordinal).ThenBy(r => r.Framework, StringComparer.Ordinal))
            {
                var path = Path.Combine(directory, item.Screenshot);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"Expected a regular file for {item.Screenshot}.");
                var bytes = File.ReadAllBytes(path);
                if (PreviewBatch.ReadDimensions(bytes) != (item.Width, item.Height))
                    throw new InvalidDataException($"PNG header or dimensions do not match {item.Screenshot}.");
                string platform = Encode(item.Platform switch { "ios" => "iOS", "android" => "Android", _ => item.Platform });
                string appearance = item.Appearance == "dark" ? "Dark" : "Light";
                string dimensions = $"{item.Width} × {item.Height} · {item.Scale.ToString("0.##", CultureInfo.InvariantCulture)}×";
                contents.AppendLine($"""
                    <button type="button" class="shot" data-platform="{platform}" data-mode="{appearance}"
                        aria-label="Enlarge {Encode(item.Id)}, {platform}, {appearance}, {Encode(item.Host)}">
                      <span class="label">{platform}<span class="mode">{appearance}</span></span>
                      <img alt="{Encode(item.Title)} on {platform} in {appearance} mode" width="{item.Width}" height="{item.Height}"
                           src="data:image/png;base64,{Convert.ToBase64String(bytes)}">
                      <span class="caption">{Encode(item.Host)} · {Encode(item.Framework)}</span>
                      <span class="size">{dimensions}</span>
                    </button>
                    """);
            }
            contents.AppendLine($"""
                  </div>
                  <p class="source">{Encode(first.Contract)} · {Encode(first.Source)}</p>
                </section>
                """);
        }
        using var stream = typeof(PreviewGallery).Assembly.GetManifestResourceStream(typeof(PreviewGallery), "PreviewGallery.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("<!-- fixtures -->", contents.ToString(), StringComparison.Ordinal);
    }

    private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? "");
}
