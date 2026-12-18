using System.Globalization;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace SeamBench;

/// <summary>What both platforms' apps do for the native driver outside the timed calls.</summary>
internal static class BenchRun
{
    /// <summary>The prefix of each line of a run's result, so that a reader of a device's log finds them.</summary>
    public const string LinePrefix = "SEAMBENCH ";

    /// <summary>The last line of a run, after its result.</summary>
    public const string Done = "SEAMBENCH-DONE";

    /// <summary>Collects on the managed side, so that one block's garbage is not collected inside the next.</summary>
    public static void Settle()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>The managed collections so far, of any generation.</summary>
    public static int Collections() => GC.CollectionCount(0);

    /// <summary>
    /// The fields of one of the two statuses, a line each, for the driver to check each transport's changes against:
    /// the title, the count, 1 or 0 for busy, and the progress.
    /// </summary>
    public static string ExpectedStatus(int index)
    {
        var status = BenchData.Statuses[index];
        return string.Create(
            CultureInfo.InvariantCulture, $"{status.Title}\n{status.Count}\n{(status.Busy ? 1 : 0)}\n{status.Progress:R}");
    }

    /// <summary>
    /// A run's result: lines that say what ran, each a name and a value, then the driver's own lines, its samples.
    /// </summary>
    public static string Result(string platform, string device, string driverLines)
    {
        var result = new StringBuilder();
        void Info(string name, object? value) =>
            result.Append("info,").Append(name).Append(',').Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\n');
        Info("platform", platform);
        Info("device", device);
        Info("runtime", RuntimeInformation.FrameworkDescription);
        Info("runtimeIdentifier", RuntimeInformation.RuntimeIdentifier);
        Info("mono", Type.GetType("Mono.Runtime") is not null);
        Info("dynamicCodeSupported", RuntimeFeature.IsDynamicCodeSupported);
        Info("dynamicCodeCompiled", RuntimeFeature.IsDynamicCodeCompiled);
        Info("processors", Environment.ProcessorCount);
        Info("serverGc", GCSettings.IsServerGC);
        Info("gcLatency", GCSettings.LatencyMode);
        Info("rows", BenchData.RowCount);
        Info("documentCharacters", BenchData.DocumentLength);
        Info("blobBytes", BenchData.BlobLength);
        result.Append(driverLines);
        if (driverLines.Length > 0 && driverLines[^1] != '\n')
            result.Append('\n');
        return result.ToString();
    }
}
