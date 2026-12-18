using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>
/// The C# that names, writes and reads a value of one contract, from its type in the model. Every name it writes is
/// qualified, from <c>global::</c> or from an extern alias such as <c>@Models::</c>, and every generic argument and
/// nullable default is written out, so nothing depends on a <c>using</c>, on type inference or on what the app has
/// named its own types.
/// </summary>
internal sealed class ValueCode(IEnumerable<NamedTypeModel> types)
{
    /// <summary>The writer's type, as generated code names it.</summary>
    public const string Writer = "global::AdamE.Oahu.Wire.OahuWriter";

    /// <summary>The reader's type, as generated code names it.</summary>
    public const string Reader = "global::AdamE.Oahu.Wire.OahuReader";

    private readonly Dictionary<string, NamedTypeModel> _types =
        types.ToDictionary(type => type.Name, StringComparer.Ordinal);

    /// <summary>The record, union or enum a value's type names.</summary>
    public NamedTypeModel Named(ValueTypeModel type) => Named(type.Name!);

    public NamedTypeModel Named(string name) => _types[name];

    /// <summary>
    /// The class the exporter keeps its codecs in. Its methods are named after the contract's types, and the exporter's
    /// own members are not, so no name of a contract can meet a member of the exporter.
    /// </summary>
    public const string Codecs = "Codec";

    /// <summary>The name of the method that writes a record, a union or an enum, as it is declared.</summary>
    public static string WriterName(string typeName) => "Write" + typeName;

    /// <summary>The name of the method that reads a record, a union or an enum, as it is declared.</summary>
    public static string ReaderName(string typeName) => "Read" + typeName;

    /// <summary>The method that writes a record, a union or an enum, as generated code calls it.</summary>
    public static string WriterCall(NamedTypeModel type) => $"{Codecs}.{WriterName(type.Name)}";

    /// <summary>The method that reads a record, a union or an enum, as generated code calls it.</summary>
    public static string ReaderCall(NamedTypeModel type) => $"{Codecs}.{ReaderName(type.Name)}";

    /// <summary>
    /// The type as generated code names it. A nullable type is <c>T?</c> in a file with <c>#nullable enable</c>, which
    /// is a <c>Nullable&lt;T&gt;</c> for a struct and a reference that may be null for a class.
    /// </summary>
    public string TypeName(ValueTypeModel type)
    {
        var name = type.Kind switch
        {
            ValueKind.Bool => "bool",
            ValueKind.Int => "int",
            ValueKind.Long => "long",
            ValueKind.Double => "double",
            ValueKind.String => "string",
            ValueKind.Instant => "global::System.DateTimeOffset",
            ValueKind.Duration => "global::System.TimeSpan",
            ValueKind.Day => "global::System.DateOnly",
            ValueKind.Time => "global::System.TimeOnly",
            ValueKind.Color => "global::AdamE.Oahu.OahuColor",
            ValueKind.Bytes => "global::AdamE.Oahu.OahuBytes",
            ValueKind.Unit => "global::AdamE.Oahu.OahuUnit",
            ValueKind.List => $"global::AdamE.Oahu.OahuList<{TypeName(type.Item!)}>",
            ValueKind.Named => Named(type).QualifiedName,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type.Kind, "Not a kind of value."),
        };
        return type.IsNullable ? name + "?" : name;
    }

    /// <summary>
    /// The last argument of a call that sends a value: the method that writes it, or a lambda
    /// <c>static (writer, value) =&gt; ...</c>, as lines.
    /// </summary>
    /// <param name="type">The value's type.</param>
    /// <param name="position">Where the value is, for a value that must not be null.</param>
    /// <param name="present">
    /// Whether the caller of the argument never gives it a null: the writer refuses a null row of a keyed list itself,
    /// before it calls what writes the row.
    /// </param>
    public List<string> WriteArgument(ValueTypeModel type, Position position, bool present = false)
    {
        // A struct or an enum cannot be null, and neither can a value the caller has checked, so its method needs
        // nothing put before it.
        if (type is { Kind: ValueKind.Named, IsNullable: false } && (present || Named(type).IsValueType))
            return [WriterCall(Named(type))];

        var body = Write(type, "value", "writer", position, new Names(), present);
        return Lambda("", "static (writer, value) =>", body, "");
    }

    /// <summary>
    /// The first argument after the bytes of a call that reads a value: the method that reads it, or a lambda
    /// <c>static (ref OahuReader reader) =&gt; ...</c>.
    /// </summary>
    public string ReadArgument(ValueTypeModel type) =>
        type is { Kind: ValueKind.Named, IsNullable: false }
            ? ReaderCall(Named(type))
            : $"static (ref {Reader} reader) => {Read(type, "reader", new Names())}";

    /// <summary>The statements that write one value, as lines.</summary>
    /// <param name="type">The value's type.</param>
    /// <param name="value">The expression that reads the value. It is evaluated once.</param>
    /// <param name="writer">The name of the writer in scope.</param>
    /// <param name="position">Where the value is, for a value that must not be null.</param>
    /// <param name="names">The names already used in the method or lambda these statements go in.</param>
    /// <param name="present">Whether the value is known not to be null: it is the value of a nullable one, found present.</param>
    public List<string> Write(
        ValueTypeModel type, string value, string writer, Position position, Names names, bool present = false)
    {
        if (type.IsNullable)
        {
            // One read of the value says whether it is present and gives it. The pattern gives the value itself for a
            // struct and for a class, with no .Value.
            var found = $"present{names.Next()}";
            var lines = new List<string> { $"if ({value} is {{ }} {found})", "{", $"    {writer}.WritePresence(true);" };
            lines.AddRange(Indent(Write(type with { IsNullable = false }, found, writer, position, names, present: true)));
            lines.AddRange(["}", "else", "{", $"    {writer}.WritePresence(false);", "}"]);
            return lines;
        }

        switch (type.Kind)
        {
            // The no-value type is no bytes.
            case ValueKind.Unit:
                return [];
            case ValueKind.String:
                return [$"{writer}.WriteString({NotNull(type, value, position, present)});"];
            case ValueKind.List:
                // A list is a struct, so it is never null; its items are checked each at its own position.
                var number = names.Next();
                var item = Write(type.Item!, $"item{number}", $"writer{number}", position.Item(), names);
                return Lambda(
                    $"{writer}.WriteList<{TypeName(type.Item!)}>({value}, ", $"static (writer{number}, item{number}) =>", item, ");");
            case ValueKind.Named:
                var named = Named(type);
                var argument = named.IsValueType ? value : NotNull(type, value, position, present);
                return [$"{WriterCall(named)}({writer}, {argument});"];
            default:
                return [$"{writer}.{Method("Write", type)}({value});"];
        }
    }

    /// <summary>The expression that reads one value.</summary>
    /// <param name="type">The value's type.</param>
    /// <param name="reader">The name of the reader in scope.</param>
    /// <param name="names">The names already used in the method or lambda this expression goes in.</param>
    public string Read(ValueTypeModel type, string reader, Names names)
    {
        // The conditional has a type of its own for a struct and for a class, so it needs no target type.
        if (type.IsNullable)
            return $"{reader}.ReadPresence() ? {Read(type with { IsNullable = false }, reader, names)} : default({TypeName(type)})";

        switch (type.Kind)
        {
            case ValueKind.Unit:
                return $"default({TypeName(type)})";
            case ValueKind.List:
                if (type.Item is { Kind: ValueKind.Named } element && Named(element) is { Kind: NamedKind.Record, IsValueType: true } record)
                {
                    var method = element.IsNullable ? "ReadNullableListInto" : "ReadListInto";
                    return $"{reader}.{method}<{record.QualifiedName}>({ReaderCall(record)})";
                }

                var item = $"reader{names.Next()}";
                return $"{reader}.ReadList<{TypeName(type.Item!)}>(static (ref {Reader} {item}) => {Read(type.Item!, item, names)})";
            case ValueKind.Named:
                return $"{ReaderCall(Named(type))}(ref {reader})";
            default:
                return $"{reader}.{Method("Read", type)}()";
        }
    }

    /// <summary>
    /// A call whose last argument is a lambda, as lines: the lambda's body follows its arrow on one line when it is
    /// one line, and is a block otherwise.
    /// </summary>
    /// <param name="before">The call up to the lambda.</param>
    /// <param name="parameters">The lambda up to and including its arrow.</param>
    /// <param name="body">The lambda's statements.</param>
    /// <param name="after">What closes the call.</param>
    public static List<string> Lambda(string before, string parameters, List<string> body, string after)
    {
        if (body.Count == 0)
            return [$"{before}{parameters} {{ }}{after}"];

        if (body.Count == 1)
            return [$"{before}{parameters} {body[0].TrimEnd(';')}{after}"];

        var lines = new List<string> { before + parameters, "{" };
        lines.AddRange(Indent(body));
        lines.Add("}" + after);
        return lines;
    }

    /// <summary>The lines, one level in.</summary>
    public static IEnumerable<string> Indent(IEnumerable<string> lines) => lines.Select(line => "    " + line);

    private string NotNull(ValueTypeModel type, string value, Position position, bool present) =>
        present ? value : Refusals.NotNull(TypeName(type), value, position);

    private static string Method(string verb, ValueTypeModel type) => verb + type.Kind switch
    {
        ValueKind.Bool => "Bool",
        ValueKind.Int => "Int",
        ValueKind.Long => "Long",
        ValueKind.Double => "Double",
        ValueKind.String => "String",
        ValueKind.Instant => "Instant",
        ValueKind.Duration => "Duration",
        ValueKind.Day => "Day",
        ValueKind.Time => "Time",
        ValueKind.Color => "Color",
        ValueKind.Bytes => "Bytes",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type.Kind, "The writer and the reader have no method for it."),
    };
}

/// <summary>
/// The numbers that keep generated names apart within one method or one lambda at the top of a call: a nested lambda's
/// parameters and a pattern's variable each take the next, so no generated name hides another.
/// </summary>
internal sealed class Names
{
    private int _last;

    /// <summary>The next number, from 1.</summary>
    public string Next() => (++_last).ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Where a written value is, as only generated code can name it: a stream's value, a record's field, a field of a
/// union's case, or an item of a list at one of those.
/// </summary>
internal readonly struct Position
{
    private readonly string _place;
    private readonly bool _isStream;
    private readonly int _items;

    private Position(string place, bool isStream, int items)
    {
        _place = place;
        _isStream = isStream;
        _items = items;
    }

    /// <summary>The value of a stream, such as <c>Stream FileName's value</c>.</summary>
    public static Position OfStream(string stream) => new($"{stream}'s value", true, 0);

    /// <summary>
    /// A field, such as <c>PartRow.Name</c>, or <c>DownloadStatus.Failed.Reason</c> for a field of a union's case.
    /// </summary>
    public static Position OfField(string owner, string field) => new($"{owner}.{field}", false, 0);

    /// <summary>An item of the list at this position, such as <c>An item of PartRow.Tags</c>.</summary>
    public Position Item() => new(_place, _isStream, _items + 1);

    /// <summary>The position as the start of a sentence.</summary>
    public override string ToString()
    {
        var place = _isStream ? (_items == 0 ? "Stream " : "stream ") + _place : _place;
        return _items == 0
            ? place
            : "An item of " + string.Concat(Enumerable.Repeat("an item of ", _items - 1)) + place;
    }
}
