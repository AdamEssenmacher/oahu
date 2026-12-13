using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The most of each count a contract or a type may have for the Kotlin emitter to generate it, <c>OAHU404</c>. The JVM
/// limits a method to 65,535 bytes of code and a class to 65,535 constants, and a class over either compiles to an error
/// of the Kotlin compiler, not of the run. Each count below is the one whose growth reaches such a limit first, and each
/// limit is one rule: the largest multiple of 100 at or below 70% of the smallest count measured to fail, in a probe
/// that generated and compiled the cheapest growth of it and the most expensive, so that a change to a generated file
/// that makes it larger leaves a margin before a limit is wrong.
/// </summary>
/// <remarks>
/// | What is counted                         | Fails first, at                                         | Limit  | Margin |
/// | ---------------------------------------- | ------------------------------------------------------- | ------ | ------ |
/// | a model's streams and members together  | at 850, deepest editables and their edits (2)           | 500    | 59%    |
/// | an enum's entries                       | its static initialiser, at 4,104 entries                | 2,800  | 68%    |
/// | a union's cases                         | its codec's write, at 2,845 cases of one field          | 1,900  | 67%    |
/// | a union's fields, in all its cases      | its codec's constants, at 850 fields (1)                | 500    | 59%    |
///
/// (1) Cases of one field each, of the deepest value, eight nullable lists of a nullable record of its own, with empty
/// cases to 1,900: 800 compile and 850 do not, the codec's class too large. Each such field has its case's read and
/// write functions and its value's own at each level, about 80 constants a field. Fields of a list of a record of its
/// own, <c>List&lt;List&lt;T?&gt;?&gt;?</c>, in cases of 50, take about 36 and 1,850 of them fail; a field of an
/// <c>Int</c> takes about 3, and 20,050 of them fail.
///
/// (2) Editables each of the deepest value, eight nullable lists of a nullable record of its own, each with its edit:
/// 325 of each, 650 streams and members, compile, and 425 of each, 850, do not; the cause of that failure was not read.
/// A model reads and writes each stream's value inline, in its constructor and its preview's functions, so its cost a
/// stream grows with the value's depth. Of the shallowest values, a model's constructor fails first, at 2,345 keyed
/// lists: a list's holder costs the most, 28 bytes, an editable's and its edit's 31 for two, a state's 23 and an event
/// stream's 19. Its preview class's constants, at 5,945 methods, and its own, at about 14 a stream, come later.
///
/// Nothing else grows without a bound the contract rules or another limit set. A record's or a case's fields are at
/// most 245, by its data class's parameter slots, <c>OAHU403</c>; its codec reads and writes each list or nullable value
/// in functions of its own, as <see cref="KotlinValueTypes.Codec"/> says, so its read and write are a call a field, and
/// each such function is bounded by one value's nesting, which <c>ValueTypeModel.MaxLists</c> bounds. Measured at the
/// widest and deepest, 245 fields each of eight lists and nine nullables of a record of its own, all compile and load:
/// the largest method is a value's write, 6,689 bytes, the codec has 14,749 constants, and the data class's largest
/// method, its <c>hashCode</c>, is 5,876 bytes. A value's write by its depth of nullable lists: one 854 bytes, two
/// 1,551, four 2,933, eight 6,672. A union's case reads and writes in functions of its own too, so only the dispatch over
/// its cases and the constants of all its fields grow with the union.
/// </remarks>
internal static class KotlinLimits
{
    /// <summary>The most streams and members, together, of a contract.</summary>
    internal const int MaxModelMembers = 500;

    /// <summary>The most entries of an enum.</summary>
    internal const int MaxEnumEntries = 2800;

    /// <summary>The most cases of a union.</summary>
    internal const int MaxUnionCases = 1900;

    /// <summary>The most fields of a union's cases, in all.</summary>
    internal const int MaxUnionFields = 500;

    /// <summary>What a contract has past its limit, or <see langword="null"/> when it fits.</summary>
    internal static string? Problem(ContractModel model)
    {
        var count = model.Streams.Length + model.Members.Length;
        return count <= MaxModelMembers
            ? null
            : Message($"the model has {count} streams and members, more than the {MaxModelMembers}", "a model's constructor", "split the contract");
    }

    /// <summary>What a type has past its limit, or <see langword="null"/> when it fits.</summary>
    internal static string? Problem(NamedTypeModel type)
    {
        switch (type.Kind)
        {
            case NamedKind.Enum when type.Members.Length > MaxEnumEntries:
                return Message(
                    $"the enum {type.Name} has {type.Members.Length} entries, more than the {MaxEnumEntries}", "an enum's static initialiser", "split the enum");
            case NamedKind.Union when type.Cases.Length > MaxUnionCases:
                return Message(
                    $"the union {type.Name} has {type.Cases.Length} cases, more than the {MaxUnionCases}", "a union codec's write", "split the union");
            case NamedKind.Union:
                var fields = type.Cases.Sum(@case => @case.Fields.Length);
                return fields <= MaxUnionFields
                    ? null
                    : Message(
                        $"the union {type.Name} has {fields} fields in its cases, more than the {MaxUnionFields}",
                        "a union codec's constants",
                        "move some cases' fields into records of their own");
            default:
                return null;
        }
    }

    private static string Message(FormattableString counted, string what, string remedy) =>
        $"{counted.ToString(CultureInfo.InvariantCulture)} the Kotlin emitter generates, as {what} must fit the JVM's limits " +
        $"with room to spare: {remedy}";
}
