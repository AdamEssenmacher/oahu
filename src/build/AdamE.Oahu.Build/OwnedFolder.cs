using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>What a difference between an owned folder and the files planned for it is.</summary>
internal enum FolderChangeKind
{
    /// <summary>A planned file, the marker or the Git attributes, that is not there.</summary>
    Missing,

    /// <summary>A planned file, the marker or the Git attributes, that is there with other bytes.</summary>
    Changed,

    /// <summary>A file the tool wrote, or a staged file of its own, that the plan no longer has: a write deletes it.</summary>
    Stale,

    /// <summary>A file or link the tool did not write: no run deletes it or writes through it.</summary>
    Unexpected,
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

    /// <summary>For a check: whether the folder is current, with no change to make, nothing unexpected, and no error.</summary>
    internal bool IsCurrent => !HasErrors && Changes.IsEmpty;
}

/// <summary>
/// A folder the native code generator owns for one language: it writes the planned source files there, and deletes
/// only files its marker says it wrote. A file named <see cref="Marker"/> at its top says that it owns the folder, and
/// lists the files.
/// </summary>
/// <remarks>
/// <para>
/// <b>The marker</b> is UTF-8 text, each line ending in a line feed: <c>oahu-generated 2</c>, the format;
/// <c>tool AdamE.Oahu.Build</c>; <c>language swift</c>; then one line for each entry, in ordinal order of the path,
/// and of one path <c>file</c>, <c>folder</c>, <c>pending</c>, <c>stale</c>: <c>file </c> and a relative path, its parts
/// set apart by <c>/</c>, for a file the tool wrote that was there when the marker was written; <c>folder </c> and a
/// path, for a folder the tool is removing; <c>pending </c>, the SHA-256 of the bytes in 64 lower-case hexadecimal
/// digits, a space and the path, for a file the tool is about to write with those bytes, beside it as its name with
/// <see cref="Staged"/> added; or <c>stale </c>, a SHA-256 and a path, for a file of the tool's with those bytes that
/// it is about to delete. One path may have more than one. The marker itself, the <see cref="GitAttributes"/> beside it, and their staged names are the
/// tool's by name, and are not listed. A marker and the plan's are at most <see cref="MostMarkerBytes"/> bytes; a plan
/// whose marker would be larger is refused, <see cref="NativeRules.FolderRefused"/>, before anything is touched.
/// </para>
/// <para>
/// <b>The tool's.</b> A regular file at a path is the tool's when the marker on disk has <c>file</c> for the path, or
/// <c>pending</c> or <c>stale</c> for it with the SHA-256 of the file's bytes: a file a run wrote, and then stopped
/// before it could say so, is known by its bytes; and a file someone else put at a path the tool had not yet written,
/// or had deleted, is not. A regular file
/// at the staged name of a <c>pending</c> path is the tool's, as only the tool makes one there while the entry stands:
/// before it writes the entry, anything at that name is a path that is taken. A folder is the tool's to remove when no
/// planned path is in it, the marker lists it as a <c>folder</c> or lists a path in it, and all it holds, if anything,
/// is the tool's to delete or remove: so a folder a stopped run had emptied is removed by the next, as the first
/// marker of that run listed it. Nothing else is the tool's: not a link, not a
/// file or folder the marker does not cover so, and not what now stands at a listed path that is no regular file.
/// .NET does not tell a Unix FIFO, socket or device from a regular file, so the tool takes one as a file, and never
/// opens an entry whose length is 0, which keeps a FIFO from blocking a read; deleting one loses no stored data.
/// </para>
/// <para>
/// <b>What a run does with each path</b>, by what is there, what the marker says of it, and whether it is planned. A
/// file "matches" when its SHA-256 is that of a <c>pending</c> or <c>stale</c> entry of the path. Write is the effect of a write; Check
/// is what a check says.
/// <list type="table">
/// <listheader><term>There; marker; planned</term><description>Write / Check</description></listheader>
/// <item><term>nothing; any; planned</term><description>written / Missing</description></item>
/// <item><term>nothing; any entry; not planned</term><description>the entry is dropped / the marker Changed</description></item>
/// <item><term>regular file; file, or pending or stale and matches; planned</term><description>written over when its bytes differ, as the marker says the tool wrote it / Changed, or current</description></item>
/// <item><term>regular file; file, or pending or stale and matches; not planned</term><description>deleted, as the marker says the tool wrote it / Stale</description></item>
/// <item><term>regular file; pending or stale and does not match, or nothing; planned</term><description>refused, <see cref="NativeRules.PathTaken"/>, and nothing is written / the same error</description></item>
/// <item><term>regular file; pending or stale and does not match, or nothing; not planned</term><description>left, and named in a warning, <see cref="NativeRules.UnexpectedEntries"/> / Unexpected</description></item>
/// <item><term>regular file at a pending path's staged name; any; any</term><description>deleted, as the marker's pending entry says the tool made it / Stale</description></item>
/// <item><term>folder; any; planned as a file</term><description>when the tool's to remove, removed and the file written; else refused, PathTaken / Missing, or the same error</description></item>
/// <item><term>folder; any; planned folder of a file</term><description>kept, when its name is the planned one in its letter case; else, unless the tool's to remove, refused, PathTaken / the same error</description></item>
/// <item><term>folder; any; not planned</term><description>removed when the tool's to remove; else left, and what is in it is named / nothing of its own</description></item>
/// <item><term>link; any; planned, or a planned folder</term><description>refused, PathTaken / the same error</description></item>
/// <item><term>link; any; not planned</term><description>left, and named in a warning / Unexpected</description></item>
/// <item><term>the marker, the Git attributes or their staged names</term><description>the tool's by name: the Git attributes only when their first line is the tool's, else refused, PathTaken</description></item>
/// </list>
/// A planned path is looked for in any letter case, as it is one path on a file system that ignores case: a file or
/// folder there in other letter case is taken unless it is going away, on every file system. The only cells that delete
/// or write over are those the marker on disk justifies, and a write puts nothing at a path through a link.
/// </para>
/// <para>
/// <b>Writing</b> keeps this, whenever a run stops, by a crash, a failure or cancellation: no path is deleted or written
/// over unless the marker on disk says the tool wrote what is there, by <c>file</c> or by a matching <c>pending</c>; and
/// every file the tool has written is in the marker on disk so, from before it is written until it is deleted. So the
/// next run misses none of the tool's files and takes no one else's. In order:
/// <list type="number">
/// <item><description>A staged marker left by a stopped run is deleted; it is the tool's by name.</description></item>
/// <item><description>The marker is written with, for each file that is the tool's, by a <c>file</c> entry or a
/// matching one: <c>file</c> when it is planned, and <c>stale</c> with the SHA-256 of its bytes when it is to be
/// deleted; each other <c>pending</c> entry it had; <c>folder</c> for each folder the tool's to remove; and
/// <c>pending</c> with its SHA-256 for each planned file to write. An entry with no file of the tool's at its path is
/// dropped, and a deleted file is the tool's only by its bytes, so a file someone puts at either path later is not the
/// tool's. If the marker cannot be written, nothing else is done.</description></item>
/// <item><description>Each stale file is deleted, deepest first; then each folder that is the tool's to remove, deepest
/// first.</description></item>
/// <item><description>The Git attributes are written, and if they cannot be, no planned file is, as Git could change its
/// line breaks.</description></item>
/// <item><description>Each planned file whose bytes differ is written: beside its target, staged as a new file, flushed
/// to the disk, and renamed over the target, so a file is always its old bytes or its new ones.</description></item>
/// <item><description>The marker is written with <c>file</c> for each planned file written or current, and keeps, for
/// what failed, the first marker's entries that still say what is the tool's: a stale file not deleted, a folder not
/// removed, a planned file not written, and its staged name.</description></item>
/// </list>
/// A file, the marker included, whose bytes are the same is not written, and keeps its time; so is a marker that
/// differs only in ending its lines with a carriage return and a line feed. A write names the marker changed only when
/// the marker on disk is the plan's. A failure to write or delete is <see cref="NativeRules.FileSystemFailure"/>, and the
/// rest is still done, the first marker and the Git attributes excepted.
/// </para>
/// <para>
/// <b>Owning.</b> A folder that is not there is made, and an empty one is taken; either gets the marker. So is a folder
/// that holds the marker's staged file <c>.oahu-generated.oahu-tmp</c> alone, a file and not a link, at its top: a run
/// that stopped before its marker was in place leaves it, and only the marker is ever staged in a folder without one.
/// A folder with the marker of format 2 and this language is owned. A folder that holds anything else and no marker, or
/// the marker of another language or format, is refused, <see cref="NativeRules.FolderRefused"/>, and nothing in it is
/// touched. Format 1, of the tool before the list, listed only the last plan, so its files cannot be told from a user's:
/// it is refused with a message to empty the folder, rather than taken by guessing.
/// </para>
/// <para>
/// <b>Rails.</b> The tool also refuses, before it looks into it, the root of a file system, a folder that holds
/// <c>.git</c>, a folder that holds an input assembly, a folder that is itself a link, and a folder inside or around
/// another owned folder, of any language. An input assembly is in the folder when its path, as given, with its folder
/// resolved, or wholly resolved, is in the folder resolved; a path is resolved as <c>realpath</c> does, part by part,
/// every link followed, a part not there yet kept as given, and letter case is ignored. An owned folder around it is
/// looked for along the path as given and as resolved. The rails are a courtesy, and best effort: they compare paths,
/// and two spellings of one folder that the file system takes as one, as Unicode forms on macOS, can pass them. That
/// deletes nothing, as safety rests on the marker: what it does not say the tool wrote, the tool does not delete.
/// </para>
/// <para>
/// <b>Git attributes.</b> The <see cref="GitAttributes"/> the tool writes at the folder's top is one comment line and
/// <c>* -text</c>, which tells Git to convert no line breaks in the folder when it checks a file in or out, whatever
/// <c>core.autocrlf</c> or a <c>.gitattributes</c> above says. So a committed folder checked out on any system holds the
/// bytes that were written, and a check compares them byte for byte.
/// </para>
/// <para>
/// <b>Checking</b> changes nothing, and gives each difference as the table says. A folder is current when it holds the
/// planned files, the Git attributes and the marker of the plan, with only <c>file</c> entries, and nothing unexpected.
/// An empty folder is no difference, and neither is a marker that ends its lines with a carriage return and a line feed.
/// </para>
/// <para>
/// The text of a file is written as UTF-8 without a byte order mark, with its line breaks written as line feeds. All
/// work and every message are in ordinal order of the paths, and messages of one path in ordinal order of their text,
/// whatever order the files are planned in and the file system lists them.
/// </para>
/// </remarks>
internal static class OwnedFolder
{
    /// <summary>The name of the file that marks a folder as owned, and lists the files the tool wrote in it.</summary>
    internal const string Marker = ".oahu-generated";

    /// <summary>What a file's name takes while it is written beside its target.</summary>
    internal const string Staged = ".oahu-tmp";

    /// <summary>
    /// The name of the file of Git attributes the tool writes at the top of the folder, which turns Git's line-break
    /// conversion off for everything in it, so that a checkout holds the bytes that were written.
    /// </summary>
    internal const string GitAttributes = ".gitattributes";

    /// <summary>The marker's format.</summary>
    internal const int Format = 2;

    /// <summary>The tool the marker names.</summary>
    internal const string Tool = "AdamE.Oahu.Build";

    /// <summary>The most bytes a marker has: the tool reads no larger one, and writes none.</summary>
    internal const int MostMarkerBytes = 16 * 1024 * 1024;

    // The most entries a warning names; it counts the rest.
    private const int MostNamed = 10;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The first line of the Git attributes, by which the tool knows its own.
    private static readonly string GitAttributesFirstLine =
        $"# Written by {Tool}, which owns this folder: Git keeps its files' bytes as written, with no line-break conversion.";

    // Unsetting text, for every path in the folder and below, the marker and this file included, tells Git to convert
    // no line breaks when it checks a file in or out; a .gitattributes deeper in a repository overrides one above it,
    // and an unset text overrides core.autocrlf and an eol set above.
    private static readonly byte[] GitAttributesBytes = Utf8.GetBytes(GitAttributesFirstLine + "\n* -text\n");

    /// <summary>Makes the folder hold the planned files, as the remarks of <see cref="OwnedFolder"/> say.</summary>
    /// <param name="folder">The folder's path.</param>
    /// <param name="language">The language, in lower case, as the marker names it, such as <c>swift</c>.</param>
    /// <param name="files">The planned files.</param>
    /// <param name="inputs">The input assemblies' paths, which the folder may not hold.</param>
    /// <param name="cancellationToken">Checked before each change; a run cancelled part way is repaired by the next.</param>
    /// <exception cref="ArgumentException">A language that is not ASCII lower-case letters, or a text that is not well-formed UTF-16.</exception>
    internal static FolderResult Write(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, CancellationToken cancellationToken = default) =>
        Run(folder, language, files, inputs, write: true, cancellationToken, changed: null);

    /// <summary>Writes, as <see cref="Write(string, string, IEnumerable{OutputFile}, IEnumerable{string}, CancellationToken)"/> does, and tells each change made on the disk as it is made.</summary>
    /// <param name="folder">The folder's path.</param>
    /// <param name="language">The language.</param>
    /// <param name="files">The planned files.</param>
    /// <param name="inputs">The input assemblies' paths.</param>
    /// <param name="cancellationToken">Checked before each change.</param>
    /// <param name="changed">Told the relative path of each file written or deleted, and each folder removed, the marker included, once it is.</param>
    internal static FolderResult Write(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, CancellationToken cancellationToken, Action<string> changed) =>
        Run(folder, language, files, inputs, write: true, cancellationToken, changed);

    /// <summary>Tells whether the folder holds the planned files and nothing unexpected, and changes nothing.</summary>
    /// <inheritdoc cref="Write(string, string, IEnumerable{OutputFile}, IEnumerable{string}, CancellationToken)" />
    internal static FolderResult Check(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, CancellationToken cancellationToken = default) =>
        Run(folder, language, files, inputs, write: false, cancellationToken, changed: null);

    private static FolderResult Run(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, bool write, CancellationToken cancellationToken,
        Action<string>? changed)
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

        if (Rail(full, Resolve(full), inputs) is { } rail)
            return Refused(diagnostics, rail);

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

        var (refusal, listing) = Ownership(full, language, entries);
        if (refusal is not null)
            return Refused(diagnostics, refusal);

        var state = new FolderState(full, language, planned, listing!, entries);
        if (state.Taken.Count > 0)
        {
            diagnostics.AddRange(state.Taken);
            return Result(diagnostics, []);
        }

        var finalMarker = MarkerBytes(language, planned.Select(file => new MarkerEntry(file.Path, MarkerKind.File, null)));
        var markerChange = Difference(full, Marker, finalMarker, state.ByPath, anyLineBreaks: true);
        var attributesChange = Difference(full, GitAttributes, GitAttributesBytes, state.ByPath);
        var fileChanges = planned.Select(file => (File: file, Change: Difference(full, file.Path, file.Bytes, state.ByPath))).ToList();

        // The first marker, as the remarks say.
        var first = new List<MarkerEntry>();
        first.AddRange(state.Ours.Select(path => state.StaleHashes.TryGetValue(path, out var hash)
            ? new MarkerEntry(path, MarkerKind.Stale, hash)
            : new MarkerEntry(path, MarkerKind.File, null)));
        foreach (var (path, hashes) in listing!.Pending.Where(each => !state.Ours.Contains(each.Key)))
            first.AddRange(hashes.Select(hash => new MarkerEntry(path, MarkerKind.Pending, hash)));
        first.AddRange(state.Emptied.Select(path => new MarkerEntry(path, MarkerKind.Folder, null)));
        foreach (var (file, change) in fileChanges)
            first.Add(change is null ? new MarkerEntry(file.Path, MarkerKind.File, null) : new MarkerEntry(file.Path, MarkerKind.Pending, file.Hash));
        var claimed = MarkerBytes(language, first);
        if (claimed.Length > MostMarkerBytes)
        {
            return Refused(diagnostics, $"The {language} output folder {full} would need a {Marker} of " +
                $"{claimed.Length.ToString(CultureInfo.InvariantCulture)} bytes to list {first.Count.ToString(CultureInfo.InvariantCulture)} " +
                $"entries, and the most the tool writes is {MostMarkerBytes.ToString(CultureInfo.InvariantCulture)}. Plan fewer files in one folder.");
        }

        var changes = new List<FolderChange>();
        if (!write)
        {
            changes.AddRange(fileChanges.Where(each => each.Change is not null).Select(each => new FolderChange(each.Change!.Value, each.File.Path)));
            if (markerChange is { } kind)
                changes.Add(new FolderChange(kind, Marker));
            if (attributesChange is { } attributesKind)
                changes.Add(new FolderChange(attributesKind, GitAttributes));
            changes.AddRange(state.Stale.Select(entry => new FolderChange(FolderChangeKind.Stale, entry.Path)));
            changes.AddRange(state.Unexpected.Select(entry => new FolderChange(FolderChangeKind.Unexpected, entry.Path)));
            return Result(diagnostics, changes);
        }

        if (state.Unexpected.Count > 0)
            diagnostics.Add(UnexpectedWarning(full, language, state.Unexpected));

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

        // 1. A staged marker left by a run that stopped is the tool's by name, and goes first, as a file is staged new.
        if (state.ByPath.TryGetValue(Marker + Staged, out var stagedMarker) && stagedMarker.Kind == EntryKind.File && !Delete(full, language, stagedMarker, diagnostics, changed))
            return Result(diagnostics, changes);

        // 2. The first marker, before anything else changes.
        if (Difference(full, Marker, claimed, state.ByPath, anyLineBreaks: true) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WriteFile(full, Marker, claimed, diagnostics))
                return Result(diagnostics, changes);
            changed?.Invoke(Marker);
        }

        // 3. Each stale file, deepest first: a path sorts after the folder it is in, so the reverse of ordinal order
        // reaches a folder's entries before the folder; then each folder that is the tool's to remove. What is not
        // deleted is kept in failed, by letter case ignored: nothing is written at or in it, and the marker keeps it.
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in state.Stale.Where(entry => entry.Path != Marker + Staged).OrderByDescending(entry => entry.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Delete(full, language, entry, diagnostics, changed))
                changes.Add(new FolderChange(FolderChangeKind.Stale, entry.Path));
            else
                failed.Add(entry.Path);
        }

        foreach (var emptied in state.Emptied.OrderByDescending(path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (failed.Any(path => path.StartsWith(emptied + "/", StringComparison.OrdinalIgnoreCase)) ||
                !Delete(full, language, new Entry(emptied, EntryKind.Folder, IsFolder: true), diagnostics, changed))
            {
                failed.Add(emptied);
            }
        }

        // 4. Without its Git attributes a folder's files can be checked out with other line breaks than they were
        // written with, and no later check finds them current: no planned file is written without them.
        if (attributesChange is { } written)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WriteFile(full, GitAttributes, GitAttributesBytes, diagnostics))
                return Result(diagnostics, changes);
            changed?.Invoke(GitAttributes);
            changes.Add(new FolderChange(written, GitAttributes));
        }

        // 5. Each planned file whose bytes differ.
        var notWritten = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, change) in fileChanges)
        {
            if (change is not { } kind)
                continue;

            cancellationToken.ThrowIfCancellationRequested();
            if (Folders(file.Path).Append(file.Path).FirstOrDefault(failed.Contains) is { } blocked)
            {
                notWritten.Add(file.Path);
                diagnostics.Add(Error(NativeRules.FileSystemFailure,
                    $"The {language} output {file.Path} in {full} is not written: {blocked}, in its way, could not be deleted."));
                continue;
            }

            if (WriteFile(full, file.Path, file.Bytes, diagnostics, language))
            {
                changed?.Invoke(file.Path);
                changes.Add(new FolderChange(kind, file.Path));
            }
            else
            {
                notWritten.Add(file.Path);
            }
        }

        // 6. The last marker: a file entry for each planned file written or current; and, for what failed, the first
        // marker's entries that still say what is the tool's.
        var plannedPaths = new HashSet<string>(planned.Select(file => file.Path), StringComparer.Ordinal);
        var last = planned.Where(file => !notWritten.Contains(file.Path)).Select(file => new MarkerEntry(file.Path, MarkerKind.File, null))
            .Concat(first.Where(entry => notWritten.Contains(entry.Path) || (!plannedPaths.Contains(entry.Path) && failed.Contains(entry.Path)) ||
                (entry.Kind == MarkerKind.Pending && failed.Contains(entry.Path + Staged))))
            .ToList();
        var lastBytes = MarkerBytes(language, last);
        var markerIsLast = true;
        if (!lastBytes.AsSpan().SequenceEqual(claimed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            markerIsLast = WriteFile(full, Marker, lastBytes, diagnostics);
            if (markerIsLast)
                changed?.Invoke(Marker);
        }

        if (markerChange is { } markerKind && markerIsLast && lastBytes.AsSpan().SequenceEqual(finalMarker))
            changes.Add(new FolderChange(markerKind, Marker));
        return Result(diagnostics, changes);
    }

    // The planned files, each with its relative path, its bytes and their SHA-256, in ordinal order of their paths; and
    // a diagnostic for each path no file system takes, and for each path that is one with a path before it, on every
    // file system or on one that ignores case, a folder and a file of one name included: all of them in ordinal order
    // of the path, and then of the message.
    private static List<Planned> Plan(string language, IEnumerable<OutputFile> files, ImmutableArray<NativeDiagnostic>.Builder diagnostics)
    {
        var found = new List<(string Path, NativeDiagnostic Diagnostic)>();
        var planned = new List<Planned>();
        foreach (var file in files.OrderBy(file => file.Path.Relative, StringComparer.Ordinal))
        {
            var problems = file.Path.Problems().ToList();
            foreach (var (rule, problem) in problems)
                found.Add((file.Path.Relative, Error(rule, $"[{language}] {problem}.")));
            if (problems.Count == 0)
            {
                var bytes = Utf8.GetBytes(file.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
                planned.Add(new Planned(file.Path.Relative, bytes, Hash(bytes)));
            }
        }

        var named = new Dictionary<string, (string Path, bool IsFile)>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<Planned>();
        foreach (var file in planned)
        {
            (string Path, bool IsFile, bool Exact)? clash = null;
            foreach (var folder in Folders(file.Path))
            {
                if (named.TryGetValue(folder, out var other) && (other.IsFile || !string.Equals(other.Path, folder, StringComparison.Ordinal)))
                    clash ??= (other.Path, other.IsFile, string.Equals(other.Path, folder, StringComparison.Ordinal));
            }

            if (named.TryGetValue(file.Path, out var same))
                clash ??= (same.Path, same.IsFile, string.Equals(same.Path, file.Path, StringComparison.Ordinal));
            if (clash is { } match)
            {
                found.Add((file.Path, Error(EmitRules.PathCollision, match switch
                {
                    { Exact: true, Path: var path } when path == file.Path && match.IsFile => $"[{language}] the output path {file.Path} is planned twice.",
                    { Exact: true, IsFile: true } => $"[{language}] the output path {file.Path} is in {match.Path}, which is planned as a file.",
                    { Exact: true } => $"[{language}] the output path {file.Path} is planned as a file and as a folder of other output paths.",
                    _ => $"[{language}] the output path {file.Path} is the path {match.Path} on a file system that ignores letter case, " +
                        "as the defaults of macOS and Windows do.",
                })));
                continue;
            }

            foreach (var folder in Folders(file.Path))
                named.TryAdd(folder, (folder, false));
            named.Add(file.Path, (file.Path, true));
            kept.Add(file);
        }

        diagnostics.AddRange(found
            .OrderBy(each => each.Path, StringComparer.Ordinal)
            .ThenBy(each => each.Diagnostic.Message, StringComparer.Ordinal)
            .Select(each => each.Diagnostic));
        return kept;
    }

    // The reason the tool refuses the folder before looking into it, or null. The folder is given as the run names it
    // and as the file system resolves it, and each "is it, or is it in it" is told of resolved paths.
    private static string? Rail(string full, string resolved, IEnumerable<string> inputs)
    {
        var root = Path.GetPathRoot(resolved);
        if (root is not null && Same(Path.TrimEndingDirectorySeparator(root), resolved))
            return $"The output folder {full} is the root of a file system, which the tool would own whole. Give the output a folder of its own.";

        if (new DirectoryInfo(full).LinkTarget is not null)
            return $"The output folder {full} is a link, which the tool does not follow. Give the output a folder of its own.";
        if (File.Exists(full))
            return $"The output folder {full} is a file. Give the output a folder of its own.";

        // The folders around it as resolved are the ones it is in; those as named are looked at first, for the message.
        var parents = new[] { full, resolved }.SelectMany(path => Ancestors(new DirectoryInfo(path)));
        foreach (var parent in parents)
        {
            if (File.Exists(Path.Combine(parent.FullName, Marker)) || Directory.Exists(Path.Combine(parent.FullName, Marker)))
            {
                return $"The output folder {full} is inside {parent.FullName}, which a {Marker} file marks as generated output that " +
                    "a run owns: each run would take the other's files for its own. Give the output a folder outside it.";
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

            // The input's own entry, its folder resolved and not itself, may be in the folder when it is a link that
            // leads out of it; what it leads to may be in the folder when the input is a link that leads in.
            var entry = Path.GetDirectoryName(path) is { } parent ? Path.Join(Resolve(parent), Path.GetFileName(path)) : path;
            if (Within(resolved, entry) || Within(resolved, Resolve(path)))
                return $"The output folder {full} holds the input assembly {path}. Give the output a folder of its own.";
        }

        if (Directory.Exists(Path.Combine(full, ".git")) || File.Exists(Path.Combine(full, ".git")))
            return $"The output folder {full} holds .git, the root of a repository. Give the output a folder of its own.";

        return null;
    }

    // The reason the tool refuses the folder for what it holds, or null and what its marker lists: nothing when it takes
    // the folder.
    private static (string? Refusal, MarkerListing? Listing) Ownership(string full, string language, List<Entry> entries)
    {
        if (entries.FirstOrDefault(entry => entry.Path != Marker && entry.Path.EndsWith("/" + Marker, StringComparison.Ordinal)) is { } nested)
        {
            return ($"The output folder {full} holds {nested.Path}, which marks a folder in it as generated output that a run " +
                "owns: each run would take the other's files for its own. Give the output a folder of its own.", null);
        }

        // A folder that holds only the marker's staged file, a file at its top, is one a run stopped in before its marker
        // was in place: it is empty.
        var marker = entries.FirstOrDefault(entry => entry.Path == Marker);
        if (marker is null)
        {
            return entries.All(entry => entry.Path == Marker + Staged && entry.Kind == EntryKind.File)
                ? (null, MarkerListing.Empty)
                : ($"The output folder {full} holds files, and no {Marker} file that says this tool owns it. The tool writes only " +
                    "to a folder it owns: give the output a new or empty folder, or empty this one.", null);
        }

        var read = marker.Kind == EntryKind.File ? ReadMarker(Path.Combine(full, Marker)) : null;
        if (read is { Format: "1" })
        {
            return ($"The output folder {full} has a {Marker} of format 1, which an earlier build of this tool wrote, and which " +
                "does not list every file the tool wrote, so the tool cannot tell its files from others. Empty the folder, and " +
                "the tool takes it.", null);
        }

        if (read is not { Format: var format, Language: { } owner, Listing: { } listing } || format != Format.ToString(CultureInfo.InvariantCulture))
        {
            return ($"The output folder {full} has a {Marker} that this tool did not write, or wrote in a format other than " +
                $"{Format.ToString(CultureInfo.InvariantCulture)}. Give the output a new or empty folder, or empty this one.", null);
        }

        if (owner != language)
        {
            return ($"The output folder {full} holds the {owner} output, as its {Marker} file says, and not the {language} output. " +
                $"Give the {language} output a folder of its own.", null);
        }

        return (null, listing);
    }

    // The marker's format, its language and its entries, or null for a file that is not a marker. A line may end in a
    // carriage return before its line feed, as a checkout that converts line breaks writes it. A format other than this
    // tool's is read no further than its first line.
    private static (string Format, string? Language, MarkerListing? Listing)? ReadMarker(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MostMarkerBytes)
                return null;
            var lines = Utf8.GetString(ReadBytes(path)).Split('\n').Select(line => line.EndsWith('\r') ? line[..^1] : line).ToArray();
            if (!lines[0].StartsWith("oahu-generated ", StringComparison.Ordinal))
                return null;

            var format = lines[0]["oahu-generated ".Length..];
            if (format != Format.ToString(CultureInfo.InvariantCulture))
                return (format, null, null);
            if (lines.Length < 4 || lines[1] != "tool " + Tool || !lines[2].StartsWith("language ", StringComparison.Ordinal) || lines[^1].Length != 0)
                return null;

            var language = lines[2]["language ".Length..];
            if (language.Length == 0 || !language.All(char.IsAsciiLetterLower))
                return null;

            var listing = MarkerListing.Empty;
            foreach (var line in lines[3..^1])
            {
                if (line.StartsWith("file ", StringComparison.Ordinal) && IsRelative(line["file ".Length..]))
                {
                    listing.Files.Add(line["file ".Length..]);
                }
                else if (line.StartsWith("folder ", StringComparison.Ordinal) && IsRelative(line["folder ".Length..]))
                {
                    listing.Folders.Add(line["folder ".Length..]);
                }
                else if (Hashed(line, "pending ") is { } pending)
                {
                    Add(listing.Pending, pending);
                }
                else if (Hashed(line, "stale ") is { } stale)
                {
                    Add(listing.Stale, stale);
                }
                else
                {
                    return null;
                }
            }

            return (format, language, listing);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    // The hash and path of a line of the kind, or null.
    private static (string Hash, string Path)? Hashed(string line, string kind)
    {
        if (!line.StartsWith(kind, StringComparison.Ordinal) || line.Length <= kind.Length + 65 || line[kind.Length + 64] != ' ')
            return null;
        var hash = line[kind.Length..(kind.Length + 64)];
        var path = line[(kind.Length + 65)..];
        return hash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f') && IsRelative(path) ? (hash, path) : null;
    }

    private static void Add(Dictionary<string, HashSet<string>> hashed, (string Hash, string Path) entry)
    {
        if (!hashed.TryGetValue(entry.Path, out var hashes))
            hashed.Add(entry.Path, hashes = new HashSet<string>(StringComparer.Ordinal));
        hashes.Add(entry.Hash);
    }

    // Whether a listed path is a relative path of parts set apart by /, none of them empty, . or .., and none with a
    // character no planned path has between parts.
    private static bool IsRelative(string path) =>
        path.Split('/').All(part => part.Length > 0 && part is not ("." or "..") && part.IndexOfAny(['\\', ':', '\0']) < 0);

    // The marker: its format, the tool, the language, and each entry once, in ordinal order of the path, then file,
    // folder, pending, stale, and entries of one kind by their hash; one line each, every line ending in a line feed.
    private static byte[] MarkerBytes(string language, IEnumerable<MarkerEntry> entries)
    {
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"oahu-generated {Format}\n")
            .Append(CultureInfo.InvariantCulture, $"tool {Tool}\n")
            .Append(CultureInfo.InvariantCulture, $"language {language}\n");
        foreach (var entry in entries.Distinct().OrderBy(entry => entry.Path, StringComparer.Ordinal).ThenBy(entry => entry.Kind)
            .ThenBy(entry => entry.Hash, StringComparer.Ordinal))
        {
            text.Append(entry.Kind switch
            {
                MarkerKind.File => $"file {entry.Path}\n",
                MarkerKind.Folder => $"folder {entry.Path}\n",
                MarkerKind.Pending => $"pending {entry.Hash} {entry.Path}\n",
                _ => $"stale {entry.Hash} {entry.Path}\n",
            });
        }

        return Utf8.GetBytes(text.ToString());
    }

    // The SHA-256 of the bytes, in lower-case hexadecimal.
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // A file's bytes. One whose length is 0 is not opened, as a FIFO, which .NET takes for a file, would block a read.
    private static byte[] ReadBytes(string path) => new FileInfo(path).Length == 0 ? [] : File.ReadAllBytes(path);

    // The warning that names what the tool leaves in the folder, as many as it names, and counts the rest.
    private static NativeDiagnostic UnexpectedWarning(string full, string language, List<Entry> unexpected)
    {
        var named = string.Join(", ", unexpected.Take(MostNamed).Select(entry => entry.Path));
        var more = unexpected.Count > MostNamed ? $", and {(unexpected.Count - MostNamed).ToString(CultureInfo.InvariantCulture)} more" : "";
        return new NativeDiagnostic(NativeRules.UnexpectedEntries, NativeSeverity.Warning,
            $"The {language} output folder {full} holds what the tool did not write, which it leaves: {named}{more}. " +
            "Move it out of the folder, as a build that takes every source file in it would compile it.", null);
    }

    // What the folder holds, sorted by what the tool may do with it, as the table of the remarks says.
    private sealed class FolderState
    {
        internal FolderState(string full, string language, List<Planned> planned, MarkerListing listing, List<Entry> entries)
        {
            ByPath = entries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
            var plannedPaths = new HashSet<string>(planned.Select(file => file.Path), StringComparer.Ordinal);

            // The tool's: a regular file at a path with a file entry, or with a pending or stale entry its bytes match.
            Ours = [.. entries.Where(entry => entry.Kind == EntryKind.File && (listing.Files.Contains(entry.Path) ||
                Matches(Native(full, entry.Path), listing.Pending.GetValueOrDefault(entry.Path), listing.Stale.GetValueOrDefault(entry.Path))))
                .Select(entry => entry.Path)];

            // Stale: the tool's that the plan does not have; a regular file at a pending path's staged name; the marker's
            // and the Git attributes' staged files.
            var staged = new HashSet<string>(listing.Pending.Keys.Select(path => path + Staged).Append(Marker + Staged).Append(GitAttributes + Staged), StringComparer.Ordinal);
            Stale = [.. entries.Where(entry => entry.Kind == EntryKind.File &&
                ((Ours.Contains(entry.Path) && !plannedPaths.Contains(entry.Path)) || staged.Contains(entry.Path)))];
            var stale = new HashSet<string>(Stale.Select(entry => entry.Path), StringComparer.Ordinal);

            // The SHA-256 of each file of the tool's to delete, for the stale entry that keeps it the tool's only by its bytes.
            StaleHashes = Ours.Where(path => !plannedPaths.Contains(path))
                .ToDictionary(path => path, path => Hash(ReadBytes(Native(full, path))), StringComparer.Ordinal);

            // The tool's to remove: a folder no planned path is in, that the marker lists or lists a path in, all it holds,
            // if anything, the tool's to delete or remove; deepest first.
            var keptFolders = new HashSet<string>(planned.SelectMany(file => Folders(file.Path)), StringComparer.Ordinal);
            var listedFolders = new HashSet<string>(
                listing.Files.Concat(listing.Pending.Keys).Concat(listing.Stale.Keys).SelectMany(Folders).Concat(listing.Folders), StringComparer.Ordinal);
            var children = entries.ToLookup(entry => entry.Path.LastIndexOf('/') is var slash and >= 0 ? entry.Path[..slash] : "", StringComparer.Ordinal);
            var emptied = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folder in entries.Where(entry => entry.Kind == EntryKind.Folder).OrderByDescending(entry => entry.Path, StringComparer.Ordinal))
            {
                if (!keptFolders.Contains(folder.Path) && listedFolders.Contains(folder.Path) &&
                    children[folder.Path].All(child => stale.Contains(child.Path) || emptied.Contains(child.Path)))
                {
                    emptied.Add(folder.Path);
                }
            }

            Emptied = [.. emptied];

            // Taken: at a planned path, or a folder on it, in any letter case, what is not going away and is not the
            // tool's file at that path or a folder of that name in its letter case.
            bool Gone(Entry entry) => stale.Contains(entry.Path) || emptied.Contains(entry.Path);
            var byFold = entries.ToLookup(entry => entry.Path, StringComparer.OrdinalIgnoreCase);
            var taken = new List<(string Path, string Message)>();
            static string What(Entry entry, string name) => entry.Kind switch
            {
                EntryKind.Link => "a link, which the tool does not write through",
                EntryKind.Folder when entry.Path != name => $"a folder whose name is {name} in other letter case",
                EntryKind.Folder => "a folder the tool did not make",
                _ => "a file the tool did not write",
            };

            foreach (var file in planned)
            {
                var blocked = Folders(file.Path).SelectMany(folder => byFold[folder].Select(entry => (Entry: entry, Name: folder)))
                    .FirstOrDefault(each => !Gone(each.Entry) && (each.Entry.Kind != EntryKind.Folder || each.Entry.Path != each.Name));
                if (blocked.Entry is null)
                {
                    blocked = byFold[file.Path].Select(entry => (Entry: entry, Name: file.Path))
                        .Concat(byFold[file.Path + Staged].Select(entry => (Entry: entry, Name: file.Path + Staged)))
                        .FirstOrDefault(each => !Gone(each.Entry) &&
                            !(each.Entry.Kind == EntryKind.File && each.Entry.Path == file.Path && Ours.Contains(file.Path)));
                }

                if (blocked.Entry is { } entry)
                {
                    taken.Add((file.Path, $"The {language} output {file.Path} in {full} cannot be written: {entry.Path} is {What(entry, blocked.Name)}. " +
                        "Move it out of the folder."));
                }
            }

            foreach (var name in new[] { GitAttributes, GitAttributes + Staged })
            {
                if (byFold[name].FirstOrDefault(entry => !Gone(entry) &&
                    !(entry.Path == GitAttributes && entry.Kind == EntryKind.File && IsOwnGitAttributes(Native(full, GitAttributes)))) is { } blocked)
                {
                    taken.Add((GitAttributes, $"The {language} output {GitAttributes} in {full} cannot be written: {blocked.Path} is {What(blocked, name)}, " +
                        $"and not the {GitAttributes} this tool writes. Move it out of the folder."));
                }
            }

            Taken = [.. taken.OrderBy(each => each.Path, StringComparer.Ordinal).ThenBy(each => each.Message, StringComparer.Ordinal)
                .Select(each => Error(NativeRules.PathTaken, each.Message))];

            // Unexpected: a file or link that is not the tool's, by the marker or by its name, and where no planned file
            // goes; one where a planned file goes is taken.
            Unexpected = [.. entries.Where(entry => entry.Kind != EntryKind.Folder && !stale.Contains(entry.Path) &&
                !(entry.Kind == EntryKind.File && (Ours.Contains(entry.Path) || entry.Path is Marker or GitAttributes)) &&
                !plannedPaths.Contains(entry.Path))];
        }

        internal Dictionary<string, Entry> ByPath { get; }

        // Each path where a regular file is the tool's.
        internal HashSet<string> Ours { get; }

        internal Dictionary<string, string> StaleHashes { get; }

        internal List<Entry> Stale { get; }

        internal List<string> Emptied { get; }

        internal List<NativeDiagnostic> Taken { get; }

        internal List<Entry> Unexpected { get; }

        // Whether the file's SHA-256 is one of the hashes; the file is read only when there are some.
        private static bool Matches(string path, HashSet<string>? pending, HashSet<string>? stale)
        {
            if (pending is null && stale is null)
                return false;
            try
            {
                var hash = Hash(ReadBytes(path));
                return (pending?.Contains(hash) ?? false) || (stale?.Contains(hash) ?? false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    // Whether the file is the Git attributes this tool writes, by its first line.
    private static bool IsOwnGitAttributes(string path)
    {
        try
        {
            if (new FileInfo(path).Length == 0)
                return false;
            using var reader = new StreamReader(path, Utf8);
            return reader.ReadLine() == GitAttributesFirstLine;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return false;
        }
    }

    // What the planned bytes at the path are to what is there: null for the same bytes in a file, or, with any line
    // breaks, for bytes that are the same once each carriage return before a line feed is taken out.
    private static FolderChangeKind? Difference(string full, string path, byte[] bytes, Dictionary<string, Entry> byPath, bool anyLineBreaks = false)
    {
        if (!byPath.TryGetValue(path, out var entry))
            return FolderChangeKind.Missing;
        if (entry.Kind != EntryKind.File)
            return FolderChangeKind.Changed;

        try
        {
            var native = Native(full, path);
            if (!anyLineBreaks && new FileInfo(native).Length != bytes.Length)
                return FolderChangeKind.Changed;
            var there = ReadBytes(native);
            if (anyLineBreaks)
                there = [.. there.Where((value, index) => value != (byte)'\r' || index + 1 >= there.Length || there[index + 1] != (byte)'\n')];
            return there.AsSpan().SequenceEqual(bytes) ? null : FolderChangeKind.Changed;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // What cannot be read is written again, and a write that fails is reported.
            return FolderChangeKind.Changed;
        }
    }

    // Deletes a file of the tool's, or a folder that is the tool's to remove; false, with a diagnostic, when it cannot.
    private static bool Delete(string full, string language, Entry entry, ImmutableArray<NativeDiagnostic>.Builder diagnostics, Action<string>? changed)
    {
        try
        {
            var path = Native(full, entry.Path);
            if (entry.Kind == EntryKind.Folder)
                Directory.Delete(path, recursive: false);
            else
                File.Delete(path);
            changed?.Invoke(entry.Path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(Error(NativeRules.FileSystemFailure, $"The {language} output {entry.Path} in {full} cannot be deleted: {exception.Message}"));
            return false;
        }
    }

    // Writes the bytes beside the path, flushes them to the disk and renames them over it. The staged file is made new,
    // never opened through what is at its name, and only a staged file this call made is deleted when it fails.
    private static bool WriteFile(string full, string path, byte[] bytes, ImmutableArray<NativeDiagnostic>.Builder diagnostics, string? language = null)
    {
        var target = Native(full, path);
        var staged = target + Staged;
        var made = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                made = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(staged, target, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (made)
            {
                try
                {
                    File.Delete(staged);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    // The next run deletes a staged file of its own as stale.
                }
            }

            diagnostics.Add(Error(NativeRules.FileSystemFailure,
                $"The {(language is null ? "" : language + " ")}output {path} in {full} cannot be written: {exception.Message}"));
            return false;
        }
    }

    // What a marker lists: the paths of file entries and of folder entries, and the hashes of each path's pending and
    // stale entries.
    private sealed record MarkerListing(
        HashSet<string> Files, HashSet<string> Folders, Dictionary<string, HashSet<string>> Pending, Dictionary<string, HashSet<string>> Stale)
    {
        internal static MarkerListing Empty => new(
            new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, HashSet<string>>(StringComparer.Ordinal), new Dictionary<string, HashSet<string>>(StringComparer.Ordinal));
    }

    // An entry of a marker: a file the tool wrote; a folder it is removing; a file it is about to write; or a file of its
    // own it is about to delete; the last two with the SHA-256 of their bytes.
    private sealed record MarkerEntry(string Path, MarkerKind Kind, string? Hash);

    private enum MarkerKind
    {
        File,
        Folder,
        Pending,
        Stale,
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

    private static IEnumerable<DirectoryInfo> Ancestors(DirectoryInfo folder)
    {
        for (var parent = folder.Parent; parent is not null; parent = parent.Parent)
            yield return parent;
    }

    // Whether two resolved paths are one, letter case ignored.
    private static bool Same(string one, string other) =>
        string.Equals(Path.TrimEndingDirectorySeparator(one), Path.TrimEndingDirectorySeparator(other), StringComparison.OrdinalIgnoreCase);

    // Whether the resolved path is the resolved folder, which is not a root, or in it, letter case ignored.
    private static bool Within(string folder, string path) =>
        Same(folder, path) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // The full path as the file system resolves it, as realpath does: part by part from the root, each part that is a
    // link replaced by what it leads to, itself resolved, and a ".." taken from the resolved folder before it. From the
    // first part that is not there, the rest is kept as given. Links that lead in a circle are given up after a number of
    // them, the rest kept as given.
    private static string Resolve(string path)
    {
        const int MostLinks = 40;
        var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        var current = Path.GetPathRoot(path)!;
        var rest = new LinkedList<string>(path[current.Length..].Split(separators, StringSplitOptions.RemoveEmptyEntries));
        var links = 0;
        while (rest.First is { } first)
        {
            var name = first.Value;
            rest.RemoveFirst();
            if (name == ".")
                continue;
            if (name == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Join(current, name);
            string? target;
            try
            {
                target = links < MostLinks ? new FileInfo(next).LinkTarget : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                target = null;
            }

            if (target is null)
            {
                if (!Path.Exists(next))
                    return Path.Join([next, .. rest]);
                current = next;
                continue;
            }

            links++;
            // A Windows junction names its target with the \\?\ prefix, which the rest of the path is not given with.
            if (target.StartsWith(@"\\?\", StringComparison.Ordinal) && !target.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
                target = target[4..];
            // A target that is not fully qualified is from the link's folder, or, starting at a separator, from its root.
            if (Path.IsPathFullyQualified(target))
            {
                current = Path.GetPathRoot(target)!;
                target = target[current.Length..];
            }
            else if (Path.IsPathRooted(target))
            {
                current = Path.GetPathRoot(current)!;
            }

            foreach (var part in target.Split(separators, StringSplitOptions.RemoveEmptyEntries).Reverse())
                rest.AddFirst(part);
        }

        return current;
    }


    private static FolderResult Refused(ImmutableArray<NativeDiagnostic>.Builder diagnostics, string message)
    {
        diagnostics.Add(Error(NativeRules.FolderRefused, message));
        return Result(diagnostics, []);
    }

    private static FolderResult Result(ImmutableArray<NativeDiagnostic>.Builder diagnostics, List<FolderChange> changes) =>
        new(diagnostics.ToImmutable(), changes.OrderBy(change => change.Path, StringComparer.Ordinal).ThenBy(change => change.Kind).ToImmutableArray());

    private static NativeDiagnostic Error(string id, string message) => new(id, NativeSeverity.Error, message, null);

    private sealed record Planned(string Path, byte[] Bytes, string Hash);

    private sealed record Entry(string Path, EntryKind Kind, bool IsFolder);

    private enum EntryKind
    {
        File,
        Folder,
        Link,
    }
}
