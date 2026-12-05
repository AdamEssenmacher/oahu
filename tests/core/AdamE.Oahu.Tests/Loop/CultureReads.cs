using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;
using Xunit.v3;

[assembly: OahuReadsNoCulture]

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// The check that Oahu reads nothing of the thread's culture. A culture is the app's: reading its formats is code of
/// the app, which can throw or block, and a message that depends on it is not the same text everywhere.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="OahuReadsNoCultureAttribute"/> makes a <see cref="WatchedCulture"/> the culture of every test of the
/// assembly, and so of the threads the test starts. A read of its number format, date format, comparison or casing is
/// recorded for the test when the code that asked the runtime for it is Oahu's, and the attribute fails the test when
/// it ends. So a message of Oahu's that formats a number with the thread's culture fails the test that reaches it,
/// with no test written for the message. The culture answers as the invariant culture does, so a test's own
/// formatting, and an assertion that formats its values as it fails, read it freely.
/// </para>
/// <para>
/// It records and does not throw, for two reasons. Where Oahu catches what a codec or an observer throws, the
/// culture's exception would be one more fault of theirs, and the test would pass. And an assertion that formats a
/// negative number as it fails reads the culture too, and would report the culture's exception in place of its own
/// message.
/// </para>
/// <para>
/// A read made to answer <see cref="object.ToString"/> belongs to whoever called it. A value's text is a question its
/// caller asks, in the caller's culture: a list writes its items with their own <c>ToString</c>, as a record the
/// compiler writes does. So the check passes over a frame that overrides <c>ToString</c>, and over the
/// <c>PrintMembers</c> the compiler gives a record, which <c>ToString</c> calls to write the members, and judges by
/// the caller above them. A test or an app that prints a value of Oahu's reads the culture freely, and Oahu printing
/// a value into a message of its own is found.
/// </para>
/// <para>
/// The runtime's code is the code in the runtime's own assemblies, which are told by the folder they are loaded
/// from. A namespace says nothing: an app may call one of its own <c>Systematic</c>. If the tests were ever published
/// with the runtime beside them, every assembly would count as the runtime's and the check would find nothing; its
/// own tests fail then, as they expect a read of Oahu's to be found.
/// </para>
/// <para>
/// A non-negative integer is formatted without the culture, so only what does read it is found: a negative number,
/// a floating-point number, a date, a format such as <c>N0</c>, and a comparison or change of case that is not
/// ordinal.
/// </para>
/// <para>
/// The UI culture is left alone. On CoreCLR the runtime reads the UI culture's name as it records a stack trace, which
/// the loop does for a fault it reports with one. That read is the subject of issue 221, and this check would fail
/// every such test until it is settled. The same culture can be made the UI culture here once it is.
/// </para>
/// </remarks>
internal static class CultureReads
{
    private static readonly Assembly s_oahu = typeof(OahuLoop).Assembly;

    // Where the runtime's own assemblies are. The tests' assemblies, Oahu's and the test framework's are elsewhere.
    private static readonly string? s_runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);

    private static readonly ConcurrentDictionary<Assembly, bool> s_runtimes = new();

    private static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> s_found = new();

    private static readonly ConcurrentDictionary<string, (CultureInfo Before, WatchedCulture Watched)> s_watched = new();

    /// <summary>
    /// Makes a watched culture the culture of the calling thread, and of the threads started from it, for the test.
    /// </summary>
    /// <param name="test">The test the reads are recorded for.</param>
    /// <param name="oahu">The assembly whose reads are recorded. The tests of the check give their own.</param>
    public static void Watch(string test, Assembly? oahu = null)
    {
        var watched = new WatchedCulture(test, oahu);
        s_watched[test] = (CultureInfo.CurrentCulture, watched);
        CultureInfo.CurrentCulture = watched;
    }

    /// <summary>
    /// Puts back the culture that <see cref="Watch"/> replaced, and takes what was recorded for the test. A culture
    /// that the test has set since is left as it is.
    /// </summary>
    public static IReadOnlyList<string> Unwatch(string test)
    {
        if (s_watched.TryRemove(test, out var was) && ReferenceEquals(CultureInfo.CurrentCulture, was.Watched))
            CultureInfo.CurrentCulture = was.Before;

        return Take(test);
    }

    /// <summary>
    /// The method of Oahu's that read the culture, or null when the code that asked the runtime for it is not Oahu's:
    /// the first frame decides that is not in an assembly of the runtime's, nor the check's own, nor an override of
    /// <see cref="object.ToString"/>, nor the method a record's <c>ToString</c> writes its members with.
    /// </summary>
    /// <param name="read">The stack of the read.</param>
    /// <param name="oahu">The assembly whose reads are found. The tests of the check give their own.</param>
    public static string? Reader(StackTrace read, Assembly? oahu = null)
    {
        foreach (var frame in read.GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (type is null || type == typeof(WatchedCulture) || type == typeof(CultureReads))
                continue;
            if (IsRuntimes(type.Assembly))
                continue;
            if (IsToString(method!) || IsPrintMembers(method!))
                continue;

            return type.Assembly == (oahu ?? s_oahu) ? $"{type.FullName}.{method!.Name}" : null;
        }

        return null;
    }

    // The runtime's code is told by where its assembly is, not by a name: an app can call a namespace of its own
    // anything, and one that begins as the runtime's do is still the app's.
    private static bool IsRuntimes(Assembly assembly) =>
        s_runtimes.GetOrAdd(
            assembly,
            static assembly => string.Equals(
                Path.GetDirectoryName(assembly.Location), s_runtimeDirectory, StringComparison.Ordinal));

    private static bool IsToString(MethodBase method) =>
        method is MethodInfo { Name: nameof(ToString) } candidate &&
        candidate.GetParameters().Length == 0 &&
        candidate.GetBaseDefinition().DeclaringType == typeof(object);

    // The method a record writes its members with, which the record's ToString calls: the compiler's, or one the
    // record's author wrote in its place. The members are formatted there, so it is part of answering ToString.
    private static bool IsPrintMembers(MethodBase method) =>
        method is MethodInfo { Name: "PrintMembers" } candidate &&
        candidate.GetParameters() is [{ ParameterType: var builder }] &&
        builder == typeof(StringBuilder);

    /// <summary>Records a read of <paramref name="what"/> for the test, if Oahu's code made it.</summary>
    public static void Check(string what, string test, Assembly? oahu = null)
    {
        if (Reader(new StackTrace(fNeedFileInfo: false), oahu) is { } reader)
            s_found.GetOrAdd(test, _ => new()).Enqueue($"{reader} read the culture's {what}");
    }

    /// <summary>Takes what was recorded for the test.</summary>
    public static IReadOnlyList<string> Take(string test) =>
        s_found.TryRemove(test, out var found) ? [.. found.Distinct()] : [];
}

/// <summary>
/// The invariant culture, which tells <see cref="CultureReads"/> of each read of what the runtime formats, compares
/// and changes case with.
/// </summary>
/// <param name="test">The test the reads are recorded for.</param>
/// <param name="oahu">The assembly whose reads are recorded. The tests of the check give their own.</param>
internal sealed class WatchedCulture(string test, Assembly? oahu = null) : CultureInfo(string.Empty)
{
    public override NumberFormatInfo NumberFormat
    {
        get
        {
            CultureReads.Check("number format", test, oahu);
            return base.NumberFormat;
        }
        set => base.NumberFormat = value;
    }

    public override DateTimeFormatInfo DateTimeFormat
    {
        get
        {
            CultureReads.Check("date format", test, oahu);
            return base.DateTimeFormat;
        }
        set => base.DateTimeFormat = value;
    }

    public override CompareInfo CompareInfo
    {
        get
        {
            CultureReads.Check("comparison", test, oahu);
            return base.CompareInfo;
        }
    }

    public override TextInfo TextInfo
    {
        get
        {
            CultureReads.Check("casing", test, oahu);
            return base.TextInfo;
        }
    }

    public override object? GetFormat(Type? formatType)
    {
        CultureReads.Check("format", test, oahu);
        return base.GetFormat(formatType);
    }
}

/// <summary>
/// Runs every test with a culture that is watched, and fails one in which Oahu's own code read the culture.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class OahuReadsNoCultureAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => CultureReads.Watch(test.UniqueID);

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        var found = CultureReads.Unwatch(test.UniqueID);
        Assert.True(
            found.Count == 0,
            "Oahu read the culture of the thread, which is the app's and can throw, block or change the text of a " +
            "message. Format with the invariant culture and compare by ordinal: " + string.Join("; ", found));
    }
}
