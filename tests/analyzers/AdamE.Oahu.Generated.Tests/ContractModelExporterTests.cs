using System.CodeDom.Compiler;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The contracts of the contract model's vectors, each compiled into this project: the generator wrote an exporter for
/// each, and constructing it gives the base the vector's native name, which the base checks, and the vector's hash.
/// </summary>
public sealed class ContractModelExporterTests
{
    private static readonly string Directory = Path.Combine(AppContext.BaseDirectory, "ContractModel");

    /// <summary>The vectors' folders.</summary>
    public static TheoryData<string> Vectors =>
        [.. System.IO.Directory.GetDirectories(Directory).Select(folder => Path.GetFileName(folder)!).Order(StringComparer.Ordinal)];

    [Fact]
    public void There_are_vectors()
    {
        Assert.True(Vectors.Count >= 7);
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void The_exporter_of_a_vector_s_contract_is_constructed_with_the_vector_s_name_and_hash(string vector)
    {
        // The signature's first line ends with the native name.
        var nativeName = File.ReadLines(Path.Combine(Directory, vector, "signature.txt")).First().Split(' ')[^1];
        var hash = ulong.Parse(File.ReadAllText(Path.Combine(Directory, vector, "hash.txt")).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var type = Assert.Single(
            typeof(ContractModelExporterTests).Assembly.GetTypes(),
            candidate => candidate.Name == nativeName + "Exporter" && candidate.Namespace?.StartsWith("Vectors.", StringComparison.Ordinal) == true);
        var contract = Assert.Single(Assert.Single(type.GetConstructors()).GetParameters()).ParameterType;
        using var loop = new OahuTestLoop();

        var exporter = (OahuExporter)Activator.CreateInstance(type, StandInViewModel.Of(contract).ViewModel)!;

        Assert.Equal(nativeName, exporter.ContractName);
        Assert.Equal(hash, exporter.ContractHash);
        Assert.True(contract.IsInterface);
        Assert.Equal(contract.IsPublic, type.IsPublic);
        Assert.Equal(contract.Namespace, type.Namespace);
        Assert.NotNull(type.GetCustomAttribute<GeneratedCodeAttribute>());
    }
}
