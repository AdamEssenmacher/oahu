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
}

/// <summary>
/// A difference between an owned folder and its plan, by the path relative to the folder, its parts set apart by
/// <c>/</c>. When checking, it is what is not current; when writing, what was made current.
/// </summary>
internal sealed record FolderChange(FolderChangeKind Kind, string Path);

/// <summary>What writing or checking an owned folder found: the diagnostics, and the changes, in ordinal order of their paths.</summary>
internal sealed record FolderResult(EquatableArray<NativeDiagnostic> Diagnostics, EquatableArray<FolderChange> Changes)
{
    /// <summary>
    /// For a rehearsal: whether the write would refuse, and change nothing, or write none of the planned files, as when
    /// it cannot tell whether the Git attributes are its own. False for a write and a check.
    /// </summary>
    internal bool Refused { get; init; }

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
/// planned path is in it, the marker lists it as a <c>folder</c> or it holds, or held, a file the tool wrote, by a
/// <c>file</c> or <c>stale</c> entry in it or a <c>pending</c> one whose bytes match, and all it holds, if anything, is
/// the tool's to delete or remove: so a folder a stopped run had emptied is removed by the next, as the first marker of
/// that run listed it. A <c>pending</c> entry alone is a file not yet written, and makes no folder the tool's: an empty
/// folder carries no bytes to tell whose it is, so one the tool made for a file it never wrote is left, as is one
/// someone else made. Leaving it is cheap: it holds nothing, a check finds no difference in it, Git does not track an
/// empty folder, and the next run that plans a file in it uses it. Whether a folder is the tool's to remove is not
/// whether it stands in a planned path's way, and the tool never destroys what it cannot restore: a folder, even an
/// empty one, carries its own permissions and attributes. A folder is clear when it is empty once the tool's to delete
/// in it are deleted, but for clear folders, whoever made it. A clear folder whose name a planned folder has in other
/// letter case, where no folder of the planned spelling is, is re-spelled by renaming it, with what is in it: first to
/// the planned folder's staged name, then to the planned spelling, the same on every file system, so the folder itself
/// is kept; never removed and made again. A clear folder at that staged name, where no folder of the planned spelling
/// is, is one a stopped run was re-spelling, and is renamed on. Where a folder of the planned spelling is beside it,
/// as on a file system that tells letter case apart, the folder is not in the way, and is left. A folder at a path
/// planned as a file has to be removed, which loses its permissions: it is, only when it is the tool's to remove;
/// a clear one that is not is taken, with a message to remove it, as the tool cannot tell one a stopped run made from
/// one someone else made. Re-spelling a folder does not make it the tool's: it gets no <c>folder</c> entry. A name that
/// ends in <see cref="Staged"/>, in any letter case, is the tool's namespace: no planned path has one, as
/// <see cref="OutputPath"/> refuses it, and what has one is known by its name alone, with no record: a regular file at
/// the staged name of a <c>pending</c> path, of the marker or of the Git attributes is deleted; a clear folder at the
/// staged name of a planned folder that is wanted and not there is renamed on to it, which loses nothing, as the folder
/// and all it holds are kept under the name the plan needs; anything else with such a name is left, and named as
/// unexpected if it is a file or link. Nothing else is the tool's: not a link, not a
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
/// <item><term>regular file; pending or stale and does not match, or nothing; not planned</term><description>left, and named in a warning, <see cref="NativeRules.UnexpectedEntries"/> / the same warning, and no difference</description></item>
/// <item><term>regular file at a pending path's staged name; any; any</term><description>deleted, as the marker's pending entry says the tool made it / Stale</description></item>
/// <item><term>folder, in any letter case, the tool's to remove; any; planned as a file</term><description>removed and the file written / Changed, or Missing when in other letter case</description></item>
/// <item><term>folder, in any letter case, clear and not the tool's to remove; any; planned as a file</term><description>refused, PathTaken, with a message to remove the folder, as removing it would lose its permissions / the same error</description></item>
/// <item><term>folder, in any letter case, not clear and not the tool's to remove; any; planned as a file</term><description>refused, PathTaken / the same error</description></item>
/// <item><term>folder; any; planned folder of a file, in its letter case</term><description>kept, and what in it is the tool's to delete deleted / what is in it, as for each path</description></item>
/// <item><term>folder in other letter case, clear: empty, or holding only the tool's staged files or files of the tool's to delete, and clear folders; any, the tool's or not; planned folder of a file, with no folder of its spelling</term><description>re-spelled: what in it is the tool's to delete deleted, then renamed, by the planned folder's staged name, to the planned spelling, keeping its permissions and the clear folders in it, with no folder entry / Missing for each planned file in it, and Stale for what is in it</description></item>
/// <item><term>clear folder at a planned folder's staged name; any; planned folder of a file, with no folder of its spelling</term><description>renamed on to the planned spelling, never deleted, as a run that stopped between the renames left it, by its name alone / Missing for each planned file in it</description></item>
/// <item><term>folder at a planned folder's staged name, not clear: holding a file not the tool's to delete; any; any</term><description>left, and what in it is not the tool's named in a warning; the planned folder made beside it / the same warning, for what is in it</description></item>
/// <item><term>clear folder at a staged name whose planned folder is there, or that no planned folder has; any; any</term><description>left / nothing of its own, and current when empty</description></item>
/// <item><term>folder at a planned file's staged name; any; planned file</term><description>refused, PathTaken, unless the tool's to remove / the same error</description></item>
/// <item><term>folder in other letter case beside a folder of the planned spelling, as on a file system that tells letter case apart; any; planned folder of a file</term><description>not in the way: left, or removed when the tool's to remove / nothing of its own</description></item>
/// <item><term>folder in other letter case, not clear: holding something not the tool's to delete, or a folder that cannot be listed; any; planned folder of a file</term><description>refused, PathTaken / the same error</description></item>
/// <item><term>folder; folder, or a file, stale or matching pending entry in it; not planned</term><description>removed when all it holds is the tool's to delete or remove; else left, and what is in it is named / nothing of its own</description></item>
/// <item><term>folder; only pending entries in it whose bytes are not there; not planned</term><description>left, as an empty folder carries nothing to tell whose it is, the tool's staged files in it deleted / nothing, and current when empty</description></item>
/// <item><term>folder; nothing in it; not planned</term><description>left, and what is in it is named / nothing of its own, and current when empty</description></item>
/// <item><term>no folder; any; planned folder of a file</term><description>made, as the file is written / Missing, for the file</description></item>
/// <item><term>no folder; any; not planned</term><description>nothing; a folder entry for it is dropped / nothing</description></item>
/// <item><term>link; any; planned, or a planned folder</term><description>refused, PathTaken / the same error</description></item>
/// <item><term>link; any; not planned</term><description>left, and named in a warning / the same warning, and no difference</description></item>
/// <item><term>the marker, the Git attributes or their staged names</term><description>the tool's by name: the Git attributes only when their first line is the tool's, else refused, PathTaken</description></item>
/// <item><term>regular file; pending or stale, and cannot tell; any</term><description>left, its entries kept, and nothing written over it: <see cref="NativeRules.FileSystemFailure"/> / the same error</description></item>
/// <item><term>regular file that cannot be read; file; planned</term><description>written over, by a rename, which needs no read, as the marker says the tool wrote it; until the rename the first marker keeps its file entry beside the pending one, and the old file is still there and still the tool's, so a run that stops loses nothing / FileSystemFailure, and not current</description></item>
/// <item><term>regular file that cannot be read; file; not planned</term><description>left, its file entry kept, as it cannot be deleted without a stale entry of its bytes: FileSystemFailure, and deleted by the first run that can read it / the same error</description></item>
/// <item><term>folder that cannot be listed; any; any</term><description>nothing in it deleted or written, every entry in it kept: FileSystemFailure / the same error</description></item>
/// <item><term>the Git attributes, cannot be read</term><description>left, and no planned file written: FileSystemFailure / the same error</description></item>
/// <item><term>the marker, cannot be read</term><description>nothing touched: FileSystemFailure / the same error</description></item>
/// </list>
/// Reading a file to hash it, or a folder to list it, gives one of three: it matches, it does not, or the tool cannot
/// tell, as the file or folder cannot be read. Cannot tell never deletes, never drops an entry from the marker, never
/// takes a file as the tool's and never writes over it or in it; it is always a FileSystemFailure naming the path, and
/// the run goes on with the rest, as it does when a delete fails.
/// Two names that read as one path are one entry: on Linux, .NET reads a name that is not valid UTF-8 with U+FFFD in
/// place of what it cannot read.
/// A planned path is looked for in any letter case, as it is one path on a file system that ignores case: a file or
/// folder there in other letter case is taken unless it is going away or re-spelled, on every file system, but for a
/// folder beside one of the planned spelling. Where the scan has nothing in any letter case at a planned path, a folder
/// on it, its staged name, the Git attributes or their staged name, the file system is asked for that exact path, as it
/// may hold a name spelled another way as the same one: anything there is taken. So is anything there at the marker's
/// staged name, when the marker is to be written. The only cells that delete or write over are those the marker on disk
/// justifies, and a write puts nothing at a path through a link.
/// </para>
/// <para>
/// <b>Writing</b> keeps this, whenever a run stops, by a crash, a failure or cancellation: no path is deleted or written
/// over unless the marker on disk says the tool wrote what is there, by <c>file</c> or by a matching <c>pending</c>; and
/// every file the tool has written is in the marker on disk so, from before it is written until it is deleted. So the
/// next run misses none of the tool's files and takes no one else's. Nor does the marker on disk ever hold a
/// <c>file</c> entry for a path the tool is about to delete or has deleted: a file to delete is listed by its bytes, and
/// one whose bytes cannot be read is not deleted. In order:
/// <list type="number">
/// <item><description>A staged marker left by a stopped run is deleted; it is the tool's by name.</description></item>
/// <item><description>The marker is written with, for each file that is the tool's, by a <c>file</c> entry or a
/// matching one: <c>file</c> when it is planned, and <c>stale</c> with the SHA-256 of its bytes when it is to be
/// deleted; each other <c>pending</c> entry it had; <c>folder</c> for each folder the tool's to remove; and
/// <c>pending</c> with its SHA-256 for each planned file to write. An entry with no file of the tool's at its path is
/// dropped, and a deleted file is the tool's only by its bytes, so a file someone puts at either path later is not the
/// tool's. If the marker cannot be written, nothing else is done.</description></item>
/// <item><description>Each stale file is deleted, deepest first; then each folder that is the tool's to remove, deepest
/// first; then each folder re-spelled, parents first, by its two renames, unless something in it could not be
/// deleted. No <c>file</c> entry names anything in a re-spelled folder then, so a stop between the renames leaves the
/// marker true.</description></item>
/// <item><description>The Git attributes are written, and if they cannot be, no planned file is, as Git could change its
/// line breaks.</description></item>
/// <item><description>Each planned file whose bytes differ is written: beside its target, staged as a new file, flushed
/// to the disk, and renamed over the target, so a file is always its old bytes or its new ones.</description></item>
/// <item><description>The marker is written with <c>file</c> for each planned file written or current, and keeps, for
/// what failed, the first marker's entries that still say what is the tool's: a stale file not deleted, a folder not
/// removed, a planned file not written, and its staged name.</description></item>
/// </list>
/// A file, the marker included, whose bytes are the same is not written, and keeps its time; so is a marker that
/// differs only in ending its lines with a carriage return and a line feed. A file, the marker included, that was missing
/// is moved to its path only if nothing is there when the move starts, so what has come there since the scan fails the
/// write. Windows refuses in the rename itself; on macOS and Linux, .NET looks first and then renames, which replaces
/// what comes between the two. A write names the marker changed only when the marker on disk is the plan's. A failure to
/// write or delete is <see cref="NativeRules.FileSystemFailure"/>, and the rest is still done, the first marker and the
/// Git attributes excepted.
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
/// every link followed, a part not there yet kept as given, and letter case is ignored. A folder, or an input assembly,
/// whose path goes through a link the walk cannot follow, one whose target cannot be read or one past the most links
/// a walk follows, cannot be compared, and the folder is refused; a link that leads to no folder is refused for that
/// alone. An owned folder around it is looked for along the path as given and as resolved. The rails are a courtesy, and best effort: they compare paths,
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
/// planned files, the Git attributes and the marker of the plan, with only <c>file</c> entries. A check answers whether
/// a write would write, delete or re-spell anything: so what the tool did not write, which a write leaves, is no
/// difference, and a check names it in the warning a write gives, <see cref="NativeRules.UnexpectedEntries"/>. After a
/// write with no error, a check of the same plan finds the folder current. An empty folder is no difference, and neither
/// is a marker that ends its lines with a carriage return and a line feed.
/// </para>
/// <para>
/// <b>Rehearsing</b> a write runs the write's own steps up to its first change on the disk, and stops there: it refuses
/// exactly what the write refuses before it changes anything, and reports what the write would report by then. Before
/// that first change, the write looks at every path it will make, write by its staged name, or rename through, and
/// refuses, changing nothing, when what is on the disk would make that step fail whatever the disk does; so no step
/// fails after another has deleted or renamed. Each step, and what makes it fail:
/// <list type="table">
/// <listheader><term>Step, in order</term><description>Fails for certain when / what the write does first</description></listheader>
/// <item><term>The folder made, with each folder above it not there</term><description>a folder above it is a file, or a link that leads to no folder / refused, <see cref="NativeRules.FolderRefused"/></description></item>
/// <item><term>A staged marker left by a stopped run deleted</term><description>never: it is a regular file, the tool's by its name; anything else there is the next row's</description></item>
/// <item><term>The first marker, and the last, each made new at its staged name and renamed over it, when it differs</term><description>a folder or a link at the staged name, or anything there in other letter case or that the file system has there under another spelling / refused, <see cref="NativeRules.PathTaken"/>; when the marker needs no writing, nothing is in its way</description></item>
/// <item><term>Each stale file deleted, then each folder the tool's to remove</term><description>never by what is on the disk: what is in a folder to remove is the tool's to delete, by the scan</description></item>
/// <item><term>Each folder re-spelled, renamed to its planned folder's staged name and then to the planned spelling</term><description>anything at that staged name, in any letter case, that is not going away / refused, PathTaken; a folder of the planned spelling there already is no rename at all</description></item>
/// <item><term>The Git attributes, at their staged name</term><description>anything at the Git attributes or their staged name that is not the tool's / refused, PathTaken</description></item>
/// <item><term>Each planned file's folders made, and the file made new at its staged name and renamed over it</term><description>a file or link at one of its folders, or anything the file system has at one under another spelling, anything at its staged name that is not going away, or anything at its path that is not the tool's / refused, PathTaken</description></item>
/// </list>
/// A step can still fail by what no look can tell before it is tried: a folder or file the user may not change, as
/// permissions, an access list, a read-only mount or a locked file decide; a full disk; and another process. Those are
/// <see cref="NativeRules.FileSystemFailure"/> as they happen, and the next run repairs what was done. A rehearsal also
/// reports what the write reports for a path it cannot tell of, and refuses when it cannot tell whether the Git
/// attributes are its own, as the write then writes no planned file. It differs from a check in one thing more: a planned
/// file of the tool's that cannot be read is an error to a check, which cannot tell whether it is current, and none to a
/// write, which renames a new file over it.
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

    /// <summary>Tells whether a write of the plan would change anything in the folder, and changes nothing.</summary>
    /// <inheritdoc cref="Write(string, string, IEnumerable{OutputFile}, IEnumerable{string}, CancellationToken)" />
    internal static FolderResult Check(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, CancellationToken cancellationToken = default) =>
        Run(folder, language, files, inputs, write: false, cancellationToken, changed: null);

    /// <summary>
    /// Runs a write up to its first change on the disk, and changes nothing: <see cref="FolderResult.Refused"/> says
    /// whether the write would refuse, and the diagnostics are those the write gives by then, as the remarks of
    /// <see cref="OwnedFolder"/> say.
    /// </summary>
    /// <inheritdoc cref="Write(string, string, IEnumerable{OutputFile}, IEnumerable{string}, CancellationToken)" />
    internal static FolderResult Rehearse(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, CancellationToken cancellationToken = default) =>
        Run(folder, language, files, inputs, write: true, cancellationToken, changed: null, rehearse: true);

    private static FolderResult Run(
        string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs, bool write, CancellationToken cancellationToken,
        Action<string>? changed, bool rehearse = false)
    {
        // What a write returns before it changes anything, a rehearsal returns as refused.
        FolderResult Stop(FolderResult result) => rehearse ? result with { Refused = true } : result;

        if (language.Length == 0 || language.Any(c => !char.IsAsciiLetterLower(c)))
            throw new ArgumentException("A language is named in ASCII lower-case letters.", nameof(language));

        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();
        var planned = Plan(language, files, diagnostics);
        if (diagnostics.Count > 0)
            return Stop(Result(diagnostics, []));

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            return Stop(Refused(diagnostics, $"The output folder {folder} is not a path: {exception.Message}"));
        }

        if (Rail(full, Resolve(full), inputs) is { } rail)
            return Stop(Refused(diagnostics, rail));

        List<Entry> entries;
        var unlisted = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            entries = Directory.Exists(full) ? Scan(full, unlisted, cancellationToken) : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            diagnostics.Add(Error(NativeRules.FileSystemFailure, $"The output folder {full} cannot be read: {exception.Message}"));
            return Stop(Result(diagnostics, []));
        }

        var (refusal, listing, refusalId) = Ownership(full, language, entries);
        if (refusal is not null)
        {
            diagnostics.Add(Error(refusalId ?? NativeRules.FolderRefused, refusal));
            return Stop(Result(diagnostics, []));
        }

        var state = new FolderState(full, language, planned, listing!, entries, unlisted);
        if (state.Taken.Count > 0)
        {
            diagnostics.AddRange(state.Taken);
            return Stop(Result(diagnostics, []));
        }

        // Each path the tool cannot tell of is an error, and the run goes on with the rest.
        diagnostics.AddRange(state.Unreadable.OrderBy(each => each.Path, StringComparer.Ordinal).Select(each => Error(NativeRules.FileSystemFailure, each.Message)));

        // A planned file the tool cannot tell of is not compared or written; one that is the tool's and cannot be read
        // is written over, by a rename, which needs no read, and a check cannot tell whether it is current.
        var finalMarker = MarkerBytes(language, planned.Select(file => new MarkerEntry(file.Path, MarkerKind.File, null)));
        var markerChange = Difference(full, Marker, finalMarker, state.ByPath, anyLineBreaks: true);
        var attributesChange = state.Unknown.ContainsKey(GitAttributes) ? null : Difference(full, GitAttributes, GitAttributesBytes, state.ByPath);
        var known = planned.Where(file => !state.IsUnknown(file.Path)).ToList();
        var fileChanges = new List<(Planned File, FolderChangeKind? Change)>();
        foreach (var file in known)
        {
            var (change, failure) = Compare(full, file.Path, file.Bytes, state.ByPath, anyLineBreaks: false);
            fileChanges.Add((file, change));
            if (failure is not null && !write)
            {
                diagnostics.Add(Error(NativeRules.FileSystemFailure,
                    $"The {language} output {file.Path} in {full} cannot be read, so the check cannot tell whether it is current: {failure}"));
            }
        }

        // The first marker, as the remarks say; what the tool cannot tell of keeps every entry it had.
        var first = new List<MarkerEntry>();
        first.AddRange(state.Ours.Select(path => state.StaleHashes.TryGetValue(path, out var hash)
            ? new MarkerEntry(path, MarkerKind.Stale, hash)
            : new MarkerEntry(path, MarkerKind.File, null)));
        foreach (var (path, hashes) in listing!.Pending.Where(each => !state.Ours.Contains(each.Key)))
            first.AddRange(hashes.Select(hash => new MarkerEntry(path, MarkerKind.Pending, hash)));
        first.AddRange(listing.Entries().Where(entry => state.IsUnknown(entry.Path)));
        first.AddRange(state.Emptied.Select(path => new MarkerEntry(path, MarkerKind.Folder, null)));
        foreach (var (file, change) in fileChanges)
            first.Add(change is null ? new MarkerEntry(file.Path, MarkerKind.File, null) : new MarkerEntry(file.Path, MarkerKind.Pending, file.Hash));
        var claimed = MarkerBytes(language, first);
        if (claimed.Length > MostMarkerBytes)
        {
            return Stop(Refused(diagnostics, $"The {language} output folder {full} would need a {Marker} of " +
                $"{claimed.Length.ToString(CultureInfo.InvariantCulture)} bytes to list {first.Count.ToString(CultureInfo.InvariantCulture)} " +
                $"entries, and the most the tool writes is {MostMarkerBytes.ToString(CultureInfo.InvariantCulture)}. Plan fewer files in one folder."));
        }

        // The marker is made new at its staged name, first when the first marker differs from the one on the disk and
        // then when the last differs from the first, as it does when no step fails: anything at that name but a regular
        // file, which the tool deletes as its own by the name, fails that, whatever the disk does.
        var expectedLast = MarkerBytes(language, known.Select(file => new MarkerEntry(file.Path, MarkerKind.File, null)).Concat(first.Where(entry => state.IsUnknown(entry.Path))));
        var markerStaged = Difference(full, Marker, claimed, state.ByPath, anyLineBreaks: true) is not null || !expectedLast.AsSpan().SequenceEqual(claimed);
        if (markerStaged &&
            state.ByPath.Values.FirstOrDefault(entry => string.Equals(entry.Path, Marker + Staged, StringComparison.OrdinalIgnoreCase) &&
                !(entry.Path == Marker + Staged && entry.Kind == EntryKind.File)) is { } inTheWay)
        {
            diagnostics.Add(Error(NativeRules.PathTaken,
                $"The {language} output folder {full} cannot have its {Marker} written: {inTheWay.Path}, the name it is written by, is " +
                $"{(inTheWay.Kind == EntryKind.Link ? "a link" : inTheWay.Kind == EntryKind.Folder ? "a folder" : "a file")} the tool did not make. Move it out of the folder."));
            return Stop(Result(diagnostics, []));
        }

        // So does what the file system holds at that name under another spelling.
        if (markerStaged && state.MarkerStagedElsewhere)
        {
            diagnostics.Add(Error(NativeRules.PathTaken,
                $"The {language} output folder {full} cannot have its {Marker} written: the file system has something at {Marker + Staged}, the name it is " +
                "written by, under another spelling, that the tool did not make. Move it out of the folder."));
            return Stop(Result(diagnostics, []));
        }

        // What is not the tool's, a write leaves and names in a warning; a check names it so too, and it is no difference.
        if (state.Unexpected.Count > 0)
            diagnostics.Add(UnexpectedWarning(full, language, state.Unexpected));

        var changes = new List<FolderChange>();
        if (!write || rehearse)
        {
            changes.AddRange(fileChanges.Where(each => each.Change is not null).Select(each => new FolderChange(each.Change!.Value, each.File.Path)));
            if (markerChange is { } kind)
                changes.Add(new FolderChange(kind, Marker));
            if (attributesChange is { } attributesKind)
                changes.Add(new FolderChange(attributesKind, GitAttributes));
            changes.AddRange(state.Stale.Select(entry => new FolderChange(FolderChangeKind.Stale, entry.Path)));

            // A rehearsal stops where the write's first change would be. A write writes no planned file when it cannot
            // tell whether the Git attributes are its own: refused, to a rehearsal.
            return Result(diagnostics, changes) with { Refused = rehearse && state.Unknown.ContainsKey(GitAttributes) };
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

        // 1. A staged marker left by a run that stopped is the tool's by name, and goes first, as a file is staged new.
        if (state.ByPath.TryGetValue(Marker + Staged, out var stagedMarker) && stagedMarker.Kind == EntryKind.File && !Delete(full, language, stagedMarker, diagnostics, changed))
            return Result(diagnostics, changes);

        // 2. The first marker, before anything else changes.
        if (Difference(full, Marker, claimed, state.ByPath, anyLineBreaks: true) is { } firstKind)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WriteFile(full, Marker, claimed, firstKind == FolderChangeKind.Missing, diagnostics))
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

        // Each folder re-spelled, by renames, never by removing it and making it again, which would lose its permissions.
        foreach (var (from, to, byStaged) in state.Renames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (failed.Any(path => path.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase)) ||
                !Rename(full, language, from, to, byStaged, diagnostics, changed, cancellationToken))
            {
                failed.Add(to);
            }
        }

        // 4. Without its Git attributes a folder's files can be checked out with other line breaks than they were
        // written with, and no later check finds them current: no planned file is written without them, nor when the
        // tool cannot tell whether those there are its own.
        if (state.Unknown.ContainsKey(GitAttributes))
            return Result(diagnostics, changes);
        if (attributesChange is { } written)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WriteFile(full, GitAttributes, GitAttributesBytes, written == FolderChangeKind.Missing, diagnostics))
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
                    $"The {language} output {file.Path} in {full} is not written: {blocked}, in its way, could not be deleted or renamed."));
                continue;
            }

            if (WriteFile(full, file.Path, file.Bytes, kind == FolderChangeKind.Missing, diagnostics, language))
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
        var last = known.Where(file => !notWritten.Contains(file.Path)).Select(file => new MarkerEntry(file.Path, MarkerKind.File, null))
            .Concat(first.Where(entry => notWritten.Contains(entry.Path) || (!plannedPaths.Contains(entry.Path) && failed.Contains(entry.Path)) ||
                (entry.Kind == MarkerKind.Pending && failed.Contains(entry.Path + Staged)) || state.IsUnknown(entry.Path)))
            .ToList();
        var lastBytes = MarkerBytes(language, last);
        var markerIsLast = true;
        if (!lastBytes.AsSpan().SequenceEqual(claimed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            markerIsLast = WriteFile(full, Marker, lastBytes, missing: false, diagnostics);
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

        var clashes = OutputPath.Clashes(planned.Select(file => file.Path).ToList()).ToDictionary(clash => clash.At, clash => clash.Problem);
        foreach (var (at, problem) in clashes)
            found.Add((planned[at].Path, Error(EmitRules.PathCollision, $"[{language}] {problem}.")));
        var kept = planned.Where((_, at) => !clashes.ContainsKey(at)).ToList();

        diagnostics.AddRange(found
            .OrderBy(each => each.Path, StringComparer.Ordinal)
            .ThenBy(each => each.Diagnostic.Message, StringComparer.Ordinal)
            .Select(each => each.Diagnostic));
        return kept;
    }

    // The reason the tool refuses the folder before looking into it, or null. The folder is given as the run names it
    // and as the file system resolves it, and each "is it, or is it in it" is told of resolved paths. Each link is read
    // as ReadLink reads it, the walk's own reading. In order: the root of a file system; the folder itself a link, one
    // whose target cannot be read refused for that, both with a folder of its own for advice; a file; the nearest folder
    // above it that is there, when it is not, a file, a link that leads to no folder, or a link whose target cannot be
    // read; a link the walk could not follow on the folder's path, as nothing about it can be told; an owned folder
    // around it; an input assembly in it, or one whose path goes through a link the walk could not follow; .git.
    private static string? Rail(string full, Resolution resolution, IEnumerable<string> inputs)
    {
        var resolved = resolution.Path;
        var root = Path.GetPathRoot(resolved);
        if (root is not null && Same(Path.TrimEndingDirectorySeparator(root), resolved))
            return $"The output folder {full} is the root of a file system, which the tool would own whole. Give the output a folder of its own.";

        var folderState = ReadLink(full).State;
        if (folderState == LinkState.Unreadable)
            return $"The output folder {full} is a link whose target the tool cannot read. Give the output a folder of its own.";
        if (folderState == LinkState.Link)
            return $"The output folder {full} is a link, which the tool does not follow. Give the output a folder of its own.";
        if (File.Exists(full))
            return $"The output folder {full} is a file. Give the output a folder of its own.";

        // The folders above it that are not there are made with it: one above them that is a file, or a link that leads to
        // no folder, fails that, whatever the disk does. A link is looked at before Directory.Exists, which on Windows is
        // true for a link made as a folder's even when it leads nowhere, as it reads the link and not where it leads; and
        // where it leads is asked of the file system, by listing through it, as the folders are made through it.
        for (var above = Directory.Exists(full) ? null : Path.GetDirectoryName(full); above is not null; above = Path.GetDirectoryName(above))
        {
            var state = ReadLink(above).State;
            if (state == LinkState.Unreadable)
                return CannotBeChecked(full, above, UnfollowedCause.TargetUnreadable);
            var link = state == LinkState.Link;
            if (link ? !LeadsToFolder(above) : !Directory.Exists(above) && File.Exists(above))
            {
                return $"The output folder {full} cannot be made: {above} is {(link ? "a link that leads to no folder" : "a file")}, " +
                    "not a folder. Give the output a folder of its own.";
            }

            if (link || Directory.Exists(above))
                break;
        }

        if (resolution.Unfollowed is { } through)
            return CannotBeChecked(full, through, resolution.Cause);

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
            var folder = Path.GetDirectoryName(path) is { } parent ? Resolve(parent) : null;
            var itself = Resolve(path);
            if (new[] { folder, itself }.FirstOrDefault(each => each?.Unfollowed is not null) is { } unfollowed)
            {
                return $"The output folder {full} cannot be checked against the input assembly {path}: " +
                    $"{Unfollowable(unfollowed.Unfollowed!, unfollowed.Cause)}. " +
                    "Name the input assembly by a path without that link.";
            }

            var entry = folder is not null ? Path.Join(folder.Path, Path.GetFileName(path)) : path;
            if (Within(resolved, entry) || Within(resolved, itself.Path))
                return $"The output folder {full} holds the input assembly {path}. Give the output a folder of its own.";
        }

        if (Directory.Exists(Path.Combine(full, ".git")) || File.Exists(Path.Combine(full, ".git")))
            return $"The output folder {full} holds .git, the root of a repository. Give the output a folder of its own.";

        return null;
    }

    // The refusal of a folder whose path goes through a link the walk cannot follow: the folder named by a path without
    // that link is one the walk can check. The folder itself a link is refused before this, its target read or not, as
    // one the tool does not follow, with a folder of its own for advice; so the link here, past the most links or with a
    // target the tool cannot read, is always one above the folder or one the walk reaches through it.
    private static string CannotBeChecked(string full, string link, UnfollowedCause cause) =>
        $"The output folder {full} cannot be checked: {Unfollowable(link, cause)}. Name the folder by a path without that link.";

    // Why the walk could not follow a link, as a message says it.
    private static string Unfollowable(string link, UnfollowedCause cause) => cause switch
    {
        UnfollowedCause.PastMostLinks => $"{link} is a link past the {MostLinks} links the tool follows in one path",
        UnfollowedCause.TargetUnreadable => $"{link} is a link whose target the tool cannot read",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "A cause the tool does not name."),
    };

    // Whether the link leads, as the file system follows it, to a folder that is there: the folder is listed through the
    // link, which every system follows as it follows it to make a folder in it, a ".." in a target included, which a
    // path worked out from the target's text would take wrongly. One that cannot be listed for want of permission is
    // not known to lead nowhere, and is not refused: making the folder in it fails as it happens, or succeeds. Any other
    // failure to list it, as none there, a file there, or links in a circle, is a link that leads to no folder.
    private static bool LeadsToFolder(string link)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(link).GetEnumerator();
            _ = entries.MoveNext();
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // The reason the tool refuses the folder for what it holds, or null and what its marker lists: nothing when it takes
    // the folder.
    private static (string? Refusal, MarkerListing? Listing, string? Id) Ownership(string full, string language, List<Entry> entries)
    {
        if (entries.FirstOrDefault(entry => entry.Path != Marker && entry.Path.EndsWith("/" + Marker, StringComparison.Ordinal)) is { } nested)
        {
            return ($"The output folder {full} holds {nested.Path}, which marks a folder in it as generated output that a run " +
                "owns: each run would take the other's files for its own. Give the output a folder of its own.", null, null);
        }

        // A folder that holds only the marker's staged file, a file at its top, is one a run stopped in before its marker
        // was in place: it is empty.
        var marker = entries.FirstOrDefault(entry => entry.Path == Marker);
        if (marker is null)
        {
            return entries.All(entry => entry.Path == Marker + Staged && entry.Kind == EntryKind.File)
                ? (null, MarkerListing.Empty, null)
                : ($"The output folder {full} holds files, and no {Marker} file that says this tool owns it. The tool writes only " +
                    "to a folder it owns: give the output a new or empty folder, or empty this one.", null, null);
        }

        (string Format, string? Language, MarkerListing? Listing)? read;
        try
        {
            read = marker.Kind == EntryKind.File ? ReadMarker(Path.Combine(full, Marker)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ($"The output folder {full} has a {Marker} that cannot be read, so the tool cannot tell what in the folder is its " +
                $"own: {exception.Message} Nothing in it is touched.", null, NativeRules.FileSystemFailure);
        }

        if (read is { Format: "1" })
        {
            return ($"The output folder {full} has a {Marker} of format 1, which an earlier build of this tool wrote, and which " +
                "does not list every file the tool wrote, so the tool cannot tell its files from others. Empty the folder, and " +
                "the tool takes it.", null, null);
        }

        if (read is not { Format: var format, Language: { } owner, Listing: { } listing } || format != Format.ToString(CultureInfo.InvariantCulture))
        {
            return ($"The output folder {full} has a {Marker} that this tool did not write, or wrote in a format other than " +
                $"{Format.ToString(CultureInfo.InvariantCulture)}. Give the output a new or empty folder, or empty this one.", null, null);
        }

        if (owner != language)
        {
            return ($"The output folder {full} holds the {owner} output, as its {Marker} file says, and not the {language} output. " +
                $"Give the {language} output a folder of its own.", null, null);
        }

        return (null, listing, null);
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
        catch (DecoderFallbackException)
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
        internal FolderState(
            string full, string language, List<Planned> planned, MarkerListing listing, List<Entry> entries, Dictionary<string, string> unlisted)
        {
            ByPath = entries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
            var plannedPaths = new HashSet<string>(planned.Select(file => file.Path), StringComparer.Ordinal);

            // Cannot tell: a folder that cannot be listed, and what is in it; a file whose bytes a hash must be read from
            // and cannot be. Each is named, and nothing at or in it is deleted, written, or taken as the tool's.
            Unknown = new Dictionary<string, string>(unlisted, StringComparer.Ordinal);
            foreach (var (path, message) in unlisted)
            {
                Unreadable.Add((path, $"The {language} output folder {path} in {full} cannot be listed, so the tool cannot tell what in it " +
                    $"is its own: {message} Nothing in it is deleted, and nothing is written in it."));
            }

            // The tool's: a regular file at a path with a file entry, or with a pending or stale entry its bytes match.
            Ours = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries.Where(entry => entry.Kind == EntryKind.File))
            {
                if (listing.Files.Contains(entry.Path))
                {
                    Ours.Add(entry.Path);
                    continue;
                }

                var (matches, failure) = Matches(Native(full, entry.Path), listing.Pending.GetValueOrDefault(entry.Path), listing.Stale.GetValueOrDefault(entry.Path));
                if (matches)
                {
                    Ours.Add(entry.Path);
                }
                else if (failure is not null)
                {
                    Unknown[entry.Path] = failure;
                    Unreadable.Add((entry.Path, $"The {language} output {entry.Path} in {full} cannot be read, so the tool cannot tell whether " +
                        $"it wrote it: {failure} It is left, its entry in the {Marker} is kept, and nothing is written over it."));
                }
            }

            // The Git attributes: the tool's by their first line, or cannot tell.
            if (ByPath.TryGetValue(GitAttributes, out var attributes) && attributes.Kind == EntryKind.File)
            {
                var (own, failure) = IsOwnGitAttributes(Native(full, GitAttributes));
                OwnGitAttributes = own;
                if (failure is not null)
                {
                    Unknown[GitAttributes] = failure;
                    Unreadable.Add((GitAttributes, $"The {language} output {GitAttributes} in {full} cannot be read, so the tool cannot tell " +
                        $"whether it wrote it: {failure} It is left, and no planned file is written without it."));
                }
            }

            // The SHA-256 of each file of the tool's to delete, for the stale entry that keeps it the tool's only by its bytes
            // once it is gone. One that cannot be read cannot have that entry, and a file entry for a path that is gone
            // would take a file put there later as the tool's: the tool cannot tell, so it is left, with its entry, until
            // it can be read.
            StaleHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in Ours.Where(path => !plannedPaths.Contains(path)).Order(StringComparer.Ordinal).ToList())
            {
                try
                {
                    StaleHashes.Add(path, Hash(ReadBytes(Native(full, path))));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Ours.Remove(path);
                    Unknown[path] = exception.Message;
                    Unreadable.Add((path, $"The {language} output {path} in {full} cannot be read, so the tool cannot keep its bytes in the " +
                        $"{Marker} before it deletes it: {exception.Message} It is left, with its entry, until it can be read."));
                }
            }

            // Stale: the tool's that the plan does not have; a regular file at a pending path's staged name; the marker's
            // and the Git attributes' staged files.
            var staged = new HashSet<string>(listing.Pending.Keys.Select(path => path + Staged).Append(Marker + Staged).Append(GitAttributes + Staged), StringComparer.Ordinal);
            Stale = [.. entries.Where(entry => entry.Kind == EntryKind.File && !IsUnknown(entry.Path) &&
                ((Ours.Contains(entry.Path) && !plannedPaths.Contains(entry.Path)) || staged.Contains(entry.Path)))];
            var stale = new HashSet<string>(Stale.Select(entry => entry.Path), StringComparer.Ordinal);


            // The tool's to remove: a folder no planned path is in, that the marker lists as a folder or that holds, or held,
            // a file the tool wrote, by a file or stale entry or a pending entry its bytes match, all it holds, if anything,
            // the tool's to delete or remove; deepest first. A pending entry alone is a file not yet written, and makes no
            // folder the tool's: an empty folder carries nothing to tell whose it is.
            var keptFolders = new HashSet<string>(planned.SelectMany(file => Folders(file.Path)), StringComparer.Ordinal);
            var listedFolders = new HashSet<string>(
                listing.Files.Concat(listing.Stale.Keys).Concat(Ours).SelectMany(Folders).Concat(listing.Folders), StringComparer.Ordinal);
            var children = entries.ToLookup(entry => entry.Path.LastIndexOf('/') is var slash and >= 0 ? entry.Path[..slash] : "", StringComparer.Ordinal);
            // Clear: a folder that is empty once the tool's to delete in it are deleted, and any folders in it clear.
            var clear = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folder in entries.Where(entry => entry.Kind == EntryKind.Folder).OrderByDescending(entry => entry.Path, StringComparer.Ordinal))
            {
                if (!IsUnknown(folder.Path) && children[folder.Path].All(child => stale.Contains(child.Path) || clear.Contains(child.Path)))
                    clear.Add(folder.Path);
            }

            // Re-spelled: a clear folder whose name a planned folder has in other letter case, where no folder of the
            // planned spelling is, is renamed to it, the folder itself kept with its permissions and all else it carries,
            // and what is in it with it; by way of the planned folder's staged name, so a run that stops between the two
            // renames leaves a clear folder at that name, which the next renames on. Parents first.
            var spelling = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in keptFolders)
                spelling.TryAdd(folder, folder);
            var moved = new Dictionary<string, string>(StringComparer.Ordinal);
            var renames = new List<(string From, string To, bool ByStaged)>();
            var stagedNames = new List<(string From, string To, string Staged)>();
            foreach (var folder in entries.Where(entry => entry.Kind == EntryKind.Folder && clear.Contains(entry.Path)).OrderBy(entry => entry.Path, StringComparer.Ordinal))
            {
                var slash = folder.Path.LastIndexOf('/');
                var parent = slash >= 0 ? folder.Path[..slash] : "";
                var name = folder.Path[(slash + 1)..];
                var at = (parent.Length == 0 ? "" : moved.GetValueOrDefault(parent, parent) + "/") + name;
                var byStaged = !name.EndsWith(Staged, StringComparison.Ordinal);
                var wanted = byStaged ? at : at[..^Staged.Length];
                if (!spelling.TryGetValue(wanted, out var target) ||
                    (target.LastIndexOf('/') is var targetSlash and >= 0 ? target[..targetSlash] : "") != (at.LastIndexOf('/') is var atSlash and >= 0 ? at[..atSlash] : ""))
                {
                    continue;
                }

                if (at == target)
                {
                    if (at != folder.Path)
                        moved[folder.Path] = target;
                    continue;
                }

                if (ByPath.ContainsKey(target) || moved.ContainsValue(target))
                    continue;
                moved[folder.Path] = target;
                renames.Add((at, target, byStaged));

                // Where the staged name of the planned folder is before any rename: the parents are renamed whole, so
                // what is in them keeps its name.
                if (byStaged)
                    stagedNames.Add((folder.Path, target, (parent.Length == 0 ? "" : parent + "/") + target[(target.LastIndexOf('/') + 1)..] + Staged));
            }

            Renames = renames;

            var emptied = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folder in entries.Where(entry => entry.Kind == EntryKind.Folder).OrderByDescending(entry => entry.Path, StringComparer.Ordinal))
            {
                if (!keptFolders.Contains(folder.Path) && !moved.ContainsKey(folder.Path) && listedFolders.Contains(folder.Path) && !IsUnknown(folder.Path) &&
                    children[folder.Path].All(child => stale.Contains(child.Path) || emptied.Contains(child.Path)))
                {
                    emptied.Add(folder.Path);
                }
            }

            Emptied = [.. emptied];

            // Taken: at a planned path, or a folder on it, in any letter case, what is not going away and is not the
            // tool's file at that path or a folder of that name in its letter case.
            bool Gone(Entry entry) => stale.Contains(entry.Path) || emptied.Contains(entry.Path);

            // A folder in other letter case is in the way unless it is re-spelled, or a folder of the planned spelling is
            // beside it, as on a file system that tells letter case apart.
            bool Away(Entry entry, string name) => Gone(entry) || (entry.Kind == EntryKind.Folder && entry.Path != name &&
                (moved.ContainsKey(entry.Path) || (ByPath.TryGetValue(name, out var there) && there.Kind == EntryKind.Folder)));
            var byFold = entries.ToLookup(entry => entry.Path, StringComparer.OrdinalIgnoreCase);

            // A name the scan has in no letter case can still be taken: a file system may hold a name spelled another
            // way as the same one, as macOS holds U+212A KELVIN SIGN as K and ß as ss. So the file system is asked for
            // the exact path, and anything there, a link included, is taken.
            bool Elsewhere(string name) => !byFold[name].Any() && Path.Exists(Native(full, name));
            var taken = new List<(string Path, string Message)>();
            static string What(Entry entry, string name) => entry.Kind switch
            {
                EntryKind.Link => "a link, which the tool does not write through",
                EntryKind.Folder when entry.Path != name => $"a folder whose name is {name} in other letter case",
                EntryKind.Folder => "a folder the tool did not make",
                _ => "a file the tool did not write",
            };

            foreach (var file in planned.Where(file => !IsUnknown(file.Path)))
            {
                var blocked = Folders(file.Path).SelectMany(folder => byFold[folder].Select(entry => (Entry: entry, Name: folder)))
                    .FirstOrDefault(each => !Away(each.Entry, each.Name) && (each.Entry.Kind != EntryKind.Folder || each.Entry.Path != each.Name));
                if (blocked.Entry is null)
                {
                    blocked = byFold[file.Path].Select(entry => (Entry: entry, Name: file.Path))
                        .Concat(byFold[file.Path + Staged].Select(entry => (Entry: entry, Name: file.Path + Staged)))
                        .FirstOrDefault(each => !Gone(each.Entry) &&
                            !(each.Entry.Kind == EntryKind.File && each.Entry.Path == file.Path && Ours.Contains(file.Path)));
                }

                if (blocked.Entry is { } entry && entry.Kind == EntryKind.Folder && clear.Contains(entry.Path) && blocked.Name == file.Path)
                {
                    taken.Add((file.Path, $"The {language} output {file.Path} in {full} cannot be written: {entry.Path} is a folder with nothing in it " +
                        "but what the tool may delete, which the tool cannot tell it made, and removing it would lose its permissions. Remove the folder."));
                }
                else if (blocked.Entry is { } other)
                {
                    taken.Add((file.Path, $"The {language} output {file.Path} in {full} cannot be written: {other.Path} is {What(other, blocked.Name)}. " +
                        "Move it out of the folder."));
                }
                else if (Folders(file.Path).Append(file.Path).Append(file.Path + Staged).FirstOrDefault(Elsewhere) is { } elsewhere)
                {
                    taken.Add((file.Path, $"The {language} output {file.Path} in {full} cannot be written: the file system has something at {elsewhere}, " +
                        "under another spelling, that the tool did not write. Move it out of the folder."));
                }
            }

            foreach (var name in new[] { GitAttributes, GitAttributes + Staged })
            {
                if (byFold[name].FirstOrDefault(entry => !Gone(entry) && !IsUnknown(entry.Path) &&
                    !(entry.Path == GitAttributes && entry.Kind == EntryKind.File && OwnGitAttributes)) is { } blocked)
                {
                    taken.Add((GitAttributes, $"The {language} output {GitAttributes} in {full} cannot be written: {blocked.Path} is {What(blocked, name)}, " +
                        $"and not the {GitAttributes} this tool writes. Move it out of the folder."));
                }
                else if (Elsewhere(name))
                {
                    taken.Add((GitAttributes, $"The {language} output {GitAttributes} in {full} cannot be written: the file system has something at {name}, " +
                        "under another spelling, that the tool did not write. Move it out of the folder."));
                }
            }

            MarkerStagedElsewhere = Elsewhere(Marker + Staged);

            // A folder is re-spelled by way of its planned folder's staged name: anything there that is not going away fails
            // the rename, whatever the disk does, after the stale files are deleted.
            foreach (var (from, to, stagedName) in stagedNames)
            {
                if (byFold[stagedName].FirstOrDefault(entry => !Gone(entry)) is { } blocked)
                {
                    taken.Add((to, $"The {language} output folder {from} in {full} cannot be renamed {to}: {blocked.Path}, the name it is renamed by, " +
                        $"is {What(blocked, stagedName)}. Move it out of the folder."));
                }
            }

            Taken = [.. taken.OrderBy(each => each.Path, StringComparer.Ordinal).ThenBy(each => each.Message, StringComparer.Ordinal)
                .Select(each => Error(NativeRules.PathTaken, each.Message))];

            // Unexpected: a file or link that is not the tool's, by the marker or by its name, and where no planned file
            // goes; one where a planned file goes is taken.
            Unexpected = [.. entries.Where(entry => entry.Kind != EntryKind.Folder && !stale.Contains(entry.Path) && !IsUnknown(entry.Path) &&
                !(entry.Kind == EntryKind.File && (Ours.Contains(entry.Path) || entry.Path is Marker or GitAttributes)) &&
                !plannedPaths.Contains(entry.Path))];
        }

        internal Dictionary<string, Entry> ByPath { get; }

        // Each path the tool cannot tell of, a file or a folder, with why.
        internal Dictionary<string, string> Unknown { get; }

        // An error for each path the tool cannot tell of, by its path.
        internal List<(string Path, string Message)> Unreadable { get; } = [];

        internal bool OwnGitAttributes { get; }

        // Each path where a regular file is the tool's.
        internal HashSet<string> Ours { get; }

        internal Dictionary<string, string> StaleHashes { get; }

        internal List<Entry> Stale { get; }

        // Each folder the tool's to remove: listed as a folder in the first marker.
        internal List<string> Emptied { get; }

        // Each rename that re-spells a folder, parents first, from where it is then; by the staged name of where it goes,
        // or, from that staged name, straight there.
        internal List<(string From, string To, bool ByStaged)> Renames { get; }

        internal List<NativeDiagnostic> Taken { get; }

        // Whether the file system has something at the marker's staged name that the scan has in no letter case.
        internal bool MarkerStagedElsewhere { get; }

        internal List<Entry> Unexpected { get; }

        // Whether the path, or a folder it is in, is one the tool cannot tell of.
        internal bool IsUnknown(string path) => Unknown.ContainsKey(path) || Folders(path).Any(Unknown.ContainsKey);

        // Whether the file's SHA-256 is one of the hashes, or, when it cannot be read, why: it matches, it does not, or
        // the tool cannot tell. The file is read only when there are hashes.
        private static (bool Matches, string? Failure) Matches(string path, HashSet<string>? pending, HashSet<string>? stale)
        {
            if (pending is null && stale is null)
                return (false, null);
            try
            {
                var hash = Hash(ReadBytes(path));
                return ((pending?.Contains(hash) ?? false) || (stale?.Contains(hash) ?? false), null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return (false, exception.Message);
            }
        }
    }

    // Whether the file is the Git attributes this tool writes, by its first line, or, when it cannot be read, why.
    private static (bool Own, string? Failure) IsOwnGitAttributes(string path)
    {
        try
        {
            if (new FileInfo(path).Length == 0)
                return (false, null);
            using var reader = new StreamReader(path, Utf8);
            return (reader.ReadLine() == GitAttributesFirstLine, null);
        }
        catch (DecoderFallbackException)
        {
            return (false, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (false, exception.Message);
        }
    }

    // What the planned bytes at the path are to what is there: null for the same bytes in a file, or, with any line
    // breaks, for bytes that are the same once each carriage return before a line feed is taken out.
    private static FolderChangeKind? Difference(string full, string path, byte[] bytes, Dictionary<string, Entry> byPath, bool anyLineBreaks = false) =>
        Compare(full, path, bytes, byPath, anyLineBreaks).Change;

    // As Difference, and why a file there cannot be read: then it is changed, to be written over.
    private static (FolderChangeKind? Change, string? Failure) Compare(string full, string path, byte[] bytes, Dictionary<string, Entry> byPath, bool anyLineBreaks)
    {
        if (!byPath.TryGetValue(path, out var entry))
            return (FolderChangeKind.Missing, null);
        if (entry.Kind != EntryKind.File)
            return (FolderChangeKind.Changed, null);

        try
        {
            var native = Native(full, path);
            if (!anyLineBreaks && new FileInfo(native).Length != bytes.Length)
                return (FolderChangeKind.Changed, null);
            var there = ReadBytes(native);
            if (anyLineBreaks)
                there = [.. there.Where((value, index) => value != (byte)'\r' || index + 1 >= there.Length || there[index + 1] != (byte)'\n')];
            return (there.AsSpan().SequenceEqual(bytes) ? null : FolderChangeKind.Changed, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // What cannot be read is written again, and a write that fails is reported.
            return (FolderChangeKind.Changed, exception.Message);
        }
    }

    // Deletes a file of the tool's, or a folder that is the tool's to remove; false, with a diagnostic, when it cannot.
    // Renames the folder to the planned spelling, by its staged name or straight there, and says each rename; or, when
    // it cannot be, says so.
    private static bool Rename(
        string full, string language, string from, string to, bool byStaged, ImmutableArray<NativeDiagnostic>.Builder diagnostics, Action<string>? changed,
        CancellationToken cancellationToken)
    {
        var at = from;
        try
        {
            if (byStaged)
            {
                Directory.Move(Native(full, at), Native(full, to + Staged));
                at = to + Staged;
                changed?.Invoke(at);
                cancellationToken.ThrowIfCancellationRequested();
            }

            Directory.Move(Native(full, at), Native(full, to));
            changed?.Invoke(to);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            diagnostics.Add(Error(NativeRules.FileSystemFailure,
                $"The {language} output folder {at} in {full} cannot be renamed {(at == from ? to + (byStaged ? Staged : "") : to)}: {exception.Message}"));
            return false;
        }
    }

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

    // Writes the bytes beside the path, flushes them to the disk and renames them over it, or, to a path that was
    // missing, moves them there only if nothing is there when the move starts, so what has come there since fails the
    // move: in the rename itself on Windows, and by .NET's look before a plain rename on macOS and Linux. The staged
    // file is made new, never opened through what is at its name, and only a staged file this call made is deleted when
    // it fails.
    private static bool WriteFile(
        string full, string path, byte[] bytes, bool missing, ImmutableArray<NativeDiagnostic>.Builder diagnostics, string? language = null)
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

            File.Move(staged, target, overwrite: !missing);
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
        // Every entry, as a marker writes it.
        internal IEnumerable<MarkerEntry> Entries() =>
            Files.Select(path => new MarkerEntry(path, MarkerKind.File, null))
                .Concat(Folders.Select(path => new MarkerEntry(path, MarkerKind.Folder, null)))
                .Concat(Pending.SelectMany(each => each.Value.Select(hash => new MarkerEntry(each.Key, MarkerKind.Pending, hash))))
                .Concat(Stale.SelectMany(each => each.Value.Select(hash => new MarkerEntry(each.Key, MarkerKind.Stale, hash))));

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

    // Every entry of the folder, at any depth, by its path relative to it, each path once, in ordinal order, and each
    // folder in it that cannot be listed, with why. A link is an entry, and is not looked into.
    private static List<Entry> Scan(string full, Dictionary<string, string> unlisted, CancellationToken cancellationToken)
    {
        var entries = new List<Entry>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var folders = new Stack<(DirectoryInfo Folder, string Path)>();
        folders.Push((new DirectoryInfo(full), ""));
        while (folders.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (folder, relative) = folders.Pop();

            // A folder in the folder that cannot be listed, whole, is one the tool cannot tell of; the folder's own
            // listing failing is the run's.
            List<FileSystemInfo> infos;
            try
            {
                infos = [.. folder.EnumerateFileSystemInfos()];
            }
            catch (Exception exception) when (relative.Length > 0 && exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                unlisted.Add(relative, exception.Message);
                continue;
            }

            // Files first: of a file and a folder whose names read as one path, the file is the entry, and no folder is
            // listed by a path that can be a file's. A known limit (#986): that holds also where the path leads to the
            // folder, as with a folder named x\uFFFD beside a file whose name only reads so. What the folder holds is
            // then not named while the file is there, and is from the first scan after the file is moved away.
            foreach (var info in infos.OrderBy(info => info is DirectoryInfo))
            {
                var path = relative.Length == 0 ? info.Name : relative + "/" + info.Name;
                // Two names can read as one path, as on Linux .NET reads a name that is not valid UTF-8 with U+FFFD in
                // place of what it cannot read: the path is one entry, and a folder there is listed once.
                if (!paths.Add(path))
                    continue;

                // Whether an entry in the folder is a link, not where it leads: no walk, so not ReadLink's; a failure is the
                // listing's, OAHU206.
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
    private static IEnumerable<string> Folders(string path) => OutputPath.FoldersOf(path);

    private static string Native(string full, string path) => Path.Combine(full, path.Replace('/', Path.DirectorySeparatorChar));

    private static IEnumerable<DirectoryInfo> Ancestors(DirectoryInfo folder)
    {
        for (var parent = folder.Parent; parent is not null; parent = parent.Parent)
            yield return parent;
    }

    // Whether two resolved paths are one, letter case ignored, each read in the form it is compared in.
    private static bool Same(string one, string other) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Compared(one)), Path.TrimEndingDirectorySeparator(Compared(other)), StringComparison.OrdinalIgnoreCase);

    // Whether the resolved path is the resolved folder, which is not a root, or in it, letter case ignored, each read in
    // the form it is compared in.
    internal static bool Within(string folder, string path) =>
        Same(folder, path) ||
        Compared(path).StartsWith(Path.TrimEndingDirectorySeparator(Compared(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // The form a resolved path is compared in: on Windows as WindowsCompared gives it, elsewhere the path itself.
    private static string Compared(string path) => OperatingSystem.IsWindows() ? WindowsCompared(path) : path;

    // The form a resolved Windows path is compared in, and never opened or shown, part (b) of the model above
    // FollowOnWindows: one folder has one form whether it is
    // named with the \\?\ or \\.\ prefix or without it (#741, #742). A prefixed path on a drive or a share is read with
    // the root a path without the prefix has, C:\ or \\server\share\, and the same parts, as given: a part the prefix
    // keeps, as "Out." or "Out ", stays apart from "Out", as it is another folder, and a path without the prefix has
    // already lost such an ending to Path.GetFullPath. Any other prefixed path, as \\?\Volume{guid}\a, keeps the \\?\
    // prefix, the one both prefixes name; one with a "/" after the prefix, which the prefix does not read as a separator,
    // is kept as given; a path without a prefix is kept as given.
    internal static string WindowsCompared(string path)
    {
        if (!path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        var after = path[4..];
        if (after.Contains('/', StringComparison.Ordinal))
            return path;
        if (after.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + after[4..];
        if (after.Length >= 3 && char.IsAsciiLetter(after[0]) && after[1] == ':' && after[2] == '\\')
            return after;
        return @"\\?\" + after;
    }

    // The most links one walk follows; Linux follows 40 in one path, macOS 32, Windows 63.
    private const int MostLinks = 40;

    // The full path as the file system resolves it, as realpath does: part by part from the root, each part read as
    // ReadPart reads it, a link replaced by what it leads to, itself resolved, and a ".." taken from the resolved folder
    // before it; on Windows as part (a) of the model above FollowOnWindows says. From the first part that is not there,
    // the rest is kept as given. At a link the walk cannot follow, the rest is kept as given too, and the resolution
    // names that link: a path through it cannot be compared, and the folder's rails refuse it.
    internal static Resolution Resolve(string path)
    {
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
            var reading = ReadPart(current, next, links);
            if (reading.Kind == PartKind.Unfollowed)
                return new Resolution(Path.Join([next, .. rest]), next, reading.Cause);
            if (reading.Kind == PartKind.NotLink)
            {
                if (!Path.Exists(next))
                    return new Resolution(Path.Join([next, .. rest]), null);
                current = next;
                continue;
            }

            links++;
            current = reading.Root;
            foreach (var part in reading.Parts.Reverse())
                rest.AddFirst(part);
        }

        return new Resolution(current, null);
    }

    // What one part of a path is to the walk, given the folder before it as resolved, the part's path from there, and the
    // links followed so far, read once, by ReadLink: not a link; a link, and the root and parts it leads to; or a link
    // the walk cannot follow, for one of two causes. Its target cannot be read: .NET cannot read it, or, on Windows, its
    // text is one the tool does not read and the file system names no end for it, as ReadOnWindows asks; to the user
    // both are a target the tool cannot read, named so. Or it is past the most links a walk follows, as in a circle. A
    // target that cannot be read is told as such wherever it is met, past the most links too.
    internal static PartReading ReadPart(string folder, string part, int links)
    {
        var (state, target) = ReadLink(part);
        if (state == LinkState.NotLink)
            return PartReading.NotLink;
        if (state == LinkState.Unreadable)
            return PartReading.Unfollowed(UnfollowedCause.TargetUnreadable);
        if (links >= MostLinks)
            return PartReading.Unfollowed(UnfollowedCause.PastMostLinks);
        if (OperatingSystem.IsWindows())
            return ReadOnWindows(folder, part, target!, () => FinalPath(part), name => Directory.Exists($@"\\?\{name}\"));

        // A target from the root starts at a separator; any other is from the link's folder.
        return PartReading.Followed(target!.StartsWith('/') ? "/" : folder, [.. target.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
    }

    // A test's own reading of a link's target in place of LinkTarget, for the flow it runs in; null, the file system's.
    internal static readonly AsyncLocal<Func<string, string?>?> LinkTargetReader = new();

    // The one reading of whether a path is a link and of its target, which the walk and the rails both use: LinkTarget,
    // or the test's reader. A path whose target cannot be read is a link whose target cannot be read when its attributes
    // say it is a link, and else no link, as on main: a part that cannot be looked at at all is then not there, or a
    // folder the file system lets the run through.
    private static (LinkState State, string? Target) ReadLink(string path)
    {
        try
        {
            var target = LinkTargetReader.Value is { } read ? read(path) : new FileInfo(path).LinkTarget;
            return target is null ? (LinkState.NotLink, null) : (LinkState.Link, target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (IsLink(path) ? LinkState.Unreadable : LinkState.NotLink, null);
        }
    }

    // What a Windows link is to the walk, given its folder as resolved, the link, its target as LinkTarget gives it, and
    // how to ask the file system where the link finally leads and whether a volume is there: a target that reads as
    // Volume{guid}\a in ReadVolumeTarget's order; any other in FollowOnWindows' reading of its text, and, for a text it
    // does not read, where the file system says the link finally leads, as FinalTarget takes it. A link none of these
    // follows is one the walk cannot follow.
    internal static PartReading ReadOnWindows(string folder, string link, string target, Func<string?> final, Func<string, bool> volumeThere)
    {
        var followed = VolumeName(target) is { } name
            ? ReadVolumeTarget(folder, link, target, final(), volumeThere(name))
            : FollowOnWindows(folder, target) ?? (final() is { } path ? FinalTarget(link, path) : null);
        return followed is { } found ? PartReading.Followed(found.Root, found.Parts) : PartReading.Unfollowed(UnfollowedCause.TargetUnreadable);
    }

    // Whether the path is a link, as its attributes say, which can be read where its target cannot; false when they
    // cannot be read either.
    private static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    // How the tool reads a path's links, on Windows above all, in three parts kept apart (#738, #741, #742, #797, #804).
    //
    // (a) Resolve's walk, which gives the path that is opened and shown. It starts at the path's root as given and keeps
    // each part as given: it trims, expands or changes the case of none, so a part "Out." stays "Out." and a short name
    // stays short. The roots it walks under, as WindowsShape reads them, are C:\; \\?\C:\ and \\.\C:\, a drive with a
    // prefix; \\server\share\ and \\?\UNC\server\share\ or \\.\UNC\server\share\, a share; and \\?\Volume{guid}\ or
    // \\.\Volume{guid}\, a volume named by its GUID. Each part is read once, by ReadLink, the one reader of links, which
    // the rails use too, and ReadPart makes it one of three things: no link; a link that is followed; or a link the walk
    // cannot follow, with its cause, a target that cannot be read or a link past the most links a walk follows. A
    // followed link's target is read from its text, as LinkTarget gives it and FollowOnWindows reads it, below: a target
    // that stays on the link's root keeps that root as the folder has it, prefix included, and a target with a root of
    // its own gives that root, as C:\ or \\server\share\. Two kinds of target are read from where the file system says
    // the link finally leads instead, FinalPath, which names each part by its long name and is taken only when the file
    // system reaches something through the link: a target that reads Volume{guid}\a, in the order ReadVolumeTarget gives,
    // and a target whose text FollowOnWindows does not read; one that has no such end is a target that cannot be read.
    // The path given is made full by Path.GetFullPath before the walk, which also gives each part that is there by its
    // long name when the path has no prefix, and trims a trailing dot or space (measured on Windows 11); a part in a path
    // with a prefix, or in a link's stored target, keeps a short 8.3 name as given.
    //
    // (b) The comparison form, which Same and Within compare and nothing opens: WindowsCompared reads a \\?\ or \\.\ path
    // on a drive or a share with the root it has without the prefix, and any other prefixed path with \\?\, its parts
    // as given; letter case is ignored. So one folder named with a prefix and without one is one folder, and a part the
    // prefix keeps, as "Out.", is another folder than "Out", which a path without the prefix has already become.
    //
    // (c) The refusals. A folder whose path goes through a link the walk cannot follow is compared with no other, and Rail
    // refuses it once, in this order: the folder itself a link, one whose target cannot be read named for that; the
    // nearest folder above it that is there, when it is not, a link that leads to no folder, as the file system lists
    // through it, or one whose target cannot be read; then the link the walk could not follow, with its cause. So a link
    // that leads nowhere, one Windows does not follow included, is refused for that alone. An input assembly whose path
    // goes through such a link refuses the folder it is checked against.
    //
    // FollowOnWindows gives the root a link's target is followed from and the parts to follow from it, given the link's
    // folder as resolved, or null for a target whose text it does not read. The target's shape, as WindowsShape reads it,
    // decides (reviews raf:b68944fe63, raf:8ae0b7c1a2, raf:8297a174d4); a relative target or one from the root is
    // followed under each root of the walk, the volume's included. "Measured" is a link made on Windows 11 by .NET and
    // by mklink, a file written through it; LinkTarget is what .NET gives for the link, which is what this reads.
    //
    //   Target as made         LinkTarget gives        Shape          Root of the result   Parts                 Known
    //   a\b, with . and ..     as made                 Relative       the folder's, as     the folder's, then    measured
    //                                                                 given                the target's, . and
    //                                                                                      .. as text (2)
    //   \a                     as made                 RootRelative   the folder's, as     the target's, . and   measured
    //                                                                 given                .. as text (2)
    //   a/b, /a (any "/")      as made                 (looked at     none: Windows does not follow it           measured
    //                                                  first)
    //   C:a                    made full by .NET and   DriveRelative  none                                       assumed (1)
    //                          mklink: C:\cwd\a
    //   C:\a, C:/a, \\.\C:\a   C:\a, made full as      DriveAbsolute  C:\                  the target's; a ".."  measured
    //                          text by .NET, mklink                                        taken where the part
    //                                                                                      before it leads
    //   \\?\C:\a               C:\a, ".." kept         DriveAbsolute  C:\                  as for C:\a           measured
    //   \\server\share\a,      made full as text       Unc            \\server\share\      the target's          measured
    //   //server/share/a                                                                                         (\\localhost\C$)
    //   \\?\UNC\server\share\a \\server\share\a, ".."  Unc            none when a part is "." or "..": Windows   measured
    //                          kept                                   does not follow it; else as \\server\share\a
    //   \??\C:\a               as made                 Other          none: Windows does not follow it           measured
    //   \\?\Volume{guid}\a     Volume{guid}\a, as a    Relative       not read here: ReadVolumeTarget            measured
    //                          relative link to a                     reads it (#738)
    //                          folder of that name
    //   stored as \\.\C:\a,    as stored, if ever      any            none: .NET and mklink store \??\, and      assumed
    //   \\?\Volume{guid}\a                                            these are not what Windows follows
    //   \\server, \\.\a,       as made, if ever        Other          none                                       assumed
    //   other \\?\ forms
    //
    // (1) .NET and mklink make a drive-relative target full from the current folder when they make the link; one stored
    //     as C:a needs the reparse point written by hand, and is not followed here.
    // (2) A part keeps a trailing dot or space and a device name, as Windows keeps them; a ".." above the root stays at
    //     the root, where Windows refuses the link.
    internal static (string Root, ImmutableArray<string> Parts)? FollowOnWindows(string folder, string target)
    {
        if (target.Contains('/', StringComparison.Ordinal) || target.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;
        var link = WindowsShape(target);
        var from = WindowsShape(folder);
        var fromFolder = from.Kind is WindowsPathKind.DriveAbsolute or WindowsPathKind.Unc or WindowsPathKind.Volume;
        return link.Kind switch
        {
            WindowsPathKind.Relative when fromFolder => (from.Given, TextCollapse(from.Parts.Concat(link.Parts))),
            WindowsPathKind.RootRelative when fromFolder => (from.Given, TextCollapse(link.Parts)),
            WindowsPathKind.DriveAbsolute => (link.Root, link.Parts),
            WindowsPathKind.Unc when !link.Parts.Any(part => part is "." or "..") => (link.Root, link.Parts),
            WindowsPathKind.Relative or WindowsPathKind.RootRelative or WindowsPathKind.DriveRelative or WindowsPathKind.Unc
                or WindowsPathKind.Volume or WindowsPathKind.Other => null,
            _ => throw new ArgumentOutOfRangeException(nameof(target), link.Kind, "A shape of a Windows path that is not read."),
        };
    }

    // Where the file system says the link finally leads, or null, taken only when the file system reaches something
    // through the link (#804). ResolveLinkTarget(returnFinalTarget: true) opens the link and asks Windows for the path of
    // what it opened; when it cannot open it, .NET follows each target's text instead, and makes the last one full from
    // the current folder, a path Windows itself never reaches through the link (measured on Windows 11: a link to
    // \\?\UNC\localhost\C$\p\a\..\b, which Windows does not follow, gives \\localhost\C$\p\b; a junction to a volume
    // path not there yet gives a path under the current folder). The file system reaches something through the link
    // when it lists a folder through it, or reaches a file through it, as OpensAsFile asks, read or not (#805).
    private static string? FinalPath(string link)
    {
        if (!LeadsToFolder(link) && !OpensAsFile(link))
            return null;
        try
        {
            return new DirectoryInfo(link).ResolveLinkTarget(returnFinalTarget: true)?.FullName is { } final && Path.Exists(final) ? final : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // Whether the file system reaches a file through the link, asked without needing to read it (#805). A link made as a
    // folder's is opened as a file only with a flag .NET does not give, so the open is refused for want of access whether
    // it leads to a folder, a file or nothing (measured on Windows 11): where it leads is LeadsToFolder's to tell alone.
    // A link made as a file's is opened for reading, and what the open says is read as FileReached reads it.
    private static bool OpensAsFile(string link)
    {
        try
        {
            if (File.GetAttributes(link).HasFlag(FileAttributes.Directory))
                return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }

        try
        {
            using var handle = File.OpenHandle(link, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FileReached(null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return FileReached(exception);
        }
    }

    // Whether opening a file through a link made as a file's reached one, given how the open failed, null for an open
    // that did not fail; measured on Windows 11 through a file link, but for the lock violation and a circle:
    //   failure                                    what is through the link         reached
    //   none                                       a file, opened                   yes
    //   IOException, HResult 0x80070020 or         a file another handle holds      yes
    //   0x80070021, a sharing or lock violation    with no reading shared
    //   UnauthorizedAccessException or             a file that denies reading, or   yes
    //   SecurityException                          a folder, as LeadsToFolder
    //                                              takes one it cannot list
    //   FileNotFoundException or                   nothing, or no folder for it     no
    //   DirectoryNotFoundException
    //   any other IOException                      nothing Windows reaches: a       no
    //                                              path it does not take
    //                                              (0x800700A1, 0x8007007B), or
    //                                              links in a circle
    internal static bool FileReached(Exception? failure) => failure switch
    {
        null => true,
        FileNotFoundException or DirectoryNotFoundException => false,
        IOException io => io.HResult is SharingViolation or LockViolation,
        UnauthorizedAccessException or System.Security.SecurityException => true,
        _ => false,
    };

    // The HResults of ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION, as .NET gives them on an IOException.
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    // Where a link whose target reads Volume{guid}\a leads (#738). The text cannot say what the link is: .NET cuts the \??\
    // from the target of a junction, a volume's mount folder or a full symbolic link, so one to \\?\Volume{guid}\a reads
    // as a relative symbolic link to a folder named Volume{guid} does (measured on Windows 11), and .NET gives no link's
    // kind, its reparse tag, to tell them apart. So it is read in this order (raf:ad47c14670):
    //   1. Where the file system says the link finally leads, given as final when it is there, and taken as FinalTarget
    //      takes it: it is the answer for a junction, a full link or a relative one alike, a relative link to a folder
    //      named Volume{guid} included.
    //   2. Failing that, the volume path, \\?\Volume{guid}\a, when the volume is there: a relative link whose target is
    //      there would have had an answer in 1, as would a link to a volume with a drive letter, so this is a volume
    //      with no drive letter, or a volume mounted on the link itself, or a folder not there yet, or a link that leads
    //      nowhere. Through a link that leads nowhere no output can be made, and the folder's rails refuse it whatever
    //      is read here.
    //   3. Failing that, the target read as relative, the only reading left, which FollowOnWindows gives.
    // A null, which only 3 can give, is a link the walk cannot follow.
    internal static (string Root, ImmutableArray<string> Parts)? ReadVolumeTarget(string folder, string link, string target, string? final, bool volumeThere)
    {
        if (final is not null && FinalTarget(link, final) is { } found)
            return found;
        var name = VolumeName(target)!;
        return volumeThere
            ? ($@"\\?\{name}\", [.. target[name.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries)])
            : FollowOnWindows(folder, target);
    }

    // The root and parts of the path the file system names for where a link finally leads, a link to a volume path or
    // one whose target's text the tool does not read, given the link, or null when that path is not one to follow: one that is not on a drive or a share, or the link itself, which
    // the file system names for a volume mounted on a folder and with no drive letter; following it would read the same
    // link again (raf:28d02f6084). The path is taken whole, each part by its long name, as Path.GetFullPath gives a path
    // without a prefix that is there (measured on Windows 11); its parts are walked again, each link in them followed.
    internal static (string Root, ImmutableArray<string> Parts)? FinalTarget(string link, string final)
    {
        var shape = WindowsShape(final);
        if (shape.Kind is not (WindowsPathKind.DriveAbsolute or WindowsPathKind.Unc))
            return null;
        return string.Equals(WindowsCompared(final).TrimEnd('\\'), WindowsCompared(link).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? null
            : (shape.Root, shape.Parts);
    }

    // The first part of a link's target as LinkTarget gives it when that part names a volume by its GUID, as
    // Volume{9dfe258a-8f1d-46db-a680-b9e8d6dbf73d} does, or null.
    internal static string? VolumeName(string target)
    {
        var end = target.IndexOf('\\', StringComparison.Ordinal);
        var name = end < 0 ? target : target[..end];
        return name.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) && name.EndsWith('}') &&
            Guid.TryParseExact(name["Volume{".Length..^1], "D", out _)
                ? name
                : null;
    }

    // The shape of a Windows path, its root, as C:\, \\server\share\ or \\?\Volume{guid}\, the root as given, with a
    // \\?\, \\.\, \\?\UNC\ or \\.\UNC\ prefix it has, and its parts after the root, either separator parting them.
    // Every string has one shape: the cases are tried in order, the prefixed forms first, and what is left is relative.
    internal static (WindowsPathKind Kind, string Root, string Given, ImmutableArray<string> Parts) WindowsShape(string path)
    {
        if (path.StartsWith(@"\??\", StringComparison.Ordinal))
            return (WindowsPathKind.Other, "", "", []);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            var after = path[4..];
            if (after.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
                return Unc(Split(after[4..]), path[..8]);
            if (IsDrive(after) && after.Length >= 3 && after[2] == '\\')
                return (WindowsPathKind.DriveAbsolute, after[..2] + @"\", path[..7], Split(after[3..]));
            return VolumeName(after) is { } volume && after.Length > volume.Length && after[volume.Length] == '\\'
                ? (WindowsPathKind.Volume, $@"\\?\{volume}\", path[..(4 + volume.Length + 1)], Split(after[(volume.Length + 1)..]))
                : (WindowsPathKind.Other, "", "", []);
        }

        if (path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]))
        {
            // \\.\ and \\?\ with a forward slash name a device, not a share.
            return path.Length >= 3 && path[2] is '.' or '?' && (path.Length == 3 || IsSeparator(path[3]))
                ? (WindowsPathKind.Other, "", "", [])
                : Unc(Split(path[2..]), @"\\");
        }

        if (path.Length >= 1 && IsSeparator(path[0]))
            return (WindowsPathKind.RootRelative, "", "", Split(path));
        if (IsDrive(path))
        {
            return path.Length >= 3 && IsSeparator(path[2])
                ? (WindowsPathKind.DriveAbsolute, path[..2] + @"\", path[..2] + @"\", Split(path[3..]))
                : (WindowsPathKind.DriveRelative, "", "", []);
        }

        return (WindowsPathKind.Relative, "", "", Split(path));

        static bool IsSeparator(char character) => character is '\\' or '/';

        static bool IsDrive(string path) => path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':';

        static ImmutableArray<string> Split(string path) => [.. path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)];

        // A share is named by a server and a share; a path with less names none.
        static (WindowsPathKind, string, string, ImmutableArray<string>) Unc(ImmutableArray<string> parts, string prefix) =>
            parts.Length >= 2
                ? (WindowsPathKind.Unc, $@"\\{parts[0]}\{parts[1]}\", $@"{prefix}{parts[0]}\{parts[1]}\", parts[2..])
                : (WindowsPathKind.Other, "", "", []);
    }

    // The parts with each "." dropped and each ".." taking the part before it, as text; one with none before it is dropped.
    internal static ImmutableArray<string> TextCollapse(IEnumerable<string> parts)
    {
        var kept = new List<string>();
        foreach (var part in parts)
        {
            if (part == "..")
            {
                if (kept.Count > 0)
                    kept.RemoveAt(kept.Count - 1);
            }
            else if (part != ".")
            {
                kept.Add(part);
            }
        }

        return [.. kept];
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

    // A path as Resolve resolves it, and the link the walk could not follow, after which the path is kept as given, or
    // null, with why it could not.
    internal sealed record Resolution(string Path, string? Unfollowed, UnfollowedCause Cause = UnfollowedCause.None);

    // What one part of a path is to the walk, as ReadPart reads it: a kind; for a link that is followed, the root and
    // parts it leads to; for one that is not, why.
    internal readonly record struct PartReading(PartKind Kind, string Root, ImmutableArray<string> Parts, UnfollowedCause Cause)
    {
        internal static PartReading NotLink => new(PartKind.NotLink, "", [], UnfollowedCause.None);

        internal static PartReading Unfollowed(UnfollowedCause cause) => new(PartKind.Unfollowed, "", [], cause);

        internal static PartReading Followed(string root, ImmutableArray<string> parts) => new(PartKind.Followed, root, parts, UnfollowedCause.None);
    }

    // Why the walk cannot follow a link.
    internal enum UnfollowedCause
    {
        None,
        TargetUnreadable,
        PastMostLinks,
    }

    // What ReadLink finds a path to be.
    private enum LinkState
    {
        NotLink,
        Link,
        Unreadable,
    }

    // The three things one part of a path can be to the walk.
    internal enum PartKind
    {
        NotLink,
        Followed,
        Unfollowed,
    }

    // The shapes of a Windows path that FollowOnWindows tells apart.
    internal enum WindowsPathKind
    {
        Relative,
        RootRelative,
        DriveRelative,
        DriveAbsolute,
        Unc,
        Volume,
        Other,
    }

    private enum EntryKind
    {
        File,
        Folder,
        Link,
    }
}
