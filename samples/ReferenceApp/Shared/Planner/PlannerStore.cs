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
    private byte[]? _invalid;

    internal sealed class ConflictException() : IOException("The planner changed in another window.");

    // Acceptance runs can request a fresh in-memory board or their own relaunch fixture.
    // Never interpret a launch parameter as a path.
    public static string? PathForLaunch(string directory, string? mode)
    {
        if (mode == "memory") return null;
        if (mode is not null && mode.StartsWith("invalid-", StringComparison.Ordinal)
            && Guid.TryParseExact(mode.AsSpan(8), "N", out var fixture))
            return Path.Combine(directory, $"test-invalid-{fixture:N}.json");
        string name = Guid.TryParseExact(mode, "N", out var id) ? $"test-{id:N}.json" : "planner.json";
        return Path.Combine(directory, name);
    }

    // One exclusive scheduler preserves submission order, including a load queued by
    // a replacement activity. Run the whole file operation off the UI thread.
    private static readonly TaskFactory Files = new(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler);

    private byte[]? ReadFile()
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException)
        {
            // Only an isolated recovery fixture starts with a truncated file.
            if (!Path.GetFileName(path).StartsWith("test-invalid-", StringComparison.Ordinal)) return null;
            using (var fixture = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                fixture.WriteByte((byte)'{');
            return File.ReadAllBytes(path);
        }
    }

    public Task<PlannerDocument> LoadAsync() => OpenAsync(recover: false);

    internal Task<PlannerDocument> OpenAsync(bool recover) => Files.StartNew(() =>
    {
        // Confirmation applies only to the exact document that failed validation.
        // A repaired file opens normally. Different bad bytes need new consent.
        var rejected = _invalid;
        _invalid = null;
        var bytes = ReadFile();
        var store = Path.GetFileName(path) == "planner.json" ? "default" : "fixture";
        RelaunchProbe.Write($"open store={store} bytes={bytes is not null}");
        if (recover && rejected is not null && bytes is not null && rejected.AsSpan().SequenceEqual(bytes))
        {
            var examples = PlannerDocument.Example();
            Write(examples, backup: $"{path}.{Guid.NewGuid():N}.bak");
            return examples;
        }

        try
        {
            var document = bytes is null ? PlannerDocument.Example()
                : JsonSerializer.Deserialize(bytes, PlannerJson.Default.PlannerDocument)
                    ?? throw new InvalidDataException("Empty planner.");
            document.Validate();
            RelaunchProbe.Snapshot("decoded", document.Home);
            _baseline = bytes;
            return document;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            _invalid = bytes;
            throw;
        }
    });

    public Task SaveAsync(PlannerDocument document) => Files.StartNew(() =>
    {
        document.Validate();
        // The comparison and replacement run in one exclusive work item. Another
        // activity in this process cannot commit between them. Missing differs from empty.
        var current = ReadFile();
        if (_baseline is null ? current is not null : current is null || !_baseline.AsSpan().SequenceEqual(current))
            throw new ConflictException();

        Write(document);
        RelaunchProbe.Snapshot("replaced", document.Home);
    });

    private void Write(PlannerDocument document, string? backup = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, PlannerJson.Default.PlannerDocument);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        if (backup is null) File.Move(temp, path, overwrite: true);
        else File.Replace(temp, path, backup);
        _baseline = bytes;
    }
}
