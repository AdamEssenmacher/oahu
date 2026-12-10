using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// What Oahu's generator read of each partial record and union a contract uses. No source generator sees what another
/// writes in its ordinary output, so a part of a partial type that another generator writes is not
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
    /// contract reaches them. A line is how many declarations the type had, or 0 for its one declaration when none is
    /// partial; then, when it reaches a partial interface, <c>+</c> and each such interface, in ordinal order, as its
    /// name, <c>=</c> and how many declarations it had, separated by <c>,</c>; then a space and the type's qualified name
    /// in C#, which identifies it; then a space and the type's line of the signature. Such as <c>2 global::App.Shape type
    /// Shape = record {Count: int}</c> or <c>0+App.IRow=1 global::App.Shape type Shape = record {Key: string}</c>. Only
    /// declarations of the compilation, and not file-local, are counted. Null when the contract uses no such type.
    /// </summary>
    internal static string? Of(ContractModel model)
    {
        var lines = model.Types.Where(Read)
            .Select(type => Count(type.Parts) +
                (type.Interfaces.IsEmpty ? "" : "+" + string.Join(",", type.Interfaces.Select(each => $"{each.Name}={Count(each.Parts)}"))) +
                " " + type.QualifiedName + " " + ContractSignature.Line(type))
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);

        static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Whether the exporter carries what the generator read of the type.</summary>
    internal static bool Read(NamedTypeModel type) => type.Parts > 0 || !type.Interfaces.IsEmpty;

    /// <summary>
    /// The types the text gives, by their qualified names in C#, each with the counts it had. Null when the text is not one that
    /// <see cref="Of"/> writes: then it is not the generator's, and nothing is compared with it.
    /// </summary>
    internal static Dictionary<string, NamedTypeModel>? Read(string text)
    {
        var read = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            // The counts, the type's qualified name and its line, separated by the first two spaces: a count, a name in
            // either list and a qualified name in C# have none.
            var space = line.IndexOf(' ');
            var named = space < 1 ? -1 : line.IndexOf(' ', space + 1);
            if (named <= space + 1)
                return null;

            // The count of the type's own is digits, so the first + ends it: a nested interface's name has one too.
            var counts = line.Substring(0, space).Split(['+'], 2);
            var identity = line.Substring(space + 1, named - space - 1);
            if (!Count(counts[0], out var parts) ||
                (counts.Length == 2 ? Interfaces(counts[1]) : []) is not { } interfaces ||
                read.ContainsKey(identity) ||
                ContractSignature.ParseLine(line.Substring(named + 1)) is not { } type)
            {
                return null;
            }

            var model = type with { QualifiedName = identity, Parts = parts, Interfaces = interfaces };
            if (!Read(model))
                return null;

            read.Add(identity, model);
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
    /// nothing it did not read. A record's fields are in its own declarations, so they are compared only when
    /// <paramref name="ownGrown"/> says it has more than the generator read, where another generator can write one.
    /// Whether it is a row comes from its own declarations and from its interfaces, so that is compared then, or when <paramref name="rowThroughGrown"/> says that one of the partial interfaces
    /// <see cref="Grown"/> gives makes it a row. A declaration the generator did not see is one another generator wrote.
    /// An exporter written before an edit the generator has not run on yet, as an editor may keep until the file is
    /// saved, read as many, and is not reported. A union's cases are not compared: a case another part declares or adds
    /// to breaks the rule on a union's cases, which reads every part, and then the contract has no model to compare.
    /// </summary>
    internal static string? Unseen(NamedTypeModel read, NamedTypeModel now, bool ownGrown, bool rowThroughGrown,
        IEnumerable<string>? reportedFields = null)
    {
        var row = now.IsKeyed && !read.IsKeyed && (ownGrown || rowThroughGrown) ? "IOahuKeyed, which makes it a row" : null;
        var fields = ownGrown ? now.Fields.Where(field => !read.Fields.Contains(field)).Select(field => field.Name)
            .Except(reportedFields ?? [], StringComparer.Ordinal).ToList() : [];
        var named = fields.Count == 0 ? null : $"its {(fields.Count == 1 ? "field" : "fields")} {List(fields)}";
        return (row, named) switch
        {
            (null, null) => null,
            (_, null) => row,
            (null, _) => named,
            _ => row + ", and " + named,
        };
    }

    /// <summary>Names as a list in a sentence: <c>A</c>, <c>A and B</c>, or <c>A, B and C</c>.</summary>
    internal static string List(IReadOnlyList<string> names) =>
        names.Count < 2 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];

    /// <summary>
    /// Whether the type has more declarations of its own than the generator read. A count of 0 is the type's one
    /// declaration, when none is partial: a type made partial with one declaration has no more.
    /// </summary>
    internal static bool InOwnParts(NamedTypeModel read, NamedTypeModel now) => now.Parts > Math.Max(read.Parts, 1);
}
