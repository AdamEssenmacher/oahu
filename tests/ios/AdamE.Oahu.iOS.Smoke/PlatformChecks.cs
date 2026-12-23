namespace AdamE.Oahu.iOS.Smoke;

/// <summary>
/// What the checks shared with the macOS smoke app need from each app: that app links them and has its own class of this
/// name.
/// </summary>
internal static class PlatformChecks
{
    /// <summary>What the class name of a container's view controller contains.</summary>
    internal const string HostingController = "UIHostingController";

    /// <summary>The platform's own container checks, run after the shared ones: none on iOS.</summary>
    internal static Task<bool> RunAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures) => Task.FromResult(true);
}
