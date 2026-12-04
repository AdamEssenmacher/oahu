using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of a contract's shape, as the analyzer reports them: one diagnostic for each, on what breaks it.
/// </summary>
public sealed class ContractAnalyzerTests
{
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    private const string Valid = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace Shapes;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<string> Title { get; }
            IOahuEditable<int> Count { get; }
            IOahuEvents<OahuUnit> Pinged { get; }
            IOahuKeyedList<Row> Rows { get; }
            void Save();
            Task Find(Query query, CancellationToken cancellation);
        }

        public sealed record Row(string Key, string Text) : IOahuKeyed;

        public sealed record Query(string Text);

        public abstract record Pet
        {
            public sealed record Cat(string Name) : Pet;
        }

        public sealed record Pair(Query Left, Query Right);
        """;

    [Fact]
    public async Task A_contract_that_keeps_the_rules_has_no_diagnostic()
    {
        Assert.Empty(await Diagnostics(Valid));
    }

    public static TheoryData<string, string, string, string[]> Broken => new()
    {
        { "a generic contract", "public interface IScreen", "public interface IScreen<T>", ["OAHU004 IScreen"] },
        { "a contract nested in a private type", "namespace Shapes;", "namespace Shapes;\npublic static class Holder { [OahuContract] private interface IHidden { IOahuState<int> Count { get; } } }", ["OAHU005 IHidden"] },
        { "a public contract nested in a private type", "namespace Shapes;", "namespace Shapes;\npublic static class Outer { private static class Inner { [OahuContract] public interface IDeep { IOahuState<int> Count { get; } } } }", ["OAHU005 IDeep"] },
        { "a nested type", "void Save();", "void Save();\n    public enum Inner { A }", ["OAHU006 Inner"] },
        { "a partial contract", "public interface IScreen", "public partial interface IScreen", ["OAHU007 IScreen"] },
        { "a contract that extends an interface", "public interface IScreen", "public interface IScreen : IDisposable", ["OAHU007 IScreen"] },
        { "a property that is not a stream", "void Save();", "int Total { get; }\n    void Save();", ["OAHU008 Total"] },
        { "an indexer", "void Save();", "int this[int index] { get; }\n    void Save();", ["OAHU008 this"] },
        { "an indexer of a stream's type", "void Save();", "IOahuState<int> this[int index] { get; }\n    void Save();", ["OAHU008 this"] },
        { "a C# event", "void Save();", "event Action Changed;\n    void Save();", ["OAHU008 Changed"] },
        { "a static method", "void Save();", "static void Make() { }\n    void Save();", ["OAHU008 Make"] },
        { "a stream with a setter", "IOahuState<string> Title { get; }", "IOahuState<string> Title { get; set; }", ["OAHU009 Title"] },
        { "a stream with an init accessor", "IOahuState<string> Title { get; }", "IOahuState<string> Title { get; init; }", ["OAHU009 Title"] },
        { "a nullable stream", "IOahuState<string> Title { get; }", "IOahuState<string>? Title { get; }", ["OAHU009 Title"] },
        { "a default implementation", "void Save();", "void Save() { }", ["OAHU010 Save"] },
        { "a protected member", "void Save();", "protected void Save();", ["OAHU011 Save"] },
        { "a method that returns a value", "void Save();", "int Save();", ["OAHU012 Save"] },
        { "a method that returns a Task of a value", "void Save();", "Task<int> Save();", ["OAHU012 Save"] },
        { "a method that returns a ValueTask", "void Save();", "ValueTask Save();", ["OAHU012 Save"] },
        { "a method that returns a nullable Task", "void Save();", "Task? Save();", ["OAHU012 Save"] },
        { "a method that takes two values", "void Save();", "void Save(Query left, Query right);", ["OAHU013 Save"] },
        { "a token on a void method", "void Save();", "void Save(CancellationToken cancellation);", ["OAHU014 cancellation"] },
        { "a token before the value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken cancellation, Query query);", ["OAHU014 cancellation"] },
        { "two tokens", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken first, CancellationToken cancellation);", ["OAHU014 first", "OAHU014 cancellation"] },
        { "a token with a default value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(Query query, CancellationToken cancellation = default);", ["OAHU014 cancellation"] },
        { "a ref parameter", "void Save();", "void Save(ref int count);", ["OAHU015 count"] },
        { "an in parameter", "void Save();", "void Save(in int count);", ["OAHU015 count"] },
        { "an optional parameter", "void Save();", "void Save(int count = 0);", ["OAHU016 count"] },
        { "a generic method", "void Save();", "void Save<T>();", ["OAHU017 Save"] },
        { "an overload", "void Save();", "void Save();\n    void Save(int count);", ["OAHU018 Save"] },
        { "a method named as a stream ignoring case", "void Save();", "void title();", ["OAHU018 title"] },
        { "a method named as another ignoring underscores", "void Save();", "void Save();\n    void Sa_ve();", ["OAHU018 Sa_ve"] },
        { "a type that is not a value", "IOahuState<string> Title { get; }", "IOahuState<float> Title { get; }", ["OAHU019 Title"] },
        { "a nullable token", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken? cancellation);", ["OAHU019 cancellation"] },
        { "a union's case on its own", "IOahuState<string> Title { get; }", "IOahuState<Pet.Cat> Title { get; }", ["OAHU020 Title"] },
        { "OahuUnit as a state", "IOahuState<string> Title { get; }", "IOahuState<OahuUnit> Title { get; }", ["OAHU021 Title"] },
        { "OahuUnit as a parameter", "void Save();", "void Save(OahuUnit nothing);", ["OAHU021 nothing"] },
        { "OahuUnit inside an events stream's value", "IOahuEvents<OahuUnit> Pinged { get; }", "IOahuEvents<OahuList<OahuUnit>> Pinged { get; }", ["OAHU021 Pinged"] },
        { "two types whose names differ in case", "public sealed record Query(string Text);", "public sealed record Query(string Text, QUERY Other);\npublic enum QUERY { One }", ["OAHU022 QUERY"] },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task Each_rule_a_contract_breaks_is_one_diagnostic_on_what_breaks_it(
        string what, string from, string to, string[] expected)
    {
        Assert.True(Valid.Contains(Indented(from), StringComparison.Ordinal), $"{what}: '{from}' is not in the contract.");
        var source = Valid.Replace(Indented(from), Indented(to), StringComparison.Ordinal);

        var diagnostics = await Diagnostics(source);

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void Every_rule_has_a_diagnostic_with_its_own_ID()
    {
        var ids = new ContractAnalyzer().SupportedDiagnostics.Select(rule => rule.Id).ToArray();

        Assert.Equal(Enumerable.Range(4, 19).Select(number => $"OAHU{number:000}"), ids);
    }

    private static string Indented(string text) => text.Replace("\n", "\n    ", StringComparison.Ordinal);

    private static async Task<ImmutableArray<Diagnostic>> Diagnostics(string source)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var analyzed = compilation.WithAnalyzers([new ContractAnalyzer()]);
        return await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }
}
