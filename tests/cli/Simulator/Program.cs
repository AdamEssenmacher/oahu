using System.Text.Json;
using AdamE.Oahu.Cli;

var directory = Directory.CreateTempSubdirectory();
try
{
    Run(directory.FullName);
}
finally
{
    directory.Delete(true);
}

static void Run(string folder)
{
    var minimum = new Version(17, 0);
    var other = Guid.NewGuid().ToString();
    var old = Guid.NewGuid().ToString();
    var created = Guid.NewGuid().ToString();
    string state = "Shutdown";
    int creates = 0, boots = 0, stops = 0;
    bool fail = false;
    File.WriteAllText(Path.Combine(folder, old + ".owned"), "retired");
    object Item(string id) => new { udid = id, name = "OAHU Preview", isAvailable = true, state };
    object Runtime(string id, bool available) => new
    {
        identifier = id,
        platform = "iOS",
        isAvailable = available,
        version = "18.0",
        supportedDeviceTypes = new[] { new { identifier = "phone", productFamily = "iPhone" } }
    };

    string Simctl(string[] command)
    {
        switch (command)
        {
            case ["list", ..]:
                return JsonSerializer.Serialize(new
                {
                    runtimes = new[] { Runtime("live", true), Runtime("retired", false) },
                    devices = new
                    {
                        live = creates > 0 ? new[] { Item(other), Item(created) } : new[] { Item(other) },
                        retired = new[] { Item(old) }
                    }
                });
            case ["create", "OAHU Preview", "phone", "live"]:
                creates++;
                return created;
            case ["boot", var id] when id.Equals(created, StringComparison.OrdinalIgnoreCase):
                boots++;
                state = "Booted";
                return "";
            case ["shutdown", var id] when id.Equals(created, StringComparison.OrdinalIgnoreCase):
                stops++;
                state = "Shutdown";
                return "";
            case ["bootstatus", _]:
                return fail ? throw new InvalidOperationException("boot failure") : "";
            default:
                throw new Exception($"Unexpected simulator operation {string.Join(' ', command)}");
        }
    }

    using var ready = new ManualResetEventSlim();
    Task second;
    using (var session = new PreviewSimulator(folder))
    {
        var device = session.Prepare(null, minimum, true, Simctl);
        Require(device.Created && device.Owned && !device.Booted);
        Require(session.Prepare(null, minimum, true, Simctl).Booted);
        second = Task.Run(() =>
        {
            using var next = new PreviewSimulator(folder);
            ready.Set();
            var reused = next.Prepare(null, minimum, true, Simctl);
            Require(!reused.Created && reused.Owned && !reused.Booted);
        });
        Require(ready.Wait(TimeSpan.FromSeconds(5)) && !second.Wait(250));
    }
    Require(second.Wait(TimeSpan.FromSeconds(5)));
    Require(creates == 1 && boots == 2 && stops == 2);
    foreach (var previous in new[] { "Booting", "Booted" })
    {
        state = previous;
        using var session = new PreviewSimulator(folder);
        Require(!session.Prepare(other, minimum, true, Simctl).Owned);
        Require(session.Prepare(null, minimum, true, Simctl).Owned);
        foreach (var selection in new[] { old, "OAHU Preview", "missing" })
        {
            try
            {
                session.Prepare(selection, minimum, true, Simctl);
                throw new Exception("Expected an unavailable or ambiguous device failure");
            }
            catch (InvalidOperationException e) when (e.Message.Contains("Expected one")) { }
        }
    }
    Require(creates == 1 && boots == 2 && stops == 2);
    state = "Shutdown";
    fail = true;
    try
    {
        using var session = new PreviewSimulator(folder);
        session.Prepare(null, minimum, true, Simctl);
        throw new Exception("Expected bootstatus to fail");
    }
    catch (InvalidOperationException e) when (e.Message == "boot failure") { }
    Require(stops == 3 && !File.Exists(Path.Combine(folder, other + ".owned")));
    Console.WriteLine("PASS simulator ownership, contention and cleanup");
}

static void Require(bool condition)
{
    if (!condition)
        throw new Exception("Unexpected simulator lifecycle");
}
