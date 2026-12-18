using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The most of each count a contract or a type may have for the Kotlin emitter to generate it, <c>OAHU404</c>. The JVM
/// limits a method to 65,535 bytes of code and a class to 65,535 constants, and a class over either compiles to an error
/// of the Kotlin compiler, not of the run. Each count below is the one whose growth reaches such a limit first. For an
/// enum and a union, whose most expensive growth was measured to fail, the limit is the largest multiple of 100 at or
/// below 70% of the smallest count measured to fail, in a probe that generated and compiled the cheapest growth of it
/// and the most expensive, so that a change to a generated file that makes it larger leaves a margin before a limit is
/// wrong. A model's limit has another basis, as note (2) says, and so has the length of a data class's descriptors, as
/// note (3) says.
/// </summary>
/// <remarks>
/// | What is counted                         | Fails first, at                                         | Limit  | Margin  |
/// | ---------------------------------------- | ------------------------------------------------------- | ------ | ------- |
/// | a model's streams and members together  | its constructor, at 2,350 shallowest keyed lists (2)    | 500    | 21% (2) |
/// | an enum's entries                       | its static initialiser, at 4,104 entries                | 2,800  | 68%     |
/// | a union's cases                         | its codec's write, at 2,845 cases of one field          | 1,900  | 67%     |
/// | a union's fields, in all its cases      | its codec's constants, at 850 fields (1)                | 500    | 59%     |
///
/// The margin is the limit as a share of the count in the second column, the smallest measured to fail.
///
/// (1) Cases of one field each, of the deepest value, eight nullable lists of a nullable record of its own, with empty
/// cases to 1,900: 800 compile and 850 do not, the codec's class too large. Each such field has its case's read and
/// write functions and its value's own at each level, about 80 constants a field. Fields of a list of a record of its
/// own, <c>List&lt;List&lt;T?&gt;?&gt;?</c>, in cases of 50, take about 36 and 1,850 of them fail; a field of an
/// <c>Int</c> takes about 3, and 20,050 of them fail.
///
/// (2) A model reads and writes each stream's value inline, in its constructor and its preview's functions, so its cost
/// a stream grows with the value's depth. Of the shallowest values, its constructor fails first: 2,300 keyed lists
/// compile, the constructor's last instruction at offset 64,288, and 2,350 fail as a method too large. Its
/// constructor's bytes a stream: a keyed list 28, an editable and its edit 31 for the pair, a state 23, an event stream
/// 19, and a method none. Its constants a counted stream or member, the model's and its preview's: a keyed list 18 and
/// 17, an editable or its edit 9.5 and 8.5, a state 13 and 6, an event stream 9 and 6, a method 1 and 11, and a Task
/// method, whose suspend form awaitX is a second function of the model, 2 and 11. Of the deepest values, eight nullable
/// lists of a nullable record of its own, no failure was measured, since compiling near one needs several times the
/// memory a build has. Measured with an 8 GB Kotlin daemon: 250 editables with their edits, 500 counted, give the model
/// 17,590 constants and a 7.5 KB constructor and its preview 21,328 constants; 425 of each, 850 counted, compile too,
/// the model 29,681 constants and a 12.9 KB constructor and its preview 36,056 constants. 500 keyed lists of such rows
/// give the model 17,117 constants and a 13.9 KB constructor and its preview 19,603; 500 methods of such an argument,
/// each of a record of its own, the model 17,766 and its preview 20,183, and 500 Task methods, whose awaitX writes the
/// argument a second time, the model 29,810 and its preview 20,184, the largest method a value's write of 6,693 bytes;
/// the suspend form makes one suspend call, its last, so it adds no class. The preview's constants a counted unit, at
/// that depth: an editable or its edit 42.7, a Task method 40.4, a keyed list 39.2; the model's are about 35 for each,
/// but a Task method's, 59.6. Extrapolated, not measured, from the two points of editables: the preview's constants
/// grow about 42 a unit, and would reach 65,535 near 1,550 deepest editables and edits; from the Task methods, the
/// model's grow about 60 a unit, and would reach it near 1,100. The limit is kept at 500, which is measured to compile
/// for each of these three kinds at the deepest value, where the nearest JVM limit is under 46% used: the model's
/// constants with 500 Task methods (29,810 of 65,535, 45.5%), and the preview's with editables, about 33% (21,328). 500
/// is under half of the first failure extrapolated for Task methods, under a third of that for editables, and under a
/// quarter, 21%, of the measured shallow one. It is the lower number because a limit can be raised later without
/// breaking a contract that compiles today, and cannot be lowered.
///
/// (3) A class file holds each of its methods' descriptors, and each generic signature, as one constant of at most
/// 65,535 bytes of modified UTF-8. The data class of a record or a union's case spells every field's JVM type in its
/// constructor's, its <c>copy</c>'s and its synthetic <c>copy$default</c>'s, a record, union or enum by its full name,
/// package included, and a list's item in the constructor's and the copy's signature. A wide data class of long names in
/// a long package passes that limit, and the Kotlin compiler fails in ASM with <c>UTF8 string too large</c>, so the
/// emitter computes each of these constants, as <see cref="Constants"/> does, and refuses a record or case whose
/// longest passes 65,535 bytes. The limit is exact, not a margin, as the constants are spelled from the fields alone.
/// Measured with Kotlin 2.4.0, JVM target 17 and the build's 2 GB Kotlin daemon: in a package of 64 characters, a record
/// of 244 fields of a record of a 200-character name and one of a 156-character name has a <c>copy$default</c> of
/// 65,535 bytes and compiles, and with the last name one character longer, 65,536 bytes, it fails; a union's case of
/// such fields compiles at 65,535 and fails at 65,536 too. In a package of 47 characters, 245 fields of lists of such
/// records give a <c>copy</c> whose signature compiles at 65,535 bytes and fails at 65,536, a record's and a case's
/// alike. A list's item is written with a wildcard, <c>+</c>, when its class can have a subclass, a list, a union or an
/// enum, and without one for a record's data class, as the compiled signatures were read to have. Other constants grow
/// with a data class's fields too, its <c>toString</c>'s recipe and its Kotlin metadata, but the compiler splits each
/// into constants that fit: 245 fields of 2,000-character names compile, the longest constant 64,462 bytes.
///
/// These limits keep each class within the JVM's. They do not bound the memory the Kotlin compiler needs, which grows
/// with all the generated code of a module: 250 editables each of an eight-deep value of a record of its own, with
/// their edits, need more than a 2 GB Kotlin daemon, and compile with 8 GB. A module that runs out of memory needs a
/// larger heap in its Gradle properties, not a smaller contract.
///
/// Nothing else grows without a bound the contract rules or another limit set. A record's or a case's fields are at
/// most 245, by its data class's parameter slots, <c>OAHU403</c>, and its constants' lengths by note (3); its codec
/// reads and writes each list or nullable value in functions of its own, as <see cref="KotlinValueTypes.Codec"/> says,
/// so its read and write are a call a field, and each such function is bounded by one value's nesting, which
/// <c>ValueTypeModel.MaxLists</c> bounds. Measured at the widest and deepest, 245 fields each of eight lists and nine
/// nullables of a record of its own, all compile and load: the largest method is a value's write, 6,689 bytes, the
/// codec has 14,749 constants, and the data class's largest method, its <c>hashCode</c>, is 5,876 bytes. A value's
/// write by its depth of nullable lists: one 854 bytes, two 1,551, four 2,933, eight 6,672. A union's case reads and
/// writes in functions of its own too, so only the dispatch over its cases and the constants of all its fields grow
/// with the union.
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

    /// <summary>The most bytes of one constant of a class file, in modified UTF-8, as a method's descriptor is.</summary>
    internal const int MaxConstantBytes = 65535;

    /// <summary>
    /// What the data class of a record or a union's case has past the JVM's limit on one constant, or
    /// <see langword="null"/> when each of its constants fits, as note (3) says.
    /// </summary>
    /// <param name="what">The data class, as the message names it: <c>record R</c>, or <c>case C of union U</c>.</param>
    /// <param name="binaryName">
    /// The data class's JVM name: the package's, with slashes, <c>/</c> and the record's, or the union's, <c>$</c> and the
    /// case's.
    /// </param>
    /// <param name="package">The run's package, every generated type's.</param>
    /// <param name="kinds">The kind of each type the fields may name, by its name.</param>
    /// <param name="fields">The data class's fields.</param>
    internal static string? Problem(
        string what, string binaryName, string package, IReadOnlyDictionary<string, NamedKind> kinds, EquatableArray<FieldModel> fields)
    {
        if (fields.IsEmpty)
            return null;
        var (method, kind, bytes) = Constants(binaryName, package, kinds, fields).MaxBy(constant => constant.Bytes);
        return bytes <= MaxConstantBytes
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"the data class of {what}, of {fields.Length} fields, has a {method} whose JVM {kind} is {bytes:N0} bytes, " +
                $"more than the {MaxConstantBytes:N0} of one constant of a class file; each field of a record, union or enum " +
                $"spells its type's full name, package {package} included: ") +
            "move some fields into a record of their own, or shorten the package or the types' names";
    }

    /// <summary>
    /// The constants of a data class of these fields that grow with them, each with its length in modified UTF-8: the
    /// descriptors of its constructor, its <c>copy</c> and its synthetic static <c>copy$default</c>, which takes the value,
    /// the fields, an <c>Int</c> mask for each 32 fields or part of 32 and a marker, and the generic signatures of its
    /// constructor and its <c>copy</c>, which spell a list's item. A method with no list has no signature of its own, and
    /// then its signature here is its descriptor.
    /// </summary>
    /// <param name="binaryName">The data class's JVM name, as <c>Problem</c> takes it.</param>
    /// <param name="package">The run's package.</param>
    /// <param name="kinds">The kind of each type the fields may name, by its name.</param>
    /// <param name="fields">The fields, at least one.</param>
    internal static IEnumerable<(string Method, string Kind, int Bytes)> Constants(
        string binaryName, string package, IReadOnlyDictionary<string, NamedKind> kinds, EquatableArray<FieldModel> fields)
    {
        var self = $"L{binaryName};";
        var jvm = new JvmTypes(package.Replace('.', '/'), kinds);
        var descriptors = string.Concat(fields.Select(field => jvm.Descriptor(field.Type)));
        var signatures = string.Concat(fields.Select(field => jvm.Signature(field.Type)));
        var masks = new string('I', (fields.Length + 31) / 32);
        return new (string Method, string Kind, string Text)[]
            {
                ("constructor", "descriptor", $"({descriptors})V"),
                ("copy", "descriptor", $"({descriptors}){self}"),
                ("copy$default", "descriptor", $"({self}{descriptors}{masks}Ljava/lang/Object;){self}"),
                ("constructor", "signature", $"({signatures})V"),
                ("copy", "signature", $"({signatures}){self}"),
            }
            .Select(constant => (constant.Method, constant.Kind, ModifiedUtf8Length(constant.Text)));
    }

    // A string's length in the modified UTF-8 of a class file's constants: a NUL takes two bytes, as does each character
    // to U+07FF, and each UTF-16 unit above that, a surrogate of a pair included, three.
    internal static int ModifiedUtf8Length(string text) =>
        text.Sum(character => character switch
        {
            '\0' => 2,
            < '\u0080' => 1,
            < '\u0800' => 2,
            _ => 3,
        });

    // The JVM types the data class of a record or a case declares its fields' values as.
    private sealed class JvmTypes(string package, IReadOnlyDictionary<string, NamedKind> kinds)
    {
        // The erased type, as a method's descriptor writes it: a non-null Boolean, Int, Long or Double is primitive, and
        // a nullable one boxed.
        internal string Descriptor(ValueTypeModel type) => type.Kind switch
        {
            ValueKind.Bool when !type.IsNullable => "Z",
            ValueKind.Int when !type.IsNullable => "I",
            ValueKind.Long when !type.IsNullable => "J",
            ValueKind.Double when !type.IsNullable => "D",
            ValueKind.List => "Ljava/util/List;",
            _ => Boxed(type),
        };

        // The type as a method's generic signature writes it, which a constructor and copy have when a field is a list.
        internal string Signature(ValueTypeModel type) => type.Kind == ValueKind.List ? $"Ljava/util/List<{Argument(type.Item!)}>;" : Descriptor(type);

        // A list's item as a type argument: boxed, and, as Kotlin writes List<out E> in a parameter, a wildcard, +, unless
        // the item's class can have no subclass: a list, a union and an enum can, a record's data class cannot.
        private string Argument(ValueTypeModel item) => item.Kind switch
        {
            ValueKind.List => "+" + Signature(item),
            ValueKind.Named when kinds[item.Name!] is NamedKind.Union or NamedKind.Enum => "+" + Boxed(item),
            _ => Boxed(item),
        };

        private string Boxed(ValueTypeModel type) => type.Kind switch
        {
            ValueKind.Bool => "Ljava/lang/Boolean;",
            ValueKind.Int => "Ljava/lang/Integer;",
            ValueKind.Long => "Ljava/lang/Long;",
            ValueKind.Double => "Ljava/lang/Double;",
            ValueKind.String => "Ljava/lang/String;",
            ValueKind.Instant => "Ljava/time/Instant;",
            ValueKind.Duration => "Ljava/time/Duration;",
            ValueKind.Day => "Ljava/time/LocalDate;",
            ValueKind.Time => "Ljava/time/LocalTime;",
            ValueKind.Color => $"L{KotlinSymbol.OahuColor.Package.Replace('.', '/')}/{KotlinSymbol.OahuColor.Name};",
            ValueKind.Bytes => $"L{KotlinSymbol.OahuBytes.Package.Replace('.', '/')}/{KotlinSymbol.OahuBytes.Name};",
            ValueKind.List => Signature(type),
            ValueKind.Named => $"L{package}/{type.Name};",
            _ => throw new InvalidOperationException($"A value of a record or a union's case is never {type.Kind}."),
        };
    }

    private static string Message(FormattableString counted, string what, string remedy) =>
        $"{counted.ToString(CultureInfo.InvariantCulture)} the Kotlin emitter generates, as {what} must fit the JVM's limits " +
        $"with room to spare: {remedy}";
}
