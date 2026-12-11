using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>What a difference between an owned folder and the files planned for it is.</summary>
internal enum FolderChangeKind
{
    /// <summary>A planned file, or the marker, that is not there.</summary>
    Missing,

    /// <summary>A planned file, or the marker, that is there with other bytes, or as a folder or a link.</summary>
    Changed,

    /// <summary>A file or link the plan does not have.</summary>
    Stale,
}

/// <summary>
/// A difference between an owned folder and its plan, by the path relative to the folder, its parts set apart by
/// <c>/</c>. When checking, it is what is not current; when writing, what was made current.
/// </summary>
internal sealed record FolderChange(FolderChangeKind Kind, string Path);

/// <summary>What writing or checking an owned folder found: the diagnostics, and the changes, in ordinal order of their paths.</summary>
internal sealed record FolderResult(EquatableArray<NativeDiagnostic> Diagnostics, EquatableArray<FolderChange> Changes)
{
    /// <summary>Whether any diagnostic is an error, which fails the run.</summary>
    internal bool HasErrors => Diagnostics.Any(diagnostic => diagnostic.Severity == NativeSeverity.Error);

    /// <summary>For a check: whether the folder is current, with no change to make and no error.</summary>
    internal bool IsCurrent => !HasErrors && Changes.IsEmpty;
}

/// <summary>
/// A folder the native code generator owns for one language: it writes the planned source files there, and deletes
/// everything else in it. A file named <see cref="Marker"/> at its top says that it owns it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Owning.</b> A folder that is not there is made, and an empty one is taken; either gets the marker. A folder with
/// the marker of this language is owned whole: anything in it that is not planned, a file someone else put there
/// included, is deleted. A folder that holds anything and no marker, or the marker of another language or of a format
/// this tool does not read, is refused, <see cref="NativeRules.FolderRefused"/>, and nothing in it is touched. So is
/// the root of a file system, a folder that holds <c>.git</c>, a folder that holds an input assembly at any depth, a
/// folder that is itself a link, and a folder inside or around another owned folder, of any language, as each run
/// would delete the other's files.
/// </para>
/// <para>
/// <b>Links.</b> No link is followed, a symbolic link or a Windows junction alike: one inside the folder is an entry,
/// never kept, so writing deletes the link and never what it leads to, and a planned file where a link was is written
/// as a file of its own.
/// </para>
/// <para>
/// <b>Writing.</b> Nothing is touched until the plan's paths, the rails and the folder's state are all found good.
/// Then: the marker is written, before anything else; then each stale entry is deleted, deepest first, which makes
/// room where a planned file's path had a folder or a link, or the same name in other letter case; then each planned
/// file whose bytes differ is written. A file is written beside its target as its name with <see cref="Staged"/>
/// added, flushed to the disk, and renamed over the target, so a file is always its old bytes or its new ones. A file
/// whose bytes are the same is not written, and keeps its time. A failure to write or delete is
/// <see cref="NativeRules.FileSystemFailure"/>, and the rest is still done.
/// </para>
/// <para>
/// <b>A run that stops part way</b>, by a crash or by cancellation, leaves the marker, as it is written first: the
/// folder is owned, and the next run takes it as it is. What it can leave is a planned file still missing or of its
/// old bytes, a stale entry not yet deleted, and a staged file. Each of those is what a run repairs: a missing or
/// different file is written, and a stale entry, a staged file included, is deleted. A folder that was made or taken
/// and stopped before its marker was written is empty, and is taken again.
/// </para>
/// <para>
/// <b>Checking</b> changes nothing. It gives each difference: a planned file, or the marker, missing or changed, and a
/// stale file or link. An empty folder is no difference.
/// </para>
/// <para>
/// The text of a file is written as UTF-8 without a byte order mark, with its line breaks written as line feeds. All work and
/// every message are in ordinal order of the paths, whatever order the files are planned in and the file system lists them.
/// </para>
/// </remarks>
internal static class OwnedFolder
{
    /// <summary>The name of the file that marks a folder as owned.</summary>
    internal const string Marker = ".oahu-generated";

    /// <summary>What a file's name takes while it is written beside its target.</summary>
    internal const string Staged = ".oahu-tmp";

    /// <summary>The marker's format.</summary>
    internal const int Format = 1;

    /// <summary>The tool the marker names.</summary>
    internal const string Tool = "AdamE.Oahu.Build";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Makes the folder hold the planned files and nothing else, as the remarks of <see cref="OwnedFolder"/> say.</summary>
    /// <param name="folder">The folder's path.</param>
    /// <param name="language">The language, in lower case, as the marker names it, such as <c>swift</c>.</param>
    /// <param name="files">The planned files.</param>
    /// <param name="inputs">The input assemblies' paths, which the folder may not hold.</param>
    /// <param name="cancellationToken">Checked before each change; a run cancelled part way is repaired by the next.</param>
    /// <exception cref="ArgumentException">A language that is not ASCII lower-case letters, or a text that is not well-formed UTF-16.</exception>
    internal static FolderResult Write(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, CancellationToken cancellationToken = default) =>
        Run(folder, language, files, inputs, write: true, cancellationToken);

    /// <summary>Tells whether the folder holds the planned files and nothing else, and changes nothing.</summary>
    /// <inheritdoc cref="Write" />
    internal static FolderResult Check(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, CancellationToken cancellationToken = default) =>
        Run(folder, language, files, inputs, write: false, cancellationToken);

    private static FolderResult Run(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, bool write, CancellationToken cancellationToken)
    {
        if (language.Length == 0 || language.Any(c => !char.IsAsciiLetterLower(c)))
            throw new ArgumentException("A language is named in ASCII lower-case letters.", nameof(language));

        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();
        var planned = Plan(language, files, diagnostics);
        if (diagnostics.Count > 0)
            return Result(diagnostics, []);

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            return Refused(diagnostics, $"The output folder {folder} is not a path: {exception.Message}");
        }

        if (Rail(full, inputs) is { } rail)
            return Refused(diagnostics, rail);

        var marker = MarkerBytes(language, planned);
        List<Entry> entries;
        try
        {
            entries = Directory.Exists(full) ? Scan(full, cancellationToken) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            diagnostics.Add(Error(NativeRules.FileSystemFailure, $"The output folder {full} cannot be read: {exception.Message}"));
            return Result(diagnostics, []);
        }

        if (Ownership(full, language, entries) is { } refusal)
            return Refused(diagnostics, refusal);

        // What is kept: the marker, each planned file that is a file, and each folder a planned file is in.
        var plannedPaths = planned.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var keptFolders = new HashSet<string>(
            planned.SelectMany(file => Folders(file.Path)), StringComparer.Ordinal);
        bool Kept(Entry entry) => entry.Kind switch
        {
            EntryKind.File => entry.Path == Marker || plannedPaths.ContainsKey(entry.Path),
            EntryKind.Folder => keptFolders.Contains(entry.Path),
            _ => false,
        };
        var byPath = entries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var stale = entries.Where(entry => !Kept(entry)).ToList();

        var changes = new List<FolderChange>();
        var markerChange = Difference(full, Marker, marker, byPath);
        var fileChanges = planned.Select(file => (File: file, Change: Difference(full, file.Path, file.Bytes, byPath))).ToList();
        if (!write)
        {
            changes.AddRange(fileChanges.Where(each => each.Change is not null).Select(each => new FolderChange(each.Change!.Value, each.File.Path)));
            if (markerChange is { } kind)
                changes.Add(new FolderChange(kind, Marker));

            // A link or folder where a planned file goes is that file changed; a folder is no difference of its own.
            changes.AddRange(stale.Where(entry => entry.Kind != EntryKind.Folder && !plannedPaths.ContainsKey(entry.Path) && entry.Path != Marker)
                .Select(entry => new FolderChange(FolderChangeKind.Stale, entry.Path)));
            return Result(diagnostics, changes);
        }

        try
        {
            if (!Directory.Exists(full))
                Directory.CreateDirectory(full);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(Error(NativeRules.FileSystemFailure, $"The output folder {full} cannot be made: {exception.Message}"));
            return Result(diagnostics, []);
        }

        if (markerChange is { } markerKind)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WriteFile(full, Marker, marker, diagnostics))
                changes.Add(new FolderChange(markerKind, Marker));
        }

        // Deepest first: a path sorts after the folder it is in, so the reverse of ordinal order reaches a folder's
        // entries before the folder.
        var failedUnder = new List<string>();
        foreach (var entry in stale.OrderByDescending(entry => entry.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Kind == EntryKind.Folder && failedUnder.Any(path => path.StartsWith(entry.Path + "/", StringComparison.Ordinal)))
                continue;

            try
            {
                var path = Native(full, entry.Path);
                // A link is deleted as the file system names it: on Windows a link to a folder, or a junction, is a
                // folder, and elsewhere every link is a file. Neither deletes what it leads to.
                if (entry.Kind == EntryKind.Folder || (entry.Kind == EntryKind.Link && entry.IsFolder && OperatingSystem.IsWindows()))
                    Directory.Delete(path, recursive: false);
                else
                    File.Delete(path);
                if (entry.Kind != EntryKind.Folder && !plannedPaths.ContainsKey(entry.Path))
                    changes.Add(new FolderChange(FolderChangeKind.Stale, entry.Path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failedUnder.Add(entry.Path);
                diagnostics.Add(Error(NativeRules.FileSystemFailure, $"The {language} output {entry.Path} in {full} cannot be deleted: {exception.Message}"));
            }
        }

        foreach (var (file, change) in fileChanges)
        {
            if (change is not { } kind)
                continue;

            cancellationToken.ThrowIfCancellationRequested();
            if (WriteFile(full, file.Path, file.Bytes, diagnostics, language))
                changes.Add(new FolderChange(kind, file.Path));
        }

        return Result(diagnostics, changes);
    }

    // The planned files, each with its relative path and its bytes, in ordinal order of their paths; and a diagnostic
    // for each path no file system takes, and for each path that is one with a path before it on a file system that
    // ignores case: a folder and a file of one name included.
    private static List<Planned> Plan(string language, IEnumerable<OutputFile> files, ImmutableArray<NativeDiagnostic>.Builder diagnostics)
    {
        var planned = new List<Planned>();
        foreach (var file in files)
        {
            var problems = file.Path.Problems().ToList();
            foreach (var (rule, problem) in problems)
                diagnostics.Add(Error(rule, $"[{language}] {problem}."));
            if (problems.Count == 0)
                planned.Add(new Planned(file.Path.Relative, Utf8.GetBytes(file.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))));
        }

        planned.Sort((one, other) => string.CompareOrdinal(one.Path, other.Path));
        var named = new Dictionary<string, (string Path, bool IsFile)>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<Planned>();
        foreach (var file in planned)
        {
            string? clash = null;
            foreach (var folder in Folders(file.Path))
            {
                if (named.TryGetValue(folder, out var other) && (other.IsFile || !string.Equals(other.Path, folder, StringComparison.Ordinal)))
                    clash ??= other.Path;
            }

            if (named.TryGetValue(file.Path, out var same))
                clash ??= same.Path;
            if (clash is not null)
            {
                diagnostics.Add(Error(EmitRules.PathCollision, clash == file.Path
                    ? $"[{language}] the output path {file.Path} is planned twice."
                    : $"[{language}] the output path {file.Path} is the path {clash} on a file system that ignores letter case, " +
                        "as the defaults of macOS and Windows do."));
                continue;
            }

            foreach (var folder in Folders(file.Path))
                named.TryAdd(folder, (folder, false));
            named.Add(file.Path, (file.Path, true));
            kept.Add(file);
        }

        return kept;
    }

    // The reason the tool refuses the folder before looking into it, or null.
    private static string? Rail(string full, IEnumerable<string> inputs)
    {
        var root = Path.GetPathRoot(full);
        if (root is not null && string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
            return $"The output folder {full} is the root of a file system, which the tool would own whole. Give the output a folder of its own.";

        var info = new DirectoryInfo(full);
        if (info.LinkTarget is not null)
            return $"The output folder {full} is a link, which the tool does not follow. Give the output a folder of its own.";
        if (File.Exists(full))
            return $"The output folder {full} is a file. Give the output a folder of its own.";

        for (var parent = info.Parent; parent is not null; parent = parent.Parent)
        {
            if (File.Exists(Path.Combine(parent.FullName, Marker)) || Directory.Exists(Path.Combine(parent.FullName, Marker)))
            {
                return $"The output folder {full} is inside {parent.FullName}, which a {Marker} file marks as generated output that " +
                    "a run owns whole: each run would delete the other's files. Give the output a folder outside it.";
            }
        }

        foreach (var input in inputs.Order(StringComparer.Ordinal))
        {
            string path;
            try
            {
                path = Path.GetFullPath(input);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
            {
                continue;
            }

            if (path.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(full + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return $"The output folder {full} holds the input assembly {path}, which the tool would delete. Give the output a folder of its own.";
            }
        }

        if (Directory.Exists(Path.Combine(full, ".git")) || File.Exists(Path.Combine(full, ".git")))
            return $"The output folder {full} holds .git, the root of a repository, which the tool would delete. Give the output a folder of its own.";

        return null;
    }

    // The reason the tool refuses the folder for what it holds, or null when it owns it or may take it.
    private static string? Ownership(string full, string language, List<Entry> entries)
    {
        if (entries.FirstOrDefault(entry => entry.Path != Marker && entry.Path.EndsWith("/" + Marker, StringComparison.Ordinal)) is { } nested)
        {
            return $"The output folder {full} holds {nested.Path}, which marks a folder in it as generated output that a run owns " +
                "whole: each run would delete the other's files. Give the output a folder of its own.";
        }

        var marker = entries.FirstOrDefault(entry => entry.Path == Marker);
        if (marker is null)
        {
            return entries.Count == 0
                ? null
                : $"The output folder {full} holds files, and no {Marker} file that says this tool owns it. The tool writes only " +
                    "to a folder it owns, from which it deletes whatever it did not write: give the output a new or empty folder, " +
                    "or empty this one.";
        }

        var (format, owner) = marker.Kind == EntryKind.File ? ReadMarker(Path.Combine(full, Marker)) : (null, null);
        if (format != Format.ToString(CultureInfo.InvariantCulture) || owner is null)
        {
            return $"The output folder {full} has a {Marker} that this tool did not write, or wrote in a format other than " +
                $"{Format.ToString(CultureInfo.InvariantCulture)}. Give the output a new or empty folder, or empty this one.";
        }

        if (owner != language)
        {
            return $"The output folder {full} holds the {owner} output, as its {Marker} file says, and not the {language} output. " +
                $"Give the {language} output a folder of its own.";
        }

        return null;
    }

    // The marker's format and language, or nulls for a file that is not a marker. Only its start is read.
    private static (string? Format, string? Language) ReadMarker(string path)
    {
        try
        {
            using var reader = new StreamReader(path, Utf8);
            var buffer = new char[256];
            var read = reader.ReadBlock(buffer);
            var lines = new string(buffer, 0, read).Split('\n');
            if (lines.Length < 4 || !lines[0].StartsWith("oahu-generated ", StringComparison.Ordinal) ||
                lines[1] != "tool " + Tool || !lines[2].StartsWith("language ", StringComparison.Ordinal))
            {
                return (null, null);
            }

            var language = lines[2]["language ".Length..];
            return (lines[0]["oahu-generated ".Length..], language.Length > 0 && language.All(char.IsAsciiLetterLower) ? language : null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return (null, null);
        }
    }

    // The marker: its format, the tool, the language, and each planned file, one line each, every line ending in a line feed.
    private static byte[] MarkerBytes(string language, List<Planned> planned)
    {
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"oahu-generated {Format}\n")
            .Append(CultureInfo.InvariantCulture, $"tool {Tool}\n")
            .Append(CultureInfo.InvariantCulture, $"language {language}\n");
        foreach (var file in planned)
            text.Append(CultureInfo.InvariantCulture, $"file {file.Path}\n");
        return Utf8.GetBytes(text.ToString());
    }

    // What the planned bytes at the path are to what is there: null for the same bytes in a file.
    private static FolderChangeKind? Difference(string full, string path, byte[] bytes, Dictionary<string, Entry> byPath)
    {
        if (!byPath.TryGetValue(path, out var entry))
            return FolderChangeKind.Missing;
        if (entry.Kind != EntryKind.File)
            return FolderChangeKind.Changed;

        try
        {
            var native = Native(full, path);
            if (new FileInfo(native).Length != bytes.Length)
                return FolderChangeKind.Changed;
            return File.ReadAllBytes(native).AsSpan().SequenceEqual(bytes) ? null : FolderChangeKind.Changed;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // What cannot be read is written again, and a write that fails is reported.
            return FolderChangeKind.Changed;
        }
    }

    // Writes the bytes beside the path, flushes them to the disk and renames them over it.
    private static bool WriteFile(string full, string path, byte[] bytes, ImmutableArray<NativeDiagnostic>.Builder diagnostics, string? language = null)
    {
        var target = Native(full, path);
        var staged = target + Staged;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var stream = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(staged, target, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(staged);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The next run deletes a staged file as stale.
            }

            diagnostics.Add(Error(NativeRules.FileSystemFailure,
                $"The {(language is null ? "" : language + " ")}output {path} in {full} cannot be written: {exception.Message}"));
            return false;
        }
    }

    // Every entry of the folder, at any depth, by its path relative to it, in ordinal order. A link is an entry, and is
    // not looked into.
    private static List<Entry> Scan(string full, CancellationToken cancellationToken)
    {
        var entries = new List<Entry>();
        var folders = new Stack<(DirectoryInfo Folder, string Path)>();
        folders.Push((new DirectoryInfo(full), ""));
        while (folders.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (folder, relative) = folders.Pop();
            foreach (var info in folder.EnumerateFileSystemInfos())
            {
                var path = relative.Length == 0 ? info.Name : relative + "/" + info.Name;
                var kind = (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null
                    ? EntryKind.Link
                    : info is DirectoryInfo ? EntryKind.Folder : EntryKind.File;
                entries.Add(new Entry(path, kind, info is DirectoryInfo));
                if (kind == EntryKind.Folder)
                    folders.Push(((DirectoryInfo)info, path));
            }
        }

        entries.Sort((one, other) => string.CompareOrdinal(one.Path, other.Path));
        return entries;
    }

    // The folders a relative path is in, outermost first.
    private static IEnumerable<string> Folders(string path)
    {
        for (var slash = path.IndexOf('/', StringComparison.Ordinal); slash >= 0; slash = path.IndexOf('/', slash + 1))
            yield return path[..slash];
    }

    private static string Native(string full, string path) => Path.Combine(full, path.Replace('/', Path.DirectorySeparatorChar));

    private static FolderResult Refused(ImmutableArray<NativeDiagnostic>.Builder diagnostics, string message)
    {
        diagnostics.Add(Error(NativeRules.FolderRefused, message));
        return Result(diagnostics, []);
    }

    private static FolderResult Result(ImmutableArray<NativeDiagnostic>.Builder diagnostics, List<FolderChange> changes) =>
        new(diagnostics.ToImmutable(), changes.OrderBy(change => change.Path, StringComparer.Ordinal).ThenBy(change => change.Kind).ToImmutableArray());

    private static NativeDiagnostic Error(string id, string message) => new(id, NativeSeverity.Error, message, null);

    private sealed record Planned(string Path, byte[] Bytes);

    private sealed record Entry(string Path, EntryKind Kind, bool IsFolder);

    private enum EntryKind
    {
        File,
        Folder,
        Link,
    }
}
