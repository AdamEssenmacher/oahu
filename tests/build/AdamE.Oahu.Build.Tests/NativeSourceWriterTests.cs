using System.Diagnostics;
using System.Text;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

public sealed class NativeSourceWriterTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-native-source-");

    public void Dispose() => _directory.Delete(recursive: true);

    public static TheoryData<string, string> FileNames()
    {
        var cases = new TheoryData<string, string>();
        string[] reservedNames =
        [
            "Aux", "Con", "Nul", "Prn",
            "Com1", "Com2", "Com3", "Com4", "Com5", "Com6", "Com7", "Com8", "Com9",
            "Lpt0", "Lpt1", "Lpt2", "Lpt3", "Lpt4", "Lpt5", "Lpt6", "Lpt7", "Lpt8", "Lpt9",
            "AUX", "CoN", "NUl", "PrN", "CoM1", "LpT0", "LpT9"
        ];
        foreach (var name in reservedNames)
            cases.Add(name, name + "_");

        string[] ordinaryNames =
        [
            "A_ux", "Aux_", "Nul__", "Auxiliary", "Com0", "Com10", "Lpt10", "Lpt09", "Order2"
        ];
        foreach (var name in ordinaryNames)
            cases.Add(name, name);

        return cases;
    }

    [Theory]
    [MemberData(nameof(FileNames))]
    public void Both_targets_write_the_expected_filename_and_keep_the_declaration(string typeName, string stem)
    {
        var swift = _directory.CreateSubdirectory("swift");
        var swiftSource = $"struct {typeName} {{}}\n";
        new NativeSourceWriter(swift.FullName).WriteSwift(typeName, swiftSource);
        AssertSingleFile(swift, stem + ".swift", swiftSource);

        var kotlin = _directory.CreateSubdirectory("kotlin");
        var kotlinSource = $"class {typeName}\n";
        new NativeSourceWriter(kotlin.FullName).WriteKotlin(typeName, kotlinSource);
        AssertSingleFile(kotlin, stem + ".kt", kotlinSource);
    }

    [Theory]
    [InlineData("Aux", "Aux_")]
    [InlineData("Aux_", "Aux")]
    [InlineData("Aux", "AUX_")]
    [InlineData("AUX_", "Aux")]
    public void A_collision_preserves_the_first_declaration(string first, string second)
    {
        var stem = first.EndsWith('_') ? first : first + "_";
        var swift = _directory.CreateSubdirectory("swift");
        var swiftWriter = new NativeSourceWriter(swift.FullName);
        var swiftSource = $"struct {first} {{}}\n";
        swiftWriter.WriteSwift(first, swiftSource);
        Assert.Throws<IOException>(() => swiftWriter.WriteSwift(second, $"struct {second} {{}}\n"));
        AssertSingleFile(swift, stem + ".swift", swiftSource);

        var kotlin = _directory.CreateSubdirectory("kotlin");
        var kotlinWriter = new NativeSourceWriter(kotlin.FullName);
        var kotlinSource = $"class {first}\n";
        kotlinWriter.WriteKotlin(first, kotlinSource);
        Assert.Throws<IOException>(() => kotlinWriter.WriteKotlin(second, $"class {second}\n"));
        AssertSingleFile(kotlin, stem + ".kt", kotlinSource);
    }

    [Theory]
    [InlineData(".swift", "struct")]
    [InlineData(".kt", "class")]
    public void Source_filename_stems_accept_200_characters_and_reject_201(string extension, string declaration)
    {
        var writer = new NativeSourceWriter(_directory.FullName);
        Action<string, string> write = extension == ".swift" ? writer.WriteSwift : writer.WriteKotlin;
        string tooLong = new('A', 201);

        var error = Assert.Throws<ArgumentException>("typeName", () => write(tooLong, $"{declaration} {tooLong} {{}}"));
        Assert.Contains(tooLong + extension, error.Message, StringComparison.Ordinal);
        Assert.Contains("201 characters", error.Message, StringComparison.Ordinal);
        Assert.Contains("The limit is 200.", error.Message, StringComparison.Ordinal);
        Assert.Empty(_directory.EnumerateFileSystemInfos());

        string longest = new('A', 200);
        string source = $"{declaration} {longest} {{}}";
        write(longest, source);
        AssertSingleFile(_directory, longest + extension, source);
    }

    [Theory]
    [InlineData(".swift", "struct Aux {}", "struct AUX_ {}")]
    [InlineData(".kt", "class Aux", "class AUX_")]
    public async Task Concurrent_colliding_writes_publish_only_the_winning_declaration(
        string extension, string auxSource, string aliasSource)
    {
        var writer = new NativeSourceWriter(_directory.FullName);
        Action<string, string> write = extension == ".swift" ? writer.WriteSwift : writer.WriteKotlin;
        using var start = new Barrier(2);
        var cancellationToken = TestContext.Current.CancellationToken;

        Task<Exception?> WriteOnWorker(string name, string source) => Task.Factory.StartNew(
            () =>
            {
                start.SignalAndWait(cancellationToken);
                return Record.Exception(() => write(name, source));
            },
            cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        var results = await Task.WhenAll(WriteOnWorker("Aux", auxSource), WriteOnWorker("AUX_", aliasSource));

        Assert.Single(results, result => result is null);
        var failure = Assert.IsType<IOException>(Assert.Single(results, result => result is not null));
        Assert.Contains("is already in use", failure.Message, StringComparison.Ordinal);
        if (results[0] is null)
            AssertSingleFile(_directory, "Aux_" + extension, auxSource);
        else
            AssertSingleFile(_directory, "AUX_" + extension, aliasSource);
    }

    [Fact]
    public void A_writer_preserves_case_aliases_already_in_the_staging_directory()
    {
        var swift = _directory.CreateSubdirectory("swift");
        File.WriteAllText(Path.Combine(swift.FullName, "AUX_.SWIFT"), "struct AUX_ {}");
        var swiftWriter = new NativeSourceWriter(swift.FullName);
        Assert.Throws<IOException>(() => swiftWriter.WriteSwift("Aux", "struct Aux {}"));
        AssertSingleFile(swift, "AUX_.SWIFT", "struct AUX_ {}");

        var kotlin = _directory.CreateSubdirectory("kotlin");
        File.WriteAllText(Path.Combine(kotlin.FullName, "AUX_.KT"), "class AUX_");
        var kotlinWriter = new NativeSourceWriter(kotlin.FullName);
        Assert.Throws<IOException>(() => kotlinWriter.WriteKotlin("Aux", "class Aux"));
        AssertSingleFile(kotlin, "AUX_.KT", "class AUX_");
    }

    [Fact]
    public void A_failed_write_can_be_retried_after_the_directory_is_restored()
    {
        var output = _directory.CreateSubdirectory("staging");
        var writer = new NativeSourceWriter(output.FullName);
        var moved = Path.Combine(_directory.FullName, "moved");
        Directory.Move(output.FullName, moved);
        Assert.ThrowsAny<IOException>(() => writer.WriteKotlin("Aux", "class Aux"));

        Directory.Move(moved, output.FullName);
        writer.WriteKotlin("Aux", "class Aux");
        AssertSingleFile(output, "Aux_.kt", "class Aux");
    }

    [Fact]
    public void Ill_formed_source_is_rejected_without_leaving_a_file_or_reserving_its_name()
    {
        var writer = new NativeSourceWriter(_directory.FullName);

        Assert.Throws<EncoderFallbackException>(() => writer.WriteSwift("Aux", "struct Aux {}\n// \uD800"));
        Assert.Empty(_directory.EnumerateFileSystemInfos());

        const string source = "struct Aux {}\n// \U0001F680";
        writer.WriteSwift("Aux", source);
        AssertSingleFile(_directory, "Aux_.swift", source);
    }

    public static bool IsMacOS => OperatingSystem.IsMacOS();

    [Fact(Skip = "Requires macOS filesystem ACLs.", SkipUnless = nameof(IsMacOS))]
    public async Task Cleanup_failure_preserves_the_original_write_exception()
    {
        var writer = new NativeSourceWriter(_directory.FullName);

        // The ACL permits file creation but denies unlinking children of the staging directory.
        await RunChmod("+a", "everyone deny delete_child", _directory.FullName);
        try
        {
            Assert.Throws<EncoderFallbackException>(() => writer.WriteSwift("Aux", "struct Aux {}\n// \uD800"));
            var temporary = Assert.Single(_directory.EnumerateFiles());
            Assert.Throws<UnauthorizedAccessException>(() => temporary.Delete());
        }
        finally
        {
            await RunChmod("-N", _directory.FullName);
        }
    }

    private static async Task RunChmod(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("/bin/chmod") { RedirectStandardError = true };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var chmod = Process.Start(startInfo)!;
        string error = await chmod.StandardError.ReadToEndAsync();
        await chmod.WaitForExitAsync();
        Assert.True(chmod.ExitCode == 0, error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("aux")]
    [InlineData("_Aux")]
    [InlineData("1Aux")]
    [InlineData("A.ux")]
    [InlineData("Aux ")]
    [InlineData("A-ux")]
    [InlineData("Åux")]
    [InlineData("Com¹")]
    [InlineData("../Escaped")]
    [InlineData("A/../Escaped")]
    [InlineData(@"A\..\Escaped")]
    public void Invalid_type_names_fail_before_writing_any_files(string typeName)
    {
        var swift = new NativeSourceWriter(_directory.CreateSubdirectory("swift").FullName);
        var kotlin = new NativeSourceWriter(_directory.CreateSubdirectory("kotlin").FullName);

        Assert.Throws<ArgumentException>(() => swift.WriteSwift(typeName, "struct Value {}"));
        Assert.Throws<ArgumentException>(() => kotlin.WriteKotlin(typeName, "class Value"));
        Assert.Empty(_directory.EnumerateFiles("*", SearchOption.AllDirectories));
    }

    private static void AssertSingleFile(DirectoryInfo directory, string name, string source)
    {
        var file = Assert.Single(directory.EnumerateFiles());
        Assert.Equal(name, file.Name);
        Assert.Equal(source, File.ReadAllText(file.FullName));
    }
}
