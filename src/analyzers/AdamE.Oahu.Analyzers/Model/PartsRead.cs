using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
    /// contract reaches them. A line is how many declarations the type had; then, when it reaches a partial interface,
    /// <c>+</c> and each such interface, in ordinal order, as its name, <c>=</c> and how many declarations it had,
    /// separated by <c>,</c>; then a space and the type's line of the signature. Such as <c>2 type Shape = record
    /// {Count: int}</c> or <c>0+App.IRow=1 type Shape = record {Key: string}</c>. Null when the contract uses no such
    /// type.
    /// </summary>
    internal static string? Of(ContractModel model)
    {
        var lines = model.Types.Where(Read)
            .Select(type => Count(type.Parts) +
                (type.Interfaces.IsEmpty ? "" : "+" + string.Join(",", type.Interfaces.Select(each => $"{each.Name}={Count(each.Parts)}"))) +
                " " + ContractSignature.Line(type))
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);

        static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Whether the exporter carries what the generator read of the type.</summary>
    internal static bool Read(NamedTypeModel type) => type.Parts > 0 || !type.Interfaces.IsEmpty;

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
            // The count of the type's own is digits, so the first + ends it: a nested interface's name has one too.
            var counts = space < 1 ? [] : line.Substring(0, space).Split(['+'], 2);
            if (counts.Length == 0 ||
                !Count(counts[0], out var parts) ||
                (counts.Length == 2 ? Interfaces(counts[1]) : []) is not { } interfaces ||
                ContractSignature.ParseLine(line.Substring(space + 1)) is not { } type ||
                read.ContainsKey(type.Name))
            {
                return null;
            }

            var model = type with { Parts = parts, Interfaces = interfaces };
            if (!Read(model))
                return null;

            read.Add(type.Name, model);
        }

        return read;

        static bool Count(string text, out int count) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count);

        // Each interface once, in ordinal order, with at least one declaration; null when the text is not that.
        static ImmutableArray<InterfaceParts>? Interfaces(string text)
        {
            var interfaces = ImmutableArray.CreateBuilder<InterfaceParts>();
            foreach (var each in text.Split(','))
            {
                var pair = each.Split('=');
                if (pair.Length != 2 || pair[0].Length == 0 || !Count(pair[1], out var parts) || parts < 1 ||
                    interfaces.Count > 0 && string.CompareOrdinal(interfaces[interfaces.Count - 1].Name, pair[0]) >= 0)
                {
                    return null;
                }

                interfaces.Add(new InterfaceParts(pair[0], parts));
            }

            return interfaces.ToImmutable();
        }
    }

    /// <summary>
    /// The partial interfaces the type reached when the generator read it that have more declarations now. An interface
    /// the type reaches now and did not then is not one: the type was edited after the exporter was written, as an
    /// editor may keep it until the file is saved, and no part of it was unseen.
    /// </summary>
    internal static IReadOnlyCollection<string> Grown(NamedTypeModel read, NamedTypeModel now)
    {
        var then = read.Interfaces.ToDictionary(each => each.Name, each => each.Parts, StringComparer.Ordinal);
        return [.. now.Interfaces.Where(each => then.TryGetValue(each.Name, out var parts) && each.Parts > parts).Select(each => each.Name)];
    }

    /// <summary>
    /// What a type has, as the project is built, that the generator did not read of it, in words: whether it is a row,
    /// and the fields of a record. Null when nothing it did not read is in declarations it did not see, or when it has
    /// nothing it did not read. A record's fields are in its own declarations, so they are compared only when it has more
    /// than the generator read. Whether it is a row comes from its own declarations and from its interfaces, so that is
    /// compared when it has more, or when <paramref name="rowThroughGrown"/> says that one of the partial interfaces
    /// <see cref="Grown"/> gives makes it a row. A declaration the generator did not see is one another generator wrote.
    /// An exporter written before an edit the generator has not run on yet, as an editor may keep until the file is
    /// saved, read as many, and is not reported. A union's cases are not compared: a case another part declares or adds
    /// to breaks the rule on a union's cases, which reads every part, and then the contract has no model to compare.
    /// </summary>
    internal static string? Unseen(NamedTypeModel read, NamedTypeModel now, bool rowThroughGrown)
    {
        var own = InOwnParts(read, now);
        var unseen = new List<string>();
        if (now.IsKeyed && !read.IsKeyed && (own || rowThroughGrown))
            unseen.Add("IOahuKeyed, which makes it a row");

        if (own)
        {
            var fields = now.Fields.Where(field => !read.Fields.Contains(field)).Select(field => field.Name).ToList();
            if (fields.Count > 0)
                unseen.Add($"its {(fields.Count == 1 ? "field" : "fields")} {string.Join(", ", fields)}");
        }

        return unseen.Count == 0 ? null : string.Join(" and ", unseen);
    }

    /// <summary>Whether the type has more declarations of its own than the generator read.</summary>
    internal static bool InOwnParts(NamedTypeModel read, NamedTypeModel now) => now.Parts > read.Parts;
}
