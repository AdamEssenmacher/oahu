using System.Globalization;
using AdamE.Oahu.Tests.Hosting;
using Xunit;

namespace AdamE.Oahu.Tests;

public sealed class ArgumentRangeTests
{
    public static TheoryData<string, int, int> Checks => new()
    {
        { "negative", -1, 0 },
        { "negative", int.MinValue, 0 },
        { "negative", 0, 0 },
        { "negative", 1, 0 },
        { "negative or zero", -1, 0 },
        { "negative or zero", int.MinValue, 0 },
        { "negative or zero", 0, 0 },
        { "negative or zero", 1, 0 },
        { "less than", -1, 1 },
        { "less than", 0, 1 },
        { "less than", 1, 1 },
        { "less than", int.MinValue, 1 },
        { "less than", -5, -3 },
        { "less than", -3, -3 },
        { "greater than or equal", 3, 3 },
        { "greater than or equal", 4, 3 },
        { "greater than or equal", 2, 3 },
        { "greater than or equal", -1, -1 },
        { "greater than or equal", -2, -1 },
        { "greater than or equal", int.MaxValue, int.MinValue },
    };

    [Theory]
    [MemberData(nameof(Checks))]
    public void Each_check_throws_what_the_runtimes_check_of_the_same_name_throws_under_the_invariant_culture(
        string check, int value, int other)
    {
        // Oahu's, with a culture that cannot be read as the thread's.
        var ours = UnreadableCulture.Run(() => Ours(check, value, other));

        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            var runtimes = Record.Exception(() => Runtimes(check, value, other));
            if (runtimes is null)
            {
                Assert.Null(ours);
                return;
            }

            // The messages are read under the invariant culture too: an exception of this type adds the value it
            // was given to its message as the message is read.
            var expected = Assert.IsType<ArgumentOutOfRangeException>(runtimes);
            var actual = Assert.IsType<ArgumentOutOfRangeException>(ours);
            Assert.Equal(expected.Message, actual.Message);
            Assert.Equal(expected.ParamName, actual.ParamName);
            Assert.Equal(expected.ActualValue, actual.ActualValue);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void A_check_names_the_argument_by_the_expression_it_was_given()
    {
        var count = -1;

        var thrown = Assert.Throws<ArgumentOutOfRangeException>(() => ArgumentRange.ThrowIfNegative(count));

        Assert.Equal("count", thrown.ParamName);
        Assert.StartsWith("count ('-1') must be a non-negative value.", thrown.Message, StringComparison.Ordinal);
    }

    private static void Ours(string check, int value, int other)
    {
        switch (check)
        {
            case "negative":
                ArgumentRange.ThrowIfNegative(value, "count");
                break;
            case "negative or zero":
                ArgumentRange.ThrowIfNegativeOrZero(value, "count");
                break;
            case "less than":
                ArgumentRange.ThrowIfLessThan(value, other, "count");
                break;
            case "greater than or equal":
                ArgumentRange.ThrowIfGreaterThanOrEqual(value, other, "count");
                break;
            default:
                Assert.Fail($"No check is known as {check}.");
                break;
        }
    }

    private static void Runtimes(string check, int value, int other)
    {
        switch (check)
        {
            case "negative":
                ArgumentOutOfRangeException.ThrowIfNegative(value, "count");
                break;
            case "negative or zero":
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, "count");
                break;
            case "less than":
                ArgumentOutOfRangeException.ThrowIfLessThan(value, other, "count");
                break;
            case "greater than or equal":
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, other, "count");
                break;
            default:
                Assert.Fail($"No check is known as {check}.");
                break;
        }
    }
}
