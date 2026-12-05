using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using AdamE.Oahu.Tests.Loop;
using Xunit;
using Xunit.v3;

[assembly: RuleFaultsAreOahus]

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// The check that a rule Oahu's hosting code checks is raised as an <see cref="OahuFaultException"/>, the one type
/// whose message the default end of the app prints.
/// </summary>
/// <remarks>
/// Every fault a test's sink handles passes through <see cref="Check"/>. A fault of another type that code in
/// <c>AdamE.Oahu.Hosting</c> threw is recorded for the test that made the sink, and
/// <see cref="RuleFaultsAreOahusAttribute"/> fails that test when it ends. The sink says which test that is, as it
/// read it when it was made: the thread that raises a fault may carry no test, and tests run in parallel, so what
/// is recorded for no test in particular could be taken by any of them. A fault that was never thrown has no stack
/// trace and is not judged: the tests raise those themselves.
/// </remarks>
internal static class RuleFaults
{
    private const string HostingNamespace = "AdamE.Oahu.Hosting";

    // Where a fault is recorded when its sink was made where no test was known.
    private const string NoTest = "";

    private static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> s_found = new();

    /// <summary>The test running on the calling thread, for a sink to read when it is made.</summary>
    public static string? CurrentTest => TestContext.Current.Test?.UniqueID;

    /// <summary>Records the fault for the test that made the sink, if it breaks the rule.</summary>
    /// <param name="fault">The fault the sink was handed.</param>
    /// <param name="test">What <see cref="CurrentTest"/> was when the sink was made.</param>
    public static void Check(Exception fault, string? test)
    {
        if (Describe(fault) is { } found)
            s_found.GetOrAdd(test ?? NoTest, _ => new()).Enqueue(found);
    }

    /// <summary>
    /// What is wrong with the fault, or null. It is wrong when it is not an <see cref="OahuFaultException"/> and the
    /// first frame of its stack trace that is not the runtime's own is hosting code: Oahu checked a rule there and
    /// threw another type.
    /// </summary>
    public static string? Describe(Exception fault)
    {
        if (fault is OahuFaultException)
            return null;

        foreach (var frame in new StackTrace(fault, fNeedFileInfo: false).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (type?.Namespace is not { } named || named.StartsWith("System", StringComparison.Ordinal))
                continue;

            return named == HostingNamespace
                ? $"{fault.GetType().FullName} thrown by {type.FullName}.{method!.Name}: {fault.Message}"
                : null;
        }

        return null;
    }

    /// <summary>Takes what was recorded for the test, and what no test could be named for.</summary>
    public static IReadOnlyList<string> Take(string testId)
    {
        var taken = new List<string>();
        foreach (var id in new[] { testId, NoTest })
        {
            if (s_found.TryRemove(id, out var found))
                taken.AddRange(found);
        }

        return taken;
    }
}

/// <summary>Fails a test in which a rule of Oahu's hosting code was raised as a type other than its own.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class RuleFaultsAreOahusAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        var found = RuleFaults.Take(test.UniqueID);
        Assert.True(
            found.Count == 0,
            "A rule that Oahu checks was raised as a fault of another type than OahuFaultException, so the default end " +
            "of the app would not print its message: " + string.Join("; ", found));
    }
}
