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
    /// The text: a line for each partial type, in the order the contract reaches them, of how many declarations it had,
    /// a space, and its line of the signature. Null when the contract uses no partial type.
    /// </summary>
    internal static string? Of(ContractModel model)
    {
        var lines = model.Types.Where(type => type.Parts > 0)
            .Select(type => $"{type.Parts.ToString(CultureInfo.InvariantCulture)} {ContractSignature.Line(type)}")
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>
    /// The types the text gives, by name, with how many declarations each had. Null when the text is not one that
    /// <see cref="Of"/> writes: then it is not the generator's, and nothing is compared with it.
    /// </summary>
    internal static Dictionary<string, (int Parts, NamedTypeModel Type)>? Read(string text)
    {
        var read = new Dictionary<string, (int Parts, NamedTypeModel Type)>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var space = line.IndexOf(' ');
            if (space < 1 ||
                !int.TryParse(line.Substring(0, space), NumberStyles.None, CultureInfo.InvariantCulture, out var parts) ||
                parts < 1 ||
                ContractSignature.ParseLine(line.Substring(space + 1)) is not { } type ||
                read.ContainsKey(type.Name))
            {
                return null;
            }

            read.Add(type.Name, (parts, type));
        }

        return read;
    }

    /// <summary>
    /// What a type has, as the project is built, that the generator did not read of it, in words: whether it is a row,
    /// and the fields of a record. Null when the type has no more declarations than the generator read, or nothing it
    /// did not read. A type has more declarations when a part was written that the generator did not see. An exporter
    /// written before an edit the generator has not run on yet, as an editor may keep until the file is saved, read as
    /// many, and is not reported. A union's cases are not compared: a case another part declares or adds to breaks
    /// the rule on a union's cases, which reads every part, and then the contract has no model to compare.
    /// </summary>
    internal static string? Unseen(int partsRead, NamedTypeModel read, NamedTypeModel now)
    {
        if (now.Parts <= partsRead)
            return null;

        var unseen = new List<string>();
        if (now.IsKeyed && !read.IsKeyed)
            unseen.Add("IOahuKeyed, which makes it a row");

        var fields = now.Fields.Where(field => !read.Fields.Contains(field)).Select(field => field.Name).ToList();
        if (fields.Count > 0)
            unseen.Add($"its {(fields.Count == 1 ? "field" : "fields")} {string.Join(", ", fields)}");

        return unseen.Count == 0 ? null : string.Join(" and ", unseen);
    }
}
