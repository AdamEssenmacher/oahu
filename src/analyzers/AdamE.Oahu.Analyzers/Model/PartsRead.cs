using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// What Oahu's generator read of each partial record and union a contract uses. No source generator sees what another
/// writes, except in its post-initialization output, so a part of a partial type that another generator writes is not
/// in the type Oahu's generator reads, and the exporter is written without what that part declares. The exporter
/// carries this text as a constant. The analyzer reads the project as it is built, with every generator's output, and
/// compares the type it reads there with this. A contract that uses no partial type carries nothing, and nothing is
/// compared: only a partial type can have another part.
/// </summary>
internal static class PartsRead
{
    /// <summary>The name of the exporter's constant.</summary>
    internal const string Constant = "OahuRead";

    /// <summary>
    /// The text: a line for each type that has a partial declaration or reaches a partial interface, in the order the
    /// contract reaches them, of how many declarations it had, a space, and its line of the signature. When it reaches
    /// a partial interface, its count is followed by <c>+</c> and how many declarations those interfaces had. Null
    /// when the contract uses no such type.
    /// </summary>
    internal static string? Of(ContractModel model)
    {
        var lines = model.Types.Where(Read)
            .Select(type => $"{Count(type.Parts)}{(type.InterfaceParts > 0 ? "+" + Count(type.InterfaceParts) : "")} {ContractSignature.Line(type)}")
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);

        static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Whether the exporter carries what the generator read of the type.</summary>
    internal static bool Read(NamedTypeModel type) => type.Parts > 0 || type.InterfaceParts > 0;

    /// <summary>
    /// The types the text gives, by name, each with the counts it had. Null when the text is not one that
    /// <see cref="Of"/> writes: then it is not the generator's, and nothing is compared with it.
    /// </summary>
    internal static Dictionary<string, NamedTypeModel>? Read(string text)
    {
        var read = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var space = line.IndexOf(' ');
            var counts = space < 1 ? [] : line.Substring(0, space).Split('+');
            if (counts.Length is not (1 or 2) ||
                !int.TryParse(counts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var parts) ||
                ContractSignature.ParseLine(line.Substring(space + 1)) is not { } type ||
                read.ContainsKey(type.Name))
            {
                return null;
            }

            var interfaces = 0;
            if (counts.Length == 2 && (!int.TryParse(counts[1], NumberStyles.None, CultureInfo.InvariantCulture, out interfaces) || interfaces < 1))
                return null;

            var model = type with { Parts = parts, InterfaceParts = interfaces };
            if (!Read(model))
                return null;

            read.Add(type.Name, model);
        }

        return read;
    }

    /// <summary>
    /// What a type has, as the project is built, that the generator did not read of it, in words: whether it is a row,
    /// and the fields of a record. Null when nothing it did not read is in declarations it did not see, or when it has
    /// nothing it did not read. A record's fields are in its own declarations, so they are compared when it has more
    /// than the generator read. Whether it is a row comes from its own declarations and from the interfaces it
    /// implements, so that is compared when it or the partial interfaces it reaches have more. A declaration the
    /// generator did not see is one another generator wrote. An exporter written before an edit the generator has
    /// not run on yet, as an editor may keep until the file is saved, read as many, and is not reported. A union's cases
    /// are not compared: a case another part declares or adds to breaks the rule on a union's cases, which reads every
    /// part, and then the contract has no model to compare.
    /// </summary>
    internal static string? Unseen(NamedTypeModel read, NamedTypeModel now)
    {
        var own = now.Parts > read.Parts;
        var unseen = new List<string>();
        if (now.IsKeyed && !read.IsKeyed && (own || now.InterfaceParts > read.InterfaceParts))
            unseen.Add("IOahuKeyed, which makes it a row");

        var fields = now.Fields.Where(field => !read.Fields.Contains(field)).Select(field => field.Name).ToList();
        if (own && fields.Count > 0)
            unseen.Add($"its {(fields.Count == 1 ? "field" : "fields")} {string.Join(", ", fields)}");

        return unseen.Count == 0 ? null : string.Join(" and ", unseen);
    }

    /// <summary>Whether what <see cref="Unseen"/> found is in the type's own declarations, and not only its interfaces'.</summary>
    internal static bool InOwnParts(NamedTypeModel read, NamedTypeModel now) => now.Parts > read.Parts;
}
