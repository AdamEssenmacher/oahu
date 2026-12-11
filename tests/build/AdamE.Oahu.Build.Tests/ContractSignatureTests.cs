using System.Collections;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Analyzers.Tests;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The native code generator's copy of the contract model: the analyzer's own files, compiled into AdamE.Oahu.Build. It
/// reads each vector's signature into a model that writes the same text and has the vector's hash, and refuses what is
/// not a signature as the analyzer's tests require of the analyzer.
/// </summary>
public sealed class ContractSignatureTests
{
    [Fact]
    public void The_model_is_compiled_into_the_build_assembly() =>
        Assert.Same(typeof(NativeSourceWriter).Assembly, typeof(ContractSignature).Assembly);

    [Theory]
    [MemberData(nameof(SignatureTexts.Vectors), MemberType = typeof(SignatureTexts))]
    public void Each_vectors_signature_is_read_back_and_writes_the_same_text_with_its_hash(string vector)
    {
        var directory = Path.Combine(SignatureTexts.VectorsDirectory, vector);
        var signature = File.ReadAllText(Path.Combine(directory, "signature.txt")).TrimEnd('\n');
        var hash = File.ReadAllText(Path.Combine(directory, "hash.txt")).Trim();

        var (model, problem) = ContractSignature.Parse(signature);

        Assert.Null(problem);
        Assert.Equal(signature, model!.Signature);
        Assert.Equal(hash, ContractSignature.HashText(model.Hash));
        Assert.Equal(hash, ContractSignature.HashText(ContractSignature.Hash(signature)));
    }

    // A model read from a signature has none of what only the C# generator reads: each fact marked [CSharpOnly], in the
    // contract and in every stream, member, type, field and case it holds, is empty or false.
    [Theory]
    [MemberData(nameof(SignatureTexts.Vectors), MemberType = typeof(SignatureTexts))]
    public void A_vectors_signature_is_read_with_nothing_only_the_CSharp_generator_reads(string vector)
    {
        var signature = File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "signature.txt")).TrimEnd('\n');
        var marked = new List<string>();

        AssertNothingMarked(ContractSignature.Parse(signature).Model!, marked);

        Assert.Contains("ContractModel.QualifiedName", marked);
    }

    [Fact]
    public void The_sample_signature_is_read() => Assert.Null(ContractSignature.Parse(SignatureTexts.Sample).Problem);

    [Theory]
    [MemberData(nameof(SignatureTexts.NotSignatures), MemberType = typeof(SignatureTexts))]
    public void What_is_not_a_signature_is_refused_with_its_line(string what, string from, string to, int line, string message)
    {
        Assert.NotEmpty(what);
        var index = SignatureTexts.Sample.IndexOf(from, StringComparison.Ordinal);
        Assert.True(index >= 0, $"\"{from}\" is not in the sample.");

        var (model, problem) = ContractSignature.Parse(SignatureTexts.Sample.Remove(index, from.Length).Insert(index, to));

        Assert.Null(model);
        Assert.Equal(new SignatureProblem(line, message), problem);
    }

    private static void AssertNothingMarked(object value, List<string> marked)
    {
        foreach (var property in value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            var held = property.GetValue(value);
            var name = $"{value.GetType().Name}.{property.Name}";
            if (property.IsDefined(typeof(CSharpOnlyAttribute)))
            {
                marked.Add(name);
                Assert.True(held switch
                {
                    string text => text.Length == 0,
                    bool flag => !flag,
                    int number => number == 0,
                    IEnumerable items => !items.GetEnumerator().MoveNext(),
                    _ => false,
                }, $"{name} is {held} in a model read from a signature.");
            }
            else if (held is IEnumerable items and not string)
            {
                foreach (var item in items.Cast<object>().Where(IsModelRecord))
                    AssertNothingMarked(item, marked);
            }
            else if (IsModelRecord(held))
            {
                AssertNothingMarked(held!, marked);
            }
        }
    }

    private static bool IsModelRecord(object? value) =>
        value?.GetType() is { IsClass: true } type && type.Namespace == typeof(ContractModel).Namespace;
}
