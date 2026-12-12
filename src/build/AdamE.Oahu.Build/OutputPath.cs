using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>
/// Where an emitter puts a source file, relative to the output folder it is given: the folders it is in, from the
/// output folder down, the stem of its name and its extension. The core, and not the emitter, turns it into a file
/// name: a stem Windows reserves for a device, such as <c>Aux</c>, takes an underscore, as <see cref="NativeSourceWriter"/>
/// gives it, so that one path is one file on every operating system.
/// </summary>
/// <param name="Directories">The folders, outermost first; none for a file in the output folder itself.</param>
/// <param name="Stem">The name before the extension, as the emitter gives it.</param>
/// <param name="Extension">One of <see cref="Extensions"/>, with its dot.</param>
internal sealed record OutputPath(EquatableArray<string> Directories, string Stem, string Extension)
{
    /// <summary>The extensions a source file can have: each language's.</summary>
    internal static readonly IReadOnlyList<string> Extensions = [.. NativeLanguage.All.Select(language => language.Extension)];

    /// <summary>The stem as the file is named: with an underscore after a stem Windows reserves.</summary>
    internal string FileStem => NativeSourceWriter.ReservedFileStems.Contains(Stem) ? Stem + "_" : Stem;

    /// <summary>The file's name.</summary>
    internal string FileName => FileStem + Extension;

    /// <summary>The path relative to the output folder, its parts set apart by <c>/</c> on every operating system.</summary>
    internal string Relative => string.Join('/', Directories.Append(FileName));

    /// <summary>
    /// What makes the path one no file system the generator writes for takes as it is, alone, with the rule each breaks.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><description>
    /// A folder's name is ASCII letters, digits, underscores, hyphens and dots, starts and ends with a letter, a digit or
    /// an underscore, so that it is never <c>.</c> or <c>..</c>, never rooted and never ends as Windows trims, has at
    /// most <see cref="NativeSourceWriter.MaxFileStemLength"/> characters, and is not, before its first dot, a name
    /// Windows reserves for a device: <see cref="EmitRules.UnusablePath"/>.
    /// </description></item>
    /// <item><description>
    /// A stem starts with an ASCII letter and has only ASCII letters, digits and underscores, as a type's name does; and
    /// the extension is one of <see cref="Extensions"/>: <see cref="EmitRules.UnusablePath"/>.
    /// </description></item>
    /// <item><description>
    /// No folder's or file's name ends in <see cref="OwnedFolder.Staged"/>, in any letter case: a name so is the tool's,
    /// for what it stages in the owned folder, so no planned path is one the tool stages at:
    /// <see cref="EmitRules.UnusablePath"/>. The owned folder's other names, <see cref="OwnedFolder.Marker"/> and
    /// <see cref="OwnedFolder.GitAttributes"/>, start with a dot, which neither a folder's name nor a stem can.
    /// </description></item>
    /// <item><description>
    /// A file's stem, with its underscore, has at most <see cref="NativeSourceWriter.MaxFileStemLength"/> characters:
    /// <see cref="EmitRules.StemTooLong"/>.
    /// </description></item>
    /// </list>
    /// Two paths that are one on a file system that ignores case are told by <see cref="OwnedFolder"/>, which has all of them.
    /// </remarks>
    internal IEnumerable<(string Rule, string Problem)> Problems()
    {
        foreach (var directory in Directories)
        {
            if (!IsFolderName(directory))
            {
                yield return (EmitRules.UnusablePath,
                    $"the output path has a folder named \"{directory}\". A folder's name is ASCII letters, digits, underscores, " +
                    "hyphens and dots, starts and ends with a letter, a digit or an underscore, has at most " +
                    $"{Count(NativeSourceWriter.MaxFileStemLength)} characters, and is not, before its first dot, a name Windows " +
                    "reserves for a device");
            }
        }

        foreach (var (name, what) in Directories.Select(directory => (directory, "a folder")).Append((FileName, "a file")))
        {
            if (name.EndsWith(OwnedFolder.Staged, StringComparison.OrdinalIgnoreCase))
            {
                yield return (EmitRules.UnusablePath,
                    $"the output path has {what} named \"{name}\", and a name that ends in {OwnedFolder.Staged}, in any letter case, " +
                    "is the tool's, for what it stages in the output folder");
            }
        }

        if (Stem.Length == 0 || !char.IsAsciiLetter(Stem[0]) || Stem.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        {
            yield return (EmitRules.UnusablePath,
                $"the source file's stem \"{Stem}\" does not start with an ASCII letter or has a character other than ASCII " +
                "letters, digits and underscores");
        }
        else if (FileStem.Length > NativeSourceWriter.MaxFileStemLength)
        {
            yield return (EmitRules.StemTooLong,
                $"the source file {FileName} has a stem of {Count(FileStem.Length)} characters, and the limit is " +
                Count(NativeSourceWriter.MaxFileStemLength));
        }

        if (!Extensions.Contains(Extension, StringComparer.Ordinal))
            yield return (EmitRules.UnusablePath, $"the source file's extension \"{Extension}\" is not one of {string.Join(", ", Extensions)}");
    }

    /// <summary>
    /// The relative paths of a plan, in ordinal order, that are one with a path before them, each with the index of that
    /// path and what makes them one: the same path planned twice; a path in a folder that is planned as a file, or the
    /// reverse; or the same path in other letter case, a folder on it included, which is one path on a file system that
    /// ignores case, as the defaults of macOS and Windows are. A path that is one with a path before it is compared with
    /// none after it.
    /// </summary>
    /// <param name="paths">The paths, as <see cref="Relative"/> gives them, in ordinal order.</param>
    internal static IEnumerable<(int At, int Other, string Problem)> Clashes(IReadOnlyList<string> paths)
    {
        var named = new Dictionary<string, (string Path, bool IsFile, int At)>(StringComparer.OrdinalIgnoreCase);
        for (var at = 0; at < paths.Count; at++)
        {
            var path = paths[at];
            (string Path, bool IsFile, bool Exact, int At)? clash = null;
            foreach (var folder in FoldersOf(path))
            {
                if (named.TryGetValue(folder, out var other) && (other.IsFile || !string.Equals(other.Path, folder, StringComparison.Ordinal)))
                    clash ??= (other.Path, other.IsFile, string.Equals(other.Path, folder, StringComparison.Ordinal), other.At);
            }

            if (named.TryGetValue(path, out var same))
                clash ??= (same.Path, same.IsFile, string.Equals(same.Path, path, StringComparison.Ordinal), same.At);
            if (clash is { } match)
            {
                yield return (at, match.At, match switch
                {
                    { Exact: true, Path: var other } when other == path && match.IsFile => $"the output path {path} is planned twice",
                    { Exact: true, IsFile: true } => $"the output path {path} is in {match.Path}, which is planned as a file",
                    { Exact: true } => $"the output path {path} is planned as a file and as a folder of other output paths",
                    _ => $"the output path {path} is the path {match.Path} on a file system that ignores letter case, " +
                        "as the defaults of macOS and Windows do",
                });
                continue;
            }

            foreach (var folder in FoldersOf(path))
                named.TryAdd(folder, (folder, false, at));
            named.Add(path, (path, true, at));
        }
    }

    /// <summary>The folders a relative path is in, outermost first: <c>a</c> and <c>a/b</c> for <c>a/b/C.swift</c>.</summary>
    /// <param name="path">A relative path, its parts set apart by <c>/</c>.</param>
    internal static IEnumerable<string> FoldersOf(string path)
    {
        for (var slash = path.IndexOf('/', StringComparison.Ordinal); slash >= 0; slash = path.IndexOf('/', slash + 1))
            yield return path[..slash];
    }

    private static bool IsFolderName(string name)
    {
        static bool IsEnd(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
        if (name.Length == 0 || name.Length > NativeSourceWriter.MaxFileStemLength || !IsEnd(name[0]) || !IsEnd(name[^1]))
            return false;
        if (name.Any(c => !IsEnd(c) && c is not ('-' or '.')))
            return false;

        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return !NativeSourceWriter.ReservedFileStems.Contains(dot < 0 ? name : name[..dot]);
    }

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A source file an emitter plans: where it goes, and its text.</summary>
internal sealed record OutputFile(OutputPath Path, string Text);
