using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The pipeline, run in process over an assembly the compiler emits with Oahu's generator and the fake emitters: it
/// writes each language's folder, or checks it, and on any error of any language touches no folder.
/// </summary>
public sealed class NativePipelineTests : IDisposable
{
    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-pipeline-");

    public void Dispose()
    {
        _stamps.Dispose();
        _directory.Delete(recursive: true);
    }

    private string Assembly => field ??= _stamps.Build("App.Contracts", [StampReaderTests.Screen]).ImplementationPath;

    private string Swift => Path.Combine(_directory.FullName, "Swift");

    private string Kotlin => Path.Combine(_directory.FullName, "Kotlin");

    // The fake emitters, Kotlin's taking its name as a package, as the command line gives it.
    internal static IReadOnlyDictionary<string, Func<INativeEmitter>> Fakes(Func<INativeEmitter>? kotlin = null, Func<INativeEmitter>? swift = null) =>
        new Dictionary<string, Func<INativeEmitter>>(StringComparer.Ordinal)
        {
            ["kotlin"] = kotlin ?? (() => new FakeEmitter("kotlin") { NameOption = "package" }),
            ["swift"] = swift ?? (() => new FakeEmitter()),
        };

    private LanguageRequest SwiftAt(string folder, string header = "one") =>
        new("swift", folder, Options(("module", "App"), ("header", header)));

    private LanguageRequest KotlinAt(string folder, string header = "one") =>
        new("kotlin", folder, Options(("package", "app.screens"), ("header", header)));

    private static ImmutableSortedDictionary<string, string> Options(params (string Name, string Value)[] options) =>
        options.ToImmutableSortedDictionary(option => option.Name, option => option.Value, StringComparer.Ordinal);

    private PipelineRequest Request(bool check, params LanguageRequest[] languages) =>
        new(ImmutableArray.Create(Assembly), languages.ToImmutableArray(), check);

    private static PipelineResult Run(PipelineRequest request, IReadOnlyDictionary<string, Func<INativeEmitter>>? emitters = null) =>
        NativePipeline.Run(request, emitters ?? Fakes(), TestContext.Current.CancellationToken);

    // Every file under the folders, with its bytes and its last write time, by its path; and each folder, by its path.
    internal static SortedDictionary<string, (string Bytes, DateTime Written)> Snapshot(params string[] folders)
    {
        var snapshot = new SortedDictionary<string, (string, DateTime)>(StringComparer.Ordinal);
        foreach (var folder in folders.Where(Directory.Exists))
        {
            snapshot[folder] = ("folder", Directory.GetLastWriteTimeUtc(folder));
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            {
                snapshot[entry] = File.Exists(entry)
                    ? (Bytes(entry), File.GetLastWriteTimeUtc(entry))
                    : ("folder", Directory.GetLastWriteTimeUtc(entry));
            }
        }

        return snapshot;
    }

    // A file's bytes; or, where it cannot be read, as one a test made unreadable or a link that leads nowhere, what
    // the entry itself says: its length and where it leads.
    private static string Bytes(string path)
    {
        try
        {
            return Convert.ToBase64String(File.ReadAllBytes(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var entry = new FileInfo(path);
            return $"unreadable, {entry.Length} bytes, {entry.LinkTarget}";
        }
    }

    [Fact]
    public void A_run_writes_each_language_and_prints_one_summary_line_for_each_in_ordinal_order()
    {
        var result = Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            [$"kotlin: 4 written, 0 deleted, 0 unchanged in {Kotlin}", $"swift: 4 written, 0 deleted, 0 unchanged in {Swift}"],
            result.Lines);
        Assert.True(File.Exists(Path.Combine(Swift, "Oahu.swift")));
        Assert.True(File.Exists(Path.Combine(Kotlin, "Oahu.kt")));
    }

    private string Plain => field ??= _stamps.Build("App.Plain", ["namespace App; public sealed class Plain;"], generate: false).ImplementationPath;

    // A build gives every assembly its project references, most of which register no contract.
    [Fact]
    public void A_reference_that_registers_no_contract_is_no_warning_and_one_that_does_is_generated_from()
    {
        var result = Run(new PipelineRequest([], ImmutableArray.Create(SwiftAt(Swift)), false, ImmutableArray.Create(Plain, Assembly)));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Diagnostics);
        Assert.Equal([$"swift: 4 written, 0 deleted, 0 unchanged in {Swift}"], result.Lines);
    }

    [Fact]
    public void An_assembly_that_registers_no_contract_is_a_warning_though_it_is_also_a_reference()
    {
        var result = Run(new PipelineRequest(ImmutableArray.Create(Plain, Assembly), ImmutableArray.Create(SwiftAt(Swift)), false, ImmutableArray.Create(Plain)));

        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((NativeRules.NoContracts, Plain), (warning.Id, warning.Assembly));
    }

    // One build at two paths is read once, and whichever path sorts first, the one given as an assembly keeps its warning.
    [Theory]
    [InlineData("Z.dll", "A.dll")]
    [InlineData("A.dll", "Z.dll")]
    public void An_assembly_that_registers_no_contract_is_a_warning_though_a_reference_is_a_copy_of_it(string assembly, string reference)
    {
        Directory.CreateDirectory(_directory.FullName);
        foreach (var name in new[] { assembly, reference })
            File.Copy(Plain, Path.Combine(_directory.FullName, name));
        var given = Path.Combine(_directory.FullName, assembly);

        var result = Run(new PipelineRequest(
            ImmutableArray.Create(given), ImmutableArray.Create(SwiftAt(Swift)), false, ImmutableArray.Create(Path.Combine(_directory.FullName, reference))));

        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal((NativeRules.NoContracts, given), (warning.Id, warning.Assembly));
    }

    [Fact]
    public void References_of_which_none_registers_a_contract_are_one_warning_of_the_tool()
    {
        var result = Run(new PipelineRequest([], ImmutableArray.Create(SwiftAt(Swift)), false, ImmutableArray.Create(Plain)));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            "oahu-native : warning OAHU200: None of the 1 referenced assemblies registers a contract, so there is no native " +
            "code to generate. A contract is registered by the exporter Oahu's generator writes for it, in a project that " +
            "references AdamE.Oahu; reference that project.",
            Assert.Single(result.Diagnostics).ToString());
    }

    [Fact]
    public void A_second_run_on_the_same_input_writes_nothing_and_counts_its_files_unchanged()
    {
        Run(Request(false, SwiftAt(Swift)));
        var before = Snapshot(Swift);

        var result = Run(Request(false, SwiftAt(Swift)));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([$"swift: 0 written, 0 deleted, 4 unchanged in {Swift}"], result.Lines);
        Assert.Equal(before, Snapshot(Swift));
    }

    [Fact]
    public void A_check_of_current_folders_is_exit_0_with_one_current_line_for_each_language()
    {
        Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)));

        var result = Run(Request(true, SwiftAt(Swift), KotlinAt(Kotlin)));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([$"kotlin: current, 4 files in {Kotlin}", $"swift: current, 4 files in {Swift}"], result.Lines);
    }

    [Fact]
    public void A_check_of_a_stale_folder_is_exit_1_with_one_line_for_each_difference_and_writes_nothing()
    {
        Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)));
        var before = Snapshot(Swift, Kotlin);

        var result = Run(Request(true, SwiftAt(Swift, header: "two"), KotlinAt(Kotlin)));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Diagnostics);
        Assert.Equal($"kotlin: current, 4 files in {Kotlin}", result.Lines[0]);
        Assert.Contains($"swift: changed {Path.Combine(Swift, "Oahu.swift")}", result.Lines);
        Assert.All(result.Lines.Skip(1), line => Assert.StartsWith($"swift: changed {Swift}", line, StringComparison.Ordinal));
        Assert.Equal(result.Lines.Skip(1).Order(StringComparer.Ordinal), result.Lines.Skip(1));
        Assert.Equal(before, Snapshot(Swift, Kotlin));
    }

    [Fact]
    public void A_check_of_a_folder_never_written_is_exit_1_and_makes_no_folder()
    {
        var result = Run(Request(true, SwiftAt(Swift)));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"swift: missing {Path.Combine(Swift, "Oahu.swift")}", result.Lines);
        Assert.All(result.Lines, line => Assert.StartsWith("swift: missing ", line, StringComparison.Ordinal));
        Assert.False(Directory.Exists(Swift));
    }

    // The second language's emitter fails after the first's planned: neither folder is touched, not even the first's.
    [Fact]
    public void When_one_language_s_emitter_fails_neither_folder_is_touched()
    {
        Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)));
        var before = Snapshot(Swift, Kotlin);
        var emitters = Fakes(swift: () => new FakeEmitter { Throws = new InvalidOperationException("broken") });

        var result = Run(Request(false, SwiftAt(Swift, header: "two"), KotlinAt(Kotlin, header: "two")), emitters);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal([NativeRules.EmitterFailed], result.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Empty(result.Lines);
        Assert.Equal(before, Snapshot(Swift, Kotlin));
    }

    // Kotlin plans well and comes first, and Swift's folder refuses its plan: Kotlin's folder is not written either.
    [Fact]
    public void When_one_language_s_folder_refuses_its_plan_neither_folder_is_touched()
    {
        Directory.CreateDirectory(Swift);
        File.WriteAllText(Path.Combine(Swift, "Oahu.swift"), "// the user's own");
        var before = Snapshot(Swift, Kotlin);

        var result = Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)));

        Assert.Equal(2, result.ExitCode);
        Assert.Equal([NativeRules.FolderRefused], result.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Empty(result.Lines);
        Assert.Equal(before, Snapshot(Swift, Kotlin));
        Assert.False(Directory.Exists(Kotlin));
    }

    [Fact]
    public void A_language_with_no_emitter_is_one_error_and_no_folder_is_touched()
    {
        var emitters = new Dictionary<string, Func<INativeEmitter>>(StringComparer.Ordinal) { ["swift"] = () => new FakeEmitter() };

        var result = Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)), emitters);

        Assert.Equal(2, result.ExitCode);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(
            new NativeDiagnostic(NativeRules.NoEmitter, NativeSeverity.Error,
                $"[kotlin] this build of the tool has no kotlin emitter, so it cannot generate the kotlin output for {Kotlin}. " +
                "Leave the kotlin output out of the run, or use a build of AdamE.Oahu.Build that has its emitter.",
                null),
            diagnostic);
        Assert.False(Directory.Exists(Swift));
        Assert.False(Directory.Exists(Kotlin));
    }

    // The tool's own registry has both emitters: a run of both languages writes both folders. NativeToolKotlinTests and
    // NativeToolSwiftTests run each registered emitter through every step.
    [Fact]
    public void The_tool_s_own_registry_has_every_emitter()
    {
        Assert.Equal(["kotlin", "swift", "typescript"], NativeEmitters.All.Keys);
        var swift = new LanguageRequest("swift", Swift, Options(("module", "App")));
        var kotlin = new LanguageRequest("kotlin", Kotlin, Options(("package", "app.screens")));

        var result = NativePipeline.Run(Request(false, swift, kotlin), TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Diagnostics);
        Assert.True(File.Exists(Path.Combine(Swift, ".oahu-generated")));
        Assert.True(File.Exists(Path.Combine(Kotlin, ".oahu-generated")));
    }

    [Theory]
    [InlineData("Out", "Out", "one folder")]
    [InlineData("Out", "Out/Swift", "one inside the other")]
    [InlineData("Out/Kotlin", "Out", "one inside the other")]
    [InlineData("OUT", "out", "one folder")]
    public void Two_languages_folders_that_overlap_are_refused_before_either_is_planned(string kotlin, string swift, string how)
    {
        var (kotlinFolder, swiftFolder) = (Path.Combine(_directory.FullName, kotlin), Path.Combine(_directory.FullName, swift));

        var result = Run(Request(false, SwiftAt(swiftFolder), KotlinAt(kotlinFolder)));

        Assert.Equal(2, result.ExitCode);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
        Assert.Contains($"are {how}, and each language owns its folder whole", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(Snapshot(kotlinFolder, swiftFolder));
    }

    [Fact]
    public void Folders_whose_names_only_start_alike_do_not_overlap()
    {
        var result = Run(Request(false, SwiftAt(Path.Combine(_directory.FullName, "Out")), KotlinAt(Path.Combine(_directory.FullName, "Out2"))));

        Assert.Equal(0, result.ExitCode);
    }

    // One folder reached through a linked parent, or a folder inside it so reached, is one folder to the overlap check:
    // the folders are resolved as the file system resolves them, even before they exist (reviews raf:a6de80533a,
    // raf:478d7cdfb2).
    [Theory]
    [InlineData("Real/Out", "Alias/Out", "one folder")]
    [InlineData("Real/Out", "Alias/Out/Swift", "one inside the other")]
    [InlineData("Alias/Out/Kotlin", "Real/Out", "one inside the other")]
    public void Two_languages_folders_that_overlap_through_a_link_are_refused(string kotlin, string swift, string how)
    {
        var real = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Real")).FullName;
        Linked(Path.Combine(_directory.FullName, "Alias"), real);
        var (kotlinFolder, swiftFolder) = (Path.Combine(_directory.FullName, kotlin), Path.Combine(_directory.FullName, swift));

        var result = Run(Request(false, SwiftAt(swiftFolder), KotlinAt(kotlinFolder)));

        Assert.Equal(2, result.ExitCode);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
        Assert.Contains($"are {how}, and each language owns its folder whole", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    // Windows takes a ".." in a link's target from the link's folder as text, before it follows the link before the "..":
    // Alias, whose target is Hop/../Out, leads to the Out beside Hop, and its folder is the Kotlin folder.
    [Fact]
    public void On_Windows_a_folder_through_a_link_whose_target_goes_up_through_a_link_is_the_folder_beside_that_link()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows takes a \"..\" in a link's target as text.");
        var (kotlin, swift, beside, through) = UpThroughALink();

        var result = Run(Request(false, SwiftAt(swift), KotlinAt(kotlin)));

        Assert.Equal(2, result.ExitCode);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
        Assert.Contains("are one folder, and each language owns its folder whole", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(beside));
        Assert.Empty(Directory.GetFileSystemEntries(through));
    }

    // Other systems take a ".." in a link's target from where the part before it leads: Alias, whose target is Hop/../Out,
    // leads to the Out beside Hop's own target, and its folder is apart from the Kotlin folder.
    [Fact]
    public void Elsewhere_a_folder_through_a_link_whose_target_goes_up_through_a_link_is_the_folder_beside_that_links_target()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("Windows takes a \"..\" in a link's target as text.");
        var (kotlin, swift, beside, through) = UpThroughALink();

        var result = Run(Request(false, SwiftAt(swift), KotlinAt(kotlin)));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["Gen"], Directory.GetFileSystemEntries(beside).Select(Path.GetFileName));
        Assert.Equal(["Gen"], Directory.GetFileSystemEntries(through).Select(Path.GetFileName));
        Assert.True(File.Exists(Path.Combine(beside, "Gen", ".oahu-generated")));
        Assert.True(File.Exists(Path.Combine(through, "Gen", ".oahu-generated")));
    }

    // Windows follows a link's target that is not fully qualified with no part trimmed: Alias, whose target is "Out.",
    // leads to a folder "Out." beside Out, as a folder made from WSL or Git may be named, and not to Out, which
    // Path.GetFullPath would make of it (review raf:b68944fe63).
    [Fact]
    public void On_Windows_a_folder_through_a_link_whose_target_ends_in_a_dot_is_not_the_folder_without_it()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows trims a trailing dot from a path.");
        var plain = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Out")).FullName;
        // A name that ends in a dot is made, listed and removed through the \\?\ prefix, which leaves it as given.
        var dotted = @"\\?\" + Path.Combine(_directory.FullName, "Out.");
        Directory.CreateDirectory(dotted);
        try
        {
            Linked(Path.Combine(_directory.FullName, "Alias"), "Out.");

            var result = Run(Request(false, SwiftAt(Path.Combine(_directory.FullName, "Alias", "Gen")), KotlinAt(Path.Combine(plain, "Gen"))));

            Assert.Equal(0, result.ExitCode);
            Assert.True(File.Exists(Path.Combine(plain, "Gen", ".oahu-generated")));
            Assert.True(File.Exists(Path.Combine(dotted, "Gen", ".oahu-generated")));
        }
        finally
        {
            Directory.Delete(dotted, recursive: true);
        }
    }

    // One folder named with the \\?\ prefix and without it, or a folder inside it named the other way, is one folder to
    // the overlap check, which compares the two in one form, and no folder is touched (#741, #742).
    [Theory]
    [InlineData(true, "Gen", "Gen", "one folder")]
    [InlineData(false, "Gen", "Gen", "one folder")]
    [InlineData(true, "Gen", @"Gen\Swift", "one inside the other")]
    [InlineData(false, "Gen", @"Gen\Swift", "one inside the other")]
    [InlineData(true, "gen", "GEN", "one folder")]
    public void On_Windows_one_folder_named_with_and_without_the_long_path_prefix_is_one_folder(bool kotlinPrefixed, string kotlin, string swift, string how)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows has the \\\\?\\ prefix.");
        var (plain, prefixed) = (Path.Combine(_directory.FullName, "Out"), @"\\?\" + Path.Combine(_directory.FullName, "Out"));
        var (kotlinFolder, swiftFolder) = kotlinPrefixed
            ? (Path.Combine(prefixed, kotlin), Path.Combine(plain, swift))
            : (Path.Combine(plain, kotlin), Path.Combine(prefixed, swift));

        var result = Run(Request(false, SwiftAt(swiftFolder), KotlinAt(kotlinFolder)));

        Assert.Equal(2, result.ExitCode);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
        Assert.Contains($"are {how}, and each language owns its folder whole", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(plain));
    }

    // A folder ending in a dot, named through the \\?\ prefix, is another folder than the one without the dot: the form
    // the overlap check compares in keeps the part as the prefix gives it, and each language writes its own folder.
    [Fact]
    public void On_Windows_a_folder_ending_in_a_dot_named_with_the_prefix_is_not_the_folder_without_it()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows trims a trailing dot from a path.");
        var plain = Path.Combine(_directory.FullName, "Out");
        var dotted = @"\\?\" + Path.Combine(_directory.FullName, "Out.");
        try
        {
            var result = Run(Request(false, SwiftAt(dotted), KotlinAt(plain)));

            Assert.Equal(0, result.ExitCode);
            Assert.True(File.Exists(Path.Combine(plain, ".oahu-generated")));
            Assert.True(File.Exists(Path.Combine(dotted, ".oahu-generated")));
            Assert.NotEqual(File.ReadAllText(Path.Combine(plain, ".oahu-generated")), File.ReadAllText(Path.Combine(dotted, ".oahu-generated")));
        }
        finally
        {
            if (Directory.Exists(dotted))
                Directory.Delete(dotted, recursive: true);
        }
    }

    // Each root the walk knows, against each kind of link: Alias, beside Real, is a relative or a full symbolic link, a
    // junction, or a junction whose target names Real by its volume's GUID, as mklink /J makes it. A folder through Alias
    // and the folder in Real, each named under the root, are one folder, and no folder is touched (#738, #741, #797).
    // Under a root named by the volume's GUID only a relative link is here: a full target names its folder by its
    // drive, which the comparison does not equate with the volume's GUID.
    public static TheoryData<string, string> RootsAndLinks()
    {
        var rows = new TheoryData<string, string>();
        foreach (var root in new[] { "drive", @"\\?\", @"\\.\" })
        {
            foreach (var link in new[] { "relative", "full", "junction", "volume junction" })
                rows.Add(root, link);
        }

        rows.Add("volume", "relative");
        return rows;
    }

    [Theory]
    [MemberData(nameof(RootsAndLinks))]
    public void On_Windows_a_folder_through_each_kind_of_link_under_each_root_is_the_folder_it_leads_to(string root, string link)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows has these roots and junctions.");
        var real = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Real")).FullName;
        var alias = Path.Combine(_directory.FullName, "Alias");
        switch (link)
        {
            case "relative":
                Linked(alias, "Real");
                break;
            case "full":
                Linked(alias, real);
                break;
            case "junction":
                Junction(alias, real);
                break;
            default:
                Junction(alias, OnVolume(real));
                break;
        }

        try
        {
            var named = root switch
            {
                "drive" => _directory.FullName,
                "volume" => OnVolume(_directory.FullName),
                _ => root + _directory.FullName,
            };

            var result = Run(Request(false, SwiftAt(Path.Combine(named, "Real", "Gen")), KotlinAt(Path.Combine(named, "Alias", "Gen"))));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
            Assert.Contains("are one folder, and each language owns its folder whole", diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(real));
        }
        finally
        {
            Directory.Delete(alias);
        }
    }

    // A junction to a volume path that names a folder by its short 8.3 name and the folder named directly by that short
    // name are one folder: Path.GetFullPath gives the folder named directly by its long names, and the file system names
    // where the junction leads by its long names too (raf:a521922386).
    [Fact]
    public void On_Windows_a_folder_through_a_junction_to_a_volume_path_with_a_short_name_is_the_folder_named_so()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows has short names.");
        var folder = Directory.CreateDirectory(Path.Combine(_directory.FullName, "A long folder name")).FullName;
        var real = Directory.CreateDirectory(Path.Combine(folder, "Real")).FullName;
        var shortened = Command("cmd", $"/c for %I in (\"{real}\") do @echo %~sI").Trim();
        if (string.Equals(shortened, real, StringComparison.OrdinalIgnoreCase))
            Assert.Skip("This volume makes no short names.");
        var junction = Path.Combine(_directory.FullName, "Junction");
        Junction(junction, OnVolume(shortened));
        try
        {
            var result = Run(Request(false, SwiftAt(Path.Combine(junction, "Gen")), KotlinAt(Path.Combine(shortened, "Gen"))));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Contains("are one folder, and each language owns its folder whole", diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(real));
        }
        finally
        {
            Directory.Delete(junction);
        }
    }

    // Two junctions to one volume path whose folder is not there yet, which the file system cannot name by a drive
    // letter, lead to that path on the volume, and a folder through each is one folder (#738); before, each was read as
    // a folder named Volume{guid} beside its junction, and only the junctions that lead to no folder were refused.
    [Fact]
    public void On_Windows_folders_through_two_junctions_to_one_volume_path_not_there_yet_are_one_folder()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows names a volume by its GUID.");
        var target = OnVolume(Path.Combine(_directory.FullName, "Later"));
        var (one, other) = (Path.Combine(_directory.FullName, "A", "J"), Path.Combine(_directory.FullName, "B", "K"));
        Directory.CreateDirectory(Path.GetDirectoryName(one)!);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        Junction(one, target);
        Junction(other, target);
        try
        {
            Assert.Equal(target + @"\Gen", OwnedFolder.Resolve(Path.Combine(one, "Gen")).Path, ignoreCase: true);

            var result = Run(Request(false, SwiftAt(Path.Combine(one, "Gen")), KotlinAt(Path.Combine(other, "Gen"))));

            // Each folder is also refused for its junction that leads to no folder yet.
            Assert.Equal(2, result.ExitCode);
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("are one folder, and each language owns its folder whole", StringComparison.Ordinal));
            Assert.False(Directory.Exists(Path.Combine(_directory.FullName, "Later")));
        }
        finally
        {
            Directory.Delete(one);
            Directory.Delete(other);
        }
    }

    // A relative symbolic link to a folder named like the drive's own volume, Volume{guid}, beside it is followed to that
    // folder, as the file system follows it, and not read as the volume: a folder through the link and the folder named
    // directly are one folder, refused before either is made (raf:ad47c14670).
    [Fact]
    public void On_Windows_a_folder_through_a_relative_link_to_a_folder_named_like_a_volume_is_that_folder()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows names a volume by its GUID.");
        var volume = OnVolume(_directory.FullName)[4..].Split('\\')[0];
        var real = Directory.CreateDirectory(Path.Combine(_directory.FullName, volume, "Real")).FullName;
        var alias = Path.Combine(_directory.FullName, "Alias");
        Linked(alias, $@"{volume}\Real");
        try
        {
            var result = Run(Request(false, SwiftAt(Path.Combine(alias, "Gen")), KotlinAt(Path.Combine(real, "Gen"))));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
            Assert.Contains("are one folder, and each language owns its folder whole", diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(real));
        }
        finally
        {
            Directory.Delete(alias);
        }
    }

    // Each part of a path is one of three things to the walk, on a real folder and link: no link, a link that is followed,
    // or one past the most links a walk follows.
    [Fact]
    public void A_part_of_a_path_is_no_link_a_followed_link_or_one_the_walk_cannot_follow()
    {
        var real = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Real")).FullName;
        var alias = Path.Combine(_directory.FullName, "Alias");
        Linked(alias, real);

        Assert.Equal(OwnedFolder.PartKind.NotLink, OwnedFolder.ReadPart(_directory.FullName, real, 0).Kind);
        Assert.Equal(OwnedFolder.PartKind.Followed, OwnedFolder.ReadPart(_directory.FullName, alias, 0).Kind);
        Assert.Equal(OwnedFolder.PartKind.Followed, OwnedFolder.ReadPart(_directory.FullName, alias, 39).Kind);
        Assert.Equal(OwnedFolder.PartReading.Unfollowed(OwnedFolder.UnfollowedCause.PastMostLinks), OwnedFolder.ReadPart(_directory.FullName, alias, 40));
        OwnedFolder.LinkTargetReader.Value = UnreadableAt("Alias");
        try
        {
            Assert.Equal(OwnedFolder.PartReading.Unfollowed(OwnedFolder.UnfollowedCause.TargetUnreadable), OwnedFolder.ReadPart(_directory.FullName, alias, 0));
            Assert.Equal(OwnedFolder.PartReading.Unfollowed(OwnedFolder.UnfollowedCause.TargetUnreadable), OwnedFolder.ReadPart(_directory.FullName, alias, 40));
            Assert.Equal(OwnedFolder.PartReading.NotLink, OwnedFolder.ReadPart(_directory.FullName, real, 0));
        }
        finally
        {
            OwnedFolder.LinkTargetReader.Value = null;
        }
    }

    // A link whose target cannot be read, with the reading of its target made to fail, is refused once, wherever it is on
    // the output folder's path, in a write and in a check alike, and nothing is written; each message's advice is one the
    // user can take there (raf:b2c29360d2, raf:2a3284a822, raf:cf6eaaf5c2, raf:64ab722e67). A link above the folder, a
    // part further up or the nearest folder above it that is there, is left out by naming the folder by a path without
    // it. The folder itself a link is not followed, its target read or not, so the folder named by its target is the
    // only way round it: the advice is a folder of its own, as for a link whose target is read.
    [Theory]
    [InlineData("Alias/Sub/Gen", "further up", false, "Name the folder by a path without that link.")]
    [InlineData("Alias/Sub/Gen", "further up", true, "Name the folder by a path without that link.")]
    [InlineData("Alias/Gen", "the nearest folder above", false, "Name the folder by a path without that link.")]
    [InlineData("Alias/Gen", "the nearest folder above", true, "Name the folder by a path without that link.")]
    [InlineData("Alias", "the folder itself", false, "Give the output a folder of its own.")]
    [InlineData("Alias", "the folder itself", true, "Give the output a folder of its own.")]
    public void A_folder_through_a_link_whose_target_cannot_be_read_is_refused_once(string through, string place, bool check, string advice)
    {
        var real = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Real", "Sub")).Parent!.FullName;
        Linked(Path.Combine(_directory.FullName, "Alias"), real);
        var swift = Path.Combine(_directory.FullName, through.Replace('/', Path.DirectorySeparatorChar));
        OwnedFolder.LinkTargetReader.Value = UnreadableAt("Alias");
        try
        {
            var result = Run(Request(check, SwiftAt(swift), KotlinAt(Kotlin)));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
            if (place == "the folder itself")
            {
                Assert.Equal($"The output folder {swift} is a link whose target the tool cannot read. {advice}", diagnostic.Message);
            }
            else
            {
                Assert.StartsWith($"The output folder {swift} cannot be checked: ", diagnostic.Message, StringComparison.Ordinal);
                Assert.EndsWith(
                    $"{Path.DirectorySeparatorChar}Alias is a link whose target the tool cannot read. {advice}",
                    diagnostic.Message,
                    StringComparison.Ordinal);
            }

            Assert.Equal(["Sub"], Directory.GetFileSystemEntries(real).Select(Path.GetFileName));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(real, "Sub")));
            Assert.False(Directory.Exists(Kotlin));
        }
        finally
        {
            OwnedFolder.LinkTargetReader.Value = null;
        }
    }

    // An input assembly whose path goes through a link whose target cannot be read, its folder's or its own, cannot be
    // told to be outside the output folder: the folder is refused once, before anything is written, and the advice, an
    // input named by a path without that link, by the folder or the file the link leads to, is one the user can take.
    [Theory]
    [InlineData("its folder", "Name the input assembly by a path without that link.")]
    [InlineData("itself", "Name the input assembly by a path without that link.")]
    public void An_input_through_a_link_whose_target_cannot_be_read_is_refused_once(string place, string advice)
    {
        var name = place == "itself" ? "Input.dll" : "Alias";
        var link = Path.Combine(_directory.FullName, name);
        if (place == "itself")
            LinkedFile(link, Assembly);
        else
            Linked(link, Path.GetDirectoryName(Assembly)!);
        var input = place == "itself" ? link : Path.Combine(link, Path.GetFileName(Assembly));
        OwnedFolder.LinkTargetReader.Value = UnreadableAt(name);
        try
        {
            var result = Run(new PipelineRequest(ImmutableArray.Create(input), ImmutableArray.Create(SwiftAt(Swift)), false));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
            Assert.StartsWith($"The output folder {Swift} cannot be checked against the input assembly {input}: ", diagnostic.Message, StringComparison.Ordinal);
            Assert.EndsWith(
                $"{Path.DirectorySeparatorChar}{name} is a link whose target the tool cannot read. {advice}",
                diagnostic.Message,
                StringComparison.Ordinal);
            Assert.False(Directory.Exists(Swift));
        }
        finally
        {
            OwnedFolder.LinkTargetReader.Value = null;
        }
    }

    // A link target reader that reads each link as the file system does, but fails for the part of the name given.
    private static Func<string, string?> UnreadableAt(string name) => path =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) == name
            ? throw new IOException("The target cannot be read.")
            : new FileInfo(path).LinkTarget;

    // On Windows, a link to \\?\UNC\…\a\..\b, which Windows does not follow, leads to no folder, and is refused for that
    // alone: it is not taken to lead to the share's b, which .NET makes of its text when it cannot open the link, and so
    // is no overlap with a folder there (#804).
    [Fact]
    public void On_Windows_a_folder_through_a_link_windows_does_not_follow_is_refused_as_leading_to_no_folder()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows has \\\\?\\UNC\\ targets.");
        var real = Directory.CreateDirectory(Path.Combine(_directory.FullName, "b")).FullName;
        var root = Path.GetPathRoot(real)!;
        var share = $@"\\localhost\{root[0]}$\{real[root.Length..]}";
        if (!Directory.Exists(share))
            Assert.Skip("This system does not let the test reach its drive's administrative share.");
        var alias = Path.Combine(_directory.FullName, "Alias");
        Linked(alias, $@"\\?\UNC\localhost\{root[0]}$\{_directory.FullName[root.Length..]}\a\..\b");

        var result = Run(Request(false, SwiftAt(Path.Combine(alias, "Gen")), KotlinAt(Path.Combine(share, "Gen"))));

        Assert.Equal(2, result.ExitCode);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Contains($"{alias} is a link that leads to no folder", diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    // On Windows, an input assembly reached through a file link to its volume path, \\?\Volume{guid}\…, which the walk
    // asks the file system to follow, is followed to its file while another handle holds it with no reading shared: the
    // file is reached, though not read (#805). The file is in the output folder, which is refused for holding it; the
    // assembly is reported as one that cannot be read too, as the run reads each input whatever the folders' rails say.
    [Fact]
    public void On_Windows_an_input_through_a_file_link_to_a_file_held_with_no_reading_shared_is_followed()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows names a volume by its GUID.");
        var output = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Out")).FullName;
        var held = Path.Combine(output, Path.GetFileName(Assembly));
        File.Copy(Assembly, held);
        var input = Path.Combine(_directory.FullName, "Input.dll");
        LinkedFile(input, OnVolume(held));
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = Run(new PipelineRequest(ImmutableArray.Create(input), ImmutableArray.Create(SwiftAt(output)), false));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics, each => each.Id == NativeRules.FolderRefused);
            Assert.Equal($"The output folder {output} holds the input assembly {input}. Give the output a folder of its own.", diagnostic.Message);
            Assert.Single(result.Diagnostics, each => each.Id == NativeRules.UnreadableAssembly && each.Assembly == input);
            Assert.Equal(2, result.Diagnostics.Length);
            Assert.Equal([Path.GetFileName(held)], Directory.GetFileSystemEntries(output).Select(Path.GetFileName));
        }
    }

    // A folder through two links that lead to each other is past the most links a walk follows, and leads to no folder:
    // it is refused once, for that, and the other language's folder is not touched.
    [Fact]
    public void A_folder_through_a_circle_of_links_is_refused_once_as_leading_to_no_folder()
    {
        var (one, two) = (Path.Combine(_directory.FullName, "One"), Path.Combine(_directory.FullName, "Two"));
        Linked(one, two);
        Linked(two, one);
        var swift = Path.Combine(one, "Gen");

        var result = Run(Request(false, SwiftAt(swift), KotlinAt(Kotlin)));

        Assert.True(OwnedFolder.Resolve(swift) is { Unfollowed: not null, Cause: OwnedFolder.UnfollowedCause.PastMostLinks });
        Assert.Equal(2, result.ExitCode);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
        Assert.Contains($"{one} is a link that leads to no folder", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Kotlin));
    }

    // A folder through more links in a row than a walk follows, which Windows follows, up to 63, cannot be compared with
    // the other language's folder: it is refused, once, in a write and in a check alike, before anything is written. The
    // link past the most is reached through the first, whether that is the nearest folder above the folder or a part
    // further up, and the folder named by a path without it is one the walk can check. The folder itself the first link
    // is never past the most: it is refused first as a link, which the tool does not follow, with a folder of its own
    // for advice (raf:64ab722e67).
    [Theory]
    [InlineData("the nearest folder above", false, "Name the folder by a path without that link.")]
    [InlineData("the nearest folder above", true, "Name the folder by a path without that link.")]
    [InlineData("further up", false, "Name the folder by a path without that link.")]
    [InlineData("further up", true, "Name the folder by a path without that link.")]
    [InlineData("the folder itself", false, "Give the output a folder of its own.")]
    [InlineData("the folder itself", true, "Give the output a folder of its own.")]
    public void On_Windows_a_folder_through_more_links_than_the_walk_follows_is_refused(string place, bool check, string advice)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows follows more links in one path than the walk does.");
        var real = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Real")).FullName;
        if (place == "further up")
            Directory.CreateDirectory(Path.Combine(real, "Gen"));
        var chain = Chain(real, 45);
        try
        {
            var swift = place == "the folder itself" ? chain[0] : Path.Combine(chain[0], "Gen");

            var result = Run(Request(check, SwiftAt(swift), KotlinAt(Path.Combine(real, "Kotlin"))));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
            Assert.Equal(
                place == "the folder itself"
                    ? $"The output folder {swift} is a link, which the tool does not follow. {advice}"
                    : $"The output folder {swift} cannot be checked: {chain[40]} is a link past the 40 links the tool follows in one path. {advice}",
                diagnostic.Message);
            Assert.Equal(place == "further up" ? new[] { "Gen" } : [], Directory.GetFileSystemEntries(real).Select(Path.GetFileName));
            if (place == "further up")
                Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(real, "Gen")));
        }
        finally
        {
            foreach (var junction in chain)
                Directory.Delete(junction);
        }
    }

    // An input assembly whose path goes through more links than a walk follows cannot be told to be outside the output
    // folder: the folder is refused, once, before anything is written.
    [Fact]
    public void On_Windows_an_input_through_more_links_than_the_walk_follows_is_refused()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("Only Windows follows more links in one path than the walk does.");
        var chain = Chain(Path.GetDirectoryName(Assembly)!, 45);
        try
        {
            var input = Path.Combine(chain[0], Path.GetFileName(Assembly));

            var result = Run(new PipelineRequest(ImmutableArray.Create(input), ImmutableArray.Create(SwiftAt(Swift)), false));

            Assert.Equal(2, result.ExitCode);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(NativeRules.FolderRefused, diagnostic.Id);
            Assert.Equal(
                $"The output folder {Swift} cannot be checked against the input assembly {input}: {chain[40]} is a link past the 40 " +
                "links the tool follows in one path. Name the input assembly by a path without that link.",
                diagnostic.Message);
            Assert.False(Directory.Exists(Swift));
        }
        finally
        {
            foreach (var junction in chain)
                Directory.Delete(junction);
        }
    }

    // Junctions in a row, each to the next and the last to the folder, in the order they are followed.
    private string[] Chain(string folder, int count)
    {
        var chain = Enumerable.Range(0, count).Select(at => Path.Combine(_directory.FullName, $"J{at}")).ToArray();
        for (var at = count - 1; at >= 0; at--)
            Junction(chain[at], at == count - 1 ? folder : chain[at + 1]);
        return chain;
    }

    // The path as its volume's GUID names it, \\?\Volume{guid}\ and the path after the drive's root, as mountvol gives
    // the volume.
    private static string OnVolume(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var volume = Command("mountvol", $"{root} /L").Trim();
        Assert.StartsWith(@"\\?\Volume{", volume, StringComparison.Ordinal);
        return volume + path[root.Length..];
    }

    // Makes a junction, as mklink /J does.
    private static void Junction(string link, string target) => Command("cmd", $"/c mklink /J \"{link}\" \"{target}\"");

    private static string Command(string file, string arguments)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, arguments) { RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }

    // Hop leads to Real/Nested, and Alias to Hop/../Out, both as relative targets; Out is beside Hop, and Real/Out beside
    // Hop's target. The Kotlin folder is Out/Gen, the Swift folder Alias/Gen.
    private (string Kotlin, string Swift, string Beside, string Through) UpThroughALink()
    {
        var separator = Path.DirectorySeparatorChar;
        var beside = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Out")).FullName;
        Directory.CreateDirectory(Path.Combine(_directory.FullName, "Real", "Nested"));
        var through = Directory.CreateDirectory(Path.Combine(_directory.FullName, "Real", "Out")).FullName;
        Linked(Path.Combine(_directory.FullName, "Hop"), Path.Combine("Real", "Nested"));
        Linked(Path.Combine(_directory.FullName, "Alias"), $"Hop{separator}..{separator}Out");
        return (Path.Combine(beside, "Gen"), Path.Combine(_directory.FullName, "Alias", "Gen"), beside, through);
    }

    // Each state of the table of OwnedFolder's remarks that fails a step of Swift's write, beside a fresh Kotlin folder:
    // the run refuses before either folder is touched (reviews raf:5e9c4e2f60, raf:2b23a3e3ff, raf:bc697cb8db).
    [Theory]
    [MemberData(nameof(BlockedStep.RefusedNames), MemberType = typeof(BlockedStep))]
    public void A_step_that_the_disk_would_fail_in_one_folder_touches_neither(string name)
    {
        var step = BlockedStep.Named(name);
        var root = _directory.CreateSubdirectory("swift").FullName;
        var (folder, plan) = step.Arrange(root);
        var before = Snapshot(root);
        var emitters = Fakes(swift: () => new DelegateEmitter(context =>
        {
            foreach (var file in plan)
                context.AddFile(file.Path, ModelRef.Run, file.Text);
        }));

        var result = Run(Request(false, new LanguageRequest("swift", folder, Options()), KotlinAt(Kotlin)), emitters);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal([step.Refusal], result.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Equal(before, Snapshot(root));
        Assert.False(Directory.Exists(Kotlin));
    }

    // A write run asks whether the write would refuse, and not whether the folder is current: a generated file it
    // cannot read is written over, and the run succeeds (review raf:0cb0c410a5).
    [Fact]
    public void A_write_run_repairs_a_generated_file_it_cannot_read()
    {
        Run(Request(false, SwiftAt(Swift)));
        var oahu = Path.Combine(Swift, "Oahu.swift");
        Unreadable(oahu);

        var check = Run(Request(true, SwiftAt(Swift, header: "two")));
        var result = Run(Request(false, SwiftAt(Swift, header: "two")));

        Assert.Equal(2, check.ExitCode);
        Assert.Equal([NativeRules.FileSystemFailure], check.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Diagnostics);
        Assert.StartsWith("// two\n", File.ReadAllText(oahu), StringComparison.Ordinal);
    }

    // An error a write would go on past stops the run as a refusal does: here a stale file of the tool's it cannot read
    // in Swift's folder, which no run can delete until it can be read; neither folder is touched.
    [Fact]
    public void An_error_a_write_would_go_on_past_touches_neither_folder()
    {
        Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)));
        var stale = Directory.GetFiles(Path.Combine(Swift, "Contracts"), "*.swift", SearchOption.AllDirectories)[0];
        Unreadable(stale);
        var before = Snapshot(Swift, Kotlin);
        var emitters = Fakes(swift: () => new DelegateEmitter(context =>
            context.AddFile(new OutputPath([], "Oahu", ".swift"), ModelRef.Run, "// only\n")));

        var result = Run(Request(false, new LanguageRequest("swift", Swift, Options()), KotlinAt(Kotlin, header: "two")), emitters);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal([NativeRules.FileSystemFailure], result.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Empty(result.Lines);
        Assert.Equal(before, Snapshot(Swift, Kotlin));
    }

    // What the tool did not write does not fail a check: it is the write's warning, on no line, and exit 0
    // (review raf:19aa405fef).
    [Fact]
    public void A_check_of_a_folder_with_a_stray_file_and_folder_is_exit_0_with_the_write_s_warning()
    {
        Run(Request(false, SwiftAt(Swift)));
        File.WriteAllText(Path.Combine(Swift, ".DS_Store"), "finder\n");
        Directory.CreateDirectory(Path.Combine(Swift, "Empty"));

        var check = Run(Request(true, SwiftAt(Swift)));
        var write = Run(Request(false, SwiftAt(Swift)));

        Assert.Equal(0, check.ExitCode);
        Assert.Equal([$"swift: current, 4 files in {Swift}"], check.Lines);
        Assert.Equal([NativeRules.UnexpectedEntries], check.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Equal(write.Diagnostics, check.Diagnostics);
    }

    // Each language's diagnostics together, its emitter's and then its folder's, language by language
    // (reviews raf:8ad3ebdff6, raf:85a410de8d).
    [Fact]
    public void Each_language_s_emitter_and_folder_diagnostics_come_together_in_language_order()
    {
        Directory.CreateDirectory(Kotlin);
        File.WriteAllText(Path.Combine(Kotlin, "Mine.kt"), "mine\n");
        var emitters = Fakes(swift: () => new FakeEmitter { Refuses = "ScreenViewModel" });

        var result = Run(Request(false, SwiftAt(Swift), KotlinAt(Kotlin)), emitters);

        Assert.Equal([NativeRules.FolderRefused, "OAHU300"], result.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Contains(Kotlin, result.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    // Makes the file unreadable, where the system has Unix file modes, as Windows does not, and this user is held to
    // them; else skips the test.
    private static void Unreadable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A file is made unreadable by its Unix mode, which Windows does not have.");
            return;
        }

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
            _ = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        Assert.Skip("This user reads what its mode forbids, as root does.");
    }

    // A symbolic link to a file, or a skip where the system does not let the test make one.
    private static void LinkedFile(string path, string target)
    {
        try
        {
            File.CreateSymbolicLink(path, target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
        }
    }

    // Links the path to the folder, or skips the test where the system does not let it.
    internal static void Linked(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
        }
    }

    [Fact]
    public void An_assembly_that_cannot_be_read_is_an_error_and_no_folder_is_touched()
    {
        var missing = Path.Combine(_directory.FullName, "Missing.dll");

        var result = Run(new PipelineRequest(ImmutableArray.Create(Assembly, missing), ImmutableArray.Create(SwiftAt(Swift)), false));

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Id == NativeRules.UnreadableAssembly && diagnostic.Assembly == missing);
        Assert.False(Directory.Exists(Swift));
    }

    [Fact]
    public void An_emitter_s_warnings_and_its_folder_s_are_kept_on_a_good_run()
    {
        Directory.CreateDirectory(Swift);
        Run(Request(false, SwiftAt(Swift)));
        File.WriteAllText(Path.Combine(Swift, "Notes.txt"), "the user's own");

        var result = Run(Request(false, SwiftAt(Swift, header: "two")));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([NativeRules.UnexpectedEntries], result.Diagnostics.Select(diagnostic => diagnostic.Id));
        Assert.StartsWith("// two\n", File.ReadAllText(Path.Combine(Swift, "Oahu.swift")), StringComparison.Ordinal);
    }

    [Fact]
    public void Diagnostics_come_in_one_order_the_missing_emitter_the_overlap_the_set_then_each_language()
    {
        var emitters = new Dictionary<string, Func<INativeEmitter>>(StringComparer.Ordinal) { ["swift"] = () => new FakeEmitter { Refuses = "ScreenViewModel" } };
        var folder = Path.Combine(_directory.FullName, "Out");
        var missing = Path.Combine(_directory.FullName, "Missing.dll");

        var result = Run(new PipelineRequest(ImmutableArray.Create(missing, Assembly), ImmutableArray.Create(SwiftAt(folder), KotlinAt(folder)), false), emitters);

        Assert.Equal(
            [NativeRules.NoEmitter, NativeRules.FolderRefused, NativeRules.UnreadableAssembly, "OAHU300"],
            result.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory]
    [InlineData("relative assembly")]
    [InlineData("relative folder")]
    [InlineData("no assembly")]
    [InlineData("no language")]
    [InlineData("a language twice")]
    public void A_request_the_command_line_never_makes_is_refused_with_an_exception(string what)
    {
        var request = what switch
        {
            "relative assembly" => new PipelineRequest(ImmutableArray.Create("App.dll"), ImmutableArray.Create(SwiftAt(Swift)), false),
            "relative folder" => Request(false, SwiftAt("Swift")),
            "no assembly" => new PipelineRequest(ImmutableArray<string>.Empty, ImmutableArray.Create(SwiftAt(Swift)), false),
            "no language" => Request(false),
            _ => Request(false, SwiftAt(Swift), SwiftAt(Kotlin)),
        };

        Assert.Throws<ArgumentException>(() => Run(request));
        Assert.False(Directory.Exists(Swift));
    }

    [Fact]
    public void A_cancelled_run_throws_and_writes_nothing()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => NativePipeline.Run(Request(false, SwiftAt(Swift)), Fakes(), cancellation.Token));
        Assert.False(Directory.Exists(Swift));
    }
}
