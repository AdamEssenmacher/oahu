using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A method that implements a contract's void method as async void, OAHU054: reported on the method's name, once, where
/// it is declared, for the implementation the compiler finds for each class or struct.
/// </summary>
public sealed class AsyncVoidImplementationTests
{
    private const string Contract = ExporterGeneratorTests.Usings + """
        namespace App;

        [OahuContract]
        public interface IScreen
        {
            void Save();
            Task Load();
        }

        """;

    public static TheoryData<string, string[]> Implementations => new()
    {
        // Implicit and explicit implementations.
        { "public sealed class Screen : IScreen { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }", ["Save 13 Screen"] },
        { "public sealed class Screen : IScreen { async void IScreen.Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }", ["Save 13 Screen"] },
        { "public struct Screen : IScreen { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }", ["Save 13 Screen"] },

        // An implementation inherited from a base class, whether the base implements the contract or not, is reported
        // once, at the base's method, however many classes derive from it.
        {
            """
            public abstract class Base : IScreen { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            public sealed class First : Base { }
            public sealed class Second : Base { }
            """,
            ["Save 13 Base"]
        },
        {
            """
            public class Base { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            public sealed class First : Base, IScreen { }
            public sealed class Second : Base, IScreen { }
            """,
            ["Save 13 Base"]
        },
        {
            """
            public class Base<T> { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            public sealed class First : Base<int>, IScreen { }
            public sealed class Second : Base<string>, IScreen { }
            """,
            ["Save 13 Base<T>"]
        },

        // An override is the implementation the compiler finds.
        {
            """
            public class Base : IScreen { public virtual void Save() { } public Task Load() => Task.CompletedTask; }
            public sealed class Derived : Base { public override async void Save() => await Task.Yield(); }
            """,
            ["Save 14 Derived"]
        },
        {
            """
            public abstract class Base : IScreen { public abstract void Save(); public Task Load() => Task.CompletedTask; }
            public class Middle : Base { public override async void Save() => await Task.Yield(); }
            public sealed class Last : Middle { }
            """,
            ["Save 14 Middle"]
        },
        {
            """
            public class Base : IScreen { public virtual async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            public sealed class Derived : Base { public override void Save() { } }
            """,
            ["Save 13 Base"]
        },

        // Two classes that implement the contract each report their own.
        {
            """
            public sealed class First : IScreen { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            public sealed class Second : IScreen { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            """,
            ["Save 13 First", "Save 14 Second"]
        },

        // A partial method is async in its implementation part, where it is reported.
        {
            """
            public sealed partial class Screen : IScreen { public partial void Save(); public Task Load() => Task.CompletedTask; }
            public sealed partial class Screen { public async partial void Save() => await Task.Yield(); }
            """,
            ["Save 14 Screen"]
        },

        // A method of a contract the class implements through an interface it implements is the contract's.
        {
            """
            public interface IScreens : IScreen { }
            public sealed class Screen : IScreens { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            """,
            ["Save 14 Screen"]
        },

        // Nothing else is reported: an async void method that implements no contract method, one of an interface that
        // is no contract, an async Task implementation of a Task method, and a void implementation that does not await.
        {
            """
            public sealed class Screen : IScreen { public void Save() { } public async Task Load() => await Task.Yield(); public async void Other() => await Task.Yield(); }
            public interface IOther { void Save(); }
            public sealed class Other : IOther { public async void Save() => await Task.Yield(); }
            """,
            []
        },
    };

    [Theory]
    [MemberData(nameof(Implementations))]
    public async Task An_async_void_implementation_of_a_contract_method_is_reported_once_where_it_is_declared(string source, string[] expected)
    {
        var diagnostics = await Analyzed(GeneratorCompilations.Compile(Contract + source));

        Assert.Equal(expected, diagnostics.Where(diagnostic => diagnostic.Id == "OAHU054").Select(Described).Order(StringComparer.Ordinal));
    }

    // A class that implements two contracts' methods with one method is reported once.
    [Fact]
    public async Task A_method_that_implements_two_contracts_is_reported_once()
    {
        var diagnostic = Assert.Single(await Analyzed(GeneratorCompilations.Compile(Contract + """
            [OahuContract]
            public interface IOther { void Save(); }
            public sealed class Screen : IScreen, IOther { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            """)), diagnostic => diagnostic.Id == "OAHU054");

        Assert.Equal("Save 15 Screen", Described(diagnostic));
    }

    // A compiled assembly does not say whether a method is async, and a project the compilation references is another's
    // source: an implementation inherited from a base class in either is not reported.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_implementation_inherited_from_a_referenced_base_class_is_not_reported(bool compiled)
    {
        var library = GeneratorCompilations.Compile(Contract +
            "public class Base { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }")
            .WithAssemblyName("Library");
        MetadataReference reference = library.ToMetadataReference();
        if (compiled)
        {
            using var image = new MemoryStream();
            Assert.True(library.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            reference = MetadataReference.CreateFromImage(image.ToArray());
        }
        var app = GeneratorCompilations.Create("namespace App2; public sealed class Screen : App.Base, App.IScreen { }")
            .AddReferences(reference);
        Assert.Empty(app.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.DoesNotContain(await Analyzed(app), diagnostic => diagnostic.Id == "OAHU054");
    }

    [Fact]
    public async Task The_message_names_the_method_its_type_and_the_contract_method()
    {
        var diagnostic = Assert.Single(await Analyzed(GeneratorCompilations.Compile(Contract +
            "public sealed class Screen : IScreen { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }")));

        Assert.Equal("OAHU054", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Method Save of App.Screen implements contract method App.IScreen.Save as async void. Its work goes on after the call " +
            "returns, and what it throws after its first await is not a failure Oahu sees. Declare the contract's method Task, or " +
            "do the work without await.",
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    // The rule is the view model's, not the contract's: a contract with another problem still has this one reported, and
    // one with no other problem keeps its exporter.
    [Fact]
    public async Task The_rule_is_reported_beside_a_contract_problem_and_withholds_no_exporter()
    {
        var implementation =
            "public sealed class Screen : IScreen { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }";

        var broken = await Analyzed(GeneratorCompilations.Compile(Contract.Replace("Task Load();", "int Count();", StringComparison.Ordinal) +
            implementation.Replace("public Task Load() => Task.CompletedTask;", "public int Count() => 0;", StringComparison.Ordinal)));
        Assert.Equal(["OAHU012", "OAHU054"], broken.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));

        var run = Generated.Run(Contract + implementation);
        Assert.Empty(run.Diagnostics);
        Assert.Single(run.Files);
        Assert.Equal(["OAHU054"], (await Analyzed(run.Output)).Select(diagnostic => diagnostic.Id));
    }

    // The method's name, its line, and the type that declares it.
    private static string Described(Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetLineSpan();
        var text = diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan);
        var type = diagnostic.Location.SourceTree.GetRoot().FindNode(diagnostic.Location.SourceSpan)
            .AncestorsAndSelf().OfType<TypeDeclarationSyntax>().First();
        return $"{text} {span.StartLinePosition.Line + 1} {type.Identifier.Text}{type.TypeParameterList}";
    }

    private static Task<ImmutableArray<Diagnostic>> Analyzed(Compilation compilation) =>
        compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
}
