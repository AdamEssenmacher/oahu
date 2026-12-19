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
/// entry is a read-only folder on Unix and a read-only file on Windows; a locked file is Windows's alone; a name that is
/// not valid UTF-8 is Linux's alone.
/// </summary>
public sealed class OwnedFolderTests : IDisposable
{
    private static readonly DateTime Old = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private const string GitAttributes =
        "# Written by AdamE.Oahu.Build, which owns this folder: Git keeps its files' bytes as written, with no line-break conversion.\n* -text\n";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-owned-folder-");

    // Whether a test ran the shell, which can make a name .NET cannot spell.
    private bool _shell;

    public void Dispose()
    {
        // .NET cannot delete a name it cannot spell.
        if (_shell)
        {
            Shell("""
                chmod -R u+rwx "$1"
                rm -rf "$1"
                """);
            return;
        }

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
            "oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile Board.swift\nfile Models/Row.swift\n",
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
                ? $"The output folder {Out} has a .oahu-generated that this tool did not write, or wrote in a format other than 2. Give the output a new or empty folder, or empty this one."
                : $"The output folder {Out} holds files, and no .oahu-generated file that says this tool owns it. The tool writes only to a folder it owns: give the output a new or empty folder, or empty this one.",
            Write(Out, "swift", [], []).Diagnostics.Single().Message);
        Assert.Equal(before, Snapshot(Out));
    }

    // Another language's folder, and a marker of another format or none this tool wrote, are refused. Format 1, of the
    // tool before the list, is refused with a message to empty the folder: its files cannot be told from a user's.
    [Theory]
    [InlineData("oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage kotlin\nfile Board.kt\n", "The output folder {0} holds the kotlin output, as its .oahu-generated file says, and not the swift output. Give the swift output a folder of its own.")]
    [InlineData("oahu-generated 1\ntool AdamE.Oahu.Build\nlanguage swift\nfile Board.kt\n", "The output folder {0} has a .oahu-generated of format 1, which an earlier build of this tool wrote, and which does not list every file the tool wrote, so the tool cannot tell its files from others. Empty the folder, and the tool takes it.")]
    [InlineData("oahu-generated 3\ntool AdamE.Oahu.Build\nlanguage swift\n", "The output folder {0} has a .oahu-generated that this tool did not write, or wrote in a format other than 2. Give the output a new or empty folder, or empty this one.")]
    [InlineData("", "The output folder {0} has a .oahu-generated that this tool did not write, or wrote in a format other than 2. Give the output a new or empty folder, or empty this one.")]
    [InlineData("oahu-generated 2\ntool Other\nlanguage swift\n", "The output folder {0} has a .oahu-generated that this tool did not write, or wrote in a format other than 2. Give the output a new or empty folder, or empty this one.")]
    [InlineData("oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile ../Board.kt\n", "The output folder {0} has a .oahu-generated that this tool did not write, or wrote in a format other than 2. Give the output a new or empty folder, or empty this one.")]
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
        "private var and var", "input that is a link in the folder",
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
                expected = $"The output folder {folder} holds the input assembly {Path.Combine(folder, "bin", "App.dll")}.";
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
                expected = $"The output folder {folder} holds the input assembly {inputs[0]}.";
                break;
            case "input that is a link in the folder":
                // The input is itself a link in the folder, to an assembly outside it: its own entry is in the folder.
                Write(folder, "swift", [Source("Board.swift", "x")], []);
                Directory.CreateDirectory(Path.Combine(folder, "bin"));
                File.WriteAllText(Path.Combine(_directory.FullName, "App.dll"), "assembly");
                if (!TryLink(() => File.CreateSymbolicLink(Path.Combine(folder, "bin", "App.dll"), Path.Combine(_directory.FullName, "App.dll"))))
                {
                    Assert.Skip("This system does not let the test make a symbolic link.");
                    return;
                }

                inputs = [Path.Combine(folder, "bin", "App.dll")];
                expected = $"The output folder {folder} holds the input assembly {inputs[0]}.";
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
                expected = $"The output folder {folder} holds the input assembly {inputs[0]}.";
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
                expected = $"The output folder {folder} holds the input assembly {inputs[0]}.";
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
    // differ is replaced. The marker, which says what is pending while a file is written, keeps its time when nothing is.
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
        Assert.NotEqual(Old, File.GetLastWriteTimeUtc(Path.Combine(Out, "B.swift")));
        Assert.Equal("b, changed\n", File.ReadAllText(Path.Combine(Out, "B.swift")));
        File.SetLastWriteTimeUtc(Path.Combine(Out, ".oahu-generated"), Old);
        Assert.Empty(Write(Out, "swift", [Source("A.swift", "a\n"), Source("B.swift", "b, changed\n"), Source("Deep/C.swift", "c\n")], []).Changes);
        Assert.Equal(Old, File.GetLastWriteTimeUtc(Path.Combine(Out, ".oahu-generated")));
    }

    // A renamed contract leaves no stale output: what the tool wrote and the plan no longer has is deleted, with the
    // folders that empties. What the tool did not write is
    // left, and named in a warning: a user's file, a user's empty folder, and a folder that still holds a user's file.
    [Fact]
    public void Only_what_the_tool_wrote_is_deleted_with_the_folders_it_empties()
    {
        Write(Out, "swift", [Source("Download.swift", "d\n"), Source("Models/Download/Row.swift", "r\n"), Source("Models/Gone/Old.swift", "o\n"), Source("Models/Keep.swift", "k\n")], []);
        File.WriteAllText(Path.Combine(Out, "Notes.txt"), "mine");
        File.WriteAllText(Path.Combine(Out, "Models", "Download", "Mine.swift"), "mine");
        Directory.CreateDirectory(Path.Combine(Out, "Empty", "Deeper"));

        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Stale, "Download.swift"),
                new FolderChange(FolderChangeKind.Stale, "Models/Download/Row.swift"),
                new FolderChange(FolderChangeKind.Stale, "Models/Gone/Old.swift"),
                new FolderChange(FolderChangeKind.Missing, "Upload.swift"),
            ],
            Check(Out, "swift", [Source("Upload.swift", "u\n"), Source("Models/Keep.swift", "k\n")], []).Changes);

        var check = Check(Out, "swift", [Source("Upload.swift", "u\n"), Source("Models/Keep.swift", "k\n")], []);
        var result = Write(Out, "swift", [Source("Upload.swift", "u\n"), Source("Models/Keep.swift", "k\n")], []);

        Assert.Equal(result.Diagnostics, check.Diagnostics);

        Assert.Equal(
            [
                new NativeDiagnostic(NativeRules.UnexpectedEntries, NativeSeverity.Warning,
                    $"The swift output folder {Out} holds what the tool did not write, which it leaves: Models/Download/Mine.swift, Notes.txt. " +
                    "Move it out of the folder, as a build that takes every source file in it would compile it.", null),
            ],
            result.Diagnostics);
        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Stale, "Download.swift"),
                new FolderChange(FolderChangeKind.Stale, "Models/Download/Row.swift"),
                new FolderChange(FolderChangeKind.Stale, "Models/Gone/Old.swift"),
                new FolderChange(FolderChangeKind.Missing, "Upload.swift"),
            ],
            result.Changes);
        Assert.Equal(
            [".gitattributes", ".oahu-generated", "Empty", "Empty/Deeper", "Models", "Models/Download", "Models/Download/Mine.swift", "Models/Keep.swift", "Notes.txt", "Upload.swift"],
            Listing(Out));
        Assert.Equal("oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile Models/Keep.swift\nfile Upload.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")));
    }

    // A warning names at most ten entries, and counts the rest.
    [Fact]
    public void The_warning_names_ten_and_counts_the_rest()
    {
        Directory.CreateDirectory(Out);
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        foreach (var index in Enumerable.Range(0, 12))
            File.WriteAllText(Path.Combine(Out, $"Mine{index:00}.txt"), "mine");

        var diagnostic = Assert.Single(Write(Out, "swift", [Source("Board.swift", "b\n")], []).Diagnostics);

        Assert.Equal(NativeRules.UnexpectedEntries, diagnostic.Id);
        Assert.Contains("Mine00.txt, Mine01.txt, Mine02.txt, Mine03.txt, Mine04.txt, Mine05.txt, Mine06.txt, Mine07.txt, Mine08.txt, Mine09.txt, and 2 more.", diagnostic.Message, StringComparison.Ordinal);
    }

    // On Linux .NET reads a name that is not valid UTF-8 with U+FFFD in place of what it cannot read, so f\377.kt and
    // f\376.kt both read as f\uFFFD.kt (#938). That path is one entry: a check, a rehearsal and a write each name it
    // once, as what the tool did not write, and leave both names.
    [Fact]
    public void Two_files_whose_names_read_as_one_are_named_once() =>
        NamedOnce("f\uFFFD.kt", """
            touch "$(printf 'f\377.kt')" "$(printf 'f\376.kt')"
            """);

    // So are two folders, neither looked into, as no folder is at the path they read as.
    [Fact]
    public void Two_folders_whose_names_read_as_one_are_named_once() =>
        NamedOnce("d\uFFFD", """
            mkdir "$(printf 'd\377')" "$(printf 'd\376')"
            touch "$(printf 'd\377/A.kt')" "$(printf 'd\376/A.kt')"
            """);

    // So are a file named x\uFFFD and a folder named x\377, whichever the listing gives first. The file is the entry: the
    // folder would be listed by the path they read as, which is the file's.
    [Fact]
    public void A_file_and_a_folder_whose_names_read_as_one_are_named_once() =>
        NamedOnce("x\uFFFD", """
            touch "$(printf 'x\357\277\275')"
            mkdir "$(printf 'x\377')"
            """);

    // A folder that cannot be listed, beside a folder whose name reads as its own: .NET takes both for the one folder,
    // which the tool lists once, and names once as a folder it cannot list.
    [Fact]
    public void A_folder_that_cannot_be_listed_beside_one_whose_name_reads_as_its_own_is_named_once()
    {
        OutputFile[] plan = [Source("Board.kt", "class Board\n")];
        Write(Out, "kotlin", plan, []);
        Shell("""
            mkdir "$(printf 'd\377')"
            """);
        Directory.CreateDirectory(Path.Combine(Out, "d\uFFFD"));
        if (!MakeUnreadable(Path.Combine(Out, "d\uFFFD")))
            return;

        FolderResult[] results =
        [
            Check(Out, "kotlin", plan, []),
            OwnedFolder.Rehearse(Out, "kotlin", plan, [], TestContext.Current.CancellationToken),
            Write(Out, "kotlin", plan, []),
        ];
        foreach (var result in results)
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
            Assert.StartsWith($"The kotlin output folder d\uFFFD in {Out} cannot be listed", diagnostic.Message, StringComparison.Ordinal);
        }
    }

    // Makes names by the shell in a folder the tool wrote; then a check, a rehearsal and a write each give the one
    // warning that names the path they read as, and leave every name.
    private void NamedOnce(string path, string make)
    {
        OutputFile[] plan = [Source("Board.kt", "class Board\n")];
        Write(Out, "kotlin", plan, []);
        var before = Shell(make + "\nls -A -b -R");
        var warning = new NativeDiagnostic(NativeRules.UnexpectedEntries, NativeSeverity.Warning,
            $"The kotlin output folder {Out} holds what the tool did not write, which it leaves: {path}. " +
            "Move it out of the folder, as a build that takes every source file in it would compile it.", null);

        Assert.Equal([warning], Check(Out, "kotlin", plan, []).Diagnostics);
        Assert.Equal([warning], OwnedFolder.Rehearse(Out, "kotlin", plan, [], TestContext.Current.CancellationToken).Diagnostics);
        Assert.Equal([warning], Write(Out, "kotlin", plan, []).Diagnostics);
        Assert.Equal(before, Shell("ls -A -b -R"));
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

    // A name that ends in the staged suffix, in any letter case, is the tool's, for what it stages: no planned folder
    // or file may have one. The owned folder's other names start with a dot, which no folder or stem may.
    [Theory]
    [InlineData("Models.oahu-tmp")]
    [InlineData("Models.OAHU-TMP")]
    [InlineData("a.Oahu-Tmp")]
    public void A_folder_named_as_the_tool_stages_is_refused(string folder)
    {
        var problem = Assert.Single(new OutputPath(ImmutableArray.Create(folder), "Board", ".swift").Problems());

        Assert.Equal(EmitRules.UnusablePath, problem.Rule);
        Assert.Equal($"the output path has a folder named \"{folder}\", and a name that ends in .oahu-tmp, in any letter case, is the tool's, " +
            "for what it stages in the output folder", problem.Problem);
    }

    [Theory]
    [InlineData(".oahu-generated")]
    [InlineData(".OAHU-GENERATED")]
    [InlineData(".gitattributes")]
    [InlineData(".oahu-generated.oahu-tmp")]
    public void A_name_the_owned_folder_has_is_refused(string name)
    {
        Assert.Contains(new OutputPath(ImmutableArray.Create(name), "Board", ".swift").Problems(), problem => problem.Rule == EmitRules.UnusablePath);
        Assert.Contains(new OutputPath([], name, ".swift").Problems(), problem => problem.Rule == EmitRules.UnusablePath);
    }

    // The sequences of reviews raf:d2e7827ad6 and raf:2862d5506d: a plan with a folder at a planned folder's or a
    // planned file's staged name is refused before anything is touched, writing and checking.
    [Theory]
    [InlineData("Models/X.swift", "Models.oahu-tmp/Y.swift", "Models.oahu-tmp")]
    [InlineData("A.swift", "A.swift.oahu-tmp/B.swift", "A.swift.oahu-tmp")]
    [InlineData("Models/X.swift", "Models.Oahu-Tmp/Y.swift", "Models.Oahu-Tmp")]
    public void A_plan_with_a_staged_name_is_refused_and_nothing_is_touched(string one, string other, string folder)
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        Directory.CreateDirectory(Path.Combine(Out, "Models.oahu-tmp"));
        var before = Snapshot(Out);
        OutputFile[] plan = [Source("Board.swift", "b\n"), Source(one, "1\n"), Source(other, "2\n")];

        foreach (var result in new[] { Write(Out, "swift", plan, []), Check(Out, "swift", plan, []) })
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(EmitRules.UnusablePath, diagnostic.Id);
            Assert.Equal($"[swift] the output path has a folder named \"{folder}\", and a name that ends in .oahu-tmp, in any letter case, is the tool's, " +
                "for what it stages in the output folder.", diagnostic.Message);
        }

        Assert.Equal(before, Snapshot(Out));
    }

    // A folder at a planned folder's staged name that holds a file someone put there is not the tool's to rename: it is
    // left, the file named as unexpected, and the planned folder is made beside it.
    [Fact]
    public void A_staged_name_folder_holding_a_users_file_is_left_and_named()
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        Directory.CreateDirectory(Path.Combine(Out, "Models.oahu-tmp"));
        File.WriteAllText(Path.Combine(Out, "Models.oahu-tmp", "Notes.txt"), "mine\n");
        OutputFile[] plan = [Source("Board.swift", "b\n"), Source("Models/X.swift", "x\n")];

        var check = Check(Out, "swift", plan, []);
        Assert.Equal(NativeRules.UnexpectedEntries, Assert.Single(check.Diagnostics).Id);
        Assert.Equal([new FolderChange(FolderChangeKind.Changed, ".oahu-generated"), new FolderChange(FolderChangeKind.Missing, "Models/X.swift")], check.Changes);

        var result = Write(Out, "swift", plan, []);
        Assert.Equal(check.Diagnostics, result.Diagnostics);
        Assert.Equal("x\n", File.ReadAllText(Path.Combine(Out, "Models", "X.swift")));
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(Out, "Models.oahu-tmp", "Notes.txt")));
    }

    // A clear folder at a staged name whose planned folder is there, or that no planned folder has, is left, and a
    // check finds the folder current.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_clear_staged_name_folder_not_wanted_is_left(bool modelsPlanned)
    {
        OutputFile[] plan = modelsPlanned ? [Source("Board.swift", "b\n"), Source("Models/X.swift", "x\n")] : [Source("Board.swift", "b\n")];
        Write(Out, "swift", plan, []);
        Directory.CreateDirectory(Path.Combine(Out, "Models.oahu-tmp"));

        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);

        Assert.True(Directory.Exists(Path.Combine(Out, "Models.oahu-tmp")));
        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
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

    // Links, where this system lets the test make them: a link is never the tool's, a listed file replaced by one
    // included. None is deleted, and what it leads to keeps its bytes; a planned path at a link, or under one, is taken.
    [Fact]
    public void A_link_is_never_deleted_or_written_through()
    {
        Write(Out, "swift", [Source("Board.swift", "b\n"), Source("Row.swift", "r\n")], []);
        var outside = _directory.CreateSubdirectory("outside");
        File.WriteAllText(Path.Combine(outside.FullName, "Precious.swift"), "precious");
        File.Delete(Path.Combine(Out, "Row.swift"));
        if (!TryLink(() => Directory.CreateSymbolicLink(Path.Combine(Out, "Linked"), outside.FullName)) ||
            !TryLink(() => File.CreateSymbolicLink(Path.Combine(Out, "Row.swift"), Path.Combine(outside.FullName, "Precious.swift"))))
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
            return;
        }

        var check = Check(Out, "swift", [Source("Board.swift", "b\n")], []);
        Assert.Equal([new FolderChange(FolderChangeKind.Changed, ".oahu-generated")], check.Changes);
        Assert.Contains("which it leaves: Linked, Row.swift.", Assert.Single(check.Diagnostics).Message, StringComparison.Ordinal);

        var result = Write(Out, "swift", [Source("Board.swift", "b\n")], []);

        Assert.Equal(NativeRules.UnexpectedEntries, Assert.Single(result.Diagnostics).Id);
        Assert.Equal([".gitattributes", ".oahu-generated", "Board.swift", "Linked", "Row.swift"], Listing(Out));
        Assert.NotNull(new FileInfo(Path.Combine(Out, "Row.swift")).LinkTarget);
        Assert.Equal("oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile Board.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")));
        var before = Snapshot(_directory.FullName);

        foreach (var (plan, taken, link) in new[] { ("Row.swift", "Row.swift", "Row.swift"), ("Linked/Inside.swift", "Linked/Inside.swift", "Linked") })
        {
            var refused = Write(Out, "swift", [Source("Board.swift", "b\n"), Source(plan, "x\n")], []);

            Assert.Equal(
                [new NativeDiagnostic(NativeRules.PathTaken, NativeSeverity.Error,
                    $"The swift output {taken} in {Out} cannot be written: {link} is a link, which the tool does not write through. Move it out of the folder.", null)],
                refused.Diagnostics);
            Assert.Empty(refused.Changes);
        }

        Assert.Equal(before, Snapshot(_directory.FullName));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(outside.FullName, "Precious.swift")));
    }

    public static TheoryData<string, string, string> TakenPaths => new()
    {
        { "Row.swift", "Row.swift", "Row.swift is a file the tool did not write" },
        { "row.swift", "Row.swift", "row.swift is a file the tool did not write" },
        { "Models", "Models/Row.swift", "Models is a file the tool did not write" },
        { "Row.swift/Notes.txt", "Row.swift", "Row.swift is a folder the tool did not make" },
        { "row.swift/Notes.txt", "Row.swift", "row.swift is a folder whose name is Row.swift in other letter case" },
        { "Row.swift.oahu-tmp", "Row.swift", "Row.swift.oahu-tmp is a file the tool did not write" },
    };

    // A planned path where something stands that the tool did not write is an error, writing and checking, and
    // nothing is written: a user's file, the same in other letter case (one path on a file system that ignores case,
    // and refused on every one), a user's file where a planned folder goes, a folder holding a user's file, in either
    // letter case, and a user's file at the staged name. An empty folder there is no one's, and is cleared.
    [Theory]
    [MemberData(nameof(TakenPaths))]
    public void A_planned_path_that_is_taken_is_an_error_and_nothing_is_written(string held, string planned, string message)
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Out, held))!);
        File.WriteAllText(Path.Combine(Out, held), "mine");
        var before = Snapshot(Out);

        foreach (var result in new[] { Write(Out, "swift", [Source("Board.swift", "b, changed\n"), Source(planned, "x\n")], []), Check(Out, "swift", [Source("Board.swift", "b, changed\n"), Source(planned, "x\n")], []) })
        {
            Assert.Equal(
                [new NativeDiagnostic(NativeRules.PathTaken, NativeSeverity.Error, $"The swift output {planned} in {Out} cannot be written: {message}. Move it out of the folder.", null)],
                result.Diagnostics);
            Assert.Empty(result.Changes);
        }

        Assert.Equal(before, Snapshot(Out));
    }

    public static TheoryData<string, string?, string> OtherSpellings => new()
    {
        { "\u212Aey.swift", "Key.swift", "Key.swift" },
        { "Stra\u00DFe.swift", "Strasse.swift", "Strasse.swift" },
        { "\u212Aeys/Notes.txt", "Keys/Row.swift", "Keys" },
        { "\u212Aey.swift.oahu-tmp", "Key.swift", "Key.swift.oahu-tmp" },
        { ".gitattribute\u017F", null, ".gitattributes" },
        { ".gitattribute\u017F.oahu-tmp", null, ".gitattributes.oahu-tmp" },
    };

    // A user's name that the file system holds as one with a planned file, a folder of it, its staged name, the Git
    // attributes or their staged name, though no letter case makes the two one, is taken, writing, checking and
    // rehearsing, and nothing is touched: macOS holds U+212A KELVIN SIGN, in Unicode's decomposed form, as K, and ß and ſ,
    // in its letter case, as ss and s. Where the file system holds the two as two names, the test is skipped (#937).
    [Theory]
    [MemberData(nameof(OtherSpellings))]
    public void A_name_the_file_system_holds_as_a_planned_one_is_taken_before_anything_is_touched(string held, string? planned, string name)
    {
        OutputFile[] plan = planned is null ? [Source("Board.swift", "b\n")] : [Source("Board.swift", "b\n"), Source(planned, "x\n")];
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        // Where the user's name is the Git attributes', the tool's are taken away, as the file system holds one of the two.
        if (name == ".gitattributes")
            File.Delete(Path.Combine(Out, ".gitattributes"));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Out, held))!);
        File.WriteAllText(Path.Combine(Out, held), "mine");
        if (!Path.Exists(Path.Combine(Out, name)))
        {
            Assert.Skip($"This file system holds {held} and {name} as two names.");
            return;
        }

        var before = Snapshot(Out);

        var rehearsal = OwnedFolder.Rehearse(Out, "swift", plan, [], TestContext.Current.CancellationToken);

        Assert.True(rehearsal.Refused);
        foreach (var result in new[] { rehearsal, Write(Out, "swift", plan, []), Check(Out, "swift", plan, []) })
        {
            Assert.Equal(
                [new NativeDiagnostic(NativeRules.PathTaken, NativeSeverity.Error, $"The swift output {planned ?? ".gitattributes"} in {Out} cannot be written: " +
                    $"the file system has something at {name}, under another spelling, that the tool did not write. Move it out of the folder.", null)],
                result.Diagnostics);
            Assert.Empty(result.Changes);
        }

        Assert.Equal(before, Snapshot(Out));
    }

    // What comes at a missing path while a write runs, after the folder was read and before the move starts, is not
    // written over: the move that would put the tool's file there fails, as a failed write does, and what came there
    // keeps its bytes (#937).
    [Theory]
    [InlineData(".oahu-generated", ".oahu-generated.oahu-tmp")]
    [InlineData(".gitattributes", ".oahu-generated")]
    [InlineData("New.swift", ".oahu-generated")]
    public void What_comes_at_a_missing_path_during_a_write_is_not_written_over(string path, string after)
    {
        if (path == ".oahu-generated")
        {
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, ".oahu-generated.oahu-tmp"), "half a marker");
        }
        else
        {
            Write(Out, "swift", [Source("Board.swift", "b\n")], []);
            if (path == ".gitattributes")
                File.Delete(Path.Combine(Out, ".gitattributes"));
        }

        var native = Path.Combine(Out, path);
        var result = OwnedFolder.Write(Out, "swift", [Source("Board.swift", "b, changed\n"), Source("New.swift", "n\n")], [], TestContext.Current.CancellationToken,
            changed =>
            {
                if (changed == after && !Path.Exists(native))
                    File.WriteAllText(native, "mine\n");
            });

        var diagnostic = Assert.Single(result.Diagnostics, each => each.Severity == NativeSeverity.Error);
        Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
        Assert.Contains($" {path} in {Out} cannot be written: ", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("mine\n", File.ReadAllText(native));
        Assert.False(Path.Exists(native + ".oahu-tmp"));
    }

    // An input assembly in the folder that the rails do not see, as no input is given here, or as it is given by
    // another Unicode form of its folder's name, which the rails do not compare, is not the tool's: it is left, and named.
    [Fact]
    public void An_input_assembly_the_rails_miss_is_left()
    {
        var folder = Path.Combine(_directory.FullName, "Caf\u00e9");
        Write(folder, "swift", [Source("Board.swift", "b\n")], []);
        Directory.CreateDirectory(Path.Combine(folder, "bin"));
        File.WriteAllText(Path.Combine(folder, "bin", "App.dll"), "assembly");

        foreach (var inputs in new[] { Array.Empty<string>(), [Path.Combine(_directory.FullName, "Cafe\u0301", "bin", "App.dll")] })
        {
            var result = Write(folder, "swift", [Source("Row.swift", "r\n")], inputs);

            Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == NativeSeverity.Error && diagnostic.Id != NativeRules.FolderRefused);
            Assert.Equal("assembly", File.ReadAllText(Path.Combine(folder, "bin", "App.dll")));
        }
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
                new FolderChange(FolderChangeKind.Changed, "Board.swift"),
                new FolderChange(FolderChangeKind.Missing, "New.swift"),
            ],
            result.Changes);
        Assert.Equal("b, changed\n", File.ReadAllText(Path.Combine(Out, "Board.swift")));
        Assert.True(File.Exists(Path.Combine(locked, "Old.swift")));

        // The marker is not the plan's, so the write does not name it changed: it still says the stale file is the tool's.
        Assert.Equal(
            $"oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile Board.swift\nfolder Locked\nstale {Sha("o\n")} Locked/Old.swift\nfile New.swift\n",
            File.ReadAllText(Path.Combine(Out, ".oahu-generated")));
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

        Assert.Equal([NativeRules.UnexpectedEntries], result.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.False(result.IsCurrent);
        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, ".oahu-generated"),
                new FolderChange(FolderChangeKind.Changed, "Board.swift"),
                new FolderChange(FolderChangeKind.Stale, "Gone.swift"),
                new FolderChange(FolderChangeKind.Missing, "New.swift"),
            ],
            result.Changes);
        Assert.Equal(before, Snapshot(Out));

        // What the tool did not write, a write leaves: it is no difference, and the folder is current with it.
        var unexpected = Check(Out, "swift", [Source("Board.swift", "b\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n")], []);
        Assert.Empty(unexpected.Changes);
        Assert.Equal(
            [new NativeDiagnostic(NativeRules.UnexpectedEntries, NativeSeverity.Warning,
                $"The swift output folder {Out} holds what the tool did not write, which it leaves: Models/Extra.swift. " +
                "Move it out of the folder, as a build that takes every source file in it would compile it.", null)],
            unexpected.Diagnostics);
        Assert.True(unexpected.IsCurrent);
    }

    // What a run that stopped part way can leave: the marker listing the old files and the new, written first; a
    // planned file of its old bytes and one missing; a stale file; a staged file. A check says it is not current, and
    // the next write repairs it.
    [Fact]
    public void A_run_that_stopped_part_way_is_repaired_by_the_next()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Old.swift", "o\n")], []);
        OutputFile[] plan = [Source("A.swift", "a, new\n"), Source("B.swift", "b\n")];
        File.WriteAllText(Path.Combine(Out, ".oahu-generated"), $"oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile A.swift\npending {Sha("a, new\n")} A.swift\npending {Sha("b\n")} B.swift\nfile Old.swift\n");
        File.WriteAllText(Path.Combine(Out, "B.swift.oahu-tmp"), "b");

        Assert.Equal(
            [
                new FolderChange(FolderChangeKind.Changed, ".oahu-generated"),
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
    // tool's files without its marker, which every later run would refuse. A folder at the marker's staged name would
    // keep it from being written, so the write refuses it before it changes anything (review raf:2b23a3e3ff).
    [Fact]
    public void A_marker_that_cannot_be_written_stops_the_run()
    {
        Write(Out, "swift", [Source("Old.swift", "o\n")], []);
        Directory.CreateDirectory(Path.Combine(Out, ".oahu-generated.oahu-tmp", "Inside"));
        var before = Snapshot(Out);

        var result = Write(Out, "swift", [Source("New.swift", "n\n")], []);

        Assert.Equal(
            [new NativeDiagnostic(NativeRules.PathTaken, NativeSeverity.Error,
                $"The swift output folder {Out} cannot have its .oahu-generated written: .oahu-generated.oahu-tmp, the name it is written by, " +
                "is a folder the tool did not make. Move it out of the folder.", null)],
            result.Diagnostics);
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

    // The Git attributes are the tool's, as the marker is: its own, by their first line, with other lines, as an
    // earlier build of the tool may write them, is written again; missing, they are added; a check names either.
    [Theory]
    [InlineData("# Written by AdamE.Oahu.Build, which owns this folder: Git keeps its files' bytes as written, with no line-break conversion.\n* -text -diff\n")]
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

    // A .gitattributes at the top that the tool did not write is a user's: it is not written over, and nothing is.
    [Fact]
    public void A_users_Git_attributes_are_not_written_over()
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        File.WriteAllText(Path.Combine(Out, ".gitattributes"), "* text=auto\n");
        var before = Snapshot(Out);

        var result = Write(Out, "swift", [Source("Board.swift", "b, changed\n")], []);

        Assert.Equal(
            [new NativeDiagnostic(NativeRules.PathTaken, NativeSeverity.Error,
                $"The swift output .gitattributes in {Out} cannot be written: .gitattributes is a file the tool did not write, and not the .gitattributes this tool writes. Move it out of the folder.", null)],
            result.Diagnostics);
        Assert.Equal(before, Snapshot(Out));
    }

    // Git attributes that cannot be written stop the run before any planned file is written, as Git could change its
    // line breaks: here a folder made at their staged name, once the marker is written, keeps them from being written.
    [Fact]
    public void Git_attributes_that_cannot_be_written_stop_the_run()
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        File.Delete(Path.Combine(Out, ".gitattributes"));

        var result = OwnedFolder.Write(Out, "swift", [Source("Board.swift", "b, changed\n"), Source("Row.swift", "r\n")], [], TestContext.Current.CancellationToken,
            path => Directory.CreateDirectory(Path.Combine(Out, ".gitattributes.oahu-tmp")));

        Assert.StartsWith($"The output .gitattributes in {Out} cannot be written: ", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
        Assert.Equal("b\n", File.ReadAllText(Path.Combine(Out, "Board.swift")));
        Assert.False(File.Exists(Path.Combine(Out, "Row.swift")));
        Assert.Equal(
            $"oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile Board.swift\npending {Sha("b, changed\n")} Board.swift\npending {Sha("r\n")} Row.swift\n",
            File.ReadAllText(Path.Combine(Out, ".oahu-generated")));
    }

    // Whenever a run stops, the marker on disk says which files the tool wrote: a run cancelled once its first new file
    // is written leaves the first marker, with a file entry for each old file and a pending entry, with its hash, for
    // each new one; the file written matches its entry, so it is the tool's, and the next run deletes it when the plan
    // no longer has it, or repairs the folder when it does.
    [Fact]
    public void A_run_that_stops_leaves_a_marker_that_says_which_files_the_tool_wrote()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Old.swift", "o\n")], []);
        OutputFile[] plan = [Source("A.swift", "a, new\n"), Source("B.swift", "b\n"), Source("C.swift", "c\n")];

        Stopped(plan, after: "B.swift");

        Assert.Equal(
            $"oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile A.swift\npending {Sha("a, new\n")} A.swift\npending {Sha("b\n")} B.swift\n" +
            $"pending {Sha("c\n")} C.swift\nstale {Sha("o\n")} Old.swift\n",
            File.ReadAllText(Path.Combine(Out, ".oahu-generated")));
        Assert.Equal([".gitattributes", ".oahu-generated", "A.swift", "B.swift"], Listing(Out));

        Assert.Equal([new FolderChange(FolderChangeKind.Changed, ".oahu-generated"), new FolderChange(FolderChangeKind.Stale, "B.swift")],
            Check(Out, "swift", [Source("A.swift", "a, new\n")], []).Changes);
        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);
        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
        Assert.Equal([".gitattributes", ".oahu-generated", "A.swift", "B.swift", "C.swift"], Listing(Out));
    }

    // The sequence of review raf:6b75ca2a7b: a run stops after its first marker and before it writes a planned file;
    // then someone puts a file of their own at that path. It is not the tool's, as its bytes do not match the pending
    // entry: a later plan without it leaves it and names it, and a plan with it is refused.
    [Fact]
    public void A_file_put_at_a_pending_path_is_not_the_tools()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        Stopped([Source("A.swift", "a\n"), Source("B.swift", "b\n")], after: ".oahu-generated");
        Assert.Contains($"pending {Sha("b\n")} B.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(Out, "B.swift"), "mine\n");

        Assert.Equal([new FolderChange(FolderChangeKind.Changed, ".oahu-generated")], Check(Out, "swift", [Source("A.swift", "a\n")], []).Changes);
        var result = Write(Out, "swift", [Source("A.swift", "a\n")], []);

        Assert.Equal(NativeRules.UnexpectedEntries, Assert.Single(result.Diagnostics).Id);
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(Out, "B.swift")));
        Assert.Equal("oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\nfile A.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")));
        Assert.Equal(NativeRules.PathTaken, Assert.Single(Write(Out, "swift", [Source("A.swift", "a\n"), Source("B.swift", "b\n")], []).Diagnostics).Id);
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(Out, "B.swift")));
    }

    // A run stops once it has deleted a stale file; then someone puts a file of their own at that path. It is not the
    // tool's, as the marker says the tool's file there was one of other bytes: it is left, and named.
    [Fact]
    public void A_file_put_where_a_stale_file_was_deleted_is_not_the_tools()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Old.swift", "o\n")], []);
        Stopped([Source("A.swift", "a\n")], after: "Old.swift");
        File.WriteAllText(Path.Combine(Out, "Old.swift"), "mine\n");

        var result = Write(Out, "swift", [Source("A.swift", "a\n")], []);

        Assert.Equal(NativeRules.UnexpectedEntries, Assert.Single(result.Diagnostics).Id);
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(Out, "Old.swift")));
    }

    public static TheoryData<string, string, string> Transitions => new()
    {
        { "Row.swift/X.swift", "Row.swift", "Row.swift/X.swift" },
        { "Row.swift", "Row.swift/X.swift", "Row.swift" },
    };

    // A folder of the tool's that becomes a file, and a file that becomes a folder, by a run that stops once it has
    // deleted the old: the next run finishes, as the first marker of the stopped run said the folder was the tool's to
    // remove.
    [Theory]
    [MemberData(nameof(Transitions))]
    public void A_run_that_stops_between_a_folder_and_a_file_is_finished_by_the_next(string before, string after, string stopAfter)
    {
        Write(Out, "swift", [Source(before, "old\n")], []);

        Stopped([Source(after, "new\n")], after: stopAfter);
        var result = Write(Out, "swift", [Source(after, "new\n")], []);

        Assert.Empty(result.Diagnostics);
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(Out, after)));
        Assert.True(Check(Out, "swift", [Source(after, "new\n")], []).IsCurrent);
    }

    // A folder whose name is a planned folder's in other letter case, not the tool's to remove, is taken on every file
    // system: on one that ignores case a planned file would go into it under the other name.
    [Fact]
    public void A_folder_in_other_letter_case_is_taken()
    {
        Write(Out, "swift", [Source("Board.swift", "b\n")], []);
        Directory.CreateDirectory(Path.Combine(Out, "models"));
        File.WriteAllText(Path.Combine(Out, "models", "Notes.txt"), "mine\n");
        var before = Snapshot(Out);

        var result = Write(Out, "swift", [Source("Board.swift", "b\n"), Source("Models/Row.swift", "r\n")], []);

        Assert.Equal(
            [new NativeDiagnostic(NativeRules.PathTaken, NativeSeverity.Error,
                $"The swift output Models/Row.swift in {Out} cannot be written: models is a folder whose name is Models in other letter case. Move it out of the folder.", null)],
            result.Diagnostics);
        Assert.Equal(before, Snapshot(Out));
    }

    // The sequence of review raf:0aba391f5f: a run that planned models/Draft.swift stops once it has made models and
    // staged the file in it; the next plan spells it Models. The folder is clear, as all it holds is the tool's to
    // delete, so it is re-spelled: the staged file deleted, the folder removed and made again as Models, on a file
    // system that ignores case and on one that does not; a check says what a write will do, and no error.
    [Fact]
    public void A_clear_folder_in_other_letter_case_is_respelled()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        Stopped([Source("A.swift", "a\n"), Source("models/Draft.swift", "d\n")], after: ".oahu-generated");
        Directory.CreateDirectory(Path.Combine(Out, "models"));
        File.WriteAllText(Path.Combine(Out, "models", "Draft.swift.oahu-tmp"), "d");
        OutputFile[] plan = [Source("A.swift", "a\n"), Source("Models/Draft.swift", "d\n")];

        var check = Check(Out, "swift", plan, []);
        Assert.Empty(check.Diagnostics);
        Assert.Contains(new FolderChange(FolderChangeKind.Missing, "Models/Draft.swift"), check.Changes);
        Assert.Contains(new FolderChange(FolderChangeKind.Stale, "models/Draft.swift.oahu-tmp"), check.Changes);

        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);

        Assert.Equal(["Models"], Directory.GetDirectories(Out).Select(Path.GetFileName));
        Assert.Equal(["Draft.swift"], Directory.GetFileSystemEntries(Path.Combine(Out, "Models")).Select(Path.GetFileName));
        var marker = File.ReadAllText(Path.Combine(Out, ".oahu-generated"));
        Assert.Contains("file Models/Draft.swift\n", marker, StringComparison.Ordinal);
        Assert.DoesNotContain("models/", marker, StringComparison.Ordinal);
        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
    }

    // A folder a stopped run made for a file it never wrote, at a path now planned as a file, holds nothing but what
    // the tool may delete; but the tool cannot tell it from one someone made, and removing it would lose its
    // permissions: it is taken, with a message to remove it, and nothing is touched (review raf:20365a45a0).
    [Fact]
    public void A_clear_folder_at_a_path_planned_as_a_file_is_taken_until_it_is_removed()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        Stopped([Source("A.swift", "a\n"), Source("Row.swift/X.swift", "x\n")], after: ".oahu-generated");
        Directory.CreateDirectory(Path.Combine(Out, "Row.swift"));
        File.WriteAllText(Path.Combine(Out, "Row.swift", "X.swift.oahu-tmp"), "x");
        OutputFile[] plan = [Source("A.swift", "a\n"), Source("Row.swift", "r\n")];
        var before = Snapshot(Out);

        foreach (var result in new[] { Write(Out, "swift", plan, []), Check(Out, "swift", plan, []) })
        {
            Assert.Equal(
                [new NativeDiagnostic(NativeRules.PathTaken, NativeSeverity.Error,
                    $"The swift output Row.swift in {Out} cannot be written: Row.swift is a folder with nothing in it but what the tool may delete, " +
                    "which the tool cannot tell it made, and removing it would lose its permissions. Remove the folder.", null)],
                result.Diagnostics);
        }

        Assert.Equal(before, Snapshot(Out));
        Directory.Delete(Path.Combine(Out, "Row.swift"), recursive: true);
        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);
        Assert.Equal("r\n", File.ReadAllText(Path.Combine(Out, "Row.swift")));
    }

    // A folder someone made, empty, whose name a planned folder has in other letter case is re-spelled by a rename, so
    // the folder keeps its permissions, and what is in it, a folder of nothing, goes with it; no error
    // (review raf:20365a45a0).
    [Fact]
    public void An_empty_folder_someone_made_in_other_letter_case_is_renamed_with_its_permissions()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        Directory.CreateDirectory(Path.Combine(Out, "models", "deep"));
        if (!SetPrivate(Path.Combine(Out, "models")))
            return;
        OutputFile[] plan = [Source("A.swift", "a\n"), Source("Models/X.swift", "x\n")];

        Assert.Empty(Check(Out, "swift", plan, []).Diagnostics);
        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);

        Assert.Equal(["Models"], Directory.GetDirectories(Out).Select(Path.GetFileName));
        Assert.Equal(["X.swift", "deep"], Directory.GetFileSystemEntries(Path.Combine(Out, "Models")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(IsPrivate(Path.Combine(Out, "Models")));
        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
    }

    // The tool's own folder in other letter case is re-spelled the same way: its files the plan does not have are
    // deleted, it is renamed, keeping its permissions, and the planned file is written in it.
    [Fact]
    public void The_tools_folder_in_other_letter_case_is_renamed_with_its_permissions()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("models/Row.swift", "r\n")], []);
        if (!SetPrivate(Path.Combine(Out, "models")))
            return;
        OutputFile[] plan = [Source("A.swift", "a\n"), Source("Models/Row.swift", "r\n")];

        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);

        Assert.Equal(["Models"], Directory.GetDirectories(Out).Select(Path.GetFileName));
        Assert.Equal(["Row.swift"], Directory.GetFileSystemEntries(Path.Combine(Out, "Models")).Select(Path.GetFileName));
        Assert.True(IsPrivate(Path.Combine(Out, "Models")));
        Assert.DoesNotContain("models/", File.ReadAllText(Path.Combine(Out, ".oahu-generated")), StringComparison.Ordinal);
        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
    }

    // A run that stops between the two renames leaves the folder at the planned folder's staged name; the next run
    // renames it on, never deletes it, and the folder keeps its permissions.
    [Fact]
    public void A_run_that_stops_between_the_renames_is_finished_by_the_next()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        Directory.CreateDirectory(Path.Combine(Out, "models"));
        if (!SetPrivate(Path.Combine(Out, "models")))
            return;
        OutputFile[] plan = [Source("A.swift", "a\n"), Source("Models/X.swift", "x\n")];

        Stopped(plan, after: "Models.oahu-tmp");
        Assert.Equal(["Models.oahu-tmp"], Directory.GetDirectories(Out).Select(Path.GetFileName));
        Assert.Empty(Check(Out, "swift", plan, []).Diagnostics);
        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);

        Assert.Equal(["Models"], Directory.GetDirectories(Out).Select(Path.GetFileName));
        Assert.Equal(["X.swift"], Directory.GetFileSystemEntries(Path.Combine(Out, "Models")).Select(Path.GetFileName));
        Assert.True(IsPrivate(Path.Combine(Out, "Models")));
        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
    }

    // A plan whose marker would be larger than the tool reads is refused before anything is touched.
    [Fact]
    public void A_plan_whose_marker_is_too_large_is_refused()
    {
        var plan = Enumerable.Range(0, 70_000).Select(index => Source($"F{index.ToString("D8", CultureInfo.InvariantCulture)}{new string('x', 190)}.swift", "")).ToArray();

        var result = Write(Out, "swift", plan, []);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
        Assert.StartsWith($"The swift output folder {Out} would need a .oahu-generated of ", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Out));
    }

    // A file the marker lists, to delete, that cannot be read: the run does not throw (review raf:62a63e51fa), and as
    // the marker cannot list a deleted file by its bytes, the tool cannot tell and leaves it, with its file entry, until
    // it can be read; a file entry for a path that is gone would take a file put there later as the tool's
    // (raf:7ff00aabfd).
    [Fact]
    public void A_listed_file_that_cannot_be_read_is_left_until_it_can_be()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Old.swift", "o\n")], []);
        var old = Path.Combine(Out, "Old.swift");
        if (!MakeUnreadable(old))
            return;

        foreach (var result in new[] { Write(Out, "swift", [Source("A.swift", "a\n")], []), Check(Out, "swift", [Source("A.swift", "a\n")], []) })
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
            Assert.StartsWith($"The swift output Old.swift in {Out} cannot be read, so the tool cannot keep its bytes in the .oahu-generated before it deletes it: ",
                diagnostic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(result.Changes, change => change.Path == "Old.swift");
        }

        Assert.True(File.Exists(old));
        Assert.Contains("file Old.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")), StringComparison.Ordinal);

        MakeReadable(old);
        Assert.Empty(Write(Out, "swift", [Source("A.swift", "a\n")], []).Diagnostics);
        Assert.False(File.Exists(old));
        Assert.True(Check(Out, "swift", [Source("A.swift", "a\n")], []).IsCurrent);
    }

    // The sequence of review raf:bf7f5b4b7d: a run stops once its first marker lists a pending file in a folder that is
    // not there yet; someone then makes the folder. A pending entry alone is a file not yet written, so the folder is
    // not the tool's: the next run, whose plan does not have the file, leaves it, and a check finds it current.
    [Fact]
    public void A_folder_made_for_a_file_not_yet_written_is_left()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        Stopped([Source("A.swift", "a\n"), Source("Models/Draft.swift", "d\n")], after: ".oahu-generated");
        Assert.Contains($"pending {Sha("d\n")} Models/Draft.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Out, "Models")));
        Directory.CreateDirectory(Path.Combine(Out, "Models"));

        Assert.Empty(Write(Out, "swift", [Source("A.swift", "a\n")], []).Diagnostics);

        Assert.True(Directory.Exists(Path.Combine(Out, "Models")));
        var check = Check(Out, "swift", [Source("A.swift", "a\n")], []);
        Assert.True(check.IsCurrent);
        Assert.Empty(check.Changes);
    }

    // The mirror: a folder that holds a file the tool wrote, by a run that finished or by one that stopped once the file
    // was written, is the tool's, and a plan without the file removes both.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_folder_that_held_a_file_the_tool_wrote_is_removed(bool stopped)
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        if (stopped)
            Stopped([Source("A.swift", "a\n"), Source("Models/Draft.swift", "d\n")], after: "Models/Draft.swift");
        else
            Write(Out, "swift", [Source("A.swift", "a\n"), Source("Models/Draft.swift", "d\n")], []);
        Assert.True(File.Exists(Path.Combine(Out, "Models", "Draft.swift")));

        Assert.Empty(Write(Out, "swift", [Source("A.swift", "a\n")], []).Diagnostics);

        Assert.False(Directory.Exists(Path.Combine(Out, "Models")));
        Assert.True(Check(Out, "swift", [Source("A.swift", "a\n")], []).IsCurrent);
    }

    // The marker on disk never has a file entry for a path that is not a regular file, at any step of a run that
    // deletes a file, puts a file where a folder of the tool's was, renames a folder by letter case, writes over a file
    // and writes new ones; and, when a stale file cannot be read, one that is left.
    [Fact]
    public void The_marker_never_lists_a_file_that_is_not_there()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Old.swift", "o\n"), Source("Gone.swift", "g\n"),
            Source("Row.swift/X.swift", "r\n"), Source("cases/X.swift", "x\n")], []);
        var unreadable = !OperatingSystem.IsWindows() && MakeUnreadableIfPossible(Path.Combine(Out, "Gone.swift"));
        Directory.CreateDirectory(Path.Combine(Out, "kit"));
        File.WriteAllText(Path.Combine(Out, "kit", "K.swift.oahu-tmp"), "k");
        File.AppendAllText(Path.Combine(Out, ".oahu-generated"), $"pending {Sha("k\n")} kit/K.swift\n");
        OutputFile[] plan = [Source("A.swift", "a, new\n"), Source("Row.swift", "m\n"), Source("Cases/X.swift", "x\n"), Source("New.swift", "n\n"),
            Source("Kit/K.swift", "k\n")];
        var steps = new List<string>();

        OwnedFolder.Write(Out, "swift", plan, [], TestContext.Current.CancellationToken, path =>
        {
            steps.Add(path);
            var marker = Path.Combine(Out, ".oahu-generated");
            if (!File.Exists(marker))
                return;
            foreach (var line in File.ReadAllLines(marker).Where(line => line.StartsWith("file ", StringComparison.Ordinal)))
            {
                var listed = line["file ".Length..];
                Assert.True(File.Exists(Path.Combine(Out, listed)) && !Directory.Exists(Path.Combine(Out, listed)),
                    $"After {path}, the marker lists {listed}, which is not a regular file.");
            }
        });

        Assert.Contains("Old.swift", steps);
        Assert.Contains("Row.swift", steps);
        Assert.Contains("Cases.oahu-tmp", steps);
        Assert.Contains("Kit", steps);
        Assert.Equal("k\n", File.ReadAllText(Path.Combine(Out, "Kit/K.swift")));
        Assert.Equal(["Cases"], Directory.GetDirectories(Out).Select(Path.GetFileName).Where(name => name!.Equals("cases", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(!unreadable, steps.Contains("Gone.swift"));
        Assert.Equal("x\n", File.ReadAllText(Path.Combine(Out, "Cases/X.swift")));
        if (unreadable)
            MakeReadable(Path.Combine(Out, "Gone.swift"));
    }

    // The sequence of review raf:dcd5983e99: a run stops once its first marker says a stale file is the tool's by its
    // hash; the file then cannot be read. The tool cannot tell, so it keeps the entry, leaves the file and says so;
    // once the file can be read again, the next run deletes it.
    [Fact]
    public void A_stale_file_that_cannot_be_read_keeps_its_entry_until_it_can()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Old.swift", "o\n")], []);
        Stopped([Source("A.swift", "a\n")], after: ".oahu-generated");
        var old = Path.Combine(Out, "Old.swift");
        if (!MakeUnreadable(old))
            return;

        foreach (var result in new[] { Write(Out, "swift", [Source("A.swift", "a\n")], []), Check(Out, "swift", [Source("A.swift", "a\n")], []) })
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
            Assert.StartsWith($"The swift output Old.swift in {Out} cannot be read, so the tool cannot tell whether it wrote it: ", diagnostic.Message, StringComparison.Ordinal);
        }

        Assert.True(File.Exists(old));
        Assert.Contains($"stale {Sha("o\n")} Old.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")), StringComparison.Ordinal);

        MakeReadable(old);
        Assert.Empty(Write(Out, "swift", [Source("A.swift", "a\n")], []).Diagnostics);
        Assert.False(File.Exists(old));
    }

    // A file at a pending path that cannot be read: the tool cannot tell whether it wrote it, so it is neither deleted
    // nor written over, planned or not, and its entry is kept.
    [Fact]
    public void A_pending_file_that_cannot_be_read_is_left_planned_or_not()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        Stopped([Source("A.swift", "a\n"), Source("B.swift", "b\n")], after: "B.swift");
        if (!MakeUnreadable(Path.Combine(Out, "B.swift")))
            return;

        foreach (var plan in new[] { new[] { Source("A.swift", "a\n") }, [Source("A.swift", "a\n"), Source("B.swift", "b, new\n")] })
        {
            foreach (var result in new[] { Write(Out, "swift", plan, []), Check(Out, "swift", plan, []) })
            {
                Assert.Equal(NativeRules.FileSystemFailure, Assert.Single(result.Diagnostics).Id);
                Assert.DoesNotContain(result.Changes, change => change.Path == "B.swift");
            }

            Assert.True(File.Exists(Path.Combine(Out, "B.swift")));
            Assert.Contains($"pending {Sha("b\n")} B.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")), StringComparison.Ordinal);
        }

        MakeReadable(Path.Combine(Out, "B.swift"));
        Assert.Equal("b\n", File.ReadAllText(Path.Combine(Out, "B.swift")));
    }

    // A planned file the marker lists that cannot be read: a write puts the new bytes over it by a rename, which needs
    // no read; a check cannot tell whether it is current, and says so.
    [Fact]
    public void A_planned_listed_file_that_cannot_be_read_is_written_over_and_not_current()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        if (!MakeUnreadable(Path.Combine(Out, "A.swift")))
            return;

        var check = Check(Out, "swift", [Source("A.swift", "a\n")], []);
        Assert.StartsWith($"The swift output A.swift in {Out} cannot be read, so the check cannot tell whether it is current: ",
            Assert.Single(check.Diagnostics).Message, StringComparison.Ordinal);
        Assert.False(check.IsCurrent);

        Assert.Empty(Write(Out, "swift", [Source("A.swift", "a, new\n")], []).Diagnostics);
        Assert.Equal("a, new\n", File.ReadAllText(Path.Combine(Out, "A.swift")));
    }

    // A folder in the folder that cannot be listed: the tool cannot tell what in it is its own, so nothing in it is
    // deleted or written, its entries are kept, and the rest is done; once it can be listed, the next run finishes.
    [Fact]
    public void A_folder_that_cannot_be_listed_is_left_and_the_rest_is_done()
    {
        Write(Out, "swift", [Source("A.swift", "a\n"), Source("Models/Old.swift", "o\n"), Source("Models/Row.swift", "r\n")], []);
        var models = Path.Combine(Out, "Models");
        if (!MakeUnreadable(models))
            return;
        OutputFile[] plan = [Source("A.swift", "a\n"), Source("B.swift", "b\n"), Source("Models/Row.swift", "r, new\n")];

        Assert.StartsWith($"The swift output folder Models in {Out} cannot be listed, ", Assert.Single(Check(Out, "swift", plan, []).Diagnostics).Message, StringComparison.Ordinal);
        var result = Write(Out, "swift", plan, []);

        Assert.StartsWith($"The swift output folder Models in {Out} cannot be listed, ", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
        Assert.Equal("b\n", File.ReadAllText(Path.Combine(Out, "B.swift")));
        Assert.Contains("file Models/Old.swift\n", File.ReadAllText(Path.Combine(Out, ".oahu-generated")), StringComparison.Ordinal);

        MakeReadable(models);
        Assert.Equal("r\n", File.ReadAllText(Path.Combine(models, "Row.swift")));
        Assert.Empty(Write(Out, "swift", plan, []).Diagnostics);
        Assert.False(File.Exists(Path.Combine(models, "Old.swift")));
        Assert.True(Check(Out, "swift", plan, []).IsCurrent);
    }

    // Git attributes that cannot be read: the tool cannot tell whether they are its own, so they are left, and no
    // planned file is written.
    [Fact]
    public void Git_attributes_that_cannot_be_read_stop_the_planned_files()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        if (!MakeUnreadable(Path.Combine(Out, ".gitattributes")))
            return;

        foreach (var result in new[] { Write(Out, "swift", [Source("A.swift", "a, new\n")], []), Check(Out, "swift", [Source("A.swift", "a, new\n")], []) })
        {
            Assert.StartsWith($"The swift output .gitattributes in {Out} cannot be read, ", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
        }

        Assert.Equal("a\n", File.ReadAllText(Path.Combine(Out, "A.swift")));
    }

    // A marker that cannot be read: the tool cannot tell what in the folder is its own, and touches nothing.
    [Fact]
    public void A_marker_that_cannot_be_read_touches_nothing()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        var before = Snapshot(Out);
        if (!MakeUnreadable(Path.Combine(Out, ".oahu-generated")))
            return;

        foreach (var result in new[] { Write(Out, "swift", [Source("A.swift", "a, new\n")], []), Check(Out, "swift", [Source("A.swift", "a, new\n")], []) })
        {
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FileSystemFailure, diagnostic.Id);
            Assert.StartsWith($"The output folder {Out} has a .oahu-generated that cannot be read", diagnostic.Message, StringComparison.Ordinal);
        }

        MakeReadable(Path.Combine(Out, ".oahu-generated"));
        Assert.Equal(before, Snapshot(Out));
    }

    // Makes the file unreadable when this user cannot read it so; else leaves it readable.
    private static bool MakeUnreadableIfPossible(string path)
    {
        if (OperatingSystem.IsWindows())
            return false;
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            _ = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        MakeReadable(path);
        return false;
    }

    // Makes the folder's mode 0700; false, and the test skipped, on Windows.
    private static bool SetPrivate(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A folder's permissions are checked by its Unix mode.");
            return false;
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return true;
    }

    private static bool IsPrivate(string path) =>
        !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    private static void MakeReadable(string path)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // Makes the file or folder unreadable, as mode 000 on Unix; false, and the test skipped, on Windows, or when this
    // user reads it anyway, as root does.
    private static bool MakeUnreadable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A file or folder is made unreadable by its Unix mode.");
            return false;
        }

        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            if (Directory.Exists(path))
                _ = Directory.GetFileSystemEntries(path);
            else
                _ = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        Assert.Skip("This user reads what its mode forbids, as root does.");
        return false;
    }

    // Writes the plan, and stops the run once the given path is changed on the disk, as a crash or a cancellation would.
    private void Stopped(OutputFile[] plan, string after)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Assert.Throws<OperationCanceledException>(() => OwnedFolder.Write(Out, "swift", plan, [], stop.Token, path =>
        {
            if (path == after)
                stop.Cancel();
        }));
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

    // Each case where a check and a write differ in what they refuse, or might, and the plain ones: what each sets up
    // in the folder, after a first write of Base, and the plan the run then has.
    private static readonly OutputFile[] Base = [Source("A.swift", "a\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n")];

    public static TheoryData<string> Rehearsals =>
    [
        "current", "changed", "a user's file in a folder the tool does not own", "a user's file at a planned path",
        "a planned file of the tool's that cannot be read", "a stale file of the tool's that cannot be read",
        "a pending file that cannot be read", "a folder that cannot be listed", "a folder to re-spell",
        "Git attributes that cannot be read", "a clear folder at a path planned as a file", "a stray file and an empty stray folder",
        "a marker that cannot be read",
    ];

    // Sets the case up, and gives the plan; the test is skipped where the system cannot make the case.
    private OutputFile[] Arrange(string name)
    {
        var folder = name == "a user's file in a folder the tool does not own" ? Path.Combine(_directory.FullName, "foreign") : Out;
        if (folder != Out)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Mine.swift"), "mine\n");
            return Base;
        }

        Write(Out, "swift", Base, []);
        switch (name)
        {
            case "changed":
                return [Source("A.swift", "a, new\n"), Source("Models/Row.swift", "r\n"), Source("New.swift", "n\n")];
            case "a user's file at a planned path":
                File.WriteAllText(Path.Combine(Out, "Mine.swift"), "mine\n");
                return [.. Base, Source("Mine.swift", "planned\n")];
            case "a planned file of the tool's that cannot be read":
                MakeUnreadable(Path.Combine(Out, "A.swift"));
                return [Source("A.swift", "a, new\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n")];
            case "a stale file of the tool's that cannot be read":
                MakeUnreadable(Path.Combine(Out, "Gone.swift"));
                return [Source("A.swift", "a, new\n"), Source("Models/Row.swift", "r\n")];
            case "a pending file that cannot be read":
                Stopped([.. Base, Source("B.swift", "b\n")], after: "B.swift");
                MakeUnreadable(Path.Combine(Out, "B.swift"));
                return [Source("A.swift", "a, new\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n")];
            case "a folder that cannot be listed":
                MakeUnreadable(Path.Combine(Out, "Models"));
                return [Source("A.swift", "a, new\n"), Source("Gone.swift", "g\n")];
            case "a folder to re-spell":
                return [Source("A.swift", "a\n"), Source("Gone.swift", "g\n"), Source("models/Row.swift", "r\n")];
            case "Git attributes that cannot be read":
                MakeUnreadable(Path.Combine(Out, ".gitattributes"));
                return [Source("A.swift", "a, new\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n")];
            case "a clear folder at a path planned as a file":
                Directory.CreateDirectory(Path.Combine(Out, "Clear.swift"));
                return [.. Base, Source("Clear.swift", "c\n")];
            case "a stray file and an empty stray folder":
                File.WriteAllText(Path.Combine(Out, ".DS_Store"), "finder\n");
                Directory.CreateDirectory(Path.Combine(Out, "Empty"));
                return [Source("A.swift", "a, new\n"), Source("Gone.swift", "g\n"), Source("Models/Row.swift", "r\n")];
            case "a marker that cannot be read":
                MakeUnreadable(Path.Combine(Out, ".oahu-generated"));
                return Base;
            default:
                return Base;
        }
    }

    // A rehearsal changes nothing, and refuses exactly what the write refuses: when it refuses, the write writes no
    // planned file and reports what the rehearsal did; when it does not, the write writes every planned file it can
    // tell of, and reports at least what the rehearsal did.
    [Theory]
    [MemberData(nameof(Rehearsals))]
    public void A_rehearsal_refuses_exactly_what_the_write_refuses(string name)
    {
        var plan = Arrange(name);
        var folder = name == "a user's file in a folder the tool does not own" ? Path.Combine(_directory.FullName, "foreign") : Out;
        var before = Survey(folder);

        var rehearsal = OwnedFolder.Rehearse(folder, "swift", plan, [], TestContext.Current.CancellationToken);

        Assert.Equal(before, Survey(folder));
        var refused = name is "a user's file in a folder the tool does not own" or "a user's file at a planned path" or
            "Git attributes that cannot be read" or "a clear folder at a path planned as a file" or "a marker that cannot be read";
        Assert.Equal(refused, rehearsal.Refused);

        var plannedBefore = plan.ToDictionary(file => file.Path.Relative, file => ReadIfAny(Path.Combine(folder, file.Path.Relative)));
        var written = Write(folder, "swift", plan, []);

        Assert.All(rehearsal.Diagnostics, diagnostic => Assert.Contains(diagnostic, written.Diagnostics));
        foreach (var file in plan)
        {
            var path = Path.Combine(folder, file.Path.Relative);
            if (refused)
                Assert.Equal(plannedBefore[file.Path.Relative], ReadIfAny(path));
            else if (!(name == "a folder that cannot be listed" && file.Path.Relative.StartsWith("Models/", StringComparison.Ordinal)))
                Assert.Equal(file.Text, ReadIfAny(path));
        }

        if (refused)
        {
            Assert.Equal(rehearsal.Diagnostics, written.Diagnostics);
            if (name != "Git attributes that cannot be read")
                Assert.Equal(before, Survey(folder));
        }
    }

    // The table of the remarks: for each step a write takes, a state of the disk that fails it whatever the disk does is
    // refused by the rehearsal and by the write before anything changes, with the same diagnostic; the step itself, taken
    // on a second build of the case, does fail; and a state the write recovers from, or that is in no step's way, is
    // not refused, and the write succeeds (reviews raf:5e9c4e2f60, raf:2b23a3e3ff, raf:bc697cb8db).
    [Theory]
    [MemberData(nameof(BlockedStep.Names), MemberType = typeof(BlockedStep))]
    public void Each_step_that_the_disk_would_fail_is_refused_before_any_change(string name)
    {
        var step = BlockedStep.Named(name);
        var root = _directory.CreateSubdirectory("one").FullName;
        var (folder, plan) = step.Arrange(root);
        var before = Survey(root);

        var rehearsal = OwnedFolder.Rehearse(folder, "swift", plan, [], TestContext.Current.CancellationToken);

        Assert.Equal(before, Survey(root));
        if (step.Refusal is { } refusal)
        {
            Assert.True(rehearsal.Refused);
            Assert.Equal([refusal], rehearsal.Diagnostics.Select(diagnostic => diagnostic.Id));
            Assert.Equal(rehearsal.Diagnostics, Write(folder, "swift", plan, []).Diagnostics);
            Assert.Equal(before, Survey(root));

            var (other, _) = step.Arrange(_directory.CreateSubdirectory("two").FullName);
            Assert.True(Record.Exception(() => step.Step!(other)) is IOException or UnauthorizedAccessException, "the step fails on the disk");
        }
        else
        {
            Assert.False(rehearsal.Refused);
            Assert.DoesNotContain(rehearsal.Diagnostics, diagnostic => diagnostic.Severity == NativeSeverity.Error);
            Assert.DoesNotContain(Write(folder, "swift", plan, []).Diagnostics, diagnostic => diagnostic.Severity == NativeSeverity.Error);
            Assert.All(plan, file => Assert.Equal(file.Text, File.ReadAllText(Path.Combine(folder, file.Path.Relative))));
            Assert.True(Check(folder, "swift", plan, []).IsCurrent);
        }
    }

    // A check cannot tell whether a planned file it cannot read is current, and says so; a write needs no read to put the
    // new bytes over it, so a rehearsal does not refuse it (review raf:0cb0c410a5).
    [Fact]
    public void A_planned_file_that_cannot_be_read_is_an_error_to_a_check_and_not_to_a_rehearsal()
    {
        Write(Out, "swift", [Source("A.swift", "a\n")], []);
        if (!MakeUnreadable(Path.Combine(Out, "A.swift")))
            return;

        Assert.Equal(NativeRules.FileSystemFailure, Assert.Single(Check(Out, "swift", [Source("A.swift", "a\n")], []).Diagnostics).Id);
        var rehearsal = OwnedFolder.Rehearse(Out, "swift", [Source("A.swift", "a\n")], [], TestContext.Current.CancellationToken);
        Assert.Empty(rehearsal.Diagnostics);
        Assert.False(rehearsal.Refused);
    }

    public static TheoryData<string> Leftovers =>
    [
        "nothing", "a stray file", "an empty stray folder", "a stray file in a generated folder", "a stray link",
        "a marker with carriage returns", "a stopped run", "a changed file", "a stale file", "a folder to re-spell",
    ];

    // A check answers whether a write would change anything: after a write with no error, a check of the same plan is
    // current, with the write's warning, whatever the write left; and a check finds a difference exactly when the next
    // write changes something on the disk (review raf:19aa405fef).
    [Theory]
    [MemberData(nameof(Leftovers))]
    public void A_check_finds_a_difference_exactly_when_a_write_would_change_something(string name)
    {
        OutputFile[] plan = [Source("A.swift", "a\n"), Source("Models/Row.swift", "r\n")];
        Write(Out, "swift", [.. plan, Source("Gone.swift", "g\n")], []);
        Write(Out, "swift", plan, []);
        switch (name)
        {
            case "a stray file":
                File.WriteAllText(Path.Combine(Out, ".DS_Store"), "finder\n");
                break;
            case "an empty stray folder":
                Directory.CreateDirectory(Path.Combine(Out, "Empty"));
                break;
            case "a stray file in a generated folder":
                File.WriteAllText(Path.Combine(Out, "Models", "Notes.txt"), "mine\n");
                break;
            case "a stray link":
                if (!TryLink(() => File.CreateSymbolicLink(Path.Combine(Out, "Linked.swift"), Path.Combine(Out, "A.swift"))))
                {
                    Assert.Skip("This system does not let the test make a symbolic link.");
                    return;
                }

                break;
            case "a marker with carriage returns":
                File.WriteAllText(Path.Combine(Out, ".oahu-generated"), File.ReadAllText(Path.Combine(Out, ".oahu-generated")).Replace("\n", "\r\n", StringComparison.Ordinal));
                break;
            case "a stopped run":
                Stopped([.. plan, Source("B.swift", "b\n")], after: ".oahu-generated");
                break;
            case "a changed file":
                File.WriteAllText(Path.Combine(Out, "A.swift"), "edited\n");
                break;
            case "a stale file":
                Write(Out, "swift", [.. plan, Source("Gone.swift", "g\n")], []);
                break;
            case "a folder to re-spell":
                plan = [Source("A.swift", "a\n"), Source("models/Row.swift", "r\n")];
                break;
        }

        var check = Check(Out, "swift", plan, []);
        var changed = new List<string>();
        var written = OwnedFolder.Write(Out, "swift", plan, [], TestContext.Current.CancellationToken, changed.Add);

        Assert.DoesNotContain(written.Diagnostics, diagnostic => diagnostic.Severity == NativeSeverity.Error);
        Assert.Equal(written.Diagnostics, check.Diagnostics);
        Assert.Equal(check.Changes.IsEmpty, changed.Count == 0);
        Assert.Equal(name is "nothing" or "a stray file" or "an empty stray folder" or "a stray file in a generated folder" or "a stray link" or "a marker with carriage returns",
            check.IsCurrent);

        var after = Check(Out, "swift", plan, []);
        Assert.True(after.IsCurrent);
        Assert.Equal(written.Diagnostics, after.Diagnostics);
    }

    // Every entry under the folder with its length and time, and its bytes where they can be read; a folder that cannot
    // be listed, as such: a snapshot of a folder that holds what cannot be read.
    private static string Survey(string folder)
    {
        var lines = new List<string>();
        void Walk(DirectoryInfo at, string relative)
        {
            FileSystemInfo[] entries;
            try
            {
                entries = at.GetFileSystemInfos();
            }
            catch (UnauthorizedAccessException)
            {
                lines.Add($"{relative}/ cannot be listed");
                return;
            }

            foreach (var info in entries)
            {
                // Read from the entry itself, not from its folder's listing: NTFS updates what a listing says of an
                // entry's time and length lazily, as when a handle to it is next closed, so the listing can say less than
                // the entry until anything opens the folder, a check that changes nothing included.
                info.Refresh();
                var path = relative.Length == 0 ? info.Name : relative + "/" + info.Name;
                if (info is DirectoryInfo inner && info.LinkTarget is null)
                {
                    lines.Add($"{path}/ {inner.LastWriteTimeUtc.Ticks}");
                    Walk(inner, path);
                }
                else
                {
                    lines.Add($"{path} {(info as FileInfo)?.Length} {info.LastWriteTimeUtc.Ticks} {ReadIfAny(info.FullName)}");
                }
            }
        }

        if (Directory.Exists(folder))
            Walk(new DirectoryInfo(folder), "");
        return string.Join("\n", lines.Order(StringComparer.Ordinal));
    }

    private static string? ReadIfAny(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"unreadable, {new FileInfo(path).LinkTarget}";
        }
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

    // The SHA-256 of the text's UTF-8 bytes, as a pending entry of the marker gives it.
    private static string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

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

    // Runs the script with /bin/sh in the output folder, to its first command that fails, with the test's folder as $1,
    // and gives what it printed. The shell can make a name that is not valid UTF-8, as "$(printf 'f\377')", which only a
    // Linux file system holds, so the test is skipped elsewhere.
    private string Shell(string script)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only a Linux file system holds a name that is not valid UTF-8.");
        _shell = true;
        var start = new System.Diagnostics.ProcessStartInfo("/bin/sh") { WorkingDirectory = Out, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])["-ec", script, "sh", _directory.FullName])
            start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return output;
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
