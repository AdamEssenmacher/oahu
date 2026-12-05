using System;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>The C# that names, writes and reads a value of a contract, from its type in the model.</summary>
internal static class ValueCode
{
    private const string Reader = "global::AdamE.Oahu.Wire.OahuReader";

    /// <summary>Whether the type is one this emitter writes code for: a built-in value type that is not nullable.</summary>
    public static bool IsBuiltIn(ValueTypeModel type) =>
        !type.IsNullable && type.Kind is not (ValueKind.List or ValueKind.Named);

    /// <summary>The type as generated code names it, which needs no <c>using</c>.</summary>
    public static string TypeName(ValueTypeModel type) => type.Kind switch
    {
        ValueKind.Bool => "bool",
        ValueKind.Int => "int",
        ValueKind.Long => "long",
        ValueKind.Double => "double",
        ValueKind.String => "string",
        ValueKind.Instant => "global::System.DateTimeOffset",
        ValueKind.Duration => "global::System.TimeSpan",
        ValueKind.Color => "global::AdamE.Oahu.OahuColor",
        ValueKind.Unit => "global::AdamE.Oahu.OahuUnit",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type.Kind, "Not a built-in value type."),
    };

    /// <summary>
    /// The lambda that writes one value of the type: <c>static (writer, value) =&gt; ...</c>.
    /// </summary>
    /// <param name="type">The value's type.</param>
    /// <param name="position">Where the value is, for a value that must not be null.</param>
    public static string WriteLambda(ValueTypeModel type, string position) => type.Kind switch
    {
        // The no-value type is no bytes.
        ValueKind.Unit => "static (writer, value) => { }",
        ValueKind.String => $"static (writer, value) => writer.WriteString({Refusals.NotNull("value", position)})",
        _ => $"static (writer, value) => writer.{Method("Write", type)}(value)",
    };

    /// <summary>The lambda that reads one value of the type: <c>static (ref OahuReader reader) =&gt; ...</c>.</summary>
    public static string ReadLambda(ValueTypeModel type) =>
        $"static (ref {Reader} reader) => reader.{Method("Read", type)}()";

    private static string Method(string verb, ValueTypeModel type) => verb + type.Kind switch
    {
        ValueKind.Bool => "Bool",
        ValueKind.Int => "Int",
        ValueKind.Long => "Long",
        ValueKind.Double => "Double",
        ValueKind.String => "String",
        ValueKind.Instant => "Instant",
        ValueKind.Duration => "Duration",
        ValueKind.Color => "Color",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type.Kind, "The writer and the reader have no method for it."),
    };
}
