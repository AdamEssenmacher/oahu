using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>Why a text is not a signature, and the line of it that says so, counted from 1.</summary>
internal sealed record SignatureProblem(int Line, string Message)
{
    /// <summary>
    /// Whether the text is refused only for its version: it starts as a signature does, with another version than
    /// <see cref="ContractSignature.Version"/>, which the reader names in the message it starts with
    /// <see cref="ContractSignature.OtherVersion"/>.
    /// </summary>
    internal bool IsOtherVersion => Line == 1 && Message.StartsWith(ContractSignature.OtherVersion, StringComparison.Ordinal);
}

/// <summary>
/// The canonical signature of a contract, and its hash. The signature is what the native code is generated from, as
/// UTF-8 text: a line for the contract, then one for each stream, each member and each named type, in that order,
/// separated by a line feed. The hash is the first 8 bytes of the signature's SHA-256, read big-endian. A signature is
/// read back into the model it was written from, less what only the C# generator reads. Nothing here uses the
/// compiler, so a tool that has no compiler can read a signature.
/// </summary>
internal static partial class ContractSignature
{
    /// <summary>The version the signature starts with. It goes up when the wire format or this text changes.</summary>
    internal const int Version = 4;

    /// <summary>The start of the reason a signature of another version is refused, which names that version next.</summary>
    /// <remarks>
    /// <see cref="SignatureProblem.IsOtherVersion"/> depends on this being the start of that one message and of no
    /// other: every other refusal of the first line starts with <c>At column</c>, and every refusal of a later line is
    /// on a line after the first. A new refusal must not start with these words.
    /// </remarks>
    internal const string OtherVersion = "The signature is of version ";

    /// <summary>The word before <c>record</c> or <c>union</c> in the line of a type that is a row.</summary>
    internal const string KeyedWord = "keyed";

    /// <summary>The word after a method's parentheses when the method returns a <c>Task</c>.</summary>
    internal const string TaskWord = "task";

    private const string ListWord = "list";

    // The word for each value that is not a list or a named type. Each starts with a lower-case letter, as "list" does,
    // and a named type's name starts with an upper-case one, so a name in a signature is never one of these words.
    private static readonly (ValueKind Kind, string Word)[] ValueWords =
    [
        (ValueKind.Bool, "bool"),
        (ValueKind.Int, "int"),
        (ValueKind.Long, "long"),
        (ValueKind.Double, "double"),
        (ValueKind.String, "string"),
        (ValueKind.Instant, "instant"),
        (ValueKind.Duration, "duration"),
        (ValueKind.Day, "day"),
        (ValueKind.Time, "time"),
        (ValueKind.Color, "color"),
        (ValueKind.Bytes, "bytes"),
        (ValueKind.Unit, "unit"),
    ];

    private static readonly (StreamKind Kind, string Word)[] StreamWords =
    [
        (StreamKind.State, "state"),
        (StreamKind.Editable, "editable"),
        (StreamKind.Events, "events"),
        (StreamKind.KeyedList, ListWord),
    ];

    /// <summary>The word the signature writes for a kind of value, or null for a named type, which is written by its name.</summary>
    internal static string? Word(ValueKind kind)
    {
        if (kind == ValueKind.List)
            return ListWord;

        foreach (var (known, word) in ValueWords)
        {
            if (known == kind)
                return word;
        }

        return null;
    }

    internal static string Of(ContractModel contract)
    {
        var lines = new List<string> { $"oahu {Version.ToString(CultureInfo.InvariantCulture)} contract {contract.NativeName}" };
        foreach (var stream in contract.Streams)
            lines.Add($"stream {Number(stream.Number)} {StreamWord(stream.Kind)} {stream.Name}: {Type(stream.Type)}");

        foreach (var member in contract.Members)
        {
            lines.Add(member.Kind == MemberKind.Edit
                ? $"member {Number(member.Number)} edit {member.Name}: stream {Number(member.EditedStream!.Value)}"
                : $"member {Number(member.Number)} method {member.Name}({(member.Value is { } value ? $"{value.Name}: {Type(value.Type)}" : "")})" +
                    (member.ReturnsTask ? " " + TaskWord : ""));
        }

        foreach (var type in contract.Types)
            lines.Add(Line(type));

        return string.Join("\n", lines);
    }

    /// <summary>The first 8 bytes of the SHA-256 of the signature's UTF-8 bytes, read big-endian.</summary>
    internal static ulong Hash(string signature)
    {
        byte[] digest;
        using (var sha = SHA256.Create())
            digest = sha.ComputeHash(Encoding.UTF8.GetBytes(signature));

        ulong hash = 0;
        for (var i = 0; i < 8; i++)
            hash = (hash << 8) | digest[i];
        return hash;
    }

    /// <summary>A hash as it is written in the test vectors: 16 lower-case hexadecimal digits.</summary>
    internal static string HashText(ulong hash) => hash.ToString("x16", CultureInfo.InvariantCulture);

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static string StreamWord(StreamKind kind)
    {
        foreach (var (known, word) in StreamWords)
        {
            if (known == kind)
                return word;
        }

        throw new ArgumentOutOfRangeException(nameof(kind), kind, "The signature has no word for this kind of stream.");
    }

    /// <summary>A named type's line of the signature.</summary>
    internal static string Line(NamedTypeModel type) => $"type {type.Name} = {(type.IsKeyed ? KeyedWord + " " : "")}{Body(type)}";

    private static string Body(NamedTypeModel type) => type.Kind switch
    {
        NamedKind.Record => $"record {{{Fields(type.Fields)}}}",
        NamedKind.Union => $"union {{{string.Join(", ", type.Cases.Select(@case => $"{@case.Name} {{{Fields(@case.Fields)}}}"))}}}",
        _ => $"enum {{{string.Join(", ", type.Members)}}}",
    };

    private static string Fields(IEnumerable<FieldModel> fields) =>
        string.Join(", ", fields.Select(field => $"{field.Name}: {Type(field.Type)}"));

    // A list is written around its item. A type is at most ValueTypeModel.MaxLists lists, so this goes no deeper.
    internal static string Type(ValueTypeModel type)
    {
        var name = type.Kind switch
        {
            ValueKind.List => $"{ListWord}<{Type(type.Item!)}>",
            ValueKind.Named => type.Name!,
            _ => Word(type.Kind)
                ?? throw new ArgumentOutOfRangeException(nameof(type), type.Kind, "The signature has no word for this kind of value."),
        };
        return type.IsNullable ? name + "?" : name;
    }
}
