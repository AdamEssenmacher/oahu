using System.Reflection;
using AdamE.Oahu.Build.Emitters.Swift;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Swift;

/// <summary>
/// The Swift emitter's output at the limits of a source filename, as <c>docs/contracts.md#names</c> sets them: a value
/// type whose file stem is exactly the 200 characters the core allows, and a value type for each name Windows reserves
/// for a device, whose file takes an underscore. The test checks the files the emitter plans, and that a stem of one
/// more character is refused on its type. With <c>OAHU_SWIFT_STEM_LIMIT_OUT</c> set to a folder, it also writes them
/// there as a Swift package, with a consumer that builds every type, for the Swift job of
/// <c>.github/workflows/native-source-filenames.yml</c> to compile and run on macOS. The files are never checked in: a
/// path that long does not check out on Windows without <c>core.longpaths</c>.
/// </summary>
public sealed class SwiftStemLimitFixture
{
    private const string OutVariable = "OAHU_SWIFT_STEM_LIMIT_OUT";

    private const string Module = "Probe";

    // The longest type name the core writes a file for: its stem is the name, 200 characters.
    private static readonly string Longest = "L" + new string('o', NativeSourceWriter.MaxFileStemLength - 1);

    private static readonly string[] Reserved =
    [
        "Aux", "Con", "Nul", "Prn",
        "Com1", "Com2", "Com3", "Com4", "Com5", "Com6", "Com7", "Com8", "Com9",
        "Lpt0", "Lpt1", "Lpt2", "Lpt3", "Lpt4", "Lpt5", "Lpt6", "Lpt7", "Lpt8", "Lpt9",
    ];

    [Fact]
    public void A_value_type_at_the_stem_limit_and_each_device_name_are_written_and_compile_on_macOS()
    {
        var emitted = Emit(Longest);

        Assert.Empty(emitted.Diagnostics);
        var stems = emitted.Files.Select(file => file.Path.Relative).ToList();
        Assert.Contains($"{Longest}.swift", stems);
        Assert.All(Reserved, name => Assert.Contains($"{name}_.swift", stems));
        Assert.Equal(NativeSourceWriter.MaxFileStemLength, emitted.Files.Max(file => file.Path.Stem.Length));

        if (Environment.GetEnvironmentVariable(OutVariable) is not { Length: > 0 } folder)
            return;
        Write(folder, emitted);
    }

    // One more character is the core's OAHU232, on the type the file is for.
    [Fact]
    public void A_value_type_one_character_past_the_limit_is_refused_on_its_type()
    {
        var name = Longest + "o";

        var emitted = Emit(name);

        var diagnostic = Assert.Single(emitted.Diagnostics);
        Assert.Equal(EmitRules.StemTooLong, diagnostic.Id);
        Assert.Contains($"contract App.ILong, type {name}:", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(emitted.Files, file => file.Path.Stem == name);
    }

    // A contract that uses the long type and each device-named type, each in a state of its own.
    private static Emitted Emit(string longest)
    {
        string[] types = [.. Reserved, longest];
        var signature = string.Join(
            "\n",
            ["oahu 3 contract Long", .. types.Select((type, index) => $"stream {index} state S{index}: {type}"), .. types.Select(type => $"type {type} = record {{Value: int}}")]);
        return EmitContext.Run(
            new SwiftEmitter(), EmitContextTests.Set(("App.ILong", signature)), new Dictionary<string, string> { ["module"] = Module },
            TestContext.Current.CancellationToken);
    }

    // The package: the emitter's files, the screen the provider names, and a consumer that builds every type, beside a
    // manifest that depends on the runtime and the SwiftUI library of this checkout.
    private static void Write(string folder, Emitted emitted)
    {
        var sources = Path.Combine(folder, "sources");
        Assert.True(!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any(), $"{folder} must be empty or not exist.");
        Directory.CreateDirectory(sources);
        foreach (var file in emitted.Files)
            File.WriteAllText(Path.Combine(sources, file.Path.Relative), file.Text);

        File.WriteAllText(Path.Combine(sources, "Screens.swift"), """
            import SwiftUI

            struct LongScreen: View {
                init(model: Long) {}

                var body: some View {
                    EmptyView()
                }
            }

            """);
        string[] types = [.. Reserved, Longest];
        File.WriteAllText(
            Path.Combine(sources, "main.swift"),
            string.Concat(types.Select(type => $"precondition({type}(value: 42).value == 42)\n")) +
            $"precondition(LongScreenProvider().contractHash != 0)\nprint(\"Loaded {types.Length} types\")\n");
        File.WriteAllText(Path.Combine(folder, "Package.swift"), $$"""
            // swift-tools-version: 6.0
            import PackageDescription

            let package = Package(
                name: "SwiftStemLimit",
                platforms: [.macOS(.v14)],
                dependencies: [
                    .package(path: "{{Path.Combine(Root, "src", "swift", "OahuRuntime")}}"),
                    .package(path: "{{Path.Combine(Root, "src", "swift", "OahuSwiftUI")}}"),
                ],
                targets: [
                    .executableTarget(
                        name: "{{Module}}",
                        dependencies: [
                            .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
                        ],
                        path: "sources"),
                ]
            )

            """);
    }

    private static string Root { get; } =
        typeof(SwiftStemLimitFixture).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;
}
