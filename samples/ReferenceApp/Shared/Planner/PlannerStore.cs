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
    // Acceptance runs can request a fresh in-memory board or their own relaunch fixture.
    // Never interpret a launch parameter as a path.
    public static PlannerStore? ForLaunch(string directory, string? mode)
    {
        if (mode == "memory") return null;
        string name = Guid.TryParseExact(mode, "N", out var id) ? $"test-{id:N}.json" : "planner.json";
        return new PlannerStore(Path.Combine(directory, name));
    }

    // One exclusive scheduler preserves submission order, including a load queued by
    // a replacement activity. Run the whole file operation off the UI thread.
    private static readonly TaskFactory Files = new(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler);

    public Task<PlannerDocument> LoadAsync() => Files.StartNew(() =>
    {
        try
        {
            using var file = File.OpenRead(path);
            var document = JsonSerializer.Deserialize(file, PlannerJson.Default.PlannerDocument)
                ?? throw new InvalidDataException("Empty planner.");
            document.Validate();
            return document;
        }
        catch (FileNotFoundException) { return PlannerDocument.Example(); }
    });

    public Task SaveAsync(PlannerDocument document) => Files.StartNew(() =>
    {
        document.Validate();
        var temp = path + ".tmp";
        using (var file = File.Create(temp))
            JsonSerializer.Serialize(file, document, PlannerJson.Default.PlannerDocument);
        File.Move(temp, path, overwrite: true);
    });
}
