namespace AdamE.Oahu.Blazor.Conformance;

/// <summary>What Program.cs saw as it initialized Oahu.</summary>
internal static class Startup
{
    internal static Exception? Failure { get; set; }

    /// <summary>How many screens the host listed as open before the call.</summary>
    internal static int? OpenScreensBefore { get; set; }

    internal static SynchronizationContext? ContextBefore { get; set; }

    internal static SynchronizationContext? ContextAfter { get; set; }
}
