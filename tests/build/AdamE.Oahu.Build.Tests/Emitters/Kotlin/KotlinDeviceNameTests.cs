using AdamE.Oahu.Build.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Kotlin;

/// <summary>
/// The 115 declarations whose Android build was measured on Windows, as
/// <c>tests/conformance/kotlin/windows-device-name/README.md</c> records: each of the 23 names Windows reserves for a
/// device as a record, an enum, a union with a case and a model, and as a record in capitals, each kind in a package of
/// its own. On Windows Server 2022 the build could not write the class file of the first; the emitter refuses each, as
/// <c>OAHU402</c>, and writes none of their files.
/// </summary>
public sealed class KotlinDeviceNameTests
{
    // The reserved names, each in the letter case a contract type takes: capitals, then the rest in lower case.
    private static IReadOnlyList<string> Names { get; } =
        NativeSourceWriter.ReservedFileStems.Select(device => device[0] + device[1..].ToLowerInvariant()).Order(StringComparer.Ordinal).ToList();

    public static TheoryData<string> Kinds => new() { "records", "capitals", "enums", "unions", "models" };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Each_declaration_named_for_a_device_is_refused(string kind)
    {
        var names = kind == "capitals" ? Names.Select(name => name.ToUpperInvariant()).ToList() : Names;
        var set = kind switch
        {
            "models" => EmitContextTests.Set(names.Select(name => ($"Devices.I{name}", $"oahu 3 contract {name}\nstream 0 state Shown: int")).ToArray()),
            _ => Types(kind, names, kind switch
            {
                "enums" => "enum {First, Second}",
                "unions" => "union {Case {Value: int}}",
                _ => "record {Value: int}",
            }),
        };

        var emitted = EmitContext.Run(new KotlinEmitter(), set, new Dictionary<string, string> { [KotlinEmitter.PackageOption] = $"devices.{kind}" }, TestContext.Current.CancellationToken);

        Assert.All(emitted.Diagnostics, diagnostic => Assert.Equal(KotlinRules.DeviceName, diagnostic.Id));
        Assert.Equal(
            names.Select(name => $"{name}.class").Order(StringComparer.Ordinal),
            emitted.Diagnostics.Select(diagnostic => System.Text.RegularExpressions.Regex.Match(diagnostic.Message, @"class file (\S+),").Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(emitted.Files, file => names.Any(name => file.Path.Stem.StartsWith(name, StringComparison.Ordinal)));
    }

    // One contract with a state of each type, named as the type.
    private static ContractSet Types(string kind, IReadOnlyList<string> names, string declaration)
    {
        var lines = new List<string> { $"oahu 3 contract {char.ToUpperInvariant(kind[0])}{kind[1..]}" };
        lines.AddRange(names.Select((name, index) => $"stream {index} state {name}: {name}"));
        lines.AddRange(names.Select(name => $"type {name} = {declaration}"));
        return EmitContextTests.Set(($"Devices.I{kind}", string.Join("\n", lines)));
    }

    [Fact]
    public void The_names_are_the_23_of_the_suffix_rule()
    {
        Assert.Equal(
            ["AUX", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "CON", "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "NUL", "PRN"],
            NativeSourceWriter.ReservedFileStems.Order(StringComparer.Ordinal));
    }
}
