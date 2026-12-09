using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using Xunit;
using Xunit.v3;

[assembly: OahuReadsNoCulture]
[assembly: AssemblyFixture(typeof(LateCultureReads))]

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
/// Whose code asked is read from the stack of the read, and <see cref="Reader"/> is the one place that says how.
/// A read made to answer <see cref="object.ToString"/> belongs to whoever called it: a value's text is a question
/// its caller asks, in the caller's culture. So a test or an app that prints a value of Oahu's reads the culture
/// freely, and Oahu printing a value into a message of its own is found.
/// </para>
/// <para>
/// A non-negative integer is formatted without the culture, so only what does read it is found: a negative number,
/// a floating-point number, a date, a format such as <c>N0</c>, and a comparison or change of case that is not
/// ordinal.
/// </para>
/// <para>
/// A read for a test that has ended, made on a thread or in a task that outlived it and still carries its culture, is
/// no test's to fail. It is kept, once however often it is made, and <see cref="LateCultureReads"/> fails the run
/// with it when the run ends.
/// </para>
/// <para>
/// The UI culture is not watched here. The runtime reads the UI culture's name whenever it takes a text from its own
/// resources: the message of an exception it makes, such as the one an argument check throws, and the text of a stack
/// trace. The exceptions Oahu throws to a caller whose call is wrong are answered in the caller's own culture, on the
/// caller's own thread, and no fault waits on them, so watching the UI culture everywhere would find them all and
/// show nothing that matters. Where it matters is between a fault and the sink: the sink must have the fault before
/// Oahu runs any of the app's code or asks for it, and the thread's cultures are the app's code that the runtime runs
/// when Oahu asks it for a text. Hooks the app installs on the runtime itself, such as a first-chance exception handler
/// or an event listener on the runtime's event sources, are outside that, as the loop's page says. That is tested
/// where it holds, under a UI culture whose name cannot be read, for each way the loop finds a fault and for a string
/// from the native side that is not well-formed UTF-8, and by the end-process probe, with a thread whose cultures
/// block.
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

    // Each read for a test that had ended, once, with the test.
    private static readonly ConcurrentDictionary<(string Test, string Read), bool> s_late = new();

    // A read is recorded for its test or kept as late, and what was recorded for a test is taken, one at a time: so a
    // read made as the test takes its reads is in what is taken or in what is left for the next take. A test's end
    // stops watching it before it takes, so a read made as the test ends is the test's or late, never left behind.
    private static readonly Lock s_gate = new();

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
    /// The method of Oahu's that read the culture, or null when the code that asked the runtime for it is not Oahu's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A frame is whose the assembly of its method's module is. Not a name, and not its type: code that is made while
    /// the app runs, such as a compiled expression, has no type, and it still has a module.
    /// </para>
    /// <para>
    /// Walking out from the read, three kinds of frame are passed over. The first frame that is none of them decides:
    /// the read is Oahu's when that frame is Oahu's, and the app's when it is anyone else's.
    /// </para>
    /// <para>
    /// The check's own frames are passed over: the watched culture's and this class's.
    /// </para>
    /// <para>
    /// The runtime's are passed over. A frame is the runtime's when its assembly is in the folder the runtime's own
    /// assemblies are loaded from. That takes in the method the runtime makes to call through reflection, which has no
    /// type and is in the runtime's module. A namespace says nothing: an app may call one of its own
    /// <c>Systematic</c>. If the tests were ever published with the runtime beside them, every assembly would count
    /// as the runtime's and the check would find nothing; its own tests fail then, as they expect a read of Oahu's
    /// to be found.
    /// </para>
    /// <para>
    /// A frame that answers <see cref="object.ToString"/> is passed over, and the caller above it is judged. That is
    /// an override of <see cref="object.ToString"/>, and the method a record writes its members with, which the
    /// record's <c>ToString</c> calls: <c>PrintMembers</c>, taking the <see cref="StringBuilder"/>. A record's is
    /// told by what the compiler wrote, which it marks: that method, or, where the record's author wrote that
    /// method, the record's <c>ToString</c>. A method that has only the name is judged as any other.
    /// </para>
    /// <para>
    /// This is a tool of the tests, and it has only a stack to go by. A method the runtime compiled into its caller
    /// is no frame, so in a Release build a read through a small method of Oahu's can be taken for its caller's; the
    /// Debug build compiles no method into another. An override of <see cref="object.ToString"/> that is given to
    /// Oahu as the callback itself is taken for Oahu printing a value. And a frame the runtime left with a tail call
    /// is not there to judge.
    /// </para>
    /// </remarks>
    /// <param name="read">The stack of the read.</param>
    /// <param name="oahu">The assembly whose reads are found. The tests of the check give their own.</param>
    public static string? Reader(StackTrace read, Assembly? oahu = null)
    {
        foreach (var frame in read.GetFrames())
        {
            if (frame.GetMethod() is not { } method)
                continue;

            var type = method.DeclaringType;
            if (type == typeof(WatchedCulture) || type == typeof(CultureReads))
                continue;

            var owner = method.Module.Assembly;
            if (IsRuntimes(owner) || AnswersToString(method))
                continue;
            if (owner != (oahu ?? s_oahu))
                return null;

            return type is null
                ? $"{method.Name}, a method with no type in {owner.GetName().Name},"
                : $"{type.FullName}.{method.Name}";
        }

        return null;
    }

    // An assembly made while the app runs is loaded from no folder, so it is not the runtime's. It is told by being
    // dynamic, before its location is read: the location of a dynamic assembly may throw rather than be empty.
    private static bool IsRuntimes(Assembly assembly) =>
        s_runtimes.GetOrAdd(
            assembly,
            static assembly => !assembly.IsDynamic && string.Equals(
                Path.GetDirectoryName(assembly.Location), s_runtimeDirectory, StringComparison.Ordinal));

    private static bool AnswersToString(MethodBase method) =>
        method is MethodInfo candidate && (IsToString(candidate) || IsMemberWriter(candidate));

    private static bool IsToString(MethodInfo method) =>
        method.Name == nameof(ToString) && method.GetBaseDefinition().DeclaringType == typeof(object);

    // The method a record's ToString writes the members with. The compiler writes both, and marks what it wrote. An
    // author may write either one in its place, and the compiler still writes the other. The writer has no type
    // parameters: a record has exactly one method of its name and parameter without them, and another of that name and
    // parameter must have some. The ToString looked for has none either: a type may also have a generic one, which
    // takes no value.
    private static bool IsMemberWriter(MethodInfo method) =>
        method.Name == "PrintMembers" &&
        !method.IsGenericMethod &&
        method.GetParameters() is [{ ParameterType: var builder }] &&
        builder == typeof(StringBuilder) &&
        (IsCompilers(method) || IsCompilers(method.DeclaringType?.GetMethod(nameof(ToString), 0, Type.EmptyTypes)));

    private static bool IsCompilers(MethodInfo? method) =>
        method is not null && method.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);

    /// <summary>Records a read of <paramref name="what"/> for the test, if Oahu's code made it.</summary>
    public static void Check(string what, string test, Assembly? oahu = null)
    {
        if (Reader(new StackTrace(fNeedFileInfo: false), oahu) is not { } reader)
            return;

        Record($"{reader} read the culture's {what}", test);
    }

    /// <summary>
    /// Records a read that Oahu's code made, for the test: found while the test is watched, and late once it has
    /// ended. The stack walk that tells whose a read is comes before, in <see cref="Check"/>.
    /// </summary>
    internal static void Record(string read, string test)
    {
        lock (s_gate)
        {
            if (s_watched.ContainsKey(test))
                s_found.GetOrAdd(test, _ => new()).Enqueue(read);
            else
                s_late.TryAdd((test, read), true);
        }
    }

    /// <summary>Takes what was recorded for the test.</summary>
    public static IReadOnlyList<string> Take(string test)
    {
        lock (s_gate)
            return s_found.TryRemove(test, out var found) ? [.. found.Distinct()] : [];
    }

    /// <summary>Takes the reads kept for the test after it ended, or for every test when none is named.</summary>
    public static IReadOnlyList<string> TakeLate(string? test = null)
    {
        var taken = new List<string>();
        foreach (var late in s_late.Keys)
        {
            if ((test is null || late.Test == test) && s_late.TryRemove(late, out _))
                taken.Add($"{late.Read}, for the test {late.Test}, which had ended");
        }

        return taken;
    }
}

/// <summary>
/// Fails the run when it ends if Oahu read the culture for a test that had already ended: on a thread or in a task
/// that outlived the test, where no test was left to fail.
/// </summary>
/// <remarks>
/// xUnit makes it before the assembly's first test and disposes of it after the last, and reports what disposing of
/// it throws as a failure of the run. A read made after that is not seen.
/// </remarks>
public sealed class LateCultureReads : IDisposable
{
    public void Dispose() => End(CultureReads.TakeLate());

    /// <summary>Fails when any read was made late.</summary>
    internal static void End(IReadOnlyList<string> late) =>
        Assert.True(
            late.Count == 0,
            "Oahu read the culture of the thread after the test it was made for had ended, on a thread or in a task " +
            "that outlived the test. The culture is the app's: format with the invariant culture and compare by " +
            "ordinal: " + string.Join("; ", late));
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

    // The runtime asks for a number or date format through this, and is handed the one the property above gives, which
    // records the read: so a read is recorded once, by what was read. Anything else asked for is recorded here.
    public override object? GetFormat(Type? formatType)
    {
        if (formatType == typeof(NumberFormatInfo))
            return NumberFormat;
        if (formatType == typeof(DateTimeFormatInfo))
            return DateTimeFormat;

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
