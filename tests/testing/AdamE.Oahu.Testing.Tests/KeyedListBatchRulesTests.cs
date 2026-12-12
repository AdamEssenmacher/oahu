using System.Collections.Immutable;
using System.Reflection;
using Xunit;
using Op = AdamE.Oahu.ListOp<AdamE.Oahu.Testing.Tests.KeyedListBatchRulesTests.Row>;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// The rules of a keyed list's batch are one source file, compiled into the core and linked into the testing package.
/// Each case runs against the testing package's copy, which nothing in the package uses yet, so it is reached by
/// reflection, and against the core's, through <see cref="KeyedListSource{T}.Apply"/>: both give the verdict the case
/// expects, with the same words.
/// </summary>
public sealed class KeyedListBatchRulesTests
{
    private static readonly Row A = new("a", "A");
    private static readonly Row B = new("b", "B");
    private static readonly Row C = new("c", "C");

    // Each batch applies to the rows [a, b]. The expected outcome is the rows after it, each as key=text, or the
    // position of the first operation that is not valid and what is wrong with it.
    public static TheoryData<string, Op?[], string> Cases() => new()
    {
        { "insert at the end", [new Op.Insert(2, C)], "a=A b=B c=C" },
        { "insert at the start", [new Op.Insert(0, C)], "c=C a=A b=B" },
        { "remove", [new Op.Remove(0)], "b=B" },
        { "move forward", [new Op.Move(0, 1)], "b=B a=A" },
        { "move to its own index", [new Op.Move(1, 1)], "a=A b=B" },
        { "replace with the same key", [new Op.Replace(0, new Row("a", "A2"))], "a=A2 b=B" },
        { "clear and insert", [new Op.Clear(), new Op.Insert(0, B), new Op.Insert(0, A)], "a=A b=B" },
        { "insert of a key an earlier operation removed", [new Op.Remove(0), new Op.Insert(1, A)], "b=B a=A" },
        { "insert before the start", [new Op.Insert(-1, C)], "0: the index -1 is not from 0 to 2" },
        { "insert past the end", [new Op.Insert(3, C)], "0: the index 3 is not from 0 to 2" },
        {
            "insert of a key the list has", [new Op.Insert(0, new Row("b", "Other"))],
            "0: the row at index 1 already has the key of the row it inserts"
        },
        {
            "insert of a key an earlier operation inserted", [new Op.Insert(0, C), new Op.Insert(0, C)],
            "1: the row at index 0 already has the key of the row it inserts"
        },
        { "insert of a null row", [new Op.Insert(0, null!)], "0: its row is null" },
        { "insert of a row with a null key", [new Op.Insert(0, new Row(null!, "No key"))], "0: the row's key is null" },
        {
            "insert of a key with U+0000", [new Op.Insert(0, new Row("k\0", "Nul"))],
            "0: the row's key \"k\\u0000\" has U+0000 or a lone surrogate at index 1"
        },
        {
            "insert of a key with a lone surrogate", [new Op.Insert(0, new Row("k\uD800", "Lone"))],
            "0: the row's key \"k\\uD800\" has U+0000 or a lone surrogate at index 1"
        },
        { "remove at the count", [new Op.Remove(2)], "0: the index 2 is not from 0 to 1" },
        { "remove before the start", [new Op.Remove(-1)], "0: the index -1 is not from 0 to 1" },
        { "move from the count", [new Op.Move(2, 0)], "0: the index 2 is not from 0 to 1" },
        { "move to the count", [new Op.Move(0, 2)], "0: the index 2 is not from 0 to 1" },
        { "replace at the count", [new Op.Replace(2, A)], "0: the index 2 is not from 0 to 1" },
        { "replace that changes the key", [new Op.Replace(0, B)], "0: a replace keeps the key of the row it replaces" },
        { "replace with a null row", [new Op.Replace(0, null!)], "0: its row is null" },
        { "a null operation", [null], "0: it is null" },
        {
            "a valid operation before one that is not", [new Op.Insert(2, C), new Op.Remove(3)],
            "1: the index 3 is not from 0 to 2"
        },
        {
            "an index valid only before an earlier operation", [new Op.Clear(), new Op.Remove(0)],
            "1: the index is 0, and the list has no rows"
        },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_testing_package_s_copy_gives_the_expected_verdict(string what, Op?[] batch, string expected)
    {
        var apply = typeof(OahuTestLoop).Assembly
            .GetType("AdamE.Oahu.KeyedListBatchRules", throwOnError: true)!
            .GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(typeof(Row));
        var rows = ImmutableList.CreateBuilder<Row>();
        rows.AddRange([A, B]);
        var keys = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        keys.UnionWith(["a", "b"]);

        var outcome = Describe(rows);
        for (var position = 0; position < batch.Length; position++)
        {
            var before = rows.ToImmutable();
            var beforeKeys = keys.ToImmutable();
            if (apply.Invoke(null, [batch[position], rows, keys]) is string why)
            {
                // An operation that is not valid changes nothing.
                Assert.Equal(before, rows.ToImmutable());
                Assert.True(beforeKeys.SetEquals(keys), what);
                outcome = $"{position}: {why}";
                break;
            }

            outcome = Describe(rows);
        }

        Assert.Equal(expected, outcome);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_core_s_copy_gives_the_same_verdict_through_a_keyed_list_source(
        string what, Op?[] batch, string expected)
    {
        var source = new KeyedListSource<Row>();
        source.Apply([new Op.Insert(0, A), new Op.Insert(1, B)]);
        var before = source.Items;

        string outcome;
        try
        {
            source.Apply(batch!);
            outcome = Describe(source.Items);
        }
        catch (ArgumentException e)
        {
            Assert.True(e.ParamName == "batch", what);
            Assert.Same(before, source.Items);
            const string prefix = "The operation at position ";
            const string suffix = ". Nothing was changed. (Parameter 'batch')";
            Assert.StartsWith(prefix, e.Message, StringComparison.Ordinal);
            Assert.EndsWith(suffix, e.Message, StringComparison.Ordinal);
            outcome = e.Message[prefix.Length..^suffix.Length]
                .Replace(" of the batch is not valid: ", ": ", StringComparison.Ordinal);
        }

        Assert.Equal(expected, outcome);
    }

    private static string Describe(IEnumerable<Row> rows) => string.Join(' ', rows.Select(row => $"{row.Key}={row.Text}"));

    /// <summary>A row of the cases.</summary>
    public sealed record Row(string Key, string Text) : IOahuKeyed;
}
