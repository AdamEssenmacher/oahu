using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Analyzers.Tests;
using AdamE.Oahu.Hosting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The stamp reader, over assemblies the compiler emits from contracts with Oahu's generator, as an app's build does:
/// each assembly is read as built and as its reference assembly. It finds the contracts the generated exporters
/// register and the signature each records, which is the generator's, and nothing else of any shape, and refuses
/// what it cannot read with a diagnostic rather than an exception.
/// </summary>
public sealed class StampReaderTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-stamp-reader-");

    public void Dispose() => _directory.Delete(recursive: true);

    internal const string Screen = """
        using AdamE.Oahu;

        namespace App;

        [OahuContract]
        public interface IScreenViewModel
        {
            IOahuState<string> Title { get; }
            IOahuState<Mood> Mood { get; }
            void Save(Note note);
        }

        public enum Mood { Calm, Busy }

        public sealed record Note(string Text, int Stars);
        """;

    // The contract's exporter, as it registers itself.
    private const string Registration = "[assembly: global::App.ScreenViewModelExporter.RegistrationAttribute(Signature = global::App.ScreenViewModelExporter.OahuSignature)]";

    public static TheoryData<bool> BothForms => [false, true];

    [Theory]
    [MemberData(nameof(BothForms))]
    public void A_contract_s_registration_gives_its_name_its_assembly_and_the_generator_s_signature(bool reference)
    {
        var built = Build("App.Contracts", [Screen]);

        var read = StampReader.Read(built.Path(reference));

        var signature = built.Signature("App.ScreenViewModelExporter");
        Assert.StartsWith("oahu 4 contract ScreenViewModel\n", signature, StringComparison.Ordinal);
        Assert.Empty(read.Diagnostics);
        var contract = Assert.Single(read.Contracts);
        Assert.Equal(new StampedContract("App.IScreenViewModel", "App.Contracts", signature, ContractSignature.Parse(signature).Model!), contract);
        Assert.Equal(signature, contract.Model.Signature);
        Assert.Equal(built.Path(reference), read.Path);
    }

    // An assembly is read whatever its size. .NET's reader takes the metadata in one of two ways: by a seek and a read
    // where it is 16 KiB or less, and by a memory map where it is more. The seek lands past the 4 KiB the stream first
    // reads once the code before the metadata is that long, as a package's assembly usually is. A handle that loses
    // seeks reads such an assembly wrongly, which CI's Android build found of one left open without waiting.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1500, 0)]
    [InlineData(0, 600)]
    [InlineData(1500, 600)]
    public void An_assembly_is_read_whatever_the_size_of_its_code_and_of_its_metadata(int statements, int fields)
    {
        var filler = $$"""
            namespace App;

            public static class Filler
            {
            {{string.Concat(Enumerable.Range(0, fields).Select(index => $"    public static int AFieldWithANameLongEnoughToFillTheStringHeap{index};\n"))}}
                public static int Sum(int number)
                {
                    var total = 0;
            {{string.Concat(Enumerable.Range(0, statements).Select(index => $"        total += number * {index};\n"))}}
                    return total;
                }
            }
            """;
        var built = Build("App.Contracts", [Screen, filler]);
        using (var image = new PEReader(new MemoryStream(built.Image)))
        {
            var (start, size) = (image.PEHeaders.MetadataStartOffset, image.PEHeaders.MetadataSize);
            if (statements > 0)
                Assert.True(start > 4096, $"The metadata starts at {start}.");
            Assert.True(fields > 0 ? size > 16 * 1024 : size <= 16 * 1024, $"The metadata is {size} bytes.");
        }

        var read = StampReader.Read(built.Path(reference: false));

        Assert.Empty(read.Diagnostics);
        var contract = Assert.Single(read.Contracts);
        Assert.Equal(("App.IScreenViewModel", built.Signature("App.ScreenViewModelExporter")), (contract.FullName, contract.Signature));
        Assert.NotNull(read.Mvid);
    }

    // Each vector's contract, compiled together as the generated-code tests compile them: the signature read is the
    // vector's, which the analyzer's tests hold its model to, and the generator's constant, and reads as the vector does.
    [Theory]
    [MemberData(nameof(BothForms))]
    public void The_vectors_registrations_record_the_vectors_signatures(bool reference)
    {
        var vectors = SignatureTexts.Vectors.Select(row => row.Data).ToArray();
        var built = Build("Vectors", vectors.Select(vector => File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "Contract.cs"))));

        var read = StampReader.Read(built.Path(reference));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(vectors.Length, read.Contracts.Length);
        Assert.Equal(read.Contracts.OrderBy(contract => contract.FullName, StringComparer.Ordinal), read.Contracts);
        foreach (var vector in vectors)
        {
            var expected = File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "signature.txt")).TrimEnd('\n');
            var contract = Assert.Single(read.Contracts, contract => contract.Signature == expected);
            var exporter = contract.FullName[..(contract.FullName.LastIndexOf('.') + 1)] + contract.Model.NativeName + "Exporter";
            Assert.Equal(built.Signature(exporter), contract.Signature);
            Assert.Equal(ContractSignature.Parse(expected).Model, contract.Model);
            Assert.Equal("Vectors", contract.Assembly);
        }
    }

    private const string Several = """
        using AdamE.Oahu;

        namespace App.Deep.Deeper
        {
            [OahuContract]
            public interface IAlphaViewModel { IOahuState<string> Name { get; } }
        }

        namespace App
        {
            public static class Outer
            {
                [OahuContract]
                public interface IBetaViewModel { IOahuState<int> Count { get; } }

                internal static class Inner
                {
                    [OahuContract]
                    internal interface IGammaViewModel { IOahuState<bool> On { get; } }
                }
            }
        }
        """;

    internal const string GenericLooking = """
        using AdamE.Oahu;

        namespace App.List1
        {
            [OahuContract]
            public interface IGrid2ViewModel { IOahuState<string> Cell { get; } }
        }
        """;

    private const string NotAscii = """
        using AdamE.Oahu;

        namespace Écrans.Café
        {
            public static class Größe
            {
                [OahuContract]
                public interface IMenuViewModel { IOahuState<string> Nom { get; } }
            }
        }
        """;

    // Nested namespaces, contracts nested in classes, names with digits where a generic type's arity would be, and
    // names that are not ASCII: each is read by its full metadata name, in ordinal order whatever the order of the source.
    [Theory]
    [MemberData(nameof(BothForms))]
    public void Several_contracts_are_read_by_their_full_metadata_names_in_ordinal_order(bool reference)
    {
        string[] sources = [Several, GenericLooking, NotAscii];
        var built = Build("App.Contracts", sources);
        var reversed = Build("App.Reversed", sources.Reverse());

        var read = StampReader.Read(built.Path(reference));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(
            ["App.Deep.Deeper.IAlphaViewModel", "App.List1.IGrid2ViewModel", "App.Outer+IBetaViewModel", "App.Outer+Inner+IGammaViewModel", "Écrans.Café.Größe+IMenuViewModel"],
            read.Contracts.Select(contract => contract.FullName));
        Assert.All(read.Contracts, contract => Assert.Equal("App.Contracts", contract.Assembly));
        Assert.Equal(
            ["AlphaViewModel", "Grid2ViewModel", "BetaViewModel", "GammaViewModel", "MenuViewModel"],
            read.Contracts.Select(contract => contract.Model.NativeName));
        Assert.Equal(
            read.Contracts.Select(contract => contract.Signature),
            StampReader.Read(reversed.Path(reference)).Contracts.Select(contract => contract.Signature));
    }

    // A generated exporter's file compiled into another assembly registers the contract there: the contract is named
    // with the assembly that defines it.
    [Theory]
    [MemberData(nameof(BothForms))]
    public void A_contract_registered_from_another_assembly_is_named_with_the_assembly_that_defines_it(bool reference)
    {
        var contracts = Build("App.Contracts", [Screen]);
        var copy = contracts.Exporter("App.ScreenViewModelExporter")
            .Replace("global::App.ScreenViewModelExporter", "global::Elsewhere.ScreenViewModelExporter", StringComparison.Ordinal)
            .Replace("namespace App\n", "namespace Elsewhere\n", StringComparison.Ordinal);
        var registrations = Build("App.Registrations", [copy], generate: false, contracts.Reference);

        var read = StampReader.Read(registrations.Path(reference));

        Assert.Empty(read.Diagnostics);
        var contract = Assert.Single(read.Contracts);
        Assert.Equal(("App.IScreenViewModel", "App.Contracts"), (contract.FullName, contract.Assembly));
        Assert.Equal(contracts.Signature("App.ScreenViewModelExporter"), contract.Signature);
        Assert.Equal(StampReader.Read(contracts.Path(reference)).Contracts, read.Contracts);
    }

    private const string LookAlikes = """
        using AdamE.Oahu;
        using AdamE.Oahu.Hosting;

        [assembly: App.Holder.RegistrationAttribute(Signature = App.Holder.Signature)]
        [assembly: App.RegistrationAttribute(Signature = App.Holder.Signature)]

        namespace App
        {
            public interface IOtherViewModel { IOahuState<string> Title { get; } }

            // A class that holds a registration of the generated shape, and is no exporter.
            public static class Holder
            {
                public const string Signature = "oahu 4 contract OtherViewModel\nstream 0 state Title: string";

                public sealed class RegistrationAttribute : OahuExporterRegistrationAttribute<IOtherViewModel>
                {
                    public override OahuExporter CreateExporter(IOtherViewModel viewModel) => throw new System.NotSupportedException();
                }
            }

            public sealed class RegistrationAttribute : OahuExporterRegistrationAttribute<IOtherViewModel>
            {
                public override OahuExporter CreateExporter(IOtherViewModel viewModel) => throw new System.NotSupportedException();
            }
        }
        """;

    // Registrations of the generated shape that no generated exporter holds are not read: only the generated
    // exporter's is, so the assembly registers its one contract.
    [Theory]
    [MemberData(nameof(BothForms))]
    public void A_registration_of_the_generated_shape_outside_a_generated_exporter_is_not_read(bool reference)
    {
        var built = Build("App.Contracts", [Screen, LookAlikes]);

        var read = StampReader.Read(built.Path(reference));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["App.IScreenViewModel"], read.Contracts.Select(contract => contract.FullName));
    }

    // A copy of the generated exporter that is not marked as Oahu's, or is marked as another tool's, is no exporter.
    [Theory]
    [InlineData("""[global::System.CodeDom.Compiler.GeneratedCodeAttribute("Other.Tool", "1.0.0.0")]""")]
    [InlineData("")]
    public void A_copy_of_an_exporter_not_marked_as_Oahu_s_is_not_read(string marker)
    {
        var contracts = Build("App.Contracts", [Screen]);
        var exporter = contracts.Exporter("App.ScreenViewModelExporter");
        var mark = exporter.Split('\n').Single(line => line.Contains("GeneratedCodeAttribute(\"AdamE.Oahu\"", StringComparison.Ordinal));
        var copy = Build("App.Copy", [Screen, exporter.Replace(mark, marker, StringComparison.Ordinal)], generate: false);

        var read = StampReader.Read(copy.Path(reference: false));

        Assert.Empty(read.Contracts);
        Assert.Equal([NativeRules.NoContracts], read.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    private const string FakeCore = """
        namespace AdamE.Oahu.Hosting;

        [System.AttributeUsage(System.AttributeTargets.Assembly)]
        public abstract class OahuExporterRegistrationAttribute<TContract> : System.Attribute where TContract : class
        {
            public string Signature { get; init; } = "";

            public abstract global::AdamE.Oahu.Hosting.OahuExporter CreateExporter(TContract viewModel);
        }
        """;

    // A generated exporter whose registration derives from a class of the core's full name in another assembly is not
    // one the reader reads.
    [Theory]
    [MemberData(nameof(BothForms))]
    public void A_registration_deriving_from_another_assembly_s_class_of_the_core_s_name_is_not_read(bool reference)
    {
        var fake = Build("Fake.Core", [FakeCore], generate: false);
        var contracts = Build("App.Contracts", [Screen]);
        var copy = "extern alias Fake;\n" + contracts.Exporter("App.ScreenViewModelExporter").Replace(
            ": global::AdamE.Oahu.Hosting.OahuExporterRegistrationAttribute<", ": Fake::AdamE.Oahu.Hosting.OahuExporterRegistrationAttribute<", StringComparison.Ordinal);
        Assert.Contains("Fake::", copy, StringComparison.Ordinal);
        var built = Build("App.Copy", [Screen, copy], generate: false, fake.Reference.WithAliases(["Fake"]));

        var read = StampReader.Read(built.Path(reference));

        Assert.Empty(read.Contracts);
        Assert.Equal([NativeRules.NoContracts], read.Diagnostics.Select(diagnostic => diagnostic.Id));
    }

    // A registration whose Signature is set to nothing, or not set, as by an AdamE.Oahu that did not record it.
    [Theory]
    [InlineData("Signature = \"\"")]
    [InlineData("")]
    [InlineData("Note = global::App.ScreenViewModelExporter.OahuSignature")]
    public void A_registration_without_a_signature_is_an_error_naming_the_contract_and_the_version(string setting)
    {
        var path = Copy(setting.Length == 0 ? "" : $"({setting})");

        var read = StampReader.Read(path);

        Assert.Empty(read.Contracts);
        Assert.Equal(
            [new NativeDiagnostic(
                NativeRules.NoSignature,
                NativeSeverity.Error,
                "Contract App.IScreenViewModel, registered by App.ScreenViewModelExporter, has no signature: the assembly was " +
                $"built with a version of AdamE.Oahu that does not record it. Rebuild the assembly with AdamE.Oahu {StampReader.PackageVersion}, " +
                "the version of this build tool.",
                path)],
            read.Diagnostics);
    }

    [Fact]
    public void A_signature_of_another_version_is_an_error_with_the_reader_s_reason()
    {
        var path = Copy("(Signature = \"oahu 3 contract ScreenViewModel\")");

        var read = StampReader.Read(path);

        Assert.Empty(read.Contracts);
        var problem = ContractSignature.Parse("oahu 3 contract ScreenViewModel").Problem!;
        Assert.True(problem.IsOtherVersion);
        Assert.Equal(
            [new NativeDiagnostic(
                NativeRules.OtherVersion,
                NativeSeverity.Error,
                "Contract App.IScreenViewModel, registered by App.ScreenViewModelExporter, has a signature this build tool does not read. " +
                $"{problem.Message} Rebuild the assembly with AdamE.Oahu {StampReader.PackageVersion}, the version of this build tool.",
                path)],
            read.Diagnostics);
    }

    // Only a signature refused for its version is one of another version; any other refusal says the signature is
    // not one, with the line the reader names.
    [Theory]
    [InlineData("oahu 4 contract ScreenViewModel\\nnonsense", 2)]
    [InlineData("oahu x contract ScreenViewModel", 1)]
    [InlineData("stream 0 state Title: string", 1)]
    public void A_signature_the_reader_refuses_otherwise_cannot_be_read(string signature, int line)
    {
        var path = Copy($"(Signature = \"{signature}\")");

        var read = StampReader.Read(path);

        Assert.Empty(read.Contracts);
        var problem = ContractSignature.Parse(signature.Replace("\\n", "\n", StringComparison.Ordinal)).Problem!;
        Assert.False(problem.IsOtherVersion);
        Assert.Equal(line, problem.Line);
        Assert.Equal(
            [new NativeDiagnostic(
                NativeRules.UnreadableAssembly,
                NativeSeverity.Error,
                "The signature of contract App.IScreenViewModel, registered by App.ScreenViewModelExporter, cannot be read: " +
                $"it is refused at its line {line}. {problem.Message}",
                path)],
            read.Diagnostics);
    }

    // A contract registered twice in one assembly, which the core refuses when the app creates its exporter, has no
    // stamp: both exporters are named.
    [Fact]
    public void A_contract_registered_twice_in_one_assembly_is_an_error_naming_both_exporters()
    {
        var contracts = Build("App.Contracts", [Screen]);
        var copy = contracts.Exporter("App.ScreenViewModelExporter")
            .Replace("global::App.ScreenViewModelExporter", "global::Elsewhere.ScreenViewModelExporter", StringComparison.Ordinal)
            .Replace("namespace App\n", "namespace Elsewhere\n", StringComparison.Ordinal);
        var built = Build("App.Twice", [Screen, copy, GenericLooking]);

        var read = StampReader.Read(built.Path(reference: false));

        Assert.Equal(["App.List1.IGrid2ViewModel"], read.Contracts.Select(contract => contract.FullName));
        Assert.Equal(
            [new NativeDiagnostic(
                NativeRules.RegisteredTwice,
                NativeSeverity.Error,
                "Contract App.IScreenViewModel is registered 2 times, by App.ScreenViewModelExporter, Elsewhere.ScreenViewModelExporter. " +
                "A contract has one exporter, the one Oahu's generator writes for it: remove the others.",
                built.Path(reference: false))],
            read.Diagnostics);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public void An_assembly_with_no_contract_is_a_warning(bool reference)
    {
        var built = Build("App.Plain", ["namespace App; public sealed class Plain;"], generate: false);

        var read = StampReader.Read(built.Path(reference));

        Assert.Empty(read.Contracts);
        Assert.Equal(
            [new NativeDiagnostic(
                NativeRules.NoContracts,
                NativeSeverity.Warning,
                "The assembly registers no contract, so there is no native code to generate from it. A contract is registered " +
                "by the exporter Oahu's generator writes for it, in a project that references AdamE.Oahu.",
                built.Path(reference))],
            read.Diagnostics);
    }

    [Theory]
    [MemberData(nameof(BothForms))]
    public void Two_reads_are_equal(bool reference)
    {
        var built = Build("App.Contracts", [Screen, Several, NotAscii]);

        Assert.Equal(StampReader.Read(built.Path(reference)), StampReader.Read(built.Path(reference)));
    }

    // The module version ID is the one the runtime's loader reads from the assembly: a copy of the file has it too, and
    // another build, as the reference assembly is, has its own. An assembly that cannot be read has none.
    [Fact]
    public void An_assembly_s_module_version_ID_is_its_manifest_module_s()
    {
        var built = Build("App.Contracts", [Screen]);
        var copy = Path.Combine(_directory.FullName, "copy.dll");
        File.Copy(built.Path(reference: false), copy);
        var context = new System.Runtime.Loader.AssemblyLoadContext("mvid", isCollectible: true);
        Guid loaded;
        try
        {
            using var image = new MemoryStream(built.Image);
            loaded = context.LoadFromStream(image).ManifestModule.ModuleVersionId;
        }
        finally
        {
            context.Unload();
        }

        var read = StampReader.Read(built.Path(reference: false));

        Assert.NotEqual(Guid.Empty, loaded);
        Assert.Equal(loaded, read.Mvid);
        Assert.Equal(loaded, StampReader.Read(copy).Mvid);
        Assert.NotNull(StampReader.Read(built.Path(reference: true)).Mvid);
        Assert.NotEqual(loaded, StampReader.Read(built.Path(reference: true)).Mvid);
        Assert.Null(StampReader.Read(Path.Combine(_directory.FullName, "missing.dll")).Mvid);
    }

    // What is not an assembly as a compiler writes one: each is unreadable, with no exception and with no more memory
    // than the file's size asks for. A pipe, a file of 2 GiB and portable PDB metadata each say which they are, and a
    // file a byte shorter is read as any other. A pipe that nothing writes to is one as well, and is not waited for.
    // On Linux and macOS, where the reader opens the file with the system's own open, a file that is missing, a folder
    // and a file held with no reading shared each say so in the reader's words; on Windows .NET says why.
    public static TheoryData<string> Hostile =>
    [
        "empty", "truncated in the headers", "truncated in the metadata", "not a PE file", "a native image",
        "a PE with no metadata", "a huge signature length", "a huge blob length", "a module", "missing",
        "a pipe", "a pipe with no writer", "2 GiB long", "a byte short of 2 GiB", "portable PDB metadata",
        "a folder", "held with no reading shared",
    ];

    [Theory]
    [MemberData(nameof(Hostile))]
    public async Task What_is_not_an_assembly_as_a_compiler_writes_one_is_unreadable(string what)
    {
        var built = Build("App.Contracts", [Screen]);
        var image = File.ReadAllBytes(built.Path(reference: false));
        var path = Path.Combine(_directory.FullName, "hostile.dll");
        string? reason = null;
        // What the test holds open while the file is read.
        FileStream? held = null;
        var unix = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
        switch (what)
        {
            case "empty":
                File.WriteAllBytes(path, []);
                break;
            case "truncated in the headers":
                File.WriteAllBytes(path, image[..200]);
                break;
            case "truncated in the metadata":
                File.WriteAllBytes(path, image[..(image.Length / 2)]);
                break;
            case "not a PE file":
                File.WriteAllText(path, Screen);
                break;
            case "a native image":
                File.WriteAllBytes(path, NativeImage());
                break;
            case "a PE with no metadata":
                File.WriteAllBytes(path, WithoutCorHeader(image));
                break;
            case "a huge signature length":
                File.WriteAllBytes(path, WithSignatureLength(image, built.Signature("App.ScreenViewModelExporter")));
                break;
            case "a huge blob length":
                File.WriteAllBytes(path, WithRegistrationBlobLength(image));
                break;
            case "a module":
                File.WriteAllBytes(path, Build("App.Module", [Screen], generate: false, kind: OutputKind.NetModule).Image);
                break;
            case "a pipe":
                Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no mkfifo.");
                held = await FifoWithWriter(path);
                reason = "it is a pipe, or another stream that cannot seek.";
                break;
            case "a pipe with no writer":
                Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no mkfifo.");
                await MakeFifo(path);
                reason = "it is a pipe, or another stream that cannot seek.";
                break;
            case "2 GiB long":
                Assert.SkipWhen(OperatingSystem.IsWindows(), "SetLength does not make a sparse file on NTFS.");
                using (var file = File.Create(path))
                    file.SetLength(int.MaxValue + 1L);
                reason = "it is 2 GiB or larger, too large to be read as a PE image.";
                break;
            case "a byte short of 2 GiB":
                Assert.SkipWhen(OperatingSystem.IsWindows(), "SetLength does not make a sparse file on NTFS.");
                using (var file = File.Create(path))
                    file.SetLength(int.MaxValue);
                reason = "it is not a .NET assembly, as it has no metadata.";
                break;
            case "portable PDB metadata":
                File.WriteAllBytes(path, PortablePdbImage());
                reason = "it is portable PDB debug metadata, not an assembly.";
                break;
            case "missing":
                reason = unix ? "No such file or directory." : null;
                break;
            case "a folder":
                Directory.CreateDirectory(path);
                reason = unix ? "it is a folder." : null;
                break;
            case "held with no reading shared":
                // On Linux and macOS the test holds the file by .NET's lock, which the process's setting can turn off.
                Assert.SkipWhen(unix && LockingIsOff(), "File locking is off in this process, so nothing holds the file.");
                File.WriteAllBytes(path, image);
                held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                reason = unix ? "another process holds it with no reading shared." : null;
                break;
        }

        // The read has a thread of its own and a time limit, so that one that never returns, as .NET's open of a FIFO
        // with no writer does not, fails the test rather than hangs it.
        AssemblyStamps read;
        long allocated;
        using (held)
        {
            (read, allocated) = await Task.Run(
                    () =>
                    {
                        var before = GC.GetAllocatedBytesForCurrentThread();
                        var stamps = StampReader.Read(path);
                        return (stamps, GC.GetAllocatedBytesForCurrentThread() - before);
                    },
                    CancellationToken.None)
                .WaitAsync(Limit, TestContext.Current.CancellationToken);
        }

        Assert.Empty(read.Contracts);
        var diagnostic = Assert.Single(read.Diagnostics);
        Assert.Equal((NativeRules.UnreadableAssembly, NativeSeverity.Error, path), (diagnostic.Id, diagnostic.Severity, diagnostic.Assembly));
        // A length past the blob's end is the registration's alone, as anything of one attribute is.
        Assert.StartsWith(
            what.StartsWith("a huge", StringComparison.Ordinal)
                ? "The assembly attribute of class App.ScreenViewModelExporter+RegistrationAttribute cannot be read, so it registers nothing: "
                : "The assembly cannot be read: ",
            diagnostic.Message,
            StringComparison.Ordinal);
        if (reason is not null)
            Assert.Equal($"The assembly cannot be read: {reason}", diagnostic.Message);
        Assert.True(allocated < 1024 * 1024 + 4L * image.Length, $"Reading allocated {allocated} bytes.");
    }

    // .NET's setting that turns its file locks off turns the reader's off as well: a file held with no reading shared
    // is then read, as .NET's own open reads it. The switch is the process's, so it is set back; nothing else in these
    // tests reads it, as .NET itself read it once, when the process opened its first file. The test needs a process
    // where locking is on and the switch is the one to say so: the environment variable, where it says yes or no,
    // says so over the switch.
    [Fact]
    public void A_file_held_with_no_reading_shared_is_read_once_file_locking_is_off()
    {
        Assert.SkipUnless(
            OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Only Linux and macOS share a file by a lock that can be turned off.");
        Assert.SkipWhen(LockingIsOff(), "File locking is off in this process, so nothing holds the file.");
        var variable = Environment.GetEnvironmentVariable(LockingVariable);
        Assert.SkipWhen(
            UnixFile.LockingDisabled(variable, true) == UnixFile.LockingDisabled(variable, false),
            $"{LockingVariable} says whether files are locked in this process, whatever the switch says.");
        var path = Build("App.Contracts", [Screen]).Path(reference: false);
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Null(StampReader.Read(path).Mvid);

        AppContext.SetSwitch(LockingSwitch, true);
        try
        {
            var read = StampReader.Read(path);

            Assert.Empty(read.Diagnostics);
            Assert.NotNull(read.Mvid);
        }
        finally
        {
            AppContext.SetSwitch(LockingSwitch, false);
        }
    }

    // .NET's setting that turns its file locks off, by its two names.
    private const string LockingVariable = "DOTNET_SYSTEM_IO_DISABLEFILELOCKING";
    private const string LockingSwitch = "System.IO.DisableFileLocking";

    // Whether the setting is on in this process, by either name. A test's own hold on a file is then no lock.
    private static bool LockingIsOff() =>
        UnixFile.LockingDisabled(
            Environment.GetEnvironmentVariable(LockingVariable),
            AppContext.TryGetSwitch(LockingSwitch, out var off) ? off : null);

    // The setting is read as .NET reads it: the environment variable where it says yes or no, in any letter case, and
    // otherwise the switch, which is off when it is not set.
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData("1", false, true)]
    [InlineData("TRUE", null, true)]
    [InlineData("0", true, false)]
    [InlineData("False", true, false)]
    [InlineData("yes", true, true)]
    [InlineData("", null, false)]
    public void Whether_file_locking_is_off_is_the_variables_to_say_before_the_switchs(string? variable, bool? @switch, bool off) =>
        Assert.Equal(off, UnixFile.LockingDisabled(variable, @switch));

    // How long a read or an open may take before the test fails.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    // Makes a FIFO at the path and opens it for writing, as `cat App.dll > fifo` has it open once a reader has come.
    // Each end's open returns once the other end is open, so a reader is opened beside the writer and closed once
    // both are open. That leaves the FIFO with its writer alone, whenever the read under test opens it.
    private static async Task<FileStream> FifoWithWriter(string path)
    {
        await MakeFifo(path);
        var reader = Task.Run(() => new FileStream(path, FileMode.Open, FileAccess.Read), CancellationToken.None);
        var writer = Task.Run(() => new FileStream(path, FileMode.Open, FileAccess.Write), CancellationToken.None);
        var open = await writer.WaitAsync(Limit, TestContext.Current.CancellationToken);
        (await reader.WaitAsync(Limit, TestContext.Current.CancellationToken)).Dispose();
        return open;
    }

    // Makes a FIFO at the path, which nothing has open.
    private static async Task MakeFifo(string path)
    {
        using var mkfifo = System.Diagnostics.Process.Start("mkfifo", [path]);
        await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, mkfifo.ExitCode);
    }

    // A path that is none, or that names no file the system can open, is the assembly's diagnostic, with the path as
    // given where it has no absolute form.
    [Theory]
    [InlineData("")]
    [InlineData("App\0.dll")]
    [InlineData(null)]
    public void A_path_that_is_not_one_is_unreadable(string? given)
    {
        var path = given ?? Path.Combine(_directory.FullName, new string('a', 5000) + ".dll");

        var read = StampReader.Read(path);

        Assert.Empty(read.Contracts);
        var diagnostic = Assert.Single(read.Diagnostics);
        Assert.Equal((NativeRules.UnreadableAssembly, NativeSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.StartsWith("The assembly cannot be read: ", diagnostic.Message, StringComparison.Ordinal);
        if (given is not null)
            Assert.Equal(given, diagnostic.Assembly);
    }

    // A registration that cannot be read is reported on its own, naming its class, and the assembly's other contracts
    // are read: here a copy of the exporter whose registration is of a generic instantiation.
    [Theory]
    [MemberData(nameof(BothForms))]
    public void A_registration_that_cannot_be_read_leaves_the_others_read(bool reference)
    {
        var contracts = Build("App.Contracts", [Screen]);
        const string Registered = "OahuExporterRegistrationAttribute<global::App.IScreenViewModel>";
        const string Factory = "CreateExporter(global::App.IScreenViewModel viewModel) => new global::Elsewhere.ScreenViewModelExporter(viewModel);";
        var copy = contracts.Exporter("App.ScreenViewModelExporter")
            .Replace("global::App.ScreenViewModelExporter", "global::Elsewhere.ScreenViewModelExporter", StringComparison.Ordinal)
            .Replace("namespace App\n", "namespace Elsewhere\n", StringComparison.Ordinal);
        Assert.Contains(Registered, copy, StringComparison.Ordinal);
        Assert.Contains(Factory, copy, StringComparison.Ordinal);
        copy = copy
            .Replace(Registered, "OahuExporterRegistrationAttribute<global::System.Collections.Generic.List<int>>", StringComparison.Ordinal)
            .Replace(Factory, "CreateExporter(global::System.Collections.Generic.List<int> viewModel) => throw null!;", StringComparison.Ordinal);
        var built = Build("App.Mixed", [Screen, copy]);

        var read = StampReader.Read(built.Path(reference));

        Assert.Equal(["App.IScreenViewModel"], read.Contracts.Select(contract => contract.FullName));
        Assert.Equal(
            [new NativeDiagnostic(
                NativeRules.UnreadableAssembly,
                NativeSeverity.Error,
                "The assembly attribute of class Elsewhere.ScreenViewModelExporter+RegistrationAttribute cannot be read, so it registers " +
                "nothing: it registers a type that is not a named type, as a contract's interface is.",
                built.Path(reference))],
            read.Diagnostics);
    }

    // A GeneratedCodeAttribute the project declares, which the generator's annotation, or a copy's, binds to. The tool
    // is read as the analyzer reads it: the first argument, declared as a string or an object, whatever follows it, an
    // enum included; or, when the constructor takes one argument, declared as an array or an object, the first item of
    // the array given. Any other first argument is not the tool, and the class is no exporter.
    [Theory]
    [InlineData("string tool, string version, System.DayOfWeek day = System.DayOfWeek.Friday", null, true)]
    [InlineData("object tool, object version", null, true)]
    [InlineData("params string[] parts", null, true)]
    [InlineData("params object[] parts", null, true)]
    [InlineData("object parts", "new[] { \"AdamE.Oahu\", \"1.0\" }", true)]
    [InlineData("object parts", "new object[] { \"AdamE.Oahu\", 1 }", true)]
    [InlineData("System.DayOfWeek day, string tool, string version", "System.DayOfWeek.Friday, \"AdamE.Oahu\", \"1.0\"", false)]
    [InlineData("string[] tools, string version", "new[] { \"AdamE.Oahu\" }, \"1.0\"", false)]
    [InlineData("object parts", "System.DayOfWeek.Friday", false)]
    [InlineData("params string[] parts", "\"1.0\", \"AdamE.Oahu\"", false)]
    public void A_project_s_own_GeneratedCodeAttribute_marks_an_exporter_as_the_analyzer_reads_it(string parameters, string? arguments, bool exporter)
    {
        var marker = $$"""
            namespace System.CodeDom.Compiler
            {
                [System.AttributeUsage(System.AttributeTargets.All)]
                public sealed class GeneratedCodeAttribute : System.Attribute
                {
                    public GeneratedCodeAttribute({{parameters}}) { }
                }
            }
            """;
        var built = arguments is null
            ? Build("App.Marked", [Screen, marker])
            : Build(
                "App.Marked",
                [
                    Screen,
                    marker,
                    Regex.Replace(
                        Build("App.Contracts", [Screen]).Exporter("App.ScreenViewModelExporter"),
                        "GeneratedCodeAttribute\\(\"AdamE\\.Oahu\", \"[^\"]*\"\\)",
                        $"GeneratedCodeAttribute({arguments})"),
                ],
                generate: false);

        foreach (var reference in new[] { false, true })
        {
            var read = StampReader.Read(built.Path(reference));

            Assert.Equal(exporter ? ["App.IScreenViewModel"] : [], read.Contracts.Select(contract => contract.FullName));
            Assert.Equal(exporter ? [] : [NativeRules.NoContracts], read.Diagnostics.Select(diagnostic => diagnostic.Id));
        }
    }

    // Hand-built metadata, as no compiler writes it: what is nested 100,000 deep is not read into, so there is no
    // stack overflow and no more memory than the file's size asks for. A marker whose first argument is an array inside
    // an array is no tool, and the class no exporter; a registration whose Signature, or another argument, holds one,
    // or whose registered type is one, is that attribute's diagnostic.
    public static TheoryData<string> Deep => ["none", "marker", "signature", "other argument", "registered type"];

    [Theory]
    [MemberData(nameof(Deep))]
    public void What_is_nested_deep_is_not_read_into(string where)
    {
        const int Depth = 100_000;
        const string Signature = "oahu 4 contract Screen\nstream 0 state Title: string";
        var path = Path.Combine(_directory.FullName, "Crafted.dll");
        var image = Crafted(
            registered: (blob, registration, contract) =>
            {
                blob.WriteByte((byte)SignatureTypeCode.GenericTypeInstance);
                blob.WriteByte((byte)SignatureTypeKind.Class);
                blob.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(registration));
                blob.WriteCompressedInteger(1);
                for (var level = 0; where == "registered type" && level < Depth; level++)
                    blob.WriteByte((byte)SignatureTypeCode.SZArray);
                blob.WriteByte((byte)SignatureTypeKind.Class);
                blob.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(contract));
            },
            marker: (signature, value) =>
            {
                signature.WriteByte((byte)SignatureAttributes.Instance);
                signature.WriteCompressedInteger(where == "marker" ? 1 : 2);
                signature.WriteByte((byte)SignatureTypeCode.Void);
                if (where == "marker")
                {
                    signature.WriteByte((byte)SignatureTypeCode.Object);
                    value.WriteUInt16(1);
                    Nested(value, Depth);
                    value.WriteSerializedString("AdamE.Oahu");
                }
                else
                {
                    signature.WriteByte((byte)SignatureTypeCode.String);
                    signature.WriteByte((byte)SignatureTypeCode.String);
                    value.WriteUInt16(1);
                    value.WriteSerializedString("AdamE.Oahu");
                    value.WriteSerializedString("1.0");
                }

                value.WriteUInt16(0);
            },
            registration: value =>
            {
                value.WriteUInt16(1);
                value.WriteUInt16(where == "other argument" ? (ushort)2 : (ushort)1);
                if (where == "other argument")
                {
                    value.WriteByte((byte)CustomAttributeNamedArgumentKind.Property);
                    value.WriteByte((byte)SerializationTypeCode.TaggedObject);
                    value.WriteSerializedString("Note");
                    Nested(value, Depth);
                    value.WriteSerializedString("note");
                }

                value.WriteByte((byte)CustomAttributeNamedArgumentKind.Property);
                value.WriteByte((byte)(where == "signature" ? SerializationTypeCode.TaggedObject : SerializationTypeCode.String));
                value.WriteSerializedString("Signature");
                if (where == "signature")
                    Nested(value, Depth);
                value.WriteSerializedString(Signature);
            });
        File.WriteAllBytes(path, image);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var read = StampReader.Read(path);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.True(allocated < 1024 * 1024 + 4L * image.Length, $"Reading allocated {allocated} bytes.");
        var expected = where switch
        {
            "none" => [],
            "marker" => [new NativeDiagnostic(NativeRules.NoContracts, NativeSeverity.Warning, read.Diagnostics.Single().Message, path)],
            _ => new[]
            {
                new NativeDiagnostic(
                    NativeRules.UnreadableAssembly,
                    NativeSeverity.Error,
                    "The assembly attribute of class App.ScreenExporter+RegistrationAttribute cannot be read, so it registers nothing: " + where switch
                    {
                        "signature" => "it sets its signature more than once, or to what is not a string.",
                        "other argument" => "it has an argument inside another, as no registration has.",
                        _ => "it registers a type that is not a named type, as a contract's interface is.",
                    },
                    path),
            },
        };
        Assert.Equal(expected, read.Diagnostics);
        Assert.Equal(where == "none" ? ["App.IScreen"] : [], read.Contracts.Select(contract => contract.FullName));
    }

    // Named arguments a registration does not use are read past without reading their values into memory, however long:
    // a large array of bytes or a long string still leaves the contract read. One that ends past the value is refused,
    // as a read past it is, and the registration is that attribute's diagnostic.
    [Theory]
    [InlineData("large bytes", true)]
    [InlineData("large string", true)]
    [InlineData("truncated ints", false)]
    [InlineData("truncated string", false)]
    public void An_unused_named_argument_is_read_past_without_its_value(string what, bool reads)
    {
        const int Large = 1_000_000;
        var path = Path.Combine(_directory.FullName, "Crafted.dll");
        var image = Crafted(
            registered: RegisteredScreen,
            marker: OahuMarker,
            registration: value =>
            {
                value.WriteUInt16(1);
                value.WriteUInt16(2);
                value.WriteByte((byte)CustomAttributeNamedArgumentKind.Property);
                value.WriteByte((byte)SerializationTypeCode.String);
                value.WriteSerializedString("Signature");
                value.WriteSerializedString("oahu 4 contract Screen\nstream 0 state Title: string");
                value.WriteByte((byte)CustomAttributeNamedArgumentKind.Property);
                switch (what)
                {
                    case "large bytes":
                        value.WriteByte((byte)SerializationTypeCode.SZArray);
                        value.WriteByte((byte)SerializationTypeCode.Byte);
                        value.WriteSerializedString("Note");
                        value.WriteUInt32(Large);
                        value.WriteBytes(7, Large);
                        break;
                    case "large string":
                        value.WriteByte((byte)SerializationTypeCode.String);
                        value.WriteSerializedString("Note");
                        value.WriteSerializedString(new string('n', Large));
                        break;
                    case "truncated ints":
                        value.WriteByte((byte)SerializationTypeCode.SZArray);
                        value.WriteByte((byte)SerializationTypeCode.Int32);
                        value.WriteSerializedString("Note");
                        value.WriteUInt32(10);
                        value.WriteBytes(7, 12);
                        break;
                    default:
                        value.WriteByte((byte)SerializationTypeCode.String);
                        value.WriteSerializedString("Note");
                        value.WriteCompressedInteger(1000);
                        value.WriteBytes((byte)'n', 10);
                        break;
                }
            });
        File.WriteAllBytes(path, image);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var read = StampReader.Read(path);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.True(allocated < 1024 * 1024 + 2L * image.Length, $"Reading allocated {allocated} bytes.");
        if (reads)
        {
            Assert.Empty(read.Diagnostics);
            Assert.Equal(["App.IScreen"], read.Contracts.Select(contract => contract.FullName));
        }
        else
        {
            Assert.Empty(read.Contracts);
            var diagnostic = Assert.Single(read.Diagnostics);
            Assert.Equal((NativeRules.UnreadableAssembly, NativeSeverity.Error, path), (diagnostic.Id, diagnostic.Severity, diagnostic.Assembly));
            Assert.StartsWith(
                "The assembly attribute of class App.ScreenExporter+RegistrationAttribute cannot be read, so it registers nothing: ",
                diagnostic.Message,
                StringComparison.Ordinal);
        }
    }

    // The registration's base: the core's registration of App.IScreen.
    private static void RegisteredScreen(BlobBuilder blob, EntityHandle registration, EntityHandle contract)
    {
        blob.WriteByte((byte)SignatureTypeCode.GenericTypeInstance);
        blob.WriteByte((byte)SignatureTypeKind.Class);
        blob.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(registration));
        blob.WriteCompressedInteger(1);
        blob.WriteByte((byte)SignatureTypeKind.Class);
        blob.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(contract));
    }

    // GeneratedCodeAttribute(string, string) naming Oahu's tool.
    private static void OahuMarker(BlobBuilder signature, BlobBuilder value)
    {
        signature.WriteByte((byte)SignatureAttributes.Instance);
        signature.WriteCompressedInteger(2);
        signature.WriteByte((byte)SignatureTypeCode.Void);
        signature.WriteByte((byte)SignatureTypeCode.String);
        signature.WriteByte((byte)SignatureTypeCode.String);
        value.WriteUInt16(1);
        value.WriteSerializedString("AdamE.Oahu");
        value.WriteSerializedString("1.0");
        value.WriteUInt16(0);
    }

    // An object holding an array of objects whose first item holds the next, to the depth: the tool's string is written
    // after the deepest.
    private static void Nested(BlobBuilder value, int depth)
    {
        for (var level = 0; level < depth; level++)
        {
            value.WriteByte((byte)SerializationTypeCode.SZArray);
            value.WriteByte((byte)SerializationTypeCode.TaggedObject);
            value.WriteUInt32(1);
        }

        value.WriteByte((byte)SerializationTypeCode.String);
    }

    // An assembly Crafted with the contract App.IScreen and its exporter App.ScreenExporter, whose nested
    // RegistrationAttribute derives from the given signature, and with the given marker and registration values.
    private static byte[] Crafted(
        Action<BlobBuilder, EntityHandle, EntityHandle> registered, Action<BlobBuilder, BlobBuilder> marker, Action<BlobBuilder> registration)
    {
        var metadata = new MetadataBuilder();
        StringHandle Text(string text) => metadata.GetOrAddString(text);
        metadata.AddModule(0, Text("Crafted.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        var assembly = metadata.AddAssembly(Text("Crafted"), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        var core = metadata.AddAssemblyReference(Text("AdamE.Oahu"), new Version(0, 0, 0, 0), default, default, 0, default);
        var runtime = metadata.AddAssemblyReference(Text("System.Runtime"), new Version(11, 0, 0, 0), default, default, 0, default);
        var exporterBase = metadata.AddTypeReference(core, Text("AdamE.Oahu.Hosting"), Text("OahuExporter"));
        var registrationBase = metadata.AddTypeReference(core, Text("AdamE.Oahu.Hosting"), Text("OahuExporterRegistrationAttribute`1"));
        var generatedCode = metadata.AddTypeReference(runtime, Text("System.CodeDom.Compiler"), Text("GeneratedCodeAttribute"));

        var fields = MetadataTokens.FieldDefinitionHandle(1);
        var methods = MetadataTokens.MethodDefinitionHandle(1);
        metadata.AddTypeDefinition(default, default, Text("<Module>"), default, fields, methods);
        var contract = metadata.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract, Text("App"), Text("IScreen"), default, fields, methods);
        var exporter = metadata.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Sealed, Text("App"), Text("ScreenExporter"), exporterBase, fields, methods);
        var spec = new BlobBuilder();
        registered(spec, registrationBase, contract);
        var registrationType = metadata.AddTypeDefinition(
            TypeAttributes.NestedAssembly | TypeAttributes.Sealed, default, Text("RegistrationAttribute"),
            metadata.AddTypeSpecification(metadata.GetOrAddBlob(spec)), fields, methods);
        metadata.AddNestedType(registrationType, exporter);
        var constructor = new BlobBuilder();
        constructor.WriteByte((byte)SignatureAttributes.Instance);
        constructor.WriteCompressedInteger(0);
        constructor.WriteByte((byte)SignatureTypeCode.Void);
        var registrationConstructor = metadata.AddMethodDefinition(
            MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, MethodImplAttributes.IL,
            Text(".ctor"), metadata.GetOrAddBlob(constructor), -1, default);

        var markerSignature = new BlobBuilder();
        var markerValue = new BlobBuilder();
        marker(markerSignature, markerValue);
        var markerConstructor = metadata.AddMemberReference(generatedCode, Text(".ctor"), metadata.GetOrAddBlob(markerSignature));
        metadata.AddCustomAttribute(exporter, markerConstructor, metadata.GetOrAddBlob(markerValue));
        var registrationValue = new BlobBuilder();
        registration(registrationValue);
        metadata.AddCustomAttribute(assembly, registrationConstructor, metadata.GetOrAddBlob(registrationValue));

        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
        return image.ToArray();
    }

    [Fact]
    public void The_build_s_own_IDs_are_its_core_s_and_differ()
    {
        var ids = typeof(NativeRules).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ids, id => Assert.InRange(int.Parse(id["OAHU".Length..], CultureInfo.InvariantCulture), 200, 229));
        Assert.All(ids, id => Assert.StartsWith("OAHU", id, StringComparison.Ordinal));
    }

    [Fact]
    public void A_diagnostic_is_written_as_MSBuild_reads_one()
    {
        Assert.Equal(
            "/x/App.dll : warning OAHU200: Text.",
            new NativeDiagnostic(NativeRules.NoContracts, NativeSeverity.Warning, "Text.", "/x/App.dll").ToString());
        Assert.Equal(
            "oahu-native : error OAHU203: Text.",
            new NativeDiagnostic(NativeRules.UnreadableAssembly, NativeSeverity.Error, "Text.", null).ToString());
    }

    // The contract's assembly with its generated exporter compiled from source, with the registration's argument list
    // replaced: the generator's own file, changed in that one line.
    internal string Copy(string arguments)
    {
        var contracts = Build("App.Contracts", [Screen]);
        var exporter = contracts.Exporter("App.ScreenViewModelExporter");
        Assert.Contains(Registration, exporter, StringComparison.Ordinal);
        const string Declared = "class RegistrationAttribute : global::AdamE.Oahu.Hosting.OahuExporterRegistrationAttribute<global::App.IScreenViewModel>";
        var body = exporter.IndexOf("{\n", exporter.IndexOf(Declared, StringComparison.Ordinal), StringComparison.Ordinal) + 2;
        var copy = exporter.Insert(body, "public string Note { get; init; } = \"\";\n")
            .Replace(Registration, $"[assembly: global::App.ScreenViewModelExporter.RegistrationAttribute{arguments}]", StringComparison.Ordinal);
        Assert.Contains("public string Note", copy, StringComparison.Ordinal);
        return Build("App.Copy", [Screen, copy], generate: false).Path(reference: false);
    }

    private static readonly MetadataReference[] References =
    [
        .. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "refs"), "*.dll").Select(path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(OahuExporter).Assembly.Location),
    ];

    // Compiles the sources, with Oahu's generator unless told not to, as an assembly of the name, and writes it and its
    // reference assembly to the test's folder.
    internal Built Build(
        string name, IEnumerable<string> sources, bool generate = true, MetadataReference? reference = null, OutputKind kind = OutputKind.DynamicallyLinkedLibrary)
    {
        var parse = CSharpParseOptions.Default;
        Compilation compilation = CSharpCompilation.Create(
            name,
            sources.Select((source, index) => CSharpSyntaxTree.ParseText(source, parse, path: $"Source{index}.cs", cancellationToken: TestContext.Current.CancellationToken)),
            reference is null ? References : [.. References, reference],
            new CSharpCompilationOptions(kind, nullableContextOptions: NullableContextOptions.Enable));
        var generated = ImmutableArray<(string HintName, string Text)>.Empty;
        if (generate)
        {
            var driver = CSharpGeneratorDriver.Create([new ExporterGenerator().AsSourceGenerator()], parseOptions: parse)
                .RunGeneratorsAndUpdateCompilation(compilation, out compilation, out _, TestContext.Current.CancellationToken);
            var result = Assert.Single(driver.GetRunResult().Results);
            Assert.Null(result.Exception);
            generated = [.. result.GeneratedSources.Select(file => (file.HintName, file.SourceText.ToString()))];
        }

        var directory = Directory.CreateDirectory(Path.Combine(_directory.FullName, Guid.NewGuid().ToString("N")));
        var path = Path.Combine(directory.FullName, name + (kind == OutputKind.NetModule ? ".netmodule" : ".dll"));
        var referencePath = Path.Combine(directory.FullName, "ref", name + ".dll");
        Directory.CreateDirectory(Path.GetDirectoryName(referencePath)!);
        using (var image = new MemoryStream())
        {
            var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
            File.WriteAllBytes(path, image.ToArray());
        }

        if (kind != OutputKind.NetModule)
        {
            using var image = new MemoryStream();
            var emitted = compilation.Emit(image, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success);
            File.WriteAllBytes(referencePath, image.ToArray());
        }

        return new(compilation, generated, path, referencePath);
    }

    internal sealed record Built(Compilation Compilation, ImmutableArray<(string HintName, string Text)> Generated, string ImplementationPath, string ReferencePath)
    {
        public string Path(bool reference) => reference ? ReferencePath : ImplementationPath;

        public byte[] Image => File.ReadAllBytes(ImplementationPath);

        public MetadataReference Reference => MetadataReference.CreateFromFile(ReferencePath);

        // The exporter's file, as the generator wrote it.
        public string Exporter(string exporter) =>
            Assert.Single(Generated, file => file.HintName == exporter.Split('.')[^1] + ".g.cs").Text;

        // The exporter's OahuSignature constant.
        public string Signature(string exporter) =>
            (string)Assert.Single(
                Compilation.GetTypeByMetadataName(exporter)!.GetMembers("OahuSignature").OfType<IFieldSymbol>()).ConstantValue!;
    }

    // A PE image with code and no metadata, as a native library is.
    private static byte[] NativeImage()
    {
        var header = new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll);
        var builder = new NativeBuilder(header);
        var blob = new BlobBuilder();
        builder.Serialize(blob);
        return blob.ToArray();
    }

    private sealed class NativeBuilder(PEHeaderBuilder header)
        : PEBuilder(header, deterministicIdProvider: _ => default)
    {
        protected override ImmutableArray<Section> CreateSections() =>
            [new Section(".text", SectionCharacteristics.ContainsCode | SectionCharacteristics.MemExecute | SectionCharacteristics.MemRead)];

        protected override BlobBuilder SerializeSection(string name, SectionLocation location)
        {
            var section = new BlobBuilder();
            section.WriteBytes(0xC3, 16);
            return section;
        }

        protected override PEDirectoriesBuilder GetDirectories() => new();
    }

    // The image with its CLI header's directory entry cleared, so that it says it has no metadata.
    private static byte[] WithoutCorHeader(byte[] image)
    {
        var copy = (byte[])image.Clone();
        using var pe = new PEReader(new MemoryStream(image));
        var optional = pe.PEHeaders.PEHeaderStartOffset;
        // The CLI header is the 15th data directory, after the 96 (PE32) or 112 (PE32+) bytes of the optional header.
        var directories = optional + (pe.PEHeaders.PEHeader!.Magic == PEMagic.PE32 ? 96 : 112);
        Array.Clear(copy, directories + (14 * 8), 8);
        return copy;
    }

    // An image of an assembly's tables whose metadata says it is portable PDB debug metadata: its GUID heap's stream
    // header renamed #Pdb, a name of the same 8 bytes. The heap's two GUIDs are read as the #Pdb stream's 32 bytes: a
    // PDB ID, no entry point and no referenced type system tables.
    private static byte[] PortablePdbImage()
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Pdb.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.GetOrAddGuid(new Guid([1, 2, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        metadata.AddAssembly(metadata.GetOrAddString("Pdb"), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(
            default, default, metadata.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder()).Serialize(image);
        var copy = image.ToArray();
        "#Pdb\0\0\0\0"u8.CopyTo(copy.AsSpan(IndexOf(copy, [.. "#GUID\0\0\0"u8])));
        return copy;
    }

    // The image with the length of the registration's signature, a serialized string, set to the most two bytes give.
    private static byte[] WithSignatureLength(byte[] image, string signature)
    {
        var text = Encoding.UTF8.GetBytes(signature);
        Assert.InRange(text.Length, 0x80, 0x3FFF);
        var at = IndexOf(image, [.. "\tSignature"u8, (byte)(0x80 | (text.Length >> 8)), (byte)text.Length, .. text]);
        var copy = (byte[])image.Clone();
        copy[at + 10] = 0xBF;
        copy[at + 11] = 0xFF;
        return copy;
    }

    // The image with the length of the registration's blob, which starts with the prolog, one named argument and the
    // property Signature of type string, set to the most two bytes give.
    private static byte[] WithRegistrationBlobLength(byte[] image)
    {
        var at = IndexOf(image, [0x01, 0x00, 0x01, 0x00, 0x54, 0x0E, .. "\tSignature"u8]);
        Assert.True((image[at - 2] & 0xC0) == 0x80, "The registration's blob has a two-byte length.");
        var copy = (byte[])image.Clone();
        copy[at - 2] = 0xBF;
        copy[at - 1] = 0xFF;
        return copy;
    }

    private static int IndexOf(byte[] image, byte[] part)
    {
        var at = image.AsSpan().IndexOf(part);
        Assert.True(at >= 0, "The image has the bytes looked for.");
        Assert.Equal(-1, image.AsSpan(at + 1).IndexOf(part));
        return at;
    }
}
