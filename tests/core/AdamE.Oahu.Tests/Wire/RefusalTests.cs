using System.Globalization;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Wire;

/// <summary>
/// The three refusals a codec makes of a value the format has no bytes for: what each throws, the words of its
/// message, and what it leaves of the writer.
/// </summary>
public sealed class RefusalTests
{
    private enum Small : byte
    {
        One = 1,
    }

    private enum Signed : sbyte
    {
        One = 1,
    }

    private enum Short : short
    {
        One = 1,
    }

    private enum Plain
    {
        One = 1,
    }

    private enum Wide : long
    {
        One = 1,
    }

    private enum Unsigned : ulong
    {
        One = 1,
    }

    [Fact]
    public void A_value_that_is_not_null_is_returned_as_it_was_given()
    {
        var text = new string('a', 3);
        var record = new Part("a");

        Assert.Same(text, OahuWriter.NotNull(text, "Part.Name"));
        Assert.Same(record, OahuWriter.NotNull(record, "Stream Part's value"));
        Assert.Same(string.Empty, OahuWriter.NotNull(string.Empty, "Part.Name"));
    }

    [Theory]
    [InlineData("Part.Name", "Part.Name is null. A value whose type has no ? is never null.")]
    [InlineData("Stream FileName's value", "Stream FileName's value is null. A value whose type has no ? is never null.")]
    [InlineData("An item of Part.Tags", "An item of Part.Tags is null. A value whose type has no ? is never null.")]
    [InlineData("", " is null. A value whose type has no ? is never null.")]
    public void A_null_is_refused_with_its_position_at_the_start_of_the_message(string position, string message)
    {
        // Assert.Throws takes the exact type: the default end of the app prints the message of this type only.
        var ofString = Assert.Throws<OahuFaultException>(() => OahuWriter.NotNull<string>(null, position));
        var ofRecord = Assert.Throws<OahuFaultException>(() => OahuWriter.NotNull<Part>(null, position));

        Assert.Equal(message, ofString.Message);
        Assert.Equal(message, ofRecord.Message);
        Assert.Null(ofString.InnerException);
    }

    [Fact]
    public void A_position_that_is_null_is_the_codecs_own_mistake_whatever_the_value_is()
    {
        Assert.Equal(
            "position",
            Assert.Throws<ArgumentNullException>(() => OahuWriter.NotNull("a", null!)).ParamName);
        Assert.Equal(
            "position",
            Assert.Throws<ArgumentNullException>(() => OahuWriter.NotNull<string>(null, null!)).ParamName);
    }

    [Fact]
    public void An_enum_value_is_refused_with_its_number_whatever_type_the_enum_is_made_of()
    {
        Assert.Equal(Number("Small", "255"), Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Small", (Small)255)));
        Assert.Equal(Number("Signed", "-128"), Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Signed", (Signed)(-128))));
        Assert.Equal(Number("Short", "-2"), Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Short", (Short)(-2))));
        Assert.Equal(Number("Plain", "0"), Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Plain", (Plain)0)));
        Assert.Equal(
            Number("Plain", "-2147483648"),
            Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Plain", (Plain)int.MinValue)));
        Assert.Equal(
            Number("Wide", "-9223372036854775808"),
            Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Wide", (Wide)long.MinValue)));
        Assert.Equal(
            Number("Wide", "9223372036854775807"),
            Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Wide", (Wide)long.MaxValue)));

        // Above the largest long: the number is not turned into a long on its way to the message.
        Assert.Equal(
            Number("Unsigned", "18446744073709551615"),
            Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Unsigned", (Unsigned)ulong.MaxValue)));
        Assert.Equal(
            Number("Unsigned", "9223372036854775808"),
            Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Unsigned", (Unsigned)(1UL + long.MaxValue))));
    }

    [Fact]
    public void An_enum_value_s_number_is_written_the_same_way_in_every_culture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberGroupSeparator = "'";
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            // The culture is in force: a number formatted with it takes its minus sign.
            Assert.Equal("~7", (-7).ToString(CultureInfo.CurrentCulture));

            Assert.Equal(Number("Plain", "-7"), Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Plain", (Plain)(-7))));
            Assert.Equal(
                Number("Wide", "-1234567"),
                Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Wide", (Wide)(-1234567))));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void The_enum_refusal_judges_nothing_and_refuses_a_declared_value_too()
    {
        // The codec's switch is what knows the enum's members. The member only words the refusal.
        Assert.Equal(Number("Plain", "1"), Refused(() => OahuWriter.ThrowUndeclaredEnumValue("Plain", Plain.One)));
    }

    [Fact]
    public void A_value_that_is_no_case_is_refused_with_the_full_name_of_its_type()
    {
        Assert.Equal(
            "Screen has no case AdamE.Oahu.Tests.Wire.RefusalTests+Part. A union's value is one of its cases.",
            Refused(() => OahuWriter.ThrowNotACase("Screen", typeof(Part))));
        Assert.Equal(
            "Screen has no case System.String. A union's value is one of its cases.",
            Refused(() => OahuWriter.ThrowNotACase("Screen", typeof(string))));
    }

    [Fact]
    public void A_type_with_no_full_name_is_named_by_its_name()
    {
        // A type parameter has no full name.
        var parameter = typeof(List<>).GetGenericArguments()[0];
        Assert.Null(parameter.FullName);

        Assert.Equal(
            "Screen has no case T. A union's value is one of its cases.",
            Refused(() => OahuWriter.ThrowNotACase("Screen", parameter)));
    }

    [Fact]
    public void A_name_or_a_type_that_is_null_is_the_codecs_own_mistake()
    {
        Assert.Equal(
            "enumName",
            Assert.Throws<ArgumentNullException>(() => OahuWriter.ThrowUndeclaredEnumValue(null!, Plain.One)).ParamName);
        Assert.Equal(
            "unionName",
            Assert.Throws<ArgumentNullException>(() => OahuWriter.ThrowNotACase(null!, typeof(Part))).ParamName);
        Assert.Equal(
            "actual",
            Assert.Throws<ArgumentNullException>(() => OahuWriter.ThrowNotACase("Screen", null!)).ParamName);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("enum")]
    [InlineData("case")]
    public void A_refusal_inside_a_message_leaves_the_writer_with_no_bytes_to_give(string refusal)
    {
        var writer = new OahuWriter();

        var thrown = Assert.Throws<OahuFaultException>(() =>
        {
            _ = writer.WriteMessage(refusal, static (w, refusal) =>
            {
                w.WriteInt(42);
                Refuse(refusal);
            });
        });

        // The refusal itself leaves the message, with nothing put around it.
        Assert.Null(thrown.InnerException);
        Assert.Throws<InvalidOperationException>(() => { _ = writer.GetCompletedSpan(); });

        writer.Reset();
        writer.WriteInt(1);
        Assert.Equal("02", Hex.Of(writer.GetCompletedSpan()));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("enum")]
    [InlineData("case")]
    public void A_refusal_inside_a_list_or_a_batch_leaves_the_writer_with_no_bytes_to_give(string refusal)
    {
        var list = new OahuWriter();
        Assert.Throws<OahuFaultException>(() => list.WriteList<string>(["a", "b"], (w, item) =>
        {
            w.WriteString(item);
            Refuse(refusal);
        }));
        Assert.Throws<InvalidOperationException>(() => { _ = list.GetCompletedSpan(); });

        var batch = new OahuWriter();
        Assert.Throws<OahuFaultException>(() => batch.WriteBatch<Row>([new ListOp<Row>.Insert(0, new Row("a"))], (w, row) =>
        {
            w.WriteString(row.Key);
            Refuse(refusal);
        }));
        Assert.Throws<InvalidOperationException>(() => { _ = batch.GetCompletedSpan(); });
    }

    [Theory]
    [InlineData("null")]
    [InlineData("enum")]
    [InlineData("case")]
    public void A_refusal_outside_a_message_marks_no_writer_and_what_was_written_before_it_stays(string refusal)
    {
        // The three are methods of the type, so they know no writer. A caller that encodes by hand and catches the
        // refusal has the bytes written before it, and discards them itself.
        var writer = new OahuWriter();
        writer.WriteInt(42);

        Assert.Throws<OahuFaultException>(() => Refuse(refusal));

        Assert.Equal("54", Hex.Of(writer.GetCompletedSpan()));
    }

    private static void Refuse(string refusal)
    {
        switch (refusal)
        {
            case "null":
                _ = OahuWriter.NotNull<string>(null, "Part.Name");
                break;
            case "enum":
                OahuWriter.ThrowUndeclaredEnumValue("Plain", (Plain)8);
                break;
            case "case":
                OahuWriter.ThrowNotACase("Screen", typeof(Part));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(refusal));
        }
    }

    private static string Refused(Action refuse) => Assert.Throws<OahuFaultException>(refuse).Message;

    private static string Number(string name, string number) =>
        $"{name} has no member with the number {number}. An enum's value is one of its members.";

    private sealed record Part(string Name);

    private sealed record Row(string Key) : IOahuKeyed;
}
