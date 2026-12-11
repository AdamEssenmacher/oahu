using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The owned output folder, on real folders of this machine's file system. Where file systems differ, a test says which
/// part runs where: letter case is tested so that the same expectations hold on a file system that ignores it (macOS,
/// Windows) and on one that does not (Linux); links are made where the system lets the test make them; a read-only
/// entry is a read-only folder on Unix and a read-only file on Windows; a locked file is Windows's alone.
/// </summary>
public sealed class OwnedFolderTests : IDisposable
{
    private static readonly DateTime Old = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private const string GitAttributes =
        "# Written by AdamE.Oahu.Build, which owns this folder: Git keeps its files' bytes as written, with no line-break conversion.\n* -text\n";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-owned-folder-");

    public void Dispose()
    {
        // Links are not walked into: one of these tests links a folder to its own parent, and Windows would follow it
        // without end.
        Unlock(_directory);
        _directory.Delete(recursive: true);
    }

    private static void Unlock(DirectoryInfo folder)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        folder.Attributes &= ~FileAttributes.ReadOnly;
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null)
                continue;
            if (entry is DirectoryInfo inner)
                Unlock(inner);
            else
                entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    private string Out => Path.Combine(_directory.FullName, "out");

    [Fact]
    public void A_missing_folder_is_made_marked_and_written_as_UTF8_with_line_feeds()
    {
        var result = Write(Out, "swift", [Source("Board.swift", "struct Board {}\r\n// é\rend"), Source("Models/Row.swift", "struct Row {}\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Missing, ".gitattributes"),
                new FolderChange(FolderChangeKind.Missing, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Missing, "Board.swift"),
                new FolderChange(FolderChangeKind.Missing, "Models/Row.swift"),
            ],
            result.Changes);
        Assert.Equal([".gitattributes", ".oahu-generated", "Board.swift", "Models", "Models/Row.swift"], Listing(Out));
        Assert.Equal("struct Board {}\n// é\nend"u8.ToArray(), File.ReadAllBytes(Path.Combine(Out, "Board.swift")));
        Assert.Equal(
            "oahu-generated 1\ntool AdamE.Oahu.Build\nlanguage swift\nfile Board.swift\nfile Models/Row.swift\n",
            File.ReadAllText(Path.Combine(Out, ".oahu-generated")));
        Assert.Equal(GitAttributes, File.ReadAllText(Path.Combine(Out, ".gitattributes")));
        Assert.True(Check(Out, "swift", [Source("Models/Row.swift", "struct Row {}\n"), Source("Board.swift", "struct Board {}\n// é\nend")], []).IsCurrent);
    }

    [Fact]
    public void An_empty_folder_is_taken()
    {
        Directory.CreateDirectory(Out);

        var result = Write(Out, "kotlin", [Source("Board.kt", "class Board\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal([".gitattributes", ".oahu-generated", "Board.kt"], Listing(Out));
    }

    // A folder that holds anything and no marker is refused, writing and checking, and nothing in it is touched: a
    // file, an empty folder, or a marker that is a folder.
    [Theory]
    [InlineData("Keep.swift")]
    [InlineData("Folder/")]
    [InlineData(".oahu-generated/")]
    public void A_folder_with_something_in_it_and_no_marker_is_refused_and_untouched(string held)
    {
        Directory.CreateDirectory(Out);
        if (held.EndsWith('/'))
            Directory.CreateDirectory(Path.Combine(Out, held));
        else
            File.WriteAllText(Path.Combine(Out, held), "mine");
        var before = Snapshot(Out);

        foreach (var result in new[] { Write(Out, "swift", [Source("Board.swift", "x")], []), Check(Out, "swift", [Source("Board.swift", "x")], []) })
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal((NativeRules.FolderRefused, NativeSeverity.Error, (string?)null), (diagnostic.Id, diagnostic.Severity, diagnostic.Assembly));
            Assert.Empty(result.Changes);
            Assert.False(result.IsCurrent);
        }

        Assert.Equal(
            held == ".oahu-generated/"
                ? $"The output folder {Out} has a .oahu-generated that this tool did not write, or wrote in a format other than 1. Give the output a new or empty folder, or empty this one."
                : $"The output folder {Out} holds files, and no .oahu-generated file that says this tool owns it. The tool writes only to a folder it owns, from which it deletes whatever it did not write: give the output a new or empty folder, or empty this one.",
            Write(Out, "swift", [], []).Diagnostics.Single().Message);
        Assert.Equal(before, Snapshot(Out));
    }

    // Another language's folder, and a marker of another format or none this tool wrote, are refused.
    [Theory]
    [InlineData("oahu-generated 1\ntool AdamE.Oahu.Build\nlanguage kotlin\n", "The output folder {0} holds the kotlin output, as its .oahu-generated file says, and not the swift output. Give the swift output a folder of its own.")]
    [InlineData("oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\n", "The output folder {0} has a .oahu-generated that this tool did not write, or wrote in a format other than 1. Give the output a new or empty folder, or empty this one.")]
    [InlineData("", "The output folder {0} has a .oahu-generated that this tool did not write, or wrote in a format other than 1. Give the output a new or empty folder, or empty this one.")]
    [InlineData("oahu-generated 1\ntool Other\nlanguage swift\n", "The output folder {0} has a .oahu-generated that this tool did not write, or wrote in a format other than 1. Give the output a new or empty folder, or empty this one.")]
    public void A_marker_of_another_language_or_format_is_refused(string marker, string message)
    {
        Directory.CreateDirectory(Out);
        File.WriteAllText(Path.Combine(Out, ".oahu-generated"), marker);
        File.WriteAllText(Path.Combine(Out, "Board.kt"), "class Board\n");
        var before = Snapshot(Out);

        var result = Write(Out, "swift", [Source("Board.swift", "x")], []);

        Assert.Equal([new NativeDiagnostic(NativeRules.FolderRefused, NativeSeverity.Error, string.Format(CultureInfo.InvariantCulture, message, Out), null)], result.Diagnostics);
        Assert.Equal(before, Snapshot(Out));
    }

    public static TheoryData<string> Rails =>
    [
        "root", "file", "git folder", "git file", "input", "inside an owned folder", "around an owned folder", "link",
        "input through a link", "input through a linked parent", "output through a linked parent", "var and private var",
        "private var and var",
    ];

    // What the tool never owns, whatever it holds: each is refused before anything is touched, writing and checking.
    [Theory]
    [MemberData(nameof(Rails))]
    public void A_rail_refuses_the_folder_before_anything_is_touched(string rail)
    {
        var folder = Out;
        string[] inputs = [];
        string expected;
        switch (rail)
        {
            case "root":
                folder = Path.GetPathRoot(_directory.FullName)!;
                expected = $"The output folder {Path.TrimEndingDirectorySeparator(folder)} is the root of a file system";
                break;
            case "file":
                File.WriteAllText(folder, "a file");
                expected = $"The output folder {folder} is a file.";
                break;
            case "git folder":
                Directory.CreateDirectory(Path.Combine(folder, ".git"));
                expected = $"The output folder {folder} holds .git, the root of a repository";
                break;
            case "git file":
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, ".git"), "gitdir: elsewhere");
                expected = $"The output folder {folder} holds .git, the root of a repository";
                break;
            case "input":
                inputs = [Path.Combine(_directory.FullName, "unrelated.dll"), Path.Combine(folder, "bin", "App.dll")];
                expected = $"The output folder {folder} holds the input assembly {Path.Combine(folder, "bin", "App.dll")}, which the tool would delete.";
                break;
            case "inside an owned folder":
                Write(Out, "kotlin", [Source("Board.kt", "class Board\n")], []);
                folder = Path.Combine(Out, "swift");
                expected = $"The output folder {folder} is inside {Out}, which a .oahu-generated file marks as generated output";
                break;
            case "around an owned folder":
                Write(Path.Combine(Out, "kotlin"), "kotlin", [Source("Board.kt", "class Board\n")], []);
                expected = $"The output folder {Out} holds kotlin/.oahu-generated, which marks a folder in it as generated output";
                break;
            case "input through a link":
                // The input is given through a link that leads into the folder: it is in the folder, and not deleted.
                Write(folder, "swift", [Source("Board.swift", "x")], []);
                Directory.CreateDirectory(Path.Combine(folder, "bin"));
                File.WriteAllText(Path.Combine(folder, "bin", "App.dll"), "assembly");
                if (!TryLink(() => Directory.CreateSymbolicLink(Path.Combine(_directory.FullName, "linked"), Path.Combine(folder, "bin"))))
                {
                    Assert.Skip("This system does not let the test make a symbolic link.");
                    return;
                }

                inputs = [Path.Combine(_directory.FullName, "linked", "App.dll")];
                expected = $"The output folder {folder} holds the input assembly {inputs[0]}, which the tool would delete.";
                break;
            case "input through a linked parent":
            case "output through a linked parent":
                if (!TryLink(() => Directory.CreateSymbolicLink(Path.Combine(_directory.FullName, "alias"), _directory.FullName)))
                {
                    Assert.Skip("This system does not let the test make a symbolic link.");
                    return;
                }

                var aliased = Path.Combine(_directory.FullName, "alias", "out");
                if (rail == "output through a linked parent")
                    (folder, aliased) = (aliased, folder);
                inputs = [Path.Combine(aliased, "bin", "App.dll")];
                expected = $"The output folder {folder} holds the input assembly {inputs[0]}, which the tool would delete.";
                break;
            case "var and private var":
            case "private var and var":
                // macOS's temporary folders are under /var, a link to /private/var: one folder by two spellings.
                if (!OperatingSystem.IsMacOS() || !_directory.FullName.StartsWith("/var/", StringComparison.Ordinal))
                {
                    Assert.Skip("Only macOS has /var as a link to /private/var, and this test's folder is not under it.");
                    return;
                }

                var spelled = "/private" + folder;
                if (rail == "private var and var")
                    (folder, spelled) = (spelled, folder);
                inputs = [Path.Combine(spelled, "bin", "App.dll")];
                expected = $"The output folder {folder} holds the input assembly {inputs[0]}, which the tool would delete.";
                break;
            default:
                var target = _directory.CreateSubdirectory("target");
                if (!TryLink(() => Directory.CreateSymbolicLink(folder, target.FullName)))
                {
                    Assert.Skip("This system does not let the test make a symbolic link.");
                    return;
                }

                expected = $"The output folder {folder} is a link, which the tool does not follow.";
                break;
        }

        var before = Snapshot(_directory.FullName);

        foreach (var result in new[] { Write(folder, "swift", [Source("Board.swift", "x")], inputs), Check(folder, "swift", [Source("Board.swift", "x")], inputs) })
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
            Assert.StartsWith(expected, diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(result.Changes);
        }

        Assert.Equal(before, Snapshot(_directory.FullName));
    }

    // A file whose bytes are the same is not written and keeps its time, for an incremental build; one whose bytes
    // differ is replaced.
    [Fact]
    public void Only_a_file_whose_bytes_differ_is_written()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("B.swift", "b\n"), Source("Deep/C.swift", "c\n")], []);
        foreach (var path in Directory.EnumerateFiles(Out, "*", SearchOption.AllDirectories).Append(Path.Combine(Out, ".oahu-generated")))
            File.SetLastWriteTimeUtc(path, Old);

        var result = Write(Out, "swift", [Source("A.swift", "a\n"), Source("B.swift", "b, changed\n"), Source("Deep/C.swift", "c\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal([new FolderChange(FolderChangeKind.Changed, "B.swift")], result.Changes);
        Assert.Equal(Old, File.GetLastWriteTimeUtc(Path.Combine(Out, "A.swift")));
        Assert.Equal(Old, File.GetLastWriteTimeUtc(Path.Combine(Out, "Deep", "C.swift")));
        Assert.Equal(Old, File.GetLastWriteTimeUtc(Path.Combine(Out, ".oahu-generated")));
        Assert.NotEqual(Old, File.GetLastWriteTimeUtc(Path.Combine(Out, "B.swift")));
        Assert.Equal("b, changed\n", File.ReadAllText(Path.Combine(Out, "B.swift")));
        Assert.Empty(Write(Out, "swift", [Source("A.swift", "a\n"), Source("B.swift", "b, changed\n"), Source("Deep/C.swift", "c\n")], []).Changes);
    }

    // A renamed contract leaves no stale output: what the plan no longer has is deleted, with the folders it empties, a
    // file someone else put in the owned folder and a staged file left by a run that stopped included.
    [Fact]
    public void What_the_plan_does_not_have_is_deleted_with_the_folders_it_empties()
    {
        Write(Out, "swift", [Source("Download.swift", "d\n"), Source("Models/Download/Row.swift", "r\n"), Source("Models/Keep.swift", "k\n")], []);
        File.WriteAllText(Path.Combine(Out, "Notes.txt"), "mine");
        File.WriteAllText(Path.Combine(Out, "Models", "Keep.swift.oahu-tmp"), "half");
        Directory.CreateDirectory(Path.Combine(Out, "Empty", "Deeper"));

        var result = Write(Out, "swift", [Source("Upload.swift", "u\n"), Source("Models/Keep.swift", "k\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Stale, "Download.swift"),
                new FolderChange(FolderChangeKind.Stale, "Models/Download/Row.swift"),
                new FolderChange(FolderChangeKind.Stale, "Models/Keep.swift.oahu-tmp"),
                new FolderChange(FolderChangeKind.Stale, "Notes.txt"),
                new FolderChange(FolderChangeKind.Missing, "Upload.swift"),
            ],
            result.Changes);
        Assert.Equal([".gitattributes", ".oahu-generated", "Models", "Models/Keep.swift", "Upload.swift"], Listing(Out));
    }

    // A path planned in other letter case than the file or folder there: on a file system that ignores case (macOS,
    // Windows) the old entry is the same one and must not be deleted after the new is written; on one that does not
    // (Linux) it is another, and stale. On both the folder ends with the planned names alone.
    [Fact]
    public void A_path_in_other_letter_case_ends_with_the_planned_name()
    {
        Write(Out, "swift", [Source("models/board.swift", "old\n")], []);

        var result = Write(Out, "swift", [Source("Models/Board.swift", "new\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal([".gitattributes", ".oahu-generated", "Models", "Models/Board.swift"], Listing(Out));
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(Out, "Models", "Board.swift")));
        Assert.True(Check(Out, "swift", [Source("Models/Board.swift", "new\n")], []).IsCurrent);
    }

    public static TheoryData<string[], string, string> UnusablePaths => new()
    {
        { ["..", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"..\"." },
        { [".", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \".\"." },
        { ["", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"\"." },
        { ["/abs", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"/abs\"." },
        { ["C:", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"C:\"." },
        { ["a/b", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"a/b\"." },
        { ["a\\b", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"a\\b\"." },
        { ["Trailing.", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"Trailing.\"." },
        { ["Café", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"Café\"." },
        { ["con", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"con\"." },
        { ["Lpt1.models", "Board"], EmitRules.UnusablePath, "[swift] the output path has a folder named \"Lpt1.models\"." },
        { [new string('d', 201), "Board"], EmitRules.UnusablePath, $"[swift] the output path has a folder named \"{new string('d', 201)}\"." },
        { ["1Board"], EmitRules.UnusablePath, "[swift] the source file's stem \"1Board\" does not start with an ASCII letter" },
        { ["Bo.ard"], EmitRules.UnusablePath, "[swift] the source file's stem \"Bo.ard\" does not start with an ASCII letter" },
        { [new string('B', 201)], EmitRules.StemTooLong, $"[swift] the source file {new string('B', 201)}.swift has a stem of 201 characters, and the limit is 200." },
    };

    // A path no file system takes is refused, and nothing is touched: the folder is not even made.
    [Theory]
    [MemberData(nameof(UnusablePaths))]
    public void A_path_no_file_system_takes_is_refused_before_anything_is_touched(string[] parts, string rule, string message)
    {
        var path = new OutputPath(parts[..^1].ToImmutableArray(), parts[^1], ".swift");

        var result = Write(Out, "swift", [new OutputFile(path, "x"), Source("Fine.swift", "x")], []);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal((rule, NativeSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.StartsWith(message, diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(result.Changes);
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public void A_stem_Windows_reserves_takes_an_underscore_and_the_limit_counts_it()
    {
        Assert.Equal("Models/Aux_.swift", new OutputPath(ImmutableArray.Create("Models"), "Aux", ".swift").Relative);
        Assert.Empty(new OutputPath([], new string('B', 200), ".kt").Problems());
        Assert.Equal([EmitRules.UnusablePath], new OutputPath([], "Board", ".java").Problems().Select(problem => problem.Rule));
        Assert.Empty(new OutputPath(ImmutableArray.Create("com", "example-app", "v1.2", "_x", "Com10", "Auxiliary"), "Board", ".kt").Problems());
        Assert.Single(new OutputPath(ImmutableArray.Create("Com1"), "Board", ".kt").Problems());
    }

    public static TheoryData<string, string, string> Collisions => new()
    {
        { "Board.swift", "BOARD.swift", "[swift] the output path Board.swift is the path BOARD.swift on a file system that ignores letter case, as the defaults of macOS and Windows do." },
        { "a/X.swift", "A/Y.swift", "[swift] the output path a/X.swift is the path A on a file system that ignores letter case, as the defaults of macOS and Windows do." },
        { "Aux.swift", "Aux_.swift", "[swift] the output path Aux_.swift is planned twice." },
        { "Board.swift", "Board.swift/X.swift", "[swift] the output path Board.swift/X.swift is in Board.swift, which is planned as a file." },
        { "Board.swift", "board.swift/X.swift", "[swift] the output path board.swift/X.swift is the path Board.swift on a file system that ignores letter case, as the defaults of macOS and Windows do." },
        { "Board.swift", "Board.swift", "[swift] the output path Board.swift is planned twice." },
    };

    // Two paths that are one on a file system that ignores case, on every file system: the second in ordinal order is
    // refused, whatever order they are planned in, and nothing is touched.
    [Theory]
    [MemberData(nameof(Collisions))]
    public void Two_paths_one_on_a_file_system_that_ignores_case_are_refused(string one, string other, string message)
    {
        foreach (var plan in new[] { new[] { Source(one, "1"), Source(other, "2") }, [Source(other, "2"), Source(one, "1")] })
        {
            var result = Write(Out, "swift", plan, []);

            Assert.Equal([new NativeDiagnostic(EmitRules.PathCollision, NativeSeverity.Error, message, null)], result.Diagnostics);
            Assert.False(Directory.Exists(Out));
        }
    }

    // Links, where this system lets the test make them: a link inside the folder is deleted and what it leads to is
    // not; a link where a planned file goes is replaced by the file, and its target keeps its bytes.
    [Fact]
    public void A_link_is_deleted_and_never_followed()
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        var outside = _directory.CreateSubdirectory("outside");
        File.WriteAllText(Path.Combine(outside.FullName, "Precious.swift"), "precious");
        if (!TryLink(() => Directory.CreateSymbolicLink(Path.Combine(Out, "Linked"), outside.FullName)) ||
            !TryLink(() => File.CreateSymbolicLink(Path.Combine(Out, "Row.swift"), Path.Combine(outside.FullName, "Precious.swift"))))
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
            return;
        }

        Assert.Equal(
            [new FolderChange(FolderChangeKind.Changed, ".oahu-generated"), new FolderChange(FolderChangeKind.Stale, "Linked"), new FolderChange(FolderChangeKind.Changed, "Row.swift")],
            Check(Out, "swift", [Source("Board.swift", "b\n"), Source("Row.swift", "r\n")], []).Changes);

        var result = Write(Out, "swift", [Source("Board.swift", "b\n"), Source("Row.swift", "r\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal([".gitattributes", ".oahu-generated", "Board.swift", "Row.swift"], Listing(Out));
        Assert.Null(new FileInfo(Path.Combine(Out, "Row.swift")).LinkTarget);
        Assert.Equal("r\n", File.ReadAllText(Path.Combine(Out, "Row.swift")));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(outside.FullName, "Precious.swift")));
    }

    // An entry the file system will not delete is a diagnostic, not an exception, and the rest is done: on Unix a file
    // in a folder that is read-only, on Windows a read-only file.
    [Fact]
    public void An_entry_that_cannot_be_deleted_is_a_diagnostic_and_the_rest_is_done()
    {
        Write(Out, "swift", [Source("Locked/Old.swift", "o\n"), Source("Board.swift", "b\n")], []);
        var locked = Path.Combine(Out, "Locked");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(Path.Combine(locked, "Old.swift"), FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            if (CanWrite(locked))
            {
                Assert.Skip("This user writes to a read-only folder, as root does.");
                return;
            }
        }

        var result = Write(Out, "swift", [Source("Board.swift", "b, changed\n"), Source("New.swift", "n\n")], []);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
        Assert.StartsWith($"The swift output Locked/Old.swift in {Out} cannot be deleted: ", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Changed, "Board.swift"),
                new FolderChange(FolderChangeKind.Missing, "New.swift"),
            ],
            result.Changes);
        Assert.Equal("b, changed\n", File.ReadAllText(Path.Combine(Out, "Board.swift")));
        Assert.True(File.Exists(Path.Combine(locked, "Old.swift")));
    }

    // A file another process holds open without sharing, which only Windows refuses to replace: a diagnostic, and the
    // rest is done.
    [Fact]
    public void A_locked_file_is_a_diagnostic_on_Windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows keeps a file from being replaced while it is open.");
            return;
        }

        Write(Out, "kotlin", [Source("Board.kt", "b\n"), Source("Row.kt", "r\n")], []);
        using var held = new FileStream(Path.Combine(Out, "Board.kt"), FileMode.Open, FileAccess.Read, FileShare.None);

        var result = Write(Out, "kotlin", [Source("Board.kt", "b, changed\n"), Source("Row.kt", "r, changed\n")], []);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
        Assert.StartsWith($"The kotlin output Board.kt in {Out} cannot be written: ", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(new FolderChange(FolderChangeKind.Changed, "Row.kt"), result.Changes);
        Assert.False(File.Exists(Path.Combine(Out, "Board.kt.oahu-tmp")));
    }

    // Checking names each difference and changes nothing, times included; a folder that is not there is not made.
    [Fact]
    public void Checking_names_each_difference_and_changes_nothing()
    {
        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Missing, ".gitattributes"),
                new FolderChange(FolderChangeKind.Missing, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Missing, "Board.swift"),
            ],
            Check(Out, "swift", [Source("Board.swift", "b\n")], []).Changes);
        Assert.False(Directory.Exists(Out));

        Write(Out, "swift", [Source("Board.swift", "b\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n")], []);
        File.WriteAllText(Path.Combine(Out, "Models", "Extra.swift"), "e");
        Directory.CreateDirectory(Path.Combine(Out, "EmptyFolder"));
        foreach (var path in Directory.EnumerateFiles(Out, "*", SearchOption.AllDirectories).Append(Path.Combine(Out, ".oahu-generated")))
            File.SetLastWriteTimeUtc(path, Old);
        var before = Snapshot(Out);

        var result = Check(Out, "swift", [Source("Board.swift", "b, changed\n"), Source("Models/Row.swift", "r\n"), Source("New.swift", "n\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.False(result.IsCurrent);
        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Changed, "Board.swift"),
                new FolderChange(FolderChangeKind.Stale, "Gone.swift"),
                new FolderChange(FolderChangeKind.Stale, "Models/Extra.swift"),
                new FolderChange(FolderChangeKind.Missing, "New.swift"),
            ],
            result.Changes);
        Assert.Equal(before, Snapshot(Out));
        Assert.True(Check(Out, "swift", [Source("Board.swift", "b\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n"), Source("Models/Extra.swift", "e")], []).Changes
            .SequenceEqual([new FolderChange(FolderChangeKind.Changed, ".oahu-generated")]));
    }

    // What a run that stopped part way can leave: the marker of the new plan, written first; a planned file of its old
    // bytes and one missing; a stale file; a staged file. A check says it is not current, and the next write repairs it.
    [Fact]
    public void A_run_that_stopped_part_way_is_repaired_by_the_next()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Old.swift", "o\n")], []);
        OutputFile[] plan = [Source("A.swift", "a, new\n"), Source("B.swift", "b\n")];
        File.WriteAllText(Path.Combine(Out, ".oahu-generated"), "oahu-generated 1\ntool AdamE.Oahu.Build\nlanguage swift\nfile A.swift\nfile B.swift\n");
        File.WriteAllText(Path.Combine(Out, "B.swift.oahu-tmp"), "b");

        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, "A.swift"),
                new FolderChange(FolderChangeKind.Missing, "B.swift"),
                new FolderChange(FolderChangeKind.Stale, "B.swift.oahu-tmp"),
                new FolderChange(FolderChangeKind.Stale, "Old.swift"),
            ],
            Check(Out, "swift", plan, []).Changes);

        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);

        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
        Assert.Equal([".gitattributes", ".oahu-generated", "A.swift", "B.swift"], Listing(Out));
    }

    // A marker that cannot be written stops the run before anything else is touched: a folder must never hold this
    // tool's files without its marker, which every later run would refuse. Here a folder at the marker's staged name
    // keeps it from being written.
    [Fact]
    public void A_marker_that_cannot_be_written_stops_the_run()
    {
        Write(Out, "swift", [Source("Old.swift", "o\n")], []);
        Directory.CreateDirectory(Path.Combine(Out, ".oahu-generated.oahu-tmp", "Inside"));
        var before = Snapshot(Out);

        var result = Write(Out, "swift", [Source("New.swift", "n\n")], []);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
        Assert.StartsWith($"The output .oahu-generated in {Out} cannot be written: ", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(result.Changes);
        Assert.Equal(before, Snapshot(Out));
    }

    public static TheoryData<string, bool> StagedMarkers => new()
    {
        { ".oahu-generated.oahu-tmp", true },
        { ".oahu-generated.oahu-tmp,Notes.txt", false },
        { "Board.swift.oahu-tmp", false },
        { ".oahu-generated.oahu-tmp/", false },
        { "Models/.oahu-generated.oahu-tmp", false },
    };

    // A run that stopped while it staged the marker of a new or empty folder leaves the marker's staged file alone,
    // which is taken as empty. Nothing else is: another staged file, the staged name as a folder or deeper in, or the
    // staged marker beside anything else, is a folder this tool cannot tell from a user's, and is refused.
    [Theory]
    [MemberData(nameof(StagedMarkers))]
    public void A_folder_that_holds_only_the_staged_marker_is_empty(string held, bool taken)
    {
        foreach (var path in held.Split(','))
        {
            var native = Path.Combine(Out, path.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(path.EndsWith('/') ? native : Path.GetDirectoryName(native)!);
            if (!path.EndsWith('/'))
                File.WriteAllText(native, "oahu-generated 1\ntool AdamE.Oahu.Build\nlang");
        }

        var result = Write(Out, "swift", [Source("Board.swift", "b\n")], []);

        if (taken)
        {
            Assert.Empty(result.Diagnostics);
            Assert.Equal([".gitattributes", ".oahu-generated", "Board.swift"], Listing(Out));
        }
        else
        {
            Assert.Equal(NativeRules.FolderRefused, Assert.Single(result.Diagnostics).Id);
            Assert.DoesNotContain(".oahu-generated", Listing(Out));
        }
    }

    // A link where a planned folder goes that cannot be deleted is not written through: the planned file in it is a
    // diagnostic, and nothing lands where the link leads. On Unix, where a read-only folder keeps its entries.
    [Fact]
    public void A_link_that_cannot_be_deleted_is_not_written_through()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Only on Unix does a read-only folder keep a link in it from being deleted.");
            return;
        }

        Write(Out, "swift", [Source("A/Keep.swift", "k\n")], []);
        var outside = _directory.CreateSubdirectory("outside");
        if (!TryLink(() => Directory.CreateSymbolicLink(Path.Combine(Out, "A", "Models"), outside.FullName)))
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
            return;
        }

        File.SetUnixFileMode(Path.Combine(Out, "A"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        if (CanWrite(Path.Combine(Out, "A")))
        {
            Assert.Skip("This user writes to a read-only folder, as root does.");
            return;
        }

        var result = Write(Out, "swift", [Source("A/Keep.swift", "k\n"), Source("A/Models/Row.swift", "r\n"), Source("B.swift", "b\n")], []);

        Assert.Equal(
            [
                $"The swift output A/Models in {Out} cannot be deleted: ",
                $"The swift output A/Models/Row.swift in {Out} is not written: A/Models, in its way, could not be deleted, and nothing is written through it.",
            ],
            result.Diagnostics.Select(diagnostic => diagnostic.Message.Contains("cannot be deleted", StringComparison.Ordinal)
                ? diagnostic.Message[..(diagnostic.Message.IndexOf(": ", StringComparison.Ordinal) + 2)]
                : diagnostic.Message));
        Assert.Contains(new FolderChange(FolderChangeKind.Missing, "B.swift"), result.Changes);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside.FullName));
    }

    // A marker with carriage returns before its line feeds, as a checkout that converts line breaks writes it, is
    // this tool's, current, and not written again.
    [Fact]
    public void A_marker_with_carriage_returns_is_current_and_kept()
    {
        OutputFile[] plan = [Source("Board.swift", "b\n")];
        Write(Out, "swift", plan, []);
        var marker = Path.Combine(Out, ".oahu-generated");
        File.WriteAllText(marker, File.ReadAllText(marker).Replace("\n", "\r\n", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(marker, Old);
        var before = Snapshot(Out);

        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
        var result = Write(Out, "swift", plan, []);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.Changes);
        Assert.Equal(before, Snapshot(Out));
        Assert.Equal([new FolderChange(FolderChangeKind.Changed, ".oahu-generated")], Check(Out, "swift", [.. plan, Source("Row.swift", "r\n")], []).Changes.Take(1));
    }

    // The diagnostics of paths no file system takes are in ordinal order of the paths too, whatever order they are
    // planned in.
    [Fact]
    public void The_order_of_the_plan_does_not_change_the_order_of_diagnostics()
    {
        OutputFile[] plan = [Source("9Z.swift", "z"), Source("Fine.swift", "f"), Source("9A.swift", "a")];

        var one = Write(Out, "swift", plan, []);
        var two = Write(Out, "swift", plan.Reverse(), []);

        Assert.Equal(2, one.Diagnostics.Length);
        Assert.Contains("\"9A\"", one.Diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Equal(one, two);
    }

    // The Git attributes are the tool's, as the marker is: one someone changed or put there is written over, with the
    // planned files' changes; one missing, as in a folder written before the tool wrote them, is added; a check names
    // either.
    [Theory]
    [InlineData("* text=auto\n")]
    [InlineData(null)]
    public void The_Git_attributes_are_written_again_when_changed_or_missing(string? there)
    {
        var kind = there is null ? FolderChangeKind.Missing : FolderChangeKind.Changed;
        OutputFile[] plan = [Source("Board.swift", "b\n")];
        Write(Out, "swift", plan, []);
        var attributes = Path.Combine(Out, ".gitattributes");
        if (there is null)
            File.Delete(attributes);
        else
            File.WriteAllText(attributes, there);

        Assert.Equal([new FolderChange(kind, ".gitattributes")], Check(Out, "swift", plan, []).Changes);
        var result = Write(Out, "swift", [.. plan, Source("Row.swift", "r\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            [new FolderChange(kind, ".gitattributes"), new FolderChange(FolderChangeKind.Changed, ".oahu-generated"), new FolderChange(FolderChangeKind.Missing, "Row.swift")],
            result.Changes);
        Assert.Equal(GitAttributes, File.ReadAllText(attributes));
        Assert.True(Check(Out, "swift", [.. plan, Source("Row.swift", "r\n")], []).IsCurrent);
    }

    // No planned file can take the Git attributes' name, at the top or deeper: no name of the plan starts with a dot.
    [Theory]
    [InlineData(".gitattributes")]
    [InlineData("Models/.gitattributes")]
    public void A_plan_cannot_name_the_Git_attributes(string path)
    {
        var result = Write(Out, "swift", [Source(path, "* text\n")], []);

        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(EmitRules.UnusablePath, diagnostic.Id));
        Assert.False(Directory.Exists(Out));
    }

    // Git attributes that cannot be written stop the run before any planned file is written, as Git could change its
    // line breaks: here a folder at their name holds a file that cannot be deleted, read-only on Windows and in a
    // read-only folder on Unix.
    [Fact]
    public void Git_attributes_that_cannot_be_written_stop_the_run()
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        File.Delete(Path.Combine(Out, ".gitattributes"));
        var locked = Directory.CreateDirectory(Path.Combine(Out, ".gitattributes", "Locked")).FullName;
        File.WriteAllText(Path.Combine(locked, "Kept.txt"), "kept");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(Path.Combine(locked, "Kept.txt"), FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            if (CanWrite(locked))
            {
                Assert.Skip("This user writes to a read-only folder, as root does.");
                return;
            }
        }

        var result = Write(Out, "swift", [Source("Board.swift", "b, changed\n")], []);

        Assert.Equal(
            [
                $"The swift output .gitattributes/Locked/Kept.txt in {Out} cannot be deleted: ",
                $"The output .gitattributes in {Out} is not written: what is at its name could not be deleted, and nothing is written through it.",
            ],
            result.Diagnostics.Select(diagnostic => diagnostic.Message.Contains("cannot be deleted", StringComparison.Ordinal)
                ? diagnostic.Message[..(diagnostic.Message.IndexOf(": ", StringComparison.Ordinal) + 2)]
                : diagnostic.Message));
        Assert.Equal("b\n", File.ReadAllText(Path.Combine(Out, "Board.swift")));
    }

    // The round trip the Git attributes are for: a folder committed to a repository that converts line breaks, by
    // core.autocrlf and by a .gitattributes above, and checked out again, is current. Where git can be run.
    [Fact]
    public void A_folder_committed_and_checked_out_by_Git_is_current()
    {
        var repository = _directory.CreateSubdirectory("repository").FullName;
        var folder = Path.Combine(repository, "out");
        OutputFile[] plan = [Source("Board.swift", "struct Board {}\n"), Source("Models/Row.swift", "struct Row {}\n")];
        if (!Git(repository, "init", "-q"))
        {
            Assert.Skip("git cannot be run here.");
            return;
        }

        File.WriteAllText(Path.Combine(repository, ".gitattributes"), "* text eol=crlf\n");
        File.WriteAllText(Path.Combine(repository, "Beside.txt"), "converted\n");
        Assert.Empty(Write(folder, "swift", plan, []).Diagnostics);
        Assert.True(Git(repository, "add", "-A"));
        Assert.True(Git(repository, "commit", "-q", "-m", "Generated"));
        Directory.Delete(folder, recursive: true);
        File.Delete(Path.Combine(repository, "Beside.txt"));
        Assert.True(Git(repository, "checkout", "-q", "--", "."));

        Assert.Equal("converted\r\n", File.ReadAllText(Path.Combine(repository, "Beside.txt")));
        Assert.True(Check(folder, "swift", plan, []).IsCurrent);
    }

    // The order files are planned in changes nothing: not the result, not the marker's bytes.
    [Fact]
    public void The_order_of_the_plan_changes_nothing()
    {
        OutputFile[] plan = [Source("Z.swift", "z"), Source("a/B.swift", "b"), Source("A.swift", "a"), Source("B/A.swift", "c")];
        var other = Path.Combine(_directory.FullName, "other");

        var one = Write(Out, "swift", plan, []);
        var two = Write(other, "swift", plan.Reverse(), []);

        Assert.Equal(one, two);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Out, ".oahu-generated")), File.ReadAllBytes(Path.Combine(other, ".oahu-generated")));
        Assert.Equal(["A.swift", "B/A.swift", "Z.swift", "a/B.swift"], one.Changes.Skip(2).Select(change => change.Path));
    }

    // The folder's diagnostics have IDs of the core's range and of the emitters' common range, none of them twice.
    [Fact]
    public void The_folder_s_IDs_are_in_their_ranges_and_differ()
    {
        static int[] Ids(Type type) => [.. type.GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Select(field => int.Parse(((string)field.GetRawConstantValue()!)["OAHU".Length..], CultureInfo.InvariantCulture))];

        Assert.All(Ids(typeof(NativeRules)), id => Assert.InRange(id, 200, 229));
        Assert.All(Ids(typeof(EmitRules)), id => Assert.InRange(id, 230, 259));
        int[] all = [.. Ids(typeof(NativeRules)), .. Ids(typeof(EmitRules))];
        Assert.Equal(all.Length, all.Distinct().Count());
    }

    private static FolderResult Write(string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs) =>
        OwnedFolder.Write(folder, language, files, inputs, TestContext.Current.CancellationToken);

    private static FolderResult Check(string folder, string language, IEnumerable<OutputFile> files, IEnumerable<string> inputs) =>
        OwnedFolder.Check(folder, language, files, inputs, TestContext.Current.CancellationToken);

    // A file in the folder, or in a folder in it, from a path whose parts are set apart by /.
    private static OutputFile Source(string path, string text)
    {
        var parts = path.Split('/');
        var name = parts[^1];
        var dot = name.LastIndexOf('.');
        return new OutputFile(new OutputPath(parts[..^1].ToImmutableArray(), name[..dot], name[dot..]), text);
    }

    // Every entry under the folder, by its path, without following a link, in ordinal order.
    private static string[] Listing(string folder) =>
        [.. Walk(new DirectoryInfo(folder), "").Select(entry => entry.Path).Order(StringComparer.Ordinal)];

    // Every entry with what it holds and its time, so that a snapshot equals another only when nothing changed.
    private static string Snapshot(string folder) =>
        string.Join("\n", Walk(new DirectoryInfo(folder), "").OrderBy(entry => entry.Path, StringComparer.Ordinal).Select(entry =>
            entry.Info switch
            {
                { LinkTarget: { } target } => $"{entry.Path} -> {target}",
                FileInfo file => $"{entry.Path} {Convert.ToHexString(File.ReadAllBytes(file.FullName))} {file.LastWriteTimeUtc.Ticks}",
                _ => $"{entry.Path}/",
            }));

    private static IEnumerable<(string Path, FileSystemInfo Info)> Walk(DirectoryInfo folder, string relative)
    {
        if (!folder.Exists)
            yield break;

        foreach (var info in folder.EnumerateFileSystemInfos())
        {
            var path = relative.Length == 0 ? info.Name : relative + "/" + info.Name;
            yield return (path, info);
            if (info is DirectoryInfo inner && info.LinkTarget is null)
            {
                foreach (var entry in Walk(inner, path))
                    yield return entry;
            }
        }
    }

    // Runs git in the folder, with no configuration but the repository's own and line breaks converted on checkout;
    // false when it fails or cannot be run.
    private static bool Git(string folder, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])["-c", "core.autocrlf=true", "-c", "user.name=Oahu", "-c", "user.email=oahu@example.invalid", "-c", "commit.gpgsign=false", .. arguments])
            start.ArgumentList.Add(argument);
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        try
        {
            using var process = System.Diagnostics.Process.Start(start)!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool TryLink(Action link)
    {
        try
        {
            link();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, "probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
