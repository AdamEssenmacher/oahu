using System.Reflection;
using AdamE.Oahu.Build.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Kotlin;

/// <summary>
/// The Kotlin sources that the Android library <c>src/android/oahu-device-names</c> compiles to check, on Windows, the
/// class files of types named as the names Windows reserves for devices, which the source filename suffix rule covers:
/// each name as a record, an enum, a union with a case, a model, and a record of the name in capitals, each declaration
/// kind in a package of its own. The folder <c>src/oahu-devices/kotlin</c> is the emitter's output for those contracts,
/// and <c>src/android/oahu-device-names-load/src/test/resources/class-files.txt</c> the class files its build writes for
/// them, which that module's test expects at each stage of the build. This test checks both are what the emitter writes
/// now. Run it with <c>OAHU_WRITE_KOTLIN_VECTORS=1</c> to write them instead, then review
/// the change.
/// </summary>
public sealed class KotlinDeviceNameSourcesTests
{
    private const string WriteVariable = "OAHU_WRITE_KOTLIN_VECTORS";

    /// <summary>The reserved names, as the suffix rule spells them, each in the letter case a contract type takes.</summary>
    internal static readonly IReadOnlyList<string> Names =
    [
        "Aux", "Con", "Nul", "Prn",
        "Com1", "Com2", "Com3", "Com4", "Com5", "Com6", "Com7", "Com8", "Com9",
        "Lpt0", "Lpt1", "Lpt2", "Lpt3", "Lpt4", "Lpt5", "Lpt6", "Lpt7", "Lpt8", "Lpt9",
    ];

    // Each run: a package, and the contracts the emitter writes into it.
    private static IEnumerable<(string Package, ContractSet Set)> Runs()
    {
        yield return ("devices.records", Types("Records", name => $"type {name} = record {{Value: int}}", Names));
        yield return ("devices.capitals", Types("Capitals", name => $"type {name} = record {{Value: int}}", Names.Select(name => name.ToUpperInvariant()).ToList()));
        yield return ("devices.enums", Types("Enums", name => $"type {name} = enum {{First, Second}}", Names));
        yield return ("devices.unions", Types("Unions", name => $"type {name} = union {{Case {{Value: int}}}}", Names));
        yield return ("devices.models", EmitContextTests.Set(Names.Select(name => ($"Devices.I{name}", $"oahu 1 contract {name}\nstream 0 state Shown: int")).ToArray()));
    }

    // One contract with a state of each type, named as the type.
    private static ContractSet Types(string contract, Func<string, string> type, IReadOnlyList<string> names)
    {
        var lines = new List<string> { $"oahu 1 contract {contract}" };
        lines.AddRange(names.Select((name, index) => $"stream {index} state {name}: {name}"));
        lines.AddRange(names.Select(type));
        return EmitContextTests.Set(($"Devices.I{contract}", string.Join("\n", lines)));
    }

    private static string Module => Path.Combine(Root, "src", "android", "oahu-device-names");

    [Fact]
    public void The_device_name_module_s_generated_folder_is_what_the_emitter_writes()
    {
        var files = new List<OutputFile>();
        string? language = null;
        foreach (var (package, set) in Runs())
        {
            var emitted = EmitContext.Run(new KotlinEmitter(), set, new Dictionary<string, string> { [KotlinEmitter.PackageOption] = package }, TestContext.Current.CancellationToken);
            Assert.Empty(emitted.Diagnostics);
            language = emitted.Language;
            files.AddRange(emitted.Files.Where(file => !file.Path.Relative.StartsWith("com/adamessenmacher/oahu/screens/", StringComparison.Ordinal)));
        }

        var folder = Path.Combine(Module, "src", "oahu-devices", "kotlin");
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            Assert.Empty(OwnedFolder.Write(folder, language!, files, [], TestContext.Current.CancellationToken).Diagnostics);
            return;
        }

        var result = OwnedFolder.Check(folder, language!, files, [], TestContext.Current.CancellationToken);
        Assert.True(
            result.IsCurrent,
            $"The folder {folder} is not what the Kotlin emitter writes. Run the tests with {WriteVariable}=1 to write it, " +
            $"then review the change. {string.Join("; ", result.Changes.Select(change => $"{change.Kind} {change.Path}").Concat(result.Diagnostics.Select(diagnostic => diagnostic.ToString())))}");
    }

    // Every type and model of a reserved name is written to its name and an underscore, so a checkout on Windows can
    // hold the source; the class files keep the declared name.
    [Fact]
    public void Each_reserved_name_s_source_file_carries_the_suffix()
    {
        foreach (var (package, set) in Runs())
        {
            var emitted = EmitContext.Run(new KotlinEmitter(), set, new Dictionary<string, string> { [KotlinEmitter.PackageOption] = package }, TestContext.Current.CancellationToken);
            var paths = emitted.Files.Select(file => file.Path.Relative).ToHashSet(StringComparer.Ordinal);
            var folder = package.Replace('.', '/');
            var names = package == "devices.capitals" ? Names.Select(name => name.ToUpperInvariant()) : Names;
            Assert.All(names, name =>
            {
                Assert.Contains($"{folder}/{name}_.kt", paths);
                Assert.DoesNotContain($"{folder}/{name}.kt", paths);
            });
        }
    }

    // The class files the library's build writes for the generated folder, as KotlinClassFiles predicts them, one per
    // line; the load module's test expects each in each stage of the build's output.
    [Fact]
    public void The_device_name_module_s_class_files_are_what_the_emitter_predicts()
    {
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (package, set) in Runs())
        {
            var folder = package.Replace('.', '/');
            foreach (var type in set.Contracts.SelectMany(contract => contract.Stamp.Model.Types).DistinctBy(type => type.Name))
                lines.UnionWith(KotlinClassFiles.Of(type).Select(each => $"{folder}/{each.Name}"));
            foreach (var contract in set.Contracts)
                lines.UnionWith(KotlinClassFiles.Of(contract.Stamp.Model).Select(name => $"{folder}/{name}"));
        }

        var text = string.Concat(lines.Select(line => line + "\n"));
        var path = Path.Combine(Root, "src", "android", "oahu-device-names-load", "src", "test", "resources", "class-files.txt");
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return;
        }

        Assert.True(
            File.Exists(path) && File.ReadAllText(path) == text,
            $"The file {path} is not the class files the emitter predicts. Run the tests with {WriteVariable}=1 to write it, then review the change.");
    }

    [Fact]
    public void The_names_are_the_suffix_rule_s()
    {
        Assert.Equal(NativeSourceWriter.ReservedFileStems.Order(StringComparer.Ordinal), Names.Select(name => name.ToUpperInvariant()).Order(StringComparer.Ordinal));
    }

    private static string Root { get; } =
        typeof(KotlinDeviceNameSourcesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;
}
