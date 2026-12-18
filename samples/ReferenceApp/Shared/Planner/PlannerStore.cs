using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReferenceApp;

[JsonSerializable(typeof(PlannerDocument))]
[JsonSourceGenerationOptions(IgnoreReadOnlyProperties = true)]
internal partial class PlannerJson : JsonSerializerContext;

// Serialize disk operations even across activity replacement. Each write owns a detached
// snapshot, so the next edit can proceed while the previous revision is on disk.
public sealed class PlannerStore(string path)
{
    // One store per gallery. Only successful reads and replacements advance its baseline.
    private byte[]? _baseline;

    internal sealed class ConflictException() : IOException("The planner changed in another window.");

    // Acceptance runs can request a fresh in-memory board or their own relaunch fixture.
    // Never interpret a launch parameter as a path.
    public static string? PathForLaunch(string directory, string? mode)
    {
        if (mode == "memory") return null;
        string name = Guid.TryParseExact(mode, "N", out var id) ? $"test-{id:N}.json" : "planner.json";
        return Path.Combine(directory, name);
    }

    // One exclusive scheduler preserves submission order, including a load queued by
    // a replacement activity. Run the whole file operation off the UI thread.
    private static readonly TaskFactory Files = new(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler);

    private byte[]? ReadFile()
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
    }

    public Task<PlannerDocument> LoadAsync() => Files.StartNew(() =>
    {
        var bytes = ReadFile();
        var document = bytes is null ? PlannerDocument.Example()
            : JsonSerializer.Deserialize(bytes, PlannerJson.Default.PlannerDocument)
                ?? throw new InvalidDataException("Empty planner.");
        document.Validate();
        _baseline = bytes;
        return document;
    });

    public Task SaveAsync(PlannerDocument document) => Files.StartNew(() =>
    {
        document.Validate();
        // The comparison and replacement run in one exclusive work item. Another
        // activity in this process cannot commit between them. Missing differs from empty.
        var current = ReadFile();
        if (_baseline is null ? current is not null : current is null || !_baseline.AsSpan().SequenceEqual(current))
            throw new ConflictException();

        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, PlannerJson.Default.PlannerDocument);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
        _baseline = bytes;
    });
}
