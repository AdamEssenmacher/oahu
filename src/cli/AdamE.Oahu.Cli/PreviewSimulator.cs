using System.Diagnostics;
using System.Text.Json;

namespace AdamE.Oahu.Cli;

// One lease per command, including every appearance in a batch. A second process must
// enumerate after cleanup, or it can observe a device that is about to shut down.
internal sealed class PreviewSimulator(string directory) : IDisposable
{
    internal sealed record Device(string Name, string Udid, string Runtime, bool Created, bool Booted, bool Owned);

    private const string Name = "OAHU Preview";
    private FileStream? lease;
    private readonly Dictionary<string, Action> shutdowns = new(StringComparer.OrdinalIgnoreCase);

    internal Device Prepare(string? requested, Version minimum, bool shutdown, Func<string[], string> simctl)
    {
        lease ??= Acquire();
        using var doc = JsonDocument.Parse(simctl(["list", "-j", "devices", "runtimes"]));
        var runtimes = doc.RootElement.GetProperty("runtimes").EnumerateArray()
            .Where(r => r.GetProperty("platform").GetString() == "iOS" && Available(r))
            .Select(r => (Id: r.GetProperty("identifier").GetString()!, Runtime: r,
                Version: Version.TryParse(r.GetProperty("version").GetString(), out var v) ? v : null))
            .Where(r => r.Version >= minimum).OrderByDescending(r => r.Version).ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToArray();
        var devices = doc.RootElement.GetProperty("devices");
        var matches = new List<(Device Device, string State)>();
        foreach (var runtime in runtimes)
        {
            if (!devices.TryGetProperty(runtime.Id, out var group))
                continue;
            foreach (var item in group.EnumerateArray())
            {
                if (!Available(item) || !Guid.TryParseExact(item.GetProperty("udid").GetString(), "D", out var id))
                    continue;
                string udid = id.ToString("D").ToUpperInvariant();
                var title = item.GetProperty("name").GetString()!;
                var marker = Marker(id);
                bool owned = title == Name && File.Exists(marker) && File.ReadAllText(marker) == runtime.Id;
                if (requested is null ? !owned : title != requested && !udid.Equals(requested, StringComparison.OrdinalIgnoreCase))
                    continue;
                var state = item.GetProperty("state").GetString()!;
                matches.Add((new(title, udid, runtime.Id, false, state == "Booted", owned), state));
            }
        }

        if (requested is not null && matches.Count != 1)
            throw new InvalidOperationException($"Expected one available iOS {minimum}+ simulator matching '{requested}'. Choose a UDID from xcrun simctl list devices available.");
        var (device, initial) = matches.Count > 0 ? matches[0] : (Create(), "Shutdown");
        if (initial == "Shutdown")
        {
            // A successful boot is proof we started this device. Register before waiting
            // so bootstatus and xcodebuild failures both run cleanup.
            simctl(["boot", device.Udid]);
            if (shutdown)
                shutdowns[device.Udid] = () => simctl(["shutdown", device.Udid]);
        }
        else if (initial is not ("Booted" or "Booting"))
            throw new InvalidOperationException($"Simulator {device.Udid} is {initial}. Wait for it to settle and try again.");
        simctl(["bootstatus", device.Udid]);
        return device;

        Device Create()
        {
            foreach (var runtime in runtimes)
            {
                if (!runtime.Runtime.TryGetProperty("supportedDeviceTypes", out var types))
                    continue;
                foreach (var type in types.EnumerateArray().Where(t => t.GetProperty("productFamily").GetString() == "iPhone"))
                {
                    string value = simctl(["create", Name, type.GetProperty("identifier").GetString()!, runtime.Id]).Trim();
                    if (!Guid.TryParseExact(value, "D", out var id))
                        throw new InvalidOperationException("simctl create did not return a simulator UDID.");
                    File.WriteAllText(Marker(id), runtime.Id);
                    return new(Name, id.ToString("D").ToUpperInvariant(), runtime.Id, true, false, true);
                }
            }
            throw new InvalidOperationException($"Install an iOS {minimum}+ simulator runtime with an iPhone in Xcode.");
        }
    }

    private static bool Available(JsonElement item) =>
        item.TryGetProperty("isAvailable", out var value) && value.ValueKind == JsonValueKind.True;

    private string Marker(Guid id) => Path.Combine(directory, $"{id:D}.owned");

    private FileStream Acquire()
    {
        Directory.CreateDirectory(directory);
        // Keep the file after release so waiters always lock the same file.
        var path = Path.Combine(directory, "session.lock");
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e)
            {
                if (timer.Elapsed >= TimeSpan.FromMinutes(4))
                    throw new IOException($"Could not acquire the simulator lock at {path}. Check for another preview session.", e);
                Thread.Sleep(100);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            var failures = new List<string>();
            foreach (var shutdown in shutdowns.Values)
            {
                try { shutdown(); }
                catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    failures.Add(e.Message);
                }
            }
            if (failures.Count > 0)
                throw new InvalidOperationException(string.Join("\n", failures));
        }
        finally
        {
            shutdowns.Clear();
            lease?.Dispose();
            lease = null;
        }
    }
}
