using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The canonical signature of a contract, and its hash. The signature is what the native code is generated from, as
/// UTF-8 text: a line for the contract, then one for each stream, each member and each named type, in that order,
/// separated by a line feed. The hash is the first 8 bytes of the signature's SHA-256, read big-endian.
/// </summary>
internal static class ContractSignature
{
    /// <summary>The version the signature starts with. It goes up when the wire format or this text changes.</summary>
    internal const int Version = 1;

    /// <summary>The word before <c>record</c> or <c>union</c> in the line of a type that is a row.</summary>
    internal const string KeyedWord = "keyed";

    internal static string Of(ContractModel contract)
    {
        var lines = new List<string> { $"oahu {Version.ToString(CultureInfo.InvariantCulture)} contract {contract.NativeName}" };
        foreach (var stream in contract.Streams)
            lines.Add($"stream {Number(stream.Number)} {StreamKindName(stream.Kind)} {stream.Name}: {Type(stream.Type)}");

        foreach (var member in contract.Members)
        {
            lines.Add(member.Kind == MemberKind.Edit
                ? $"member {Number(member.Number)} edit {member.Name}: stream {Number(member.EditedStream!.Value)}"
                : $"member {Number(member.Number)} method {member.Name}({(member.Value is { } value ? $"{value.Name}: {Type(value.Type)}" : "")})");
        }

        foreach (var type in contract.Types)
            lines.Add($"type {type.Name} = {(type.IsKeyed ? KeyedWord + " " : "")}{Body(type)}");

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

    private static string StreamKindName(StreamKind kind) => kind switch
    {
        StreamKind.State => "state",
        StreamKind.Editable => "editable",
        StreamKind.Events => "events",
        _ => "list",
    };

    private static string Body(NamedTypeModel type) => type.Kind switch
    {
        NamedKind.Record => $"record {{{Fields(type.Fields)}}}",
        NamedKind.Union => $"union {{{string.Join(", ", type.Cases.Select(@case => $"{@case.Name} {{{Fields(@case.Fields)}}}"))}}}",
        _ => $"enum {{{string.Join(", ", type.Members)}}}",
    };

    private static string Fields(IEnumerable<FieldModel> fields) =>
        string.Join(", ", fields.Select(field => $"{field.Name}: {Type(field.Type)}"));

    private static string Type(ValueTypeModel type)
    {
        var name = type.Kind switch
        {
            ValueKind.Bool => "bool",
            ValueKind.Int => "int",
            ValueKind.Long => "long",
            ValueKind.Double => "double",
            ValueKind.String => "string",
            ValueKind.Instant => "instant",
            ValueKind.Duration => "duration",
            ValueKind.Color => "color",
            ValueKind.Unit => "unit",
            ValueKind.List => $"list<{Type(type.Item!)}>",
            _ => type.Name!,
        };
        return type.IsNullable ? name + "?" : name;
    }
}
