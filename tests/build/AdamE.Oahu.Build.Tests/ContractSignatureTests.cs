using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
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
    // contract and in every stream, member, type, field and case it holds, is empty or false. The vectors together reach
    // every marked fact of the model's records, found by reflection, so the walk is known to descend into each record
    // that holds one.
    [Fact]
    public void The_vectors_signatures_are_read_with_nothing_only_the_CSharp_generator_reads()
    {
        var visited = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var vector in SignatureTexts.Vectors.Select(row => row.Data))
        {
            var signature = File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, vector, "signature.txt")).TrimEnd('\n');
            AssertNothingMarked(ContractSignature.Parse(signature).Model!, visited);
        }

        var marked = typeof(ContractModel).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(ContractModel).Namespace)
            .SelectMany(type => type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Where(property => property.IsDefined(typeof(CSharpOnlyAttribute)))
            .Select(property => $"{property.DeclaringType!.Name}.{property.Name}")
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(marked.Order(StringComparer.Ordinal), visited);
        Assert.Contains("NamedTypeModel.QualifiedName", visited);
        Assert.Contains("CaseModel.QualifiedName", visited);
    }

    // A model read from a signature says which methods return a Task: the download vector's Retry does, its other
    // methods do not, and an edit never does.
    [Fact]
    public void A_signature_is_read_with_which_methods_return_a_Task()
    {
        var signature = File.ReadAllText(Path.Combine(SignatureTexts.VectorsDirectory, "download", "signature.txt")).TrimEnd('\n');

        var model = ContractSignature.Parse(signature).Model!;

        Assert.Equal(
            [("Cancel", false), ("SaveTo", false), ("Retry", true)],
            model.Members.Select(member => (member.Name, member.ReturnsTask)));
        Assert.All(ContractSignature.Parse(SignatureTexts.Sample).Model!.Members.Where(member => member.Kind == MemberKind.Edit),
            edit => Assert.False(edit.ReturnsTask));
    }

    // The model is only ever linked from the analyzer, never copied: no source of AdamE.Oahu.Build declares its namespace,
    // or, in any namespace, a top-level type the linked files declare. Those are the top-level types AdamE.Oahu.Build holds
    // in the model's namespace, which only the linked files can declare once the first check holds. A nested type, such as
    // the parser's Reader, is left out: a copy still declares the type it is nested in, and its name is free elsewhere.
    // The build copies the project's sources, less bin and obj, beside the tests.
    [Fact]
    public void No_source_of_the_build_project_is_a_copy_of_the_model()
    {
        var sources = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "BuildProject"), "*.cs", SearchOption.AllDirectories);
        var modelTypes = typeof(ContractModel).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(ContractModel).Namespace && !type.IsNested && !type.IsDefined(typeof(CompilerGeneratedAttribute)))
            .Select(type => type.Name.Split('`')[0])
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains(sources, file => Path.GetFileName(file) == "NativeSourceWriter.cs");
        Assert.Superset(new HashSet<string>(["ContractModel", "ContractSignature", "EquatableArray", "NamedTypeModel", "SignatureProblem"]), modelTypes);
        Assert.DoesNotContain(sources, file =>
            File.ReadAllText(file).Contains("namespace AdamE.Oahu.Analyzers.Model", StringComparison.Ordinal));
        Assert.Empty(sources.SelectMany(file => Declaration.Matches(File.ReadAllText(file))
            .Select(match => match.Groups["name"].Value)
            .Where(modelTypes.Contains)
            .Select(name => $"{Path.GetFileName(file)} declares {name}")));
    }

    // A type's declaration at the start of a line, after any modifiers: a class, struct, enum, interface or record.
    private static readonly Regex Declaration = new(
        @"^[ \t]*(?:(?:public|internal|private|protected|file|static|sealed|abstract|readonly|partial|ref|unsafe|new)\s+)*" +
        @"(?:class|struct|enum|interface|record(?:\s+(?:class|struct))?)\s+@?(?<name>\w+)",
        RegexOptions.Multiline);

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

    private static void AssertNothingMarked(object value, ISet<string> marked)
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
