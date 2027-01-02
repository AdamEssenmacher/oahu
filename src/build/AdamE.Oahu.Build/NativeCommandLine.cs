using System.Collections.Immutable;
using System.Text;

namespace AdamE.Oahu.Build;

/// <summary>
/// The tool's command line, read into a <see cref="PipelineRequest"/>:
/// <c>--assembly &lt;path&gt;... [--reference &lt;path&gt;...] [--previews &lt;capture.json&gt;...] [--swift-out &lt;dir&gt; --swift-module &lt;Name&gt;] [--kotlin-out &lt;dir&gt; --kotlin-package &lt;a.b.c&gt; [--kotlin-previews-out &lt;dir&gt;]] [--qt-out &lt;dir&gt; --qt-module &lt;Name&gt;] [--typescript-out &lt;dir&gt; [--typescript-runtime &lt;module&gt;]] [--vala-out &lt;dir&gt; --vala-namespace &lt;Name&gt;] [--check] [@file.rsp]</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Options.</b> An option's value follows it as the next argument, or after <c>=</c> in the same argument, as in
/// <c>--swift-out=Generated</c>. <c>--assembly</c>, <c>--reference</c> and <c>--previews</c> may be given any number of
/// times; every other option at most once. A reference is read as an input assembly is, but may register no contract: a build gives every
/// assembly a project references, and is warned of none that registers nothing.
/// <c>--check</c> takes no value. A value may not be empty, nor start with <c>--</c>, which is taken as a value left
/// out. A language is asked for by its folder and its name together: <c>--swift-out</c> with <c>--swift-module</c>,
/// <c>--kotlin-out</c> with <c>--kotlin-package</c>, <c>--qt-out</c> with <c>--qt-module</c>, <c>--vala-out</c> with <c>--vala-namespace</c>.
/// TypeScript's files have no name of their own, so it is asked for by
/// its folder alone, <c>--typescript-out</c>; <c>--typescript-runtime</c>, which is given only with it, names the module
/// the files import the runtime from. A scoped module starts with <c>@</c>, which alone names a response file, so it is
/// given with an equals sign: <c>--typescript-runtime=@scope/name</c>. At least one assembly or reference, and one
/// language, are required.
/// <c>--previews</c> names a preview capture file, whose catalogs each language writes: Swift's, Qt's and Vala's in their own output folders, and
/// Kotlin's in the folder <c>--kotlin-previews-out</c> names, which is given only with <c>--kotlin-out</c>, and must be
/// when <c>--previews</c> is. Each mistake
/// is <see cref="NativeRules.OptionInvalid"/>, and every one is reported, in the order of the arguments and then of the
/// rules above.
/// </para>
/// <para>
/// <b>Paths.</b> An assembly's path and a folder's path are made absolute against the current folder here, once; the
/// pipeline takes them as they are then.
/// </para>
/// <para>
/// <b>Response files</b>, as <c>dotnet</c> and the C# compiler read them: an argument that starts with <c>@</c> is the
/// path of a file whose arguments stand in its place. Its path is resolved against the current folder. Each line of it
/// holds arguments set apart by white space; a line whose first character other than white space is <c>#</c> is a
/// comment; double quotes group white space into one argument and are dropped, and there is no escape within them. A
/// response file may name another, which is read in its place, but not one that is being read already, and not deeper
/// than <see cref="MostDepth"/> files. A file that cannot be read, a quote left open, a file named within itself, and a
/// file too deep are each <see cref="NativeRules.OptionInvalid"/>. So no argument can start with <c>@</c> but a response
/// file's.
/// </para>
/// <para>
/// A file is known by its path resolved as the file system resolves it, every link followed, and compared ordinally: on
/// a file system that tells letter case apart, <c>args.rsp</c> and <c>Args.rsp</c> are two files, and one may name the
/// other. On one that ignores case they are one file, and a file that names itself in other letter case is read once
/// more under that spelling, and is then seen as itself, as it names the same spelling again: each file's text is fixed,
/// so the spellings a chain can name are finite, and a loop always ends. The depth limit is a backstop, against a chain
/// of many spellings or files.
/// </para>
/// </remarks>
internal static class NativeCommandLine
{
    /// <summary>The command line's form, as a message gives it.</summary>
    internal const string Usage =
        "AdamE.Oahu.Build --assembly <path>... [--reference <path>...] [--previews <capture.json>...] [--swift-out <dir> --swift-module <Name>] " +
        "[--kotlin-out <dir> --kotlin-package <a.b.c> [--kotlin-previews-out <dir>]] [--qt-out <dir> --qt-module <Name>] " +
        "[--typescript-out <dir> [--typescript-runtime <module>]] [--vala-out <dir> --vala-namespace <Name>] [--check] [@file.rsp]";

    // Each language's folder option and name option, the emitter option its name is, and whether a run that gives the
    // folder must give the name too.
    private static readonly (string Language, string Out, string Name, string Option, bool NameRequired)[] Languages =
    [
        ("kotlin", "--kotlin-out", "--kotlin-package", "package", true),
        ("qt", "--qt-out", "--qt-module", "module", true),
        ("swift", "--swift-out", "--swift-module", "module", true),
        ("typescript", "--typescript-out", "--typescript-runtime", "runtime", false),
        ("vala", "--vala-out", "--vala-namespace", "namespace", true),
    ];

    /// <summary>The most response files read one inside another.</summary>
    internal const int MostDepth = 32;

    private const string Assembly = "--assembly";
    private const string Reference = "--reference";
    private const string Check = "--check";
    private const string Previews = "--previews";
    private const string KotlinPreviewsOut = "--kotlin-previews-out";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Reads the arguments, resolving relative paths against the folder given.</summary>
    /// <param name="arguments">The arguments, as <c>Main</c> takes them.</param>
    /// <param name="currentFolder">The absolute path of the current folder.</param>
    /// <returns>The request, or null and the diagnostics that say why there is none.</returns>
    internal static (PipelineRequest? Request, ImmutableArray<NativeDiagnostic> Errors) Read(IReadOnlyList<string> arguments, string currentFolder)
    {
        var errors = ImmutableArray.CreateBuilder<NativeDiagnostic>();
        var expanded = new List<string>();
        Expand(arguments, currentFolder, [], expanded, errors);
        if (errors.Count > 0)
            return (null, errors.ToImmutable());

        var single = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var assemblies = new List<string>();
        var references = new List<string>();
        var previews = new List<string>();
        var check = false;
        var known = Languages.SelectMany(language => new[] { language.Out, language.Name })
            .Append(Assembly).Append(Reference).Append(Check).Append(Previews).Append(KotlinPreviewsOut).Order(StringComparer.Ordinal).ToList();
        for (var at = 0; at < expanded.Count; at++)
        {
            var argument = expanded[at];
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                errors.Add(Error($"the argument \"{argument}\" is no option, nor an option's value. Usage: {Usage}"));
                continue;
            }

            var equals = argument.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? argument : argument[..equals];
            string? value = equals < 0 ? null : argument[(equals + 1)..];
            if (!known.Contains(name, StringComparer.Ordinal))
            {
                // What follows it is taken as its value, which would otherwise be a second error for one mistake.
                if (value is null && at + 1 < expanded.Count && !expanded[at + 1].StartsWith("--", StringComparison.Ordinal))
                    at++;
                errors.Add(Error($"the option {name} is not one the tool takes, which takes {string.Join(", ", known)}."));
                continue;
            }

            seen.Add(name);

            if (name == Check)
            {
                if (value is not null)
                    errors.Add(Error($"the option {Check} takes no value."));
                else if (check)
                    errors.Add(Error($"the option {Check} is given twice."));
                check = true;
                continue;
            }

            if (value is null && at + 1 < expanded.Count && !expanded[at + 1].StartsWith("--", StringComparison.Ordinal))
                value = expanded[++at];
            if (string.IsNullOrEmpty(value))
            {
                errors.Add(Error($"the option {name} needs a value."));
                continue;
            }

            if (name is Assembly or Reference or Previews || name.EndsWith("-out", StringComparison.Ordinal))
            {
                if (Absolute(value, currentFolder) is not { } path)
                {
                    errors.Add(Error($"the value of {name}, \"{value}\", is not a path."));
                    continue;
                }

                value = path;
            }

            if (name == Assembly)
                assemblies.Add(value);
            else if (name == Reference)
                references.Add(value);
            else if (name == Previews)
                previews.Add(value);
            else if (!single.TryAdd(name, value))
                errors.Add(Error($"the option {name} is given twice."));
        }

        if (assemblies.Count == 0 && references.Count == 0)
            errors.Add(Error($"no {Assembly} or {Reference} is given: a run reads at least one assembly. Usage: {Usage}"));

        var languages = ImmutableArray.CreateBuilder<LanguageRequest>();
        foreach (var (language, outOption, nameOption, option, nameRequired) in Languages)
        {
            var hasOut = single.TryGetValue(outOption, out var folder);
            var hasName = single.TryGetValue(nameOption, out var given);
            if (!nameRequired && seen.Contains(nameOption) && !seen.Contains(outOption))
            {
                errors.Add(Error($"the option {nameOption} is given without {outOption}: it names what the {language} output in that folder imports."));
            }
            else if (nameRequired && seen.Contains(outOption) != seen.Contains(nameOption))
            {
                errors.Add(Error(seen.Contains(outOption)
                    ? $"the option {outOption} is given without {nameOption}: the {language} output needs both."
                    : $"the option {nameOption} is given without {outOption}: the {language} output needs both."));
            }
            else if (hasOut && (hasName || (!nameRequired && !seen.Contains(nameOption))))
            {
                single.TryGetValue(KotlinPreviewsOut, out var previewsFolder);
                var options = ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);
                languages.Add(new LanguageRequest(
                    language, folder!, hasName ? options.Add(option, given!) : options,
                    language == "kotlin" ? previewsFolder : null));
            }
        }

        // Kotlin's catalogs are in a folder of their own, meant for the debug source set, so a run with previews names it.
        if (seen.Contains(KotlinPreviewsOut) && !seen.Contains("--kotlin-out"))
            errors.Add(Error($"the option {KotlinPreviewsOut} is given without --kotlin-out: it is the folder of the Kotlin output's preview catalogs."));
        else if (previews.Count > 0 && seen.Contains("--kotlin-out") && !seen.Contains(KotlinPreviewsOut))
            errors.Add(Error($"the option {Previews} is given with --kotlin-out and without {KotlinPreviewsOut}: the Kotlin preview catalogs are written to a folder of their own, meant to be src/debug/kotlin/generated."));

        if (!seen.Any(key => Languages.Any(language => key == language.Out || key == language.Name)))
        {
            errors.Add(Error(
                $"no language is asked for: give {string.Join(" or ", Languages.Select(language => language.NameRequired ? $"{language.Out} with {language.Name}" : language.Out))}. " +
                $"Usage: {Usage}"));
        }

        return errors.Count > 0
            ? (null, errors.ToImmutable())
            : (new PipelineRequest(assemblies.ToImmutableArray(), languages.ToImmutable(), check, references.ToImmutableArray(), previews.ToImmutableArray()), []);
    }

    // The arguments with each response file read in its place, depth first.
    private static void Expand(
        IEnumerable<string> arguments, string currentFolder, List<(string Path, string Resolved)> reading, List<string> expanded,
        ImmutableArray<NativeDiagnostic>.Builder errors)
    {
        foreach (var argument in arguments)
        {
            if (!argument.StartsWith('@'))
            {
                expanded.Add(argument);
                continue;
            }

            if (argument.Length == 1 || Absolute(argument[1..], currentFolder) is not { } path)
            {
                errors.Add(Error($"the response file \"{argument[1..]}\" is not a path."));
                continue;
            }

            // The path is only told from those being read, as text: a link the walk cannot follow leaves it as given, and
            // the depth limit stops a circle through such a link.
            var resolved = OwnedFolder.Resolve(path).Path;
            if (reading.Any(each => string.Equals(each.Resolved, resolved, StringComparison.Ordinal)))
            {
                errors.Add(Error($"the response file {path} names itself, through {string.Join(", then ", reading.Select(each => each.Path))}."));
                continue;
            }

            if (reading.Count == MostDepth)
            {
                errors.Add(Error($"the response file {path} is named inside {MostDepth.ToString(System.Globalization.CultureInfo.InvariantCulture)} " +
                    $"others, from {reading[0].Path}, the most the tool reads."));
                continue;
            }

            string text;
            try
            {
                text = Utf8.GetString(File.ReadAllBytes(path)).TrimStart('﻿');
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or DecoderFallbackException)
            {
                errors.Add(Error($"the response file {path} cannot be read: {EmitContext.Bounded(exception.Message)}"));
                continue;
            }

            var tokens = new List<string>();
            var lineNumber = 0;
            foreach (var line in text.Split('\n'))
            {
                lineNumber++;
                var trimmed = line.TrimEnd('\r').Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#')
                    continue;

                if (!Split(trimmed, tokens))
                    errors.Add(Error($"the response file {path} leaves a double quote open on line {lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)}."));
            }

            reading.Add((path, resolved));
            Expand(tokens, currentFolder, reading, expanded, errors);
            reading.RemoveAt(reading.Count - 1);
        }
    }

    // The line's arguments, set apart by white space outside double quotes, the quotes dropped; false for a quote left open.
    private static bool Split(string line, List<string> tokens)
    {
        var token = new StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                    tokens.Add(token.ToString());
                token.Clear();
                any = false;
            }
            else
            {
                token.Append(c);
                any = true;
            }
        }

        if (any)
            tokens.Add(token.ToString());
        return !quoted;
    }

    private static string? Absolute(string path, string currentFolder)
    {
        if (path.Length == 0 || path.Contains('\0', StringComparison.Ordinal))
            return null;
        try
        {
            return Path.GetFullPath(path, currentFolder);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // A sentence, its first letter upper-case.
    private static NativeDiagnostic Error(string message) =>
        new(NativeRules.OptionInvalid, NativeSeverity.Error, string.Concat(message[..1].ToUpperInvariant(), message[1..]), null);
}
