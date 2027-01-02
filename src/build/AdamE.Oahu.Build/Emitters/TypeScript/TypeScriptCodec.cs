using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// How generated TypeScript spells a value's type, reads it and writes it, with the runtime's <c>OahuReader</c> and
/// <c>OahuWriter</c>, for one file, whose imports it adds to.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>bool</term><description><c>boolean</c></description></item>
/// <item><term>int, double, day</term><description><c>number</c>: an int is whole and of 32 bits, and a day counts days from 1970-01-01</description></item>
/// <item><term>long, instant, duration, time</term><description><c>bigint</c>: milliseconds since the epoch, and ticks of 100 nanoseconds</description></item>
/// <item><term>string</term><description><c>string</c></description></item>
/// <item><term>color</term><description>the runtime's <c>OahuColor</c></description></item>
/// <item><term>bytes</term><description><c>Uint8Array</c></description></item>
/// <item><term>a nullable value</term><description><c>T | null</c></description></item>
/// <item><term>a list</term><description><c>readonly T[]</c></description></item>
/// <item><term>a record, a union or an enum</term><description>its name, whose constant of the same name is its codec</description></item>
/// <item><term>unit</term><description><c>undefined</c>, as the whole type of an events stream: no byte is read</description></item>
/// </list>
/// A nullable value and a list take a function for what they hold: a named type's codec as it is, <c>Point.read</c>,
/// and for anything else an arrow function, whose parameters are numbered by how deep it is, <c>reader1</c> inside
/// <c>reader</c>, so that none hides another.
/// </remarks>
/// <param name="imports">The file's imports.</param>
internal sealed class TypeScriptCodec(TypeScriptImports imports)
{
    /// <summary>The type, as a field, a parameter or a type argument is declared with it.</summary>
    internal string Type(ValueTypeModel type) => type.IsNullable ? Single(type) + " | null" : Single(type);

    /// <summary>An expression that reads one value from the reader of the name given.</summary>
    /// <param name="type">The value's type.</param>
    /// <param name="reader">The reader's name.</param>
    /// <param name="depth">How many arrow functions the expression is inside.</param>
    internal string Read(ValueTypeModel type, string reader, int depth = 0)
    {
        if (type.IsNullable)
            return $"{reader}.readNullable({ReadFunction(type with { IsNullable = false }, depth)})";
        return type.Kind switch
        {
            ValueKind.List => $"{reader}.readList({ReadFunction(type.Item!, depth)})",
            ValueKind.Named => $"{imports.Generated(type.Name!)}.read({reader})",
            ValueKind.Unit => "undefined",
            _ => $"{reader}.read{Method(type.Kind)}()",
        };
    }

    /// <summary>A function that reads one value from the reader it is given: what a store, a list or a nullable value takes.</summary>
    /// <param name="type">The value's type.</param>
    /// <param name="depth">How many arrow functions the function is inside.</param>
    internal string ReadFunction(ValueTypeModel type, int depth = 0)
    {
        if (type is { IsNullable: false, Kind: ValueKind.Named })
            return imports.Generated(type.Name!) + ".read";
        if (type.Kind == ValueKind.Unit)
            return "() => undefined";
        var reader = "reader" + Number(depth + 1);
        return $"({reader}) => {Read(type, reader, depth + 1)}";
    }

    /// <summary>A statement, without its semicolon, that writes the value of the expression given to the writer of the name given.</summary>
    /// <param name="type">The value's type.</param>
    /// <param name="writer">The writer's name.</param>
    /// <param name="value">The expression of the value.</param>
    /// <param name="depth">How many arrow functions the statement is inside.</param>
    internal string Write(ValueTypeModel type, string writer, string value, int depth = 0)
    {
        if (type.IsNullable)
            return $"{writer}.writeNullable({value}, {WriteFunction(type with { IsNullable = false }, depth)})";
        return type.Kind switch
        {
            ValueKind.List => $"{writer}.writeList({value}, {WriteFunction(type.Item!, depth)})",
            ValueKind.Named => $"{imports.Generated(type.Name!)}.write({writer}, {value})",
            ValueKind.Unit => throw new ArgumentException("No value is written for unit, which only an events stream has.", nameof(type)),
            _ => $"{writer}.write{Method(type.Kind)}({value})",
        };
    }

    /// <summary>A function that writes the value it is given to the writer it is given: what an editable, a list or a nullable value takes.</summary>
    /// <param name="type">The value's type.</param>
    /// <param name="depth">How many arrow functions the function is inside.</param>
    internal string WriteFunction(ValueTypeModel type, int depth = 0)
    {
        if (type is { IsNullable: false, Kind: ValueKind.Named })
            return imports.Generated(type.Name!) + ".write";
        var (writer, value) = ("writer" + Number(depth + 1), "value" + Number(depth + 1));
        return $"({writer}, {value}) => {{ {Write(type, writer, value, depth + 1)}; }}";
    }

    // A type that is not nullable, or the part of a nullable type before its null.
    private string Single(ValueTypeModel type) => type.Kind switch
    {
        ValueKind.Bool => "boolean",
        ValueKind.Int or ValueKind.Double or ValueKind.Day => "number",
        ValueKind.Long or ValueKind.Instant or ValueKind.Duration or ValueKind.Time => "bigint",
        ValueKind.String => "string",
        ValueKind.Color => imports.Type("OahuColor"),
        ValueKind.Bytes => imports.Global("Uint8Array"),
        ValueKind.Unit => "undefined",
        ValueKind.List => $"readonly {Item(type.Item!)}[]",
        _ => imports.Generated(type.Name!),
    };

    // A list's item, in parentheses where its type is more than one word: a nullable value or a list.
    private string Item(ValueTypeModel item) => item.IsNullable || item.Kind == ValueKind.List ? $"({Type(item)})" : Type(item);

    // The word a reader's and a writer's methods have for a kind, as in readInt and writeInt.
    private static string Method(ValueKind kind) => kind switch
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
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A list, a named type and unit have no method of their own."),
    };

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);
}
