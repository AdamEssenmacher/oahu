using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A method that a call through a contract's void method runs, and that is async void, OAHU054. Each diagnostic is the
/// type's that reports it, in that type's declaration: on the method's name, by the type that declares the method; or,
/// where a class takes the method from a base class that does not implement the contract, on that class's name.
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

    private const string Load = "public Task Load() => Task.CompletedTask;";

    // Each diagnostic, as what it is on, its line and the type whose declaration has it. The source starts at line 13.
    public static TheoryData<string, string[]> Implementations => new()
    {
        // Implicit and explicit implementations.
        { $"public sealed class Screen : IScreen {{ public async void Save() => await Task.Yield(); {Load} }}", ["Save 13 Screen"] },
        { $"public sealed class Screen : IScreen {{ async void IScreen.Save() => await Task.Yield(); {Load} }}", ["Save 13 Screen"] },
        { $"public struct Screen : IScreen {{ public async void Save() => await Task.Yield(); {Load} }}", ["Save 13 Screen"] },

        // A base class that implements the contract reports its method, once; the classes that derive from it do not.
        {
            $$"""
            public abstract class Base : IScreen { public async void Save() => await Task.Yield(); {{Load}} }
            public sealed class First : Base { }
            public sealed class Second : Base { }
            """,
            ["Save 13 Base"]
        },

        // A base class that does not implement the contract reports nothing: each class that takes its method as the
        // contract's implementation reports it on its own name.
        {
            $$"""
            public class Base { public async void Save() => await Task.Yield(); {{Load}} }
            public sealed class First : Base, IScreen { }
            public sealed class Second : Base, IScreen { }
            """,
            ["First 14 First", "Second 15 Second"]
        },
        {
            $$"""
            public class Base<T> { public async void Save() => await Task.Yield(); {{Load}} }
            public sealed class First : Base<int>, IScreen { }
            public sealed class Second : Base<string>, IScreen { }
            """,
            ["First 14 First", "Second 15 Second"]
        },

        // An override is what a call through the contract runs, and its class reports it.
        {
            $$"""
            public class Base : IScreen { public virtual void Save() { } {{Load}} }
            public sealed class Derived : Base { public override async void Save() => await Task.Yield(); }
            """,
            ["Save 14 Derived"]
        },
        {
            $$"""
            public abstract class Base : IScreen { public abstract void Save(); {{Load}} }
            public class Middle : Base { public override async void Save() => await Task.Yield(); }
            public sealed class Last : Middle { }
            """,
            ["Save 14 Middle"]
        },
        {
            $$"""
            public class Base : IScreen { public virtual async void Save() => await Task.Yield(); {{Load}} }
            public sealed class Derived : Base { public override void Save() { } }
            """,
            ["Save 13 Base"]
        },

        // A method declared with new hides, and overrides nothing: a call through the contract runs it only where the
        // class implements the contract again.
        {
            $$"""
            public class Base : IScreen { public void Save() { } {{Load}} }
            public sealed class Derived : Base { public new async void Save() => await Task.Yield(); }
            """,
            []
        },
        {
            $$"""
            public class Base : IScreen { public void Save() { } {{Load}} }
            public sealed class Derived : Base, IScreen { public new async void Save() => await Task.Yield(); }
            """,
            ["Save 14 Derived"]
        },
        {
            $$"""
            public class Base : IScreen { public virtual void Save() { } {{Load}} }
            public class Middle : Base { public new virtual void Save() { } }
            public sealed class Last : Middle { public override async void Save() => await Task.Yield(); }
            """,
            []
        },
        {
            $$"""
            public class Base : IScreen { public virtual void Save() { } {{Load}} }
            public class Middle : Base { public new virtual void Save() { } }
            public sealed class Last : Middle, IScreen { public override async void Save() => await Task.Yield(); }
            """,
            ["Save 15 Last"]
        },

        // A class between that implements the contract, but runs another method for it, does not report the hiding
        // method: the class that implements the contract again with it does.
        {
            $$"""
            public class Base : IScreen { public void Save() { } {{Load}} }
            public class Middle : Base { public new async void Save() => await Task.Yield(); }
            public class Last : Middle, IScreen { }
            public sealed class Below : Last { }
            """,
            ["Last 15 Last"]
        },

        // The class that takes a base class's method for the contract reports it; a class below it, which takes the
        // contract's implementation from it, does not, nor does one that lists the contract again.
        {
            """
            public class Base { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            public class First : Base, IScreen { }
            public sealed class Second : First { }
            """,
            ["First 14 First"]
        },
        {
            """
            public class Base { public async void Save() => await Task.Yield(); public Task Load() => Task.CompletedTask; }
            public class First : Base, IScreen { }
            public class Second : First { }
            public sealed class Third : Second, IScreen { }
            """,
            ["First 14 First"]
        },

        // A class that lists the contract again, taking the method its base class already runs for it, reports nothing.
        {
            $$"""
            public class Base : IScreen { public async void Save() => await Task.Yield(); {{Load}} }
            public sealed class Derived : Base, IScreen { }
            """,
            ["Save 13 Base"]
        },

        // Two classes that implement the contract each report their own.
        {
            $$"""
            public sealed class First : IScreen { public async void Save() => await Task.Yield(); {{Load}} }
            public sealed class Second : IScreen { public async void Save() => await Task.Yield(); {{Load}} }
            """,
            ["Save 13 First", "Save 14 Second"]
        },

        // A partial method is async in its implementation part, where it is reported.
        {
            $$"""
            public sealed partial class Screen : IScreen { public partial void Save(); {{Load}} }
            public sealed partial class Screen { public async partial void Save() => await Task.Yield(); }
            """,
            ["Save 14 Screen"]
        },

        // A method of a contract the class implements through an interface it implements is the contract's.
        {
            $$"""
            public interface IScreens : IScreen { }
            public sealed class Screen : IScreens { public async void Save() => await Task.Yield(); {{Load}} }
            """,
            ["Save 14 Screen"]
        },

        // An interface's implementation of the contract's method is the interface's, and a class that takes it reports
        // nothing. The class has no async void method of its own, so a check that reads only classes misses it.
        {
            $$"""
            public interface IDefault : IScreen { async void IScreen.Save() => await Task.Yield(); }
            public sealed class Screen : IDefault { {{Load}} }
            """,
            ["Save 13 IDefault"]
        },

        // Only the interface that declares the implementation reports it, not one that derives from it.
        {
            $$"""
            public interface IDefault : IScreen { async void IScreen.Save() => await Task.Yield(); }
            public interface IMore : IDefault { }
            public sealed class Screen : IMore { {{Load}} }
            """,
            ["Save 13 IDefault"]
        },

        // Nothing else is reported: an async void method that implements no contract method, one of an interface that
        // is no contract, an async Task implementation of a Task method, and a void implementation that does not await.
        {
            $$"""
            public sealed class Screen : IScreen { public void Save() { } public async Task Load() => await Task.Yield(); public async void Other() => await Task.Yield(); }
            public interface IOther { void Save(); }
            public sealed class Other : IOther { public async void Save() => await Task.Yield(); }
            """,
            []
        },
    };

    [Theory]
    [MemberData(nameof(Implementations))]
    public async Task An_async_void_implementation_is_reported_by_the_type_that_owns_it(string source, string[] expected)
    {
        var diagnostics = await Analyzed(GeneratorCompilations.Compile(Contract + source));

        Assert.Equal(expected, diagnostics.Where(diagnostic => diagnostic.Id == "OAHU054").Select(Described).Order(StringComparer.Ordinal));
    }

    // A method that implements two contracts' methods is reported once, naming the first contract by its full name.
    [Fact]
    public async Task A_method_that_implements_two_contracts_is_reported_once_naming_the_first()
    {
        var diagnostic = Assert.Single(await Analyzed(GeneratorCompilations.Compile(Contract + $$"""
            [OahuContract]
            public interface IOther { void Save(); }
            public sealed class Screen : IScreen, IOther { public async void Save() => await Task.Yield(); {{Load}} }
            """)), diagnostic => diagnostic.Id == "OAHU054");

        Assert.Equal("Save 15 Screen", Described(diagnostic));
        Assert.StartsWith("Method Save of App.Screen implements contract method App.IOther.Save as", Message(diagnostic), StringComparison.Ordinal);
    }

    // Two classes that take one base method for two contracts each name their own.
    [Fact]
    public async Task Each_class_that_takes_a_base_method_names_its_own_contract()
    {
        var diagnostics = await Analyzed(GeneratorCompilations.Compile(Contract + $$"""
            [OahuContract]
            public interface IOther { void Save(); }
            public class Base { public async void Save() => await Task.Yield(); {{Load}} }
            public sealed class First : Base, IScreen { }
            public sealed class Second : Base, IOther { }
            """));

        Assert.Equal(
            [
                "Class App.First implements contract method App.IScreen.Save with App.Base.Save, which is async void.",
                "Class App.Second implements contract method App.IOther.Save with App.Base.Save, which is async void.",
            ],
            diagnostics.Select(diagnostic => Message(diagnostic).Split(" Its work")[0]).Order(StringComparer.Ordinal));
    }

    // OAHU054 is reported for an implementation declared in the project being built. A method of a referenced assembly
    // or project is not examined, whether or not it is async; its own project reports it where it implements the contract.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_implementation_inherited_from_a_referenced_base_class_is_not_reported(bool compiled)
    {
        var library = GeneratorCompilations.Compile(Contract +
            $"public class Base {{ public async void Save() => await Task.Yield(); {Load} }}")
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
            $"public sealed class Screen : IScreen {{ public async void Save() => await Task.Yield(); {Load} }}")));

        Assert.Equal("OAHU054", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Method Save of App.Screen implements contract method App.IScreen.Save as async void. Its work goes on after the call " +
            "returns, and what it throws after its first await is not a failure Oahu sees. Declare the contract's method Task, or " +
            "do the work without await.",
            Message(diagnostic));
    }

    [Fact]
    public async Task The_message_on_a_class_names_the_contract_method_and_the_base_method()
    {
        var diagnostic = Assert.Single(await Analyzed(GeneratorCompilations.Compile(Contract + $$"""
            public class Base { public async void Save() => await Task.Yield(); {{Load}} }
            public sealed class Screen : Base, IScreen { }
            """)));

        Assert.Equal(
            "Class App.Screen implements contract method App.IScreen.Save with App.Base.Save, which is async void. Its work goes " +
            "on after the call returns, and what it throws after its first await is not a failure Oahu sees. Declare the " +
            "contract's method Task, or do the work without await.",
            Message(diagnostic));
    }

    // The analysis of one document, which an editor runs while it is open, reports what is in that document, whichever
    // document is analysed first.
    [Theory]
    [InlineData(": IScreen", "", 0)]
    [InlineData("", ", IScreen", 1)]
    public async Task The_analysis_of_one_document_reports_the_diagnostic_in_it(string baseList, string derivedList, int owner)
    {
        var compilation = GeneratorCompilations.Compile(
            Contract,
            $"namespace App; public abstract class Base {baseList} {{ public async void Save() => await System.Threading.Tasks.Task.Yield(); public System.Threading.Tasks.Task Load() => System.Threading.Tasks.Task.CompletedTask; }}",
            $"namespace App; public sealed class First : Base{derivedList} {{ }}");
        var (baseFile, derivedFile) = (compilation.SyntaxTrees.ElementAt(1), compilation.SyntaxTrees.ElementAt(2));

        foreach (var order in new[] { new[] { derivedFile, baseFile }, [baseFile, derivedFile] })
        {
            var analyzed = compilation.WithAnalyzers([new ContractAnalyzer()]);
            var shown = new Dictionary<SyntaxTree, int>();
            foreach (var document in order)
            {
                shown[document] = (await analyzed.GetAnalyzerSemanticDiagnosticsAsync(
                    compilation.GetSemanticModel(document), null, TestContext.Current.CancellationToken)).Count(diagnostic => diagnostic.Id == "OAHU054");
            }

            Assert.Equal(owner == 0 ? (1, 0) : (0, 1), (shown[baseFile], shown[derivedFile]));
        }
    }

    // The rule is the view model's, not the contract's: a contract with another problem still has this one reported, and
    // one with no other problem keeps its exporter.
    [Fact]
    public async Task The_rule_is_reported_beside_a_contract_problem_and_withholds_no_exporter()
    {
        var implementation = $"public sealed class Screen : IScreen {{ public async void Save() => await Task.Yield(); {Load} }}";

        var broken = await Analyzed(GeneratorCompilations.Compile(Contract.Replace("Task Load();", "int Count();", StringComparison.Ordinal) +
            implementation.Replace(Load, "public int Count() => 0;", StringComparison.Ordinal)));
        Assert.Equal(["OAHU012", "OAHU054"], broken.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));

        var run = Generated.Run(Contract + implementation);
        Assert.Empty(run.Diagnostics);
        Assert.Single(run.Files);
        Assert.Equal(["OAHU054"], (await Analyzed(run.Output)).Select(diagnostic => diagnostic.Id));
    }

    private static string Message(Diagnostic diagnostic) => diagnostic.GetMessage(CultureInfo.InvariantCulture);

    // What the diagnostic is on, its line, and the type whose declaration has it.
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
