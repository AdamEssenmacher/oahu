using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// How a message names the assembly of a type: after the type, set off by a comma, as in <c>R, in Library</c>. A message
/// that names types by text names with its assembly each of them that it would otherwise name as another, where those
/// are of more than one assembly, as one full name of two assemblies referenced by extern aliases is: by the assembly's
/// name, or by its whole identity, with its version, culture and key, where another of them is of an assembly of that
/// name too, as two versions of one signed assembly are. Where two of those identities are one, as the project's own
/// assembly and a reference of the same identity have, the project's is named as this project's assembly and the
/// other as the referenced assembly. Only the types the message names count. Types of one assembly that read alike,
/// as file-local types of one full name in two files do, are named as they are: their assembly would read alike too.
/// </summary>
internal sealed class AssemblyLabels
{
    // The names that two or more assemblies of each compilation have, as the use prefix reads them.
    private static readonly ConditionalWeakTable<Compilation, Dictionary<string, IAssemblySymbol[]>> SharedNames = new();

    private readonly Dictionary<INamedTypeSymbol, string> _labels = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// The labels of the types a message names, each named by the text <paramref name="named"/> gives, in the
    /// compilation whose own assembly is <paramref name="own"/>.
    /// </summary>
    internal AssemblyLabels(IEnumerable<INamedTypeSymbol> types, Func<INamedTypeSymbol, string> named, IAssemblySymbol own)
    {
        var distinct = types.Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var alike in distinct.GroupBy(named, StringComparer.Ordinal).Where(alike => alike.Count() > 1))
        {
            if (alike.Select(type => type.ContainingAssembly).Distinct<IAssemblySymbol>(SymbolEqualityComparer.Default).Count() < 2)
                continue;

            // No two match but where two identities are one: unquoted names have no comma, identities always do, and
            // quoted names start with a quote. The words before such an identity have a space, which no unquoted name
            // has, and do not start with a quote.
            var labels = alike.Select(type => (Type: type, Label: alike.Count(other => other.ContainingAssembly.Name == type.ContainingAssembly.Name) > 1
                ? Identity(type.ContainingAssembly.Identity)
                : Quoted(type.ContainingAssembly.Name))).ToArray();
            foreach (var (type, label) in labels)
            {
                _labels.Add(type, labels.Count(other => other.Label == label) == 1
                    ? label
                    : SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, own)
                        ? $"this project's assembly {label}"
                        : $"the referenced assembly {label}");
            }
        }
    }

    /// <summary>Whether the message names any type with its assembly.</summary>
    internal bool Any => _labels.Count > 0;

    /// <summary>Whether the message names the type with its assembly.</summary>
    internal bool Has(INamedTypeSymbol type) => _labels.ContainsKey(type);

    /// <summary>
    /// The text that names the type, or something of it such as a field, followed by the type's assembly where the
    /// message names the type with it.
    /// </summary>
    internal string Named(string text, INamedTypeSymbol type) =>
        _labels.TryGetValue(type, out var assembly) ? In(text, assembly) : text;

    /// <summary>
    /// The label of an assembly that a problem placed on a use names, in the compilation the problem is shown in: its
    /// whole identity where another assembly of the compilation, its own or one it references, has the same name, as two
    /// versions of one signed assembly do, and its name otherwise. Where another also has the same identity, the
    /// project's is named as this project's assembly and the other as the referenced assembly. It reads the compilation
    /// alone, so every contract of it, and the generator's error, label the assembly alike. The shared names are found
    /// once for each compilation.
    /// </summary>
    internal static string Of(IAssemblySymbol assembly, Compilation compilation)
    {
        var shared = SharedNames.GetValue(compilation, static compilation => compilation.SourceModule.ReferencedAssemblySymbols
            .Prepend(compilation.Assembly)
            .Distinct<IAssemblySymbol>(SymbolEqualityComparer.Default)
            .GroupBy(each => each.Name, StringComparer.Ordinal)
            .Where(alike => alike.Count() > 1)
            .ToDictionary(alike => alike.Key, alike => alike.ToArray(), StringComparer.Ordinal));
        if (!shared.TryGetValue(assembly.Name, out var alike))
            return Quoted(assembly.Name);

        var identity = Identity(assembly.Identity);
        return !alike.Any(other => !SymbolEqualityComparer.Default.Equals(other, assembly) && other.Identity.Equals(assembly.Identity))
            ? identity
            : SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)
                ? $"this project's assembly {identity}"
                : $"the referenced assembly {identity}";
    }

    /// <summary>A text that names something, followed by the label of its assembly, as in <c>R.Next, in Library</c>.</summary>
    internal static string In(string text, string assembly) => $"{text}, in {assembly}";

    /// <summary>
    /// An assembly's identity as the compiler writes it, as in <c>Lib, Version=1.0.0.0, Culture=neutral,
    /// PublicKeyToken=null</c>, with its name and culture each quoted where it needs to be. It is written from the
    /// identity's parts, so that nothing in them is checked again.
    /// </summary>
    internal static string Identity(AssemblyIdentity identity)
    {
        // The compiler reads the culture neutral, in any case, as the empty one, from source and metadata alike.
        var culture = identity.CultureName.Length == 0 ? "neutral" : Quoted(identity.CultureName);
        var token = identity.PublicKeyToken.IsDefaultOrEmpty
            ? "null"
            : string.Concat(identity.PublicKeyToken.Select(part => part.ToString("x2", CultureInfo.InvariantCulture)));
        return $"{Quoted(identity.Name)}, Version={identity.Version}, Culture={culture}, PublicKeyToken={token}" +
            (identity.IsRetargetable ? ", Retargetable=Yes" : "") +
            (identity.ContentType == AssemblyContentType.WindowsRuntime ? ", ContentType=WindowsRuntime" : "");
    }

    /// <summary>
    /// An assembly's name or culture: as it is when it has only letters, digits, dots, underscores and hyphens, and any
    /// other in double quotes, so that no comma, semicolon or other mark in it reads as the message's own. In the
    /// quotes, a quote or backslash is after a backslash; a line feed, carriage return or tab is \n, \r or \t; and a
    /// control (Cc), format (Cf), line or paragraph separator (Zl, Zp) or lone surrogate (Cs) is \uXXXX, or \UXXXXXXXX
    /// past U+FFFF, so that the message stays one line, in its order, with its own marks. Every other character is
    /// written as it is: names that differ only in characters that look alike or show nothing print alike.
    /// </summary>
    internal static string Quoted(string name)
    {
        if (name.Length > 0 && name.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-'))
            return name;

        var quoted = new StringBuilder("\"");
        for (var at = 0; at < name.Length; at++)
        {
            var character = name[at];
            var pair = char.IsSurrogatePair(name, at);
            var point = pair ? char.ConvertToUtf32(name, at) : character;
            if (character is '"' or '\\')
                quoted.Append('\\').Append(character);
            else if (character is '\n' or '\r' or '\t')
                quoted.Append(character switch { '\n' => "\\n", '\r' => "\\r", _ => "\\t" });
            else if (CharUnicodeInfo.GetUnicodeCategory(name, at) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate)
                quoted.Append(pair ? "\\U" : "\\u").Append(point.ToString(pair ? "X8" : "X4", CultureInfo.InvariantCulture));
            else
                quoted.Append(name, at, pair ? 2 : 1);
            if (pair)
                at++;
        }

        return quoted.Append('"').ToString();
    }
}

/// <summary>A name a message shows, and whether it is followed by its assembly.</summary>
internal readonly record struct ShownName(string Name, bool WithAssembly)
{
    /// <summary>
    /// The name where the sentence goes on after it, as before a verb or "and": followed by a comma when it has its
    /// assembly, so that the assembly is set off by commas, as in <c>Lib.R, in Contracts, and Lib.R, in Other</c>.
    /// </summary>
    internal string Closed => WithAssembly ? $"{Name}," : Name;
}

/// <summary>
/// The messages of one rule's diagnostics that name contracts and types, written together, so that a contract or type
/// is named alike in every one of them: in full, and followed by its assembly where another of the same display name is
/// shown by any of them, as <see cref="AssemblyLabels"/> says. A message is added with every contract and type it shows,
/// the contract whose problem it is included, and written once all are added.
/// </summary>
/// <typeparam name="T">What each message is for, such as the symbol its problem is on.</typeparam>
internal sealed class ShownMessages<T>
{
    private readonly List<(T For, INamedTypeSymbol[] Shown, Func<ShownName[], string> Write)> _messages = [];

    /// <summary>Adds a message, written from the names of <paramref name="shown"/>, in that order.</summary>
    internal void Add(T @for, INamedTypeSymbol[] shown, Func<ShownName[], string> write) => _messages.Add((@for, shown, write));

    /// <summary>Each message added, in order, with the names of every contract and type the messages show.</summary>
    /// <param name="own">The compilation's own assembly.</param>
    internal IEnumerable<(T For, string Message)> Written(IAssemblySymbol own)
    {
        var labels = new AssemblyLabels(_messages.SelectMany(message => message.Shown), symbol => symbol.ToDisplayString(), own);
        foreach (var (@for, shown, write) in _messages)
        {
            yield return (@for, write([.. shown.Select(symbol =>
                new ShownName(labels.Named(symbol.ToDisplayString(), symbol), labels.Has(symbol)))]));
        }
    }
}
