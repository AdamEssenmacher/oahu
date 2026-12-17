using System.Collections;
using System.Text;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// Tests of <see cref="OahuExceptionDescription"/>, the text every host's default failure and fault handlers log.
/// </summary>
public sealed class ExceptionDescriptionTests
{
    private const string Omitted = " more inner exceptions not listed";

    [Fact]
    public void ReadsNoVirtualMemberOfTheException()
    {
        var hostile = new HostileException(new ArgumentException("inside"));

        var described = OahuExceptionDescription.Describe(new AggregateException(new ArgumentException("first"), hostile));
        var alone = OahuExceptionDescription.Describe(hostile);
        var name = OahuExceptionDescription.TypeName(hostile);

        Assert.Equal(0, hostile.Reads);
        Assert.Equal(
            Lines(
                "System.AggregateException",
                "  inner 1: System.ArgumentException",
                "  inner 2: " + typeof(HostileException).FullName,
                "  inner 2.1: System.ArgumentException"),
            described);
        Assert.Equal(Lines(typeof(HostileException).FullName!, "  inner 1: System.ArgumentException"), alone);
        Assert.Equal(typeof(HostileException).FullName, name);
    }

    [Fact]
    public void AFailureSaysWhereItCameFromAndLeavesTheMessageOut()
    {
        var thrown = new IOException("The user's file name.");

        Assert.Equal(
            "TasksViewModel.save failed: System.IO.IOException",
            OahuExceptionDescription.DescribeFailure(new AdamE.Oahu.Hosting.OahuFailure(thrown, "TasksViewModel", "save")));
        Assert.Equal(
            "TasksViewModel failed: System.IO.IOException",
            OahuExceptionDescription.DescribeFailure(new AdamE.Oahu.Hosting.OahuFailure(thrown, "TasksViewModel", null)));
        Assert.Equal(
            "An Oahu screen failed: System.IO.IOException",
            OahuExceptionDescription.DescribeFailure(new AdamE.Oahu.Hosting.OahuFailure(thrown, null, null)));
    }

    [Fact]
    public void WritesTheMessageOfOahusOwnExceptionsOnly()
    {
        Assert.Equal(
            "AdamE.Oahu.OahuFaultException: broke a rule",
            OahuExceptionDescription.Describe(new OahuFaultException("broke a rule")));
        Assert.Equal(
            "AdamE.Oahu.Wire.OahuFormatException: bad byte",
            OahuExceptionDescription.Describe(new OahuFormatException("bad byte", 3)));
        Assert.Equal(
            Lines("System.InvalidOperationException", "  inner 1: AdamE.Oahu.OahuFaultException: inner rule"),
            OahuExceptionDescription.Describe(
                new InvalidOperationException("app secret", new OahuFaultException("inner rule"))));
    }

    [Fact]
    public void DescribesAnExceptionWithoutInnerExceptionsByItsTypeAlone()
    {
        Assert.Equal("System.ArgumentException", OahuExceptionDescription.Describe(new ArgumentException("x")));
        Assert.Equal("System.AggregateException", OahuExceptionDescription.Describe(new AggregateException()));
    }

    [Fact]
    public void ListsInnerExceptionsBreadthFirst()
    {
        var described = OahuExceptionDescription.Describe(
            new AggregateException(
                new AggregateException(
                    new ArgumentException("a"),
                    new InvalidOperationException("b", new ArgumentNullException("c"))),
                new FormatException("d")));

        Assert.Equal(
            Lines(
                "System.AggregateException",
                "  inner 1: System.AggregateException",
                "  inner 2: System.FormatException",
                "  inner 1.1: System.ArgumentException",
                "  inner 1.2: System.InvalidOperationException",
                "  inner 1.2.1: System.ArgumentNullException"),
            described);
    }

    [Fact]
    public void ListsFourLevelsAndCountsTheInnerExceptionsBelow()
    {
        Exception deep = new ArgumentException("leaf");
        for (var level = 0; level < 10; level++)
            deep = new InvalidOperationException("level", deep);

        Assert.Equal(
            Lines(
                "System.InvalidOperationException",
                "  inner 1: System.InvalidOperationException",
                "  inner 1.1: System.InvalidOperationException",
                "  inner 1.1.1: System.InvalidOperationException",
                "  inner 1.1.1.1: System.InvalidOperationException",
                "  … 1" + Omitted),
            OahuExceptionDescription.Describe(deep));
    }

    [Fact]
    public void ListsSixteenInnerExceptionsOfOneAndCountsTheRest()
    {
        var described = OahuExceptionDescription.Describe(
            new AggregateException(Enumerable.Range(0, 20).Select(static _ => new ArgumentException("wide"))));

        var expected = new List<string> { "System.AggregateException" };
        for (var index = 1; index <= 16; index++)
            expected.Add("  inner " + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ": System.ArgumentException");
        expected.Add("  … 4" + Omitted);
        Assert.Equal(Lines([.. expected]), described);
    }

    [Fact]
    public void CutsALongNonAsciiTypeNameToItsLimitOnACharacter()
    {
        var described = OahuExceptionDescription.Describe(new ΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩException());

        // 51 ASCII bytes, then as many two-byte characters as leave room for the three-byte marker.
        Assert.Equal(
            "AdamE.Oahu.Tests.Hosting.ExceptionDescriptionTests+" + new string('Ω', 101) + "…",
            described);
        Assert.Equal(OahuExceptionDescription.MaxNameBytes, Encoding.UTF8.GetByteCount(described));
    }

    [Fact]
    public void CutsALongMessageOfOahusOwnBeforeASurrogatePair()
    {
        var message = "ab" + string.Concat(Enumerable.Repeat("\U0001F600", 300));

        var described = OahuExceptionDescription.Describe(new OahuFormatException(message, 0));

        // 2 + 254 * 4 bytes, with no room for a 255th four-byte character beside the marker.
        Assert.Equal(
            "AdamE.Oahu.Wire.OahuFormatException: ab" + string.Concat(Enumerable.Repeat("\U0001F600", 254)) + "…",
            described);
    }

    [Fact]
    public void KeepsAPairAfterAnUnpairedHighSurrogateWhenItFits()
    {
        var position = new string('a', 1014) + "\uD800" + "\U0001F600";

        var fault = Assert.Throws<OahuFaultException>(() => OahuWriter.NotNull<string>(null, position));
        var described = OahuExceptionDescription.Describe(fault);

        // 1,014 bytes, 3 for the unpaired high surrogate as U+FFFD and 4 for the pair fill the 1,021 left beside the
        // marker. Taking the unpaired surrogate with the pair's first half would keep two halves and drop the pair.
        Assert.Equal("AdamE.Oahu.OahuFaultException: " + position + "…", described);
    }

    [Fact]
    public void CutsAroundUnpairedSurrogatesOnACharacter()
    {
        // Not a theory: attribute arguments are stored as UTF-8, which has no unpaired surrogates.

        // An unpaired high surrogate that fits, followed by ASCII, is kept alone, as U+FFFD's 3 bytes.
        AssertCutAfter1018Bytes("\uD800b", "\uD800");

        // An unpaired low surrogate that fits is kept alone.
        AssertCutAfter1018Bytes("\uDC00b", "\uDC00");

        // An unpaired low surrogate before a pair: each is measured by itself, and the pair does not fit.
        AssertCutAfter1018Bytes("\uDC00\U0001F600", "\uDC00");

        // A pair whose first half would fit but whose 4 bytes do not: neither half is kept.
        AssertCutAfter1018Bytes("\U0001F600", "");

        // 1,018 ASCII bytes leave 3 of the 1,021 beside the marker.
        static void AssertCutAfter1018Bytes(string after, string kept)
        {
            var prefix = new string('a', 1018);

            var described = OahuExceptionDescription.Describe(new OahuFaultException(prefix + after + new string('b', 20)));

            Assert.Equal("AdamE.Oahu.OahuFaultException: " + prefix + kept + "…", described);
        }
    }

    [Fact]
    public void StopsAtTheBudgetWithRoomForTheNotice()
    {
        var described = OahuExceptionDescription.Describe(
            new AggregateException(Enumerable.Range(0, 16).Select(static _ => new ΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩException())));

        // The type's line is 25 bytes, and each inner line 268 or 269: ten fit within 3,000 less the notice's 80.
        var lines = described.Split('\n');
        Assert.Equal(12, lines.Length);
        Assert.Equal("  inner 10: AdamE.Oahu.Tests.Hosting.ExceptionDescriptionTests+" + new string('Ω', 101) + "…", lines[10]);
        Assert.Equal("  … 6" + Omitted, lines[11]);
        Assert.Equal(2747, Encoding.UTF8.GetByteCount(described));
    }

    [Fact]
    public void KeepsLongMessagesOfOahusOwnWithinTheBudget()
    {
        var message = new string('m', 2000);
        var described = OahuExceptionDescription.Describe(
            new AggregateException(Enumerable.Range(0, 16).Select(_ => new OahuFaultException(message))));

        var lines = described.Split('\n');
        Assert.Equal(4, lines.Length);
        Assert.Equal("  inner 2: AdamE.Oahu.OahuFaultException: " + new string('m', 1021) + "…", lines[2]);
        Assert.Equal("  … 14" + Omitted, lines[3]);
        Assert.True(Encoding.UTF8.GetByteCount(described) <= OahuExceptionDescription.Budget);
    }

    private static string Lines(params string[] lines) => string.Join('\n', lines);

    private sealed class ΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩΩException() : Exception("omega");

    // Every virtual member an exception's description could read throws, and counts the read.
    private sealed class HostileException(Exception inner) : Exception("unused", inner)
    {
        private int _reads;

        internal int Reads => Volatile.Read(ref _reads);

        public override string Message => Read<string>();

        public override string? StackTrace => Read<string?>();

        public override string? Source
        {
            get => Read<string?>();
            set => Read<string?>();
        }

        public override string? HelpLink
        {
            get => Read<string?>();
            set => Read<string?>();
        }

        public override IDictionary Data => Read<IDictionary>();

        public override Exception GetBaseException() => Read<Exception>();

        public override string ToString() => Read<string>();

        private T Read<T>()
        {
            Interlocked.Increment(ref _reads);
            throw new InvalidOperationException("A member of the exception was read.");
        }
    }
}
