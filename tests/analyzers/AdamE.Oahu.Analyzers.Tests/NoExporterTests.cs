using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The generator's error for a contract with no exporter: what it says, that what it quotes is what the analyzer
/// reports and where, how many problems it quotes, where it is and what turns it off, and that a contract with its
/// exporter has no part in it.
/// </summary>
public sealed class NoExporterTests
{
    private const string Usings = ExporterGeneratorTests.Usings;

    private const string Head =
        "No exporter is generated for contract A.IScreen, so the type ScreenExporter does not exist, and that is the " +
        "cause of each compiler error that names it, such as CS0246. ";

    // ---- The text.

    [Fact]
    public async Task The_error_names_the_contract_and_its_exporter_and_quotes_the_problem_with_its_rule_and_place()
    {
        const string source = Usings + "namespace A;\n[OahuContract] public interface IScreen\n{\n    int Count();\n}";
        var run = Generated.Run(source);
        var reported = Assert.Single(await Analyzed(run.Input));

        var error = Assert.Single(run.Diagnostics);

        Assert.Equal("OAHU012", reported.Id);
        Assert.Equal(
            Head + "The contract has 1 problem. Problem: " +
            "OAHU012 on method A.IScreen.Count() at Source0.cs(8,9): " + reported.GetMessage(CultureInfo.InvariantCulture),
            error.GetMessage(CultureInfo.InvariantCulture));
        Assert.DoesNotContain('\n', error.GetMessage(CultureInfo.InvariantCulture));
    }

    // A rule reads nothing of what another refuses, so fixing the problems may bring out another, and only the next
    // build shows whether the contract gets its exporter. The error does not say it will: not beside what the reading
    // leaves to the compiler, a parameter with no name; and not for a refused generic case, whose field's type the next
    // build refuses.
    [Theory]
    [InlineData("    int Count();\n    void Save(int);\n", "OAHU012 on method A.IScreen.Count() at ")]
    [InlineData("    IOahuState<Shape> Shape { get; }\n}\npublic abstract record Shape\n{\n    public sealed record End<T>(decimal Cost) : Shape;\n",
        "OAHU023 on record A.Shape.End<T> at ")]
    public void The_error_does_not_say_that_fixing_the_problems_gives_the_exporter(string members, string problem)
    {
        var source = Usings + "namespace A;\n[OahuContract] public interface IScreen\n{\n" + members + "}";
        var text = Assert.Single(Generated.Run(source).Diagnostics).GetMessage(CultureInfo.InvariantCulture);

        Assert.StartsWith(Head + "The contract has 1 problem. Problem: " + problem, text);
        Assert.DoesNotContain("exporter when", text);
    }

    [Theory]
    [InlineData("IOahuState<float> Rate { get; }", "OAHU019 on property A.IScreen.Rate at Source0.cs(8,23): ")]
    [InlineData("void Go(float rate);", "OAHU019 on parameter rate of A.IScreen.Go(float) at Source0.cs(8,19): ")]
    [InlineData("IOahuState<Sample> Sample { get; }", "OAHU019 on field Rate of record A.Sample at Source0.cs(10,35): ")]
    [InlineData("IOahuState<Kind> Kind { get; }", "OAHU032 on enum A.Kind at Source0.cs(11,13): ")]
    public async Task A_quoted_problem_says_what_it_is_on_in_a_word_and_by_name(string member, string expected)
    {
        var source = Usings + $$"""
            namespace A;
            [OahuContract] public interface IScreen
            {
                {{member}}
            }
            public sealed record Sample(float Rate);
            public enum Kind { }
            """;
        var run = Generated.Run(source);
        var reported = Assert.Single(await Analyzed(run.Input));

        var error = Assert.Single(run.Diagnostics);

        Assert.EndsWith(" Problem: " + expected + reported.GetMessage(CultureInfo.InvariantCulture), error.GetMessage(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    public void The_text_is_the_same_in_every_culture(string culture)
    {
        var source = Broken(1234);
        var expected = Assert.Single(Generated.Run(source).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        string written;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(culture, CultureInfo.CurrentCulture.Name);
            written = Assert.Single(Generated.Run(source).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before;
        }

        Assert.Contains("The contract has 1234 problems", written);
        Assert.Contains("The other 1231 are quoted", written);
        Assert.Equal(expected, written);
    }

    // ---- How many problems are quoted.

    [Theory]
    [InlineData(1, "The contract has 1 problem. Problem: OAHU012 on method A.IScreen.M1()", null)]
    [InlineData(2, "The contract has 2 problems. Problem 1 of 2: OAHU012 on method A.IScreen.M1()", null)]
    [InlineData(3, "The contract has 3 problems. Problem 1 of 3: OAHU012 on method A.IScreen.M1()", null)]
    [InlineData(4, "The contract has 4 problems. Problem 1 of 4: OAHU012 on method A.IScreen.M1()", " The other 1 is quoted here when these are fixed: build again.")]
    [InlineData(5, "The contract has 5 problems. Problem 1 of 5: OAHU012 on method A.IScreen.M1()", " The other 2 are quoted here when these are fixed: build again.")]
    [InlineData(40, "The contract has 40 problems. Problem 1 of 40: OAHU012 on method A.IScreen.M1()", " The other 37 are quoted here when these are fixed: build again.")]
    public void The_error_quotes_three_problems_at_most_and_says_how_many_more_there_are(int problems, string starts, string? ends)
    {
        var text = Assert.Single(Generated.Run(Broken(problems)).Diagnostics).GetMessage(CultureInfo.InvariantCulture);

        Assert.StartsWith(Head + starts, text);
        var quoted = Math.Min(problems, NoExporter.Quoted);
        Assert.Equal(3, NoExporter.Quoted);
        Assert.Equal(quoted, Count(text, "OAHU012 on method "));
        for (var index = 1; index <= problems; index++)
            Assert.Equal(index <= quoted, text.Contains($"A.IScreen.M{index}()", StringComparison.Ordinal));

        if (problems > 1)
        {
            for (var index = 1; index <= quoted; index++)
                Assert.Contains($" Problem {index} of {problems}: OAHU012 on method A.IScreen.M{index}() at Source0.cs({7 + index},9): ", text);
        }

        if (ends is null)
            Assert.DoesNotContain("The other", text);
        else
            Assert.EndsWith(ends, text);
    }

    // The first fixes bring the next problems into the error: a reader with only a build's log reaches every one.
    [Fact]
    public void Fixing_the_quoted_problems_brings_the_next_ones_into_the_error()
    {
        var text = Assert.Single(Generated.Run(Broken(5).Replace("int M1();", "void M1();").Replace("int M2();", "void M2();"))
            .Diagnostics).GetMessage(CultureInfo.InvariantCulture);

        Assert.Contains("The contract has 3 problems", text);
        Assert.Contains(" Problem 3 of 3: OAHU012 on method A.IScreen.M5() at ", text);
        Assert.DoesNotContain("The other", text);
    }

    // A method's tokens can break the rule in several ways at once. Each is a problem of its own, so the error counts
    // and quotes each, in the builder's order, as the analyzer reports it: the count of tokens and the void return on
    // the method, then the default value on its token. None waits in the log for another to be fixed.
    [Theory]
    [InlineData("void Save(CancellationToken a, CancellationToken b = default);",
        new[] { "Save: Method Save takes more than one token.", "Save: Method Save returns void and takes a token:", "b: Method Save gives its token a default value." })]
    [InlineData("void Save(CancellationToken b = default);",
        new[] { "b: Method Save returns void and takes a token:", "b: Method Save gives its token a default value." })]
    public async Task The_error_quotes_each_cause_of_a_methods_tokens(string member, string[] causes)
    {
        var source = Usings + "namespace A;\n[OahuContract] public interface IScreen\n{\n    " + member + "\n}";
        var run = Generated.Run(source);
        var reported = await Analyzed(run.Input);
        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);

        Assert.Equal(causes.Length, reported.Length);
        Assert.All(reported, diagnostic => Assert.Equal("OAHU014", diagnostic.Id));
        Assert.Contains($"The contract has {causes.Length} problems.", text);
        Assert.DoesNotContain("The other", text);
        var quoted = text.Split(" Problem ").Skip(1).Select(each => each[(each.IndexOf(": ", StringComparison.Ordinal) + 2)..]).ToArray();
        Assert.Equal(causes.Length, quoted.Length);
        for (var index = 0; index < causes.Length; index++)
        {
            var on = causes[index][..causes[index].IndexOf(':', StringComparison.Ordinal)];
            Assert.StartsWith(on == "Save" ? "OAHU014 on method A.IScreen.Save(" : $"OAHU014 on parameter {on} of A.IScreen.Save(", quoted[index]);
            Assert.Contains(": " + causes[index][(on.Length + 2)..], quoted[index]);
            Assert.Single(reported, diagnostic => Quotes(quoted[index], diagnostic));
        }
    }

    // ---- What is quoted is what the analyzer reports, and where it reports it.

    [Fact]
    public async Task For_every_source_the_tests_hold_the_error_quotes_what_the_analyzer_reports_where_it_reports_it()
    {
        int errors = 0, quoted = 0, counted = 0, alone = 0, withExporter = 0, clashing = 0, left = 0, named = 0, unbound = 0;
        foreach (var held in TestSources.All)
        {
            var run = Generated.Run(held);
            if (Contracts(run.Input).Count == 0)
                run = Generated.Run(Usings + held);

            Diagnostic[]? compilerErrors = null;
            var contracts = Contracts(run.Input);
            var readings = run.Driver.GetRunResult().Results.Single().TrackedSteps.TryGetValue(ExporterGenerator.ReadingsStep, out var steps)
                ? steps.SelectMany(step => step.Outputs).Select(output => output.Value).OfType<ContractReading>().ToArray()
                : [];

            // A run that writes nothing and reports nothing tracks no step, so its readings are not seen. Then each of
            // its contracts is one whose cause the compiler's errors certainly give: no model, no problem, no type it
            // could not find, and something left to the compiler.
            if (readings.Length == 0 && contracts.Count > 0)
            {
                Assert.Empty(run.Files);
                Assert.Empty(run.Diagnostics);
                var read = ContractValues.Create(run.Input)!;
                foreach (var contract in contracts)
                {
                    var (model, problems, _, leftToCompiler, unfound) = ContractModelBuilder.BuildWithTypes(contract, read, recordCaseCandidates: true, TestContext.Current.CancellationToken);
                    Assert.True(model is null && problems.IsEmpty && !leftToCompiler.IsEmpty && unfound.IsEmpty, $"{contract.Name} has no error and no exporter.\nThe source:\n{held}");
                    left++;
                }

                continue;
            }

            Assert.Equal(contracts.Count, readings.Length);

            // One error for each contract with no exporter, and none for a contract with one, or for one whose cause
            // the compiler's errors certainly give and whose names clash with no other contract's.
            Assert.All(run.Diagnostics, diagnostic => Assert.Equal(NoExporter.Id, diagnostic.Id));
            var clashingNames = Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).SingleOrDefault();
            var compilers = readings.Count(reading =>
                reading.Refused is { Count: 0, Failure: null, Unfound.IsEmpty: true } && Clash.Of(reading.Name, clashingNames) == 0);
            left += compilers;
            Assert.True(contracts.Count - run.Files.Count - compilers == run.Diagnostics.Count, $"{Generated.Lines(run.Diagnostics)}\nThe source:\n{held}");
            errors += run.Diagnostics.Count;
            withExporter += run.Files.Count;

            // An error names each type its contract uses that the generator could not find.
            foreach (var reading in readings.Where(reading => reading.Refused is { Unfound.IsEmpty: false }))
            {
                named++;
                var text = Assert.Single(
                        run.Diagnostics,
                        diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith(
                            $"No exporter is generated for contract {reading.Contract},", StringComparison.Ordinal))
                    .GetMessage(CultureInfo.InvariantCulture);
                Assert.Contains($" The contract uses {reading.Refused!.Unfound[0]}", text, StringComparison.Ordinal);
            }

            // A contract's name is the same from its model as from its symbol: the clash's message names both kinds.
            Assert.Equal(
                contracts.Select(contract => contract.ToDisplayString()).Order(StringComparer.Ordinal),
                readings.Select(reading => reading.Contract).Order(StringComparer.Ordinal));

            var reported = await Analyzed(run.Input);

            // The pipeline finds the same clashes of names as the builder, asked with every contract and the types each
            // uses, and counts as many for each contract. Each error counts its contract's clashes among its problems,
            // and quotes the first of them first, each as the analyzer reports it and where.
            var values = ContractValues.Create(run.Input);
            var clashes = values is null ? [] : ContractModelBuilder.NativeNameClashes(contracts.Select(contract =>
                    (contract, ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken).Types)))
                .ToArray();
            Assert.Equal(
                clashes.GroupBy(clash => ExporterGenerator.MetadataName(clash.Contract), StringComparer.Ordinal)
                    .Select(group => new Clash(group.Key, group.Count()))
                    .OrderBy(clash => clash.Name, StringComparer.Ordinal),
                Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).SingleOrDefault().OrderBy(clash => clash.Name, StringComparer.Ordinal));
            foreach (var group in clashes.GroupBy(clash => clash.Contract, SymbolEqualityComparer.Default))
            {
                clashing++;
                var contract = (INamedTypeSymbol)group.Key!;
                var reading = Assert.Single(readings, reading => reading.Contract == contract.ToDisplayString());
                var problems = group.Count() + (reading.Refused?.Count ?? 0);
                var text = Assert.Single(
                        run.Diagnostics,
                        diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith(
                            $"No exporter is generated for contract {reading.Contract},", StringComparison.Ordinal))
                    .GetMessage(CultureInfo.InvariantCulture);
                Assert.Contains($" The contract has {problems} problem{(problems == 1 ? "" : "s")}. Problem", text);
                foreach (var (clash, index) in group.Take(NoExporter.Quoted).Select((clash, index) => (clash.Problem, index)))
                {
                    var analyzers = Assert.Single(
                        reported, diagnostic => diagnostic.Id == clash.Rule && diagnostic.GetMessage(CultureInfo.InvariantCulture) == clash.Message);
                    var line = analyzers.Location.GetMappedLineSpan();
                    var label = problems == 1 ? " Problem: " : $" Problem {index + 1} of {problems}: ";
                    Assert.Contains(label + clash.Rule + " on ", text);
                    Assert.Contains(
                        $" at {line.Path}({line.StartLinePosition.Line + 1},{line.StartLinePosition.Character + 1}): {clash.Message}" +
                        (index + 1 < problems ? $" Problem {index + 2} of {problems}: " : ""),
                        text);
                }
            }

            foreach (var reading in readings)
            {
                if (reading.Refused is not { } refused)
                    continue;

                // The error counts the builder's problems as the builder gives them, and quotes the first of them. A
                // union's problem beside a nested type whose base the compiler cannot bind is the generator's alone:
                // the analyzer sees the build, where that base is the compiler's error, and reports nothing of it. The
                // compiler reports an error wherever it fails to bind a name, so the source has one: in the type's base
                // list, or at an alias it names, however the alias is written.
                var contract = Assert.Single(contracts, contract => contract.ToDisplayString() == reading.Contract);
                var built = ContractModelBuilder.Build(contract, ContractValues.Create(run.Input)!, TestContext.Current.CancellationToken).Problems;
                counted++;
                Assert.Equal(built.Length, refused.Count);
                Assert.Equal(Math.Min(refused.Count, NoExporter.Quoted), refused.Problems.Length);
                foreach (var (problem, index) in refused.Problems.Select((problem, index) => (problem, index)))
                {
                    quoted++;
                    if (!built[index].Unbound.IsEmpty)
                    {
                        unbound++;
                        Assert.DoesNotContain(reported, diagnostic => Quotes(problem, diagnostic));
                        var cancellation = TestContext.Current.CancellationToken;
                        compilerErrors ??= run.Input.GetDiagnostics(cancellation)
                            .Where(error => error.Severity == DiagnosticSeverity.Error && error.Location.IsInSource).ToArray();
                        foreach (var nested in built[index].Unbound)
                        {
                            Assert.Equal(TypeKind.Error, nested.BaseType!.TypeKind);
                            var sites = BaseErrorSites(run.Input, nested, cancellation).ToArray();
                            Assert.True(compilerErrors.Any(error => sites.Any(site =>
                                    site.Tree == error.Location.SourceTree && site.Span.Contains(error.Location.SourceSpan))),
                                $"No compiler error at the name, a base or an alias of {nested.ToDisplayString()}.\n" +
                                $"Compiler errors:\n{Generated.Lines(compilerErrors)}\nThe source:\n{held}");
                        }

                        continue;
                    }

                    Assert.True(
                        reported.Any(diagnostic => Quotes(problem, diagnostic)),
                        $"The analyzer reports nothing that this quotes:\n{problem}\nIt reports:\n{Generated.Lines(reported)}\nThe source:\n{held}");
                }
            }

            // With one contract, every problem the analyzer reports is that contract's, and the error counts as many:
            // the builder gives each problem once.
            if (contracts.Count == 1 && readings[0].Refused is { } only)
            {
                alone++;
                var generatorsAlone = ContractModelBuilder.Build(contracts.Single(), ContractValues.Create(run.Input)!, TestContext.Current.CancellationToken)
                    .Problems.Count(problem => !problem.Unbound.IsEmpty);
                Assert.True(reported.Length == only.Count - generatorsAlone, $"{only.Count} counted.\n{Generated.Lines(reported)}\nThe source:\n{held}");
            }
        }

        // Without these floors a harvest that found nothing would pass.
        var found = $"{errors} errors, {quoted} problems quoted, {counted} counts compared with the builder's and {alone} with the analyzer's, {withExporter} exporters, {clashing} contracts with a clash of names, {left} left to the compiler's errors, {named} naming a type the generator could not find, {unbound} the generator's alone, beside a base the compiler cannot bind.";
        Assert.True(errors >= 200, found);
        Assert.True(quoted >= 200, found);
        Assert.True(counted >= 200, found);
        Assert.True(alone >= 150, found);
        Assert.True(withExporter >= 100, found);
        Assert.True(clashing >= 30, found);
        Assert.True(left >= 3, found);
        Assert.True(named >= 50, found);
        Assert.True(unbound >= 1, found);
    }

    // An unresolved base can be reported at the use or at the target of a using alias in the base list. A base that
    // binds and is an error only for deriving from the type itself is reported at the type's name, in its first
    // declaration, which may be a part with no base list.
    private static IEnumerable<(SyntaxTree Tree, TextSpan Span)> BaseErrorSites(Compilation compilation, INamedTypeSymbol nested, CancellationToken cancellation)
    {
        foreach (var reference in nested.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(cancellation) is not TypeDeclarationSyntax declaration)
                continue;

            yield return (declaration.SyntaxTree, declaration.Identifier.Span);
            if (declaration.BaseList is not { } bases)
                continue;

            yield return (bases.SyntaxTree, bases.Span);
            var model = compilation.GetSemanticModel(bases.SyntaxTree);
            foreach (var name in bases.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name ||
                    name.Parent is AliasQualifiedNameSyntax aliased && aliased.Name == name)
                    continue;

                // Roslyn may return no alias at the use when the target is unresolved. The alias is still in scope.
                var alias = model.GetAliasInfo(name, cancellation);
                if (alias is null && model.GetSymbolInfo(name, cancellation).Symbol is null or IErrorTypeSymbol)
                {
                    alias = model.GetImportScopes(name.SpanStart, cancellation).SelectMany(scope => scope.Aliases)
                        .FirstOrDefault(candidate => candidate.Name == name.Identifier.ValueText);
                }

                if (alias?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellation) is UsingDirectiveSyntax directive)
                    yield return (directive.SyntaxTree, directive.NamespaceOrType.Span);
            }
        }
    }

    // A problem of a type in a referenced assembly or project is placed on the nearest use of it in the compilation,
    // by the analyzer and by the error alike, and the error quotes the analyzer's message, which names what the problem
    // is of. A record's field is named the same whether the record is read from a project or from a compiled assembly.
    [Theory]
    [InlineData(true, "IOahuState<Sample> Sample { get; }", "property A.IScreen.Sample at Source0.cs(9,24)")]
    [InlineData(false, "IOahuState<Sample> Sample { get; }", "property A.IScreen.Sample at Source0.cs(9,24)")]
    [InlineData(true, "void Take(Sample sample);", "parameter sample of A.IScreen.Take(Lib.Sample) at Source0.cs(9,22)")]
    [InlineData(false, "void Take(Sample sample);", "parameter sample of A.IScreen.Take(Lib.Sample) at Source0.cs(9,22)")]
    [InlineData(true, "IOahuState<Holder> Holder { get; }", "field Held of record A.Holder at Source0.cs(11,36)")]
    [InlineData(false, "IOahuState<Holder> Holder { get; }", "field Held of record A.Holder at Source0.cs(11,36)")]
    public async Task A_problem_of_a_referenced_type_is_quoted_at_the_use_the_analyzer_reports_it_at(bool compiled, string member, string use)
    {
        var library = GeneratorCompilations.Compile("namespace Lib;\npublic sealed record Sample(float Rate);").WithAssemblyName("Lib");
        MetadataReference reference;
        if (compiled)
        {
            using var image = new MemoryStream();
            Assert.True(library.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            reference = MetadataReference.CreateFromImage(image.ToArray());
        }
        else
        {
            reference = library.ToMetadataReference();
        }

        var run = Generated.Run(GeneratorCompilations.Create(Usings + $$"""
            using Lib;
            namespace A;
            [OahuContract] public interface IScreen
            {
                {{member}}
            }
            public sealed record Holder(Sample Held);
            """).AddReferences(reference));
        var reported = Assert.Single(await Analyzed(run.Input));
        var place = reported.Location.GetLineSpan();

        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);

        Assert.Equal("OAHU019", reported.Id);
        var message = reported.GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith("Lib.Sample.Rate, in Lib: float is not a type a contract value may have.", message);
        Assert.EndsWith($" Problem: OAHU019 on {use}: {message}", text);
        Assert.EndsWith(
            $" at {place.Path}({place.StartLinePosition.Line + 1},{place.StartLinePosition.Character + 1})",
            use);
    }

    // ---- Where the error is, and what turns it off.

    [Theory]
    [InlineData("a contract with a problem", "namespace A { [OahuContract] public interface IScreen { int Count(); } }", "IScreen")]
    [InlineData("a generic contract", "namespace A { [OahuContract] public interface IScreen<T> { void Go(); } }", "IScreen")]
    [InlineData("a contract nested in a class", "namespace A { public class Outer { [OahuContract] public interface IScreen { int Count(); } } }", "IScreen")]
    [InlineData("a contract in the global namespace", "[OahuContract] public interface IScreen { int Count(); }", "IScreen")]
    [InlineData(
        "a contract nested in a class in a generic class, in a namespace in another",
        "namespace A.B { public class Outer<T> { public class Inner { [OahuContract] public interface IScreen { int Count(); } } } }",
        "IScreen")]
    [InlineData(
        "a contract in a namespace and a class whose names are keywords",
        "namespace @class.@int { public class @event { [OahuContract] public interface @interface { int Count(); } } }",
        "@interface")]
    [InlineData("a contract only its file can name", "namespace A { [OahuContract] file interface IScreen { int Count(); } }", "IScreen")]
    [InlineData(
        "two contracts of one name that only their file can name, beside one that any can",
        "namespace A { [OahuContract] file interface IScreen { int Count(); } [OahuContract] public interface IOther { int Count(); } }",
        "IScreen, IOther")]
    [InlineData(
        "two contracts with one native name, each with a model",
        "namespace A { [OahuContract] public interface IScreen { void Go(); } } namespace B { [OahuContract] public interface ISCREEN { void Go(); } }",
        "IScreen, ISCREEN")]
    [InlineData(
        "two contracts with one native name, one with a problem",
        "namespace A { [OahuContract] public interface IScreen { void Go(); } } namespace B { [OahuContract] public interface Screen { int Broken(); } }",
        "IScreen, Screen")]
    [InlineData(
        "two contracts with one native name, nested in classes",
        "namespace A { public class One { [OahuContract] public interface IScreen { void Go(); } } public class Two { [OahuContract] public interface IScreen { void Go(); } } }",
        "IScreen, IScreen")]
    public void The_error_is_an_ordinary_error_on_the_contracts_name_in_its_own_syntax_tree(string what, string source, string names)
    {
        _ = what;
        var run = Generated.Run("// A line above.\n" + Usings + source);

        Assert.Equal(names.Split(", ").Length, run.Diagnostics.Count);
        Assert.All(run.Diagnostics, error =>
        {
            Assert.Equal(NoExporter.Id, error.Id);
            Assert.Equal(DiagnosticSeverity.Error, error.Severity);
            Assert.Equal(DiagnosticSeverity.Error, error.DefaultSeverity);
            Assert.DoesNotContain(WellKnownDiagnosticTags.NotConfigurable, error.Descriptor.CustomTags);
            Assert.Same(run.Input.SyntaxTrees.Single(), error.Location.SourceTree);
            var token = error.Location.SourceTree!.GetRoot(TestContext.Current.CancellationToken).FindToken(error.Location.SourceSpan.Start);
            Assert.Equal(error.Location.SourceSpan, token.Span);
            Assert.IsType<InterfaceDeclarationSyntax>(token.Parent);
        });
        Assert.Equal(
            names.Split(", "),
            run.Diagnostics.OrderBy(error => error.Location.SourceSpan.Start)
                .Select(error => error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan)));
    }

    // The error of a contract with a model is placed by the contract's name, and each contract of a clash gets its
    // own, which quotes the builder's problem: it names another contract of the clash and counts the rest.
    [Fact]
    public void Each_contract_of_a_clash_gets_the_error_on_itself_naming_another_and_counting_the_rest()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }",
            Usings + "namespace B;\n[OahuContract] public interface IS_creen { void Go(); }",
            Usings + "namespace C;\n[OahuContract] public interface Screen { int Broken(); }");

        Assert.Empty(run.Files);
        var errors = run.Diagnostics.OrderBy(error => error.Location.SourceTree!.FilePath, StringComparer.Ordinal).ToArray();
        Assert.Equal(["Source0.cs", "Source1.cs", "Source2.cs"], errors.Select(error => error.Location.SourceTree!.FilePath));
        var texts = errors.Select(error => error.GetMessage(CultureInfo.InvariantCulture)).ToArray();
        Assert.Contains("contract A.IScreen, so the type ScreenExporter does not exist", texts[0]);
        Assert.Contains("has 1 problem. Problem: OAHU043 on interface A.IScreen at Source0.cs(6,33): Contract A.IScreen has the native name Screen, and so do B.IS_creen and 1 other contract, compared", texts[0]);
        Assert.Contains("contract B.IS_creen, so the type S_creenExporter does not exist", texts[1]);
        Assert.Contains("OAHU043 on interface B.IS_creen at Source1.cs(6,33): Contract B.IS_creen has the native name S_creen, and so do A.IScreen and 1 other contract, compared", texts[1]);
        Assert.Contains("contract C.Screen, so the type ScreenExporter does not exist", texts[2]);
        Assert.Contains("has 2 problems. Problem 1 of 2: OAHU043 on interface C.Screen at Source2.cs(6,33): Contract C.Screen has the native name Screen, and so do A.IScreen and 1 other contract, compared", texts[2]);
        Assert.Contains(" Problem 2 of 2: OAHU012 on method C.Screen.Broken() at Source2.cs(6,46): ", texts[2]);
    }

    // Two contracts of one name in two namespaces: each has the error on itself, and it names the other.
    [Fact]
    public void Contracts_of_one_name_in_two_namespaces_each_get_the_error_on_themselves()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }",
            Usings + "namespace B;\n[OahuContract] public interface IScreen { void Go(); }");

        Assert.Empty(run.Files);
        var errors = run.Diagnostics.OrderBy(error => error.Location.SourceTree!.FilePath, StringComparer.Ordinal).ToArray();
        Assert.Equal(["Source0.cs", "Source1.cs"], errors.Select(error => error.Location.SourceTree!.FilePath));
        Assert.Contains(
            "Problem: OAHU043 on interface A.IScreen at Source0.cs(6,33): Contract A.IScreen has the native name Screen, and so does B.IScreen, compared",
            errors[0].GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains(
            "Problem: OAHU043 on interface B.IScreen at Source1.cs(6,33): Contract B.IScreen has the native name Screen, and so does A.IScreen, compared",
            errors[1].GetMessage(CultureInfo.InvariantCulture));
    }

    // Every contract's native model and the types the contracts use are in one generated module. A type one contract
    // uses that has another contract's native name is the user's problem alone: the other contract keeps its exporter.
    // The clash is quoted on the use that reaches the type, and the error is on the contract's name.
    [Fact]
    public async Task A_type_with_another_contracts_native_name_refuses_the_contract_that_uses_it_and_is_quoted_at_the_use()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IPoint { void Go(); }",
            Usings + "namespace B;\n[OahuContract] public interface IShape { IOahuState<POINT> At { get; } }\npublic sealed record POINT(int X);");

        Assert.Equal(["PointExporter.g.cs"], run.Files.Select(file => file.HintName));
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("IShape", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Equal("Source1.cs", error.Location.SourceTree.FilePath);
        var text = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(
            " The contract has 1 problem. Problem: OAHU043 on property B.IShape.At at Source1.cs(6,60): " +
            "Contract B.IShape uses the type B.POINT, whose name is the native name of contract A.IPoint, compared",
            text);
        var analyzers = Assert.Single(await Analyzed(run.Input));
        Assert.EndsWith(" Problem: " + analyzers.Id + " on property B.IShape.At at Source1.cs(6,60): " + analyzers.GetMessage(CultureInfo.InvariantCulture), text);
    }

    // Two types of one name that two contracts use are a problem of each contract, quoted at its own use. One type that
    // two contracts use is one name in the module, and is none.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_types_of_one_name_refuse_both_contracts_and_one_type_used_by_both_refuses_neither(bool oneType)
    {
        var item = oneType ? "S.Item" : "B.Item";
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IOne { void Take(S.Item item); }",
            Usings + $"namespace B;\n[OahuContract] public interface ITwo {{ IOahuState<{item}> Item {{ get; }} }}\npublic sealed record Item(string Text);",
            Usings + "namespace S;\npublic sealed record Item(int Count);");

        if (oneType)
        {
            Assert.Empty(run.Diagnostics);
            Assert.Equal(["OneExporter.g.cs", "TwoExporter.g.cs"], run.Files.Select(file => file.HintName).Order());
            Assert.Empty(Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).Single());
            return;
        }

        Assert.Empty(run.Files);
        Assert.Equal(
            [new Clash("A.IOne", 1), new Clash("B.ITwo", 1)],
            Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).Single());
        var errors = run.Diagnostics.OrderBy(error => error.Location.SourceTree!.FilePath, StringComparer.Ordinal).ToArray();
        Assert.Equal(
            ["IOne", "ITwo"],
            errors.Select(error => error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan)));
        Assert.Contains(
            " Problem: OAHU043 on parameter item of A.IOne.Take(S.Item) at Source0.cs(6,57): Contract A.IOne uses the type S.Item, " +
            "and contract B.ITwo uses the type B.Item, whose names are equal",
            errors[0].GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains(
            " Problem: OAHU043 on property B.ITwo.Item at Source1.cs(6,59): Contract B.ITwo uses the type B.Item, " +
            "and contract A.IOne uses the type S.Item, whose names are equal",
            errors[1].GetMessage(CultureInfo.InvariantCulture));
    }

    // Two types of one full name in two assemblies, which a project tells apart by extern aliases, are two types.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Types_of_one_full_name_in_two_assemblies_are_two_types(bool oneAssembly)
    {
        MetadataReference Library(string name) =>
            GeneratorCompilations.Compile("namespace Lib;\npublic sealed record Item(int Count);").WithAssemblyName(name).ToMetadataReference();
        var first = Library("First").WithAliases(["First"]);
        var second = oneAssembly ? first.WithAliases(["Second"]) : Library("Second").WithAliases(["Second"]);
        var run = Generated.Run(GeneratorCompilations.Create(
                "extern alias First;\n" + Usings + "namespace A;\n[OahuContract] public interface IOne { void Take(First::Lib.Item item); }",
                "extern alias Second;\n" + Usings + "namespace B;\n[OahuContract] public interface ITwo { void Take(Second::Lib.Item item); }")
            .AddReferences(first, second));

        Assert.Empty(run.Input.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error));
        if (oneAssembly)
        {
            Assert.Empty(run.Diagnostics);
            Assert.Equal(["OneExporter.g.cs", "TwoExporter.g.cs"], run.Files.Select(file => file.HintName).Order());
            run.AssertCompilesClean();
            return;
        }

        Assert.Empty(run.Files);
        Assert.Equal([new Clash("A.IOne", 1), new Clash("B.ITwo", 1)], Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).Single());
        Assert.All(run.Diagnostics, error => Assert.Contains(" whose names are equal compared ignoring letter case and underscores.", error.GetMessage(CultureInfo.InvariantCulture)));
    }

    // A type with its own contract's native name is OAHU022 there, and the pipeline leaves that use out of both sides
    // of its comparisons, as the builder does: its contract has that one problem, and the other contract only its clash
    // with the first's native name. One text, so that the harvest of the tests' sources reads the two contracts together.
    [Fact]
    public void A_type_with_its_own_contracts_native_name_is_counted_once_as_the_analyzer_reports_it()
    {
        var run = Generated.Run(
            Usings + "[OahuContract] public interface IView { IOahuState<A.View> V { get; } }\n" +
            "[OahuContract] public interface IOther { IOahuState<B.View> W { get; } }\n" +
            "namespace A { public sealed record View(int N); }\nnamespace B { public sealed record View(int N); }");

        Assert.Empty(run.Files);
        Assert.Equal([new Clash("IOther", 1)], Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).Single());
        var errors = run.Diagnostics.Select(error => error.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(2, errors.Length);
        Assert.StartsWith("No exporter is generated for contract IOther,", errors[0], StringComparison.Ordinal);
        Assert.Contains(" The contract has 1 problem. Problem: OAHU043 on property IOther.W at ", errors[0]);
        Assert.StartsWith("No exporter is generated for contract IView,", errors[1], StringComparison.Ordinal);
        Assert.Contains(" The contract has 1 problem. Problem: OAHU022 on property IView.V at ", errors[1]);
        Assert.All(errors, error => Assert.DoesNotContain("defect", error, StringComparison.Ordinal));
    }

    // A contract's clashes are counted with its own problems, quoted first, in the builder's order: its native name,
    // then each type it uses. A contract whose native name only a type of another's has keeps its exporter.
    [Fact]
    public void A_contracts_clashes_are_counted_with_its_problems_and_quoted_first()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }",
            Usings + "namespace B;\n[OahuContract] public interface IScreen { IOahuState<Point> At { get; } int Broken(); }\npublic sealed record Point(int X);",
            Usings + "namespace C;\n[OahuContract] public interface IPoint { void Go(); }");

        Assert.Equal(["PointExporter.g.cs"], run.Files.Select(file => file.HintName));
        Assert.Equal(
            [new Clash("A.IScreen", 1), new Clash("B.IScreen", 2)],
            Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).Single());
        var errors = run.Diagnostics.OrderBy(error => error.Location.SourceTree!.FilePath, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, errors.Length);
        Assert.Contains(" The contract has 1 problem. Problem: OAHU043 on interface A.IScreen at ", errors[0].GetMessage(CultureInfo.InvariantCulture));
        var text = errors[1].GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(
            " The contract has 3 problems. Problem 1 of 3: OAHU043 on interface B.IScreen at Source1.cs(6,33): " +
            "Contract B.IScreen has the native name Screen, and so does A.IScreen, compared",
            text);
        Assert.Contains(
            " Problem 2 of 3: OAHU043 on property B.IScreen.At at Source1.cs(6,61): Contract B.IScreen uses the type B.Point, whose name is the native name of contract C.IPoint, compared",
            text);
        Assert.Contains(" Problem 3 of 3: OAHU012 on method B.IScreen.Broken() at Source1.cs(6,77): ", text);
    }

    // Whether a contract clashes is the names of every contract and of the types each uses: renaming a type in one
    // contract's file can take another contract's exporter, and renaming it back brings it again.
    [Fact]
    public void Renaming_a_type_of_one_contract_takes_another_contracts_exporter_and_renaming_it_back_brings_it()
    {
        const string Holder = Usings + "namespace B;\n[OahuContract] public interface IHolder { IOahuState<Held> Held { get; } }\npublic sealed record Held(int X);";
        var first = Generated.Run(One, Holder);
        Assert.Equal(["HolderExporter.g.cs", "OneExporter.g.cs"], first.Files.Select(file => file.HintName).Order());

        var renamed = first.Input.ReplaceSyntaxTree(first.Input.SyntaxTrees[1], Parse(Holder.Replace("Held", "One"), first.Input.SyntaxTrees[1]));
        var second = Generated.Run(renamed, first.Driver);
        Assert.Equal(["OneExporter.g.cs"], second.Files.Select(file => file.HintName));
        Assert.Equal([new Clash("B.IHolder", 1)], Outputs<EquatableArray<Clash>>(second, ExporterGenerator.ClashingStep).Single());
        Assert.Equal("IHolder", second.Diagnostics.Single().Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(second.Diagnostics.Single().Location.SourceSpan));

        var back = second.Input.ReplaceSyntaxTree(second.Input.SyntaxTrees[1], Parse(Holder, second.Input.SyntaxTrees[1]));
        var third = Generated.Run(back, second.Driver);
        Assert.Empty(third.Diagnostics);
        Assert.Equal(first.Files.OrderBy(file => file.HintName), third.Files.OrderBy(file => file.HintName));
    }

    // Two files can have one path, and an interface's name at the same place in each. The error is on the contract
    // that has no exporter, in that contract's file, whichever of the two the compilation has first: a #pragma in
    // the other file, before the other contract, does not reach it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_error_is_on_its_own_contract_when_two_files_have_one_path_and_a_name_at_the_same_place(bool brokenFirst)
    {
        var pragma = $"#pragma warning disable {NoExporter.Id}";
        var valid = pragma + "\n" + Usings + "namespace A;\n[OahuContract] public interface IAlpha { void Go(); }";
        var broken = "//".PadRight(pragma.Length) + "\n" + Usings + "namespace A;\n[OahuContract] public interface IBravo { int Count(); }";
        var compilation = WithOnePath(brokenFirst ? [broken, valid] : [valid, broken]);
        var brokenTree = compilation.SyntaxTrees[brokenFirst ? 0 : 1];

        var run = Generated.Run(compilation);

        Assert.Equal("AlphaExporter.g.cs", Assert.Single(run.Files).HintName);
        var error = Assert.Single(run.Diagnostics);
        Assert.Contains("No exporter is generated for contract A.IBravo,", error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Same(brokenTree, error.Location.SourceTree);
        Assert.Equal("IBravo", brokenTree.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.False(error.IsSuppressed);
    }

    // The same with two contracts of one name, in two namespaces, and a problem in each: the name at that place is
    // the same word in both files, and each contract has its error in its own file.
    [Fact]
    public void Contracts_of_one_name_in_two_files_of_one_path_each_get_the_error_in_their_own_file()
    {
        var compilation = WithOnePath(
            Usings + "namespace A;\n[OahuContract] public interface IScreen { int Count(); }",
            Usings + "namespace B;\n[OahuContract] public interface IScreen { int Count(); }");

        var run = Generated.Run(compilation);

        Assert.Empty(run.Files);
        Assert.Equal(2, run.Diagnostics.Count);
        foreach (var (tree, contract) in new[] { (compilation.SyntaxTrees[0], "A.IScreen"), (compilation.SyntaxTrees[1], "B.IScreen") })
        {
            var error = Assert.Single(run.Diagnostics, error => ReferenceEquals(error.Location.SourceTree, tree));
            Assert.Contains($"No exporter is generated for contract {contract},", error.GetMessage(CultureInfo.InvariantCulture));
        }
    }

    // A partial contract has parts without the attribute, and has no model: a contract is one declaration. The error
    // is on the part that has the attribute, which is the part the contract is read at, whichever part the
    // compilation has first, and with or without another contract of its native name. Here the two parts are in
    // files of one path with the contract's name at the same place, and a #pragma before the part without the
    // attribute does not reach the error.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void The_error_of_a_partial_contract_is_on_the_part_that_has_the_attribute(bool attributedFirst, bool clash)
    {
        var pragma = $"#pragma warning disable {NoExporter.Id}";
        var bare = pragma + "\n" + Usings + "namespace A;\n" + "//".PadRight("[OahuContract]".Length) +
            "\npublic partial interface IBravo { }";
        var attributed = "//".PadRight(pragma.Length) + "\n" + Usings + "namespace A;\n[OahuContract]\npublic partial interface IBravo { void Go(); }";
        var other = pragma + "\n" + Usings + "namespace B;\n[OahuContract] public interface Bravo { void Go(); }";
        string[] parts = attributedFirst ? [attributed, bare] : [bare, attributed];
        var compilation = WithOnePath(clash ? [.. parts, other] : parts);
        var attributedTree = compilation.SyntaxTrees[attributedFirst ? 0 : 1];
        Assert.Equal(Name(compilation.SyntaxTrees[0]).Span, Name(compilation.SyntaxTrees[1]).Span);

        var run = Generated.Run(compilation);

        Assert.Empty(run.Files);
        Assert.Equal(clash ? 2 : 1, run.Diagnostics.Count);
        var error = Assert.Single(run.Diagnostics, error => error.GetMessage(CultureInfo.InvariantCulture).Contains("contract A.IBravo,", StringComparison.Ordinal));
        Assert.Contains(
            clash ? " Problem 1 of 2: OAHU043 on interface A.IBravo at " : " Problem: OAHU007 on interface A.IBravo at ",
            error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Same(attributedTree, error.Location.SourceTree);
        Assert.Equal(Name(attributedTree).Span, error.Location.SourceSpan);
        Assert.False(error.IsSuppressed);

        static SyntaxToken Name(SyntaxTree tree) =>
            tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<InterfaceDeclarationSyntax>().Single().Identifier;
    }

    // The same in one file, where the part without the contract's attribute has another: a #pragma around that part
    // does not reach the error, and one around the part with the contract's attribute does.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pragma_reaches_the_error_of_a_partial_contract_around_the_part_that_has_the_attribute_only(bool aroundTheAttributed)
    {
        var off = $"#pragma warning disable {NoExporter.Id}\n";
        var on = $"#pragma warning restore {NoExporter.Id}\n";
        var bare = "[System.Obsolete(\"Old.\")] public partial interface IBravo { int Count(); }\n";
        var attributed = "[OahuContract] public partial interface IBravo { void Go(); }\n";

        var run = Generated.Run(Usings + "namespace A;\n" + (aroundTheAttributed ? bare + off + attributed + on : off + bare + on + attributed));

        var error = Assert.Single(run.Diagnostics);
        var declaration = Assert.IsType<InterfaceDeclarationSyntax>(
            error.Location.SourceTree!.GetRoot(TestContext.Current.CancellationToken).FindToken(error.Location.SourceSpan.Start).Parent);
        Assert.Equal(declaration.Identifier.Span, error.Location.SourceSpan);
        Assert.Equal("[OahuContract]", declaration.AttributeLists.ToString());
        Assert.Equal(aroundTheAttributed, error.IsSuppressed);
    }

    // With the attribute on two of its parts, the error is on the first of them, where the contract is read.
    [Theory]
    [InlineData("[OahuContract] public partial interface IScreen { int Count(); }\n[OahuContract] public partial interface IScreen { }", "")]
    [InlineData("[OahuContract] public partial interface IScreen { }", "[OahuContract] public partial interface IScreen { int Count(); }")]
    [InlineData("public partial interface IScreen { }\n[OahuContract] public partial interface IScreen { int Count(); }", "[OahuContract] public partial interface IScreen { }")]
    public void The_error_of_a_contract_with_the_attribute_on_two_declarations_is_on_the_first_that_has_it(string first, string second)
    {
        var run = second.Length == 0
            ? Generated.Run(Usings + "namespace A;\n" + first)
            : Generated.Run(Usings + "namespace A;\n" + first, Usings + "namespace A;\n" + second);

        var error = Assert.Single(run.Diagnostics);
        var attributed = run.Input.SyntaxTrees[0].GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes().OfType<InterfaceDeclarationSyntax>().First(declaration => declaration.AttributeLists.Count > 0);
        Assert.Equal(attributed.Identifier.GetLocation(), error.Location);
    }

    // An interface declared twice, or a partial one with the attribute on two of its parts, is one contract with a
    // compiler's error. It is read once: it is not two contracts with one native name.
    [Theory]
    [InlineData("[OahuContract] public partial interface IScreen { void Go(); }\n[OahuContract] public partial interface IScreen { }", "")]
    [InlineData("[OahuContract] public partial interface IScreen { void Go(); }", "[OahuContract] public partial interface IScreen { }")]
    [InlineData("[OahuContract] public interface IScreen { void Go(); }\n[OahuContract] public interface IScreen { }", "")]
    public void A_contract_with_the_attribute_on_two_declarations_is_read_once(string first, string second)
    {
        var run = second.Length == 0
            ? Generated.Run(Usings + "namespace A;\n" + first)
            : Generated.Run(Usings + "namespace A;\n" + first, Usings + "namespace A;\n" + second);

        Assert.Contains(run.Input.GetDiagnostics(TestContext.Current.CancellationToken), error => error.Id == "CS0579");
        Assert.Single(Contracts(run.Input));
        Assert.Single(Outputs<ContractReading>(run, ExporterGenerator.ReadingsStep));
        Assert.Empty(Outputs<EquatableArray<Clash>>(run, ExporterGenerator.ClashingStep).Single());
        Assert.Equal(1, run.Files.Count + run.Diagnostics.Count);
        Assert.DoesNotContain(run.Diagnostics, error => error.GetMessage(CultureInfo.InvariantCulture).Contains(ContractRules.NativeNames, StringComparison.Ordinal));
    }

    // The quoted clash is the analyzer's own text.
    [Fact]
    public async Task The_quoted_clash_is_what_the_analyzer_reports()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }",
            Usings + "namespace B;\n[OahuContract] public interface IS_creen { void Go(); }");
        var reported = await Analyzed(run.Input);
        Assert.Equal(2, reported.Length);

        Assert.All(run.Diagnostics, error =>
        {
            var analyzers = Assert.Single(reported, diagnostic => diagnostic.Location.SourceTree == error.Location.SourceTree);
            Assert.Equal(analyzers.Location, error.Location);
            var path = error.Location.SourceTree!.FilePath;
            Assert.EndsWith(
                $" Problem: {analyzers.Id} on interface {(path == "Source0.cs" ? "A.IScreen" : "B.IS_creen")} at {path}(6,33): " +
                analyzers.GetMessage(CultureInfo.InvariantCulture),
                error.GetMessage(CultureInfo.InvariantCulture));
        });
    }

    [Theory]
    [InlineData("a contract with a problem", "namespace A { [OahuContract] public interface IScreen { int Count(); } }")]
    [InlineData(
        "two contracts with one native name",
        "namespace A { [OahuContract] public interface IScreen { void Go(); } } namespace B { [OahuContract] public interface IScreen { void Go(); } }")]
    public void A_pragma_and_the_projects_options_turn_the_error_off_and_bring_no_exporter(string what, string source)
    {
        _ = what;
        Assert.NotEmpty(Generated.Run(Usings + source).Diagnostics);

        // The compiler keeps a diagnostic that a pragma turns off, marked, and prints none that is marked.
        var pragma = Generated.Run($"#pragma warning disable {NoExporter.Id}\n" + Usings + source);
        Assert.NotEmpty(pragma.Diagnostics);
        Assert.All(pragma.Diagnostics, error => Assert.True(error.IsSuppressed));
        Assert.Empty(pragma.Files);

        // A pragma that ends before the contract's name does not reach it.
        var restored = Generated.Run($"#pragma warning disable {NoExporter.Id}\n#pragma warning restore {NoExporter.Id}\n" + Usings + source);
        Assert.NotEmpty(restored.Diagnostics);
        Assert.All(restored.Diagnostics, error => Assert.False(error.IsSuppressed));

        var compilation = GeneratorCompilations.Create(Usings + source);
        var options = Generated.Run(compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(
            ImmutableDictionary<string, ReportDiagnostic>.Empty.Add(NoExporter.Id, ReportDiagnostic.Suppress))));
        Assert.Empty(options.Diagnostics);
        Assert.Empty(options.Files);

        var warning = Generated.Run(compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(
            ImmutableDictionary<string, ReportDiagnostic>.Empty.Add(NoExporter.Id, ReportDiagnostic.Warn))));
        Assert.All(warning.Diagnostics, error => Assert.Equal(DiagnosticSeverity.Warning, error.Severity));
        Assert.NotEmpty(warning.Diagnostics);
    }

    // ---- A contract with its exporter has no part in it.

    private const string One = Usings + "namespace A;\n[OahuContract] public interface IOne { void Go(); IOahuState<int> Count { get; } }";

    private const string Two = Usings + "namespace B;\n[OahuContract] public interface ITwo { void Stop(); }";

    private const string BrokenThree = Usings + "namespace C;\n[OahuContract] public interface IThree { int Count(); }";

    [Fact]
    public void A_contract_with_its_exporter_keeps_nothing_for_the_error_and_an_edit_that_moves_it_runs_nothing_again()
    {
        var first = Generated.Run(One, Two);

        // A reading is the names the contract is found and compared by, and the model, and no more.
        Assert.Equal(
            ["Name", "NameKey", "Types", "Model", "Refused"],
            typeof(ContractReading).GetConstructors().Single().GetParameters().Select(parameter => parameter.Name));
        var readings = Outputs<ContractReading>(first, ExporterGenerator.ReadingsStep);
        Assert.Equal(2, readings.Count);
        Assert.All(readings, reading =>
        {
            Assert.NotNull(reading.Model);
            Assert.Null(reading.Refused);
        });
        Assert.Empty(Outputs<Refusal>(first, ExporterGenerator.RefusalsStep));
        Assert.Empty(first.Diagnostics);

        // Lines typed above the contract move its name, and a comment typed into it moves its members.
        var edited = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[0],
            Parse(("// Moved.\n\n" + One).Replace("void Go();", "// A way to go.\n    void Go();"), first.Input.SyntaxTrees[0]));
        var second = Generated.Run(edited, first.Driver);

        Assert.Equal(
            [IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Unchanged],
            second.Reasons(ExporterGenerator.ReadingsStep));
        Assert.All(second.Reasons(ExporterGenerator.ContractsStep), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        Assert.All(second.Reasons(ExporterGenerator.ClashingStep), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        Assert.Empty(Outputs<Refusal>(second, ExporterGenerator.RefusalsStep));

        // Two outputs, one for each file. The output that reports the error has nothing to run for.
        Assert.Equal([IncrementalStepRunReason.Cached, IncrementalStepRunReason.Cached], second.OutputReasons());
        Assert.Empty(second.Diagnostics);
        Assert.Equal(first.Files, second.Files);
    }

    [Fact]
    public void While_a_contract_has_no_exporter_an_edit_reports_its_error_again_where_it_now_is_and_writes_no_file_again()
    {
        var first = Generated.Run(One, Two, BrokenThree, "namespace D; public static class Helper { }");
        Assert.Equal(6, Assert.Single(first.Diagnostics).Location.GetLineSpan().StartLinePosition.Line + 1);

        // An edit to a file with no contract in it: the error is in the new compilation's tree, and no file is written.
        var elsewhere = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[3], Parse("namespace D; public static class Helper { public static void More() { } }", first.Input.SyntaxTrees[3]));
        var second = Generated.Run(elsewhere, first.Driver);

        var again = Assert.Single(second.Diagnostics);
        Assert.Contains(again.Location.SourceTree, second.Input.SyntaxTrees);
        Assert.Equal(
            [IncrementalStepRunReason.Cached],
            second.Reasons(ExporterGenerator.RefusalsStep));
        Assert.Equal(
            [IncrementalStepRunReason.Cached, IncrementalStepRunReason.Cached],
            FileOutputReasons(second));
        Assert.Equal(first.Files, second.Files);

        // Lines typed above the broken contract: the error moves with the contract's name.
        var moved = second.Input.ReplaceSyntaxTree(
            second.Input.SyntaxTrees[2], Parse("// Moved.\n\n" + BrokenThree, second.Input.SyntaxTrees[2]));
        var third = Generated.Run(moved, second.Driver);

        var after = Assert.Single(third.Diagnostics);
        Assert.Same(third.Input.SyntaxTrees[2], after.Location.SourceTree);
        Assert.Equal(8, after.Location.GetLineSpan().StartLinePosition.Line + 1);
        Assert.Contains("at Source2.cs(8,46): ", after.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(
            [IncrementalStepRunReason.Cached, IncrementalStepRunReason.Cached],
            FileOutputReasons(third));

        // The problem is fixed: the error goes, the contract gets its exporter, and the others' are not written again.
        var fixedSource = third.Input.ReplaceSyntaxTree(
            third.Input.SyntaxTrees[2], Parse(BrokenThree.Replace("int Count();", "void Count();"), third.Input.SyntaxTrees[2]));
        var fourth = Generated.Run(fixedSource, third.Driver);

        Assert.Empty(fourth.Diagnostics);
        Assert.Equal(["OneExporter.g.cs", "ThreeExporter.g.cs", "TwoExporter.g.cs"], fourth.Files.Select(file => file.HintName).Order());
        Assert.Equal(
            [IncrementalStepRunReason.New, IncrementalStepRunReason.Cached, IncrementalStepRunReason.Cached],
            FileOutputReasons(fourth).Order());
    }

    // ---- Helpers.

    // A contract with as many problems as asked for, each a method that returns a value, one to a line from line 8.
    private static string Broken(int problems) =>
        Usings + "namespace A;\n[OahuContract] public interface IScreen\n{\n" +
        string.Concat(Enumerable.Range(1, problems).Select(index => $"    int M{index}();\n")) + "}";

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    // A referenced record holds the Lib.R of two signed versions of Lib, each with a float X. Both problems are placed
    // at the contract's one stream, and each names its field with its assembly's identity, so that they read apart: the
    // analyzer reports both, beside OAHU022 for the two Rs, and the generator's error quotes each as the analyzer
    // reports it.
    [Fact]
    public async Task Problems_of_fields_of_one_full_name_of_two_versions_at_one_use_are_both_reported_with_their_identities()
    {
        var one = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(float X); }",
            ValueGraphTests.SigningKey);
        var two = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(float X); }",
            ValueGraphTests.SigningKey);
        var wrappers = ValueGraphTests.Emitted("Wrappers", "extern alias one;\nextern alias two;\npublic sealed record Wrap(one::Lib.R A, two::Lib.R B);",
            one.WithAliases(["one"]), two.WithAliases(["two"]));

        var run = Generated.Run(GeneratorCompilations.Create(Usings + """
            namespace A;
            [OahuContract] public interface IScreen { IOahuState<Wrap> Value { get; } }
            """).AddReferences(wrappers, one.WithAliases(["one"]), two.WithAliases(["two"])));
        var reported = await Analyzed(run.Input);

        const string Rest = ": float is not a type a contract value may have. A value is a bool, an int, a long, a double, a " +
            "string, a DateTimeOffset, a TimeSpan, an OahuColor, an enum, a record, a union, an OahuList<T> of values, or a " +
            "nullable value of one of them.";
        Assert.Equal(
            [
                $"OAHU019 Lib.R.X, in Lib, Version=1.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54{Rest}",
                $"OAHU019 Lib.R.X, in Lib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54{Rest}",
                "OAHU022 Contract A.IScreen uses the types Lib.R, in Lib, Version=1.0.0.0, Culture=neutral, " +
                "PublicKeyToken=65b97b136e6cba54, and Lib.R, in Lib, Version=2.0.0.0, Culture=neutral, " +
                "PublicKeyToken=65b97b136e6cba54, whose names are equal compared ignoring letter case and underscores. Native " +
                "code names a type by its name alone: rename one.",
            ],
            reported.Select(diagnostic => $"{diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}").Order(StringComparer.Ordinal));
        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        var quoted = text.Split(" Problem ").Skip(1).Select(each => each[(each.IndexOf(": ", StringComparison.Ordinal) + 2)..]).ToArray();
        Assert.Equal(reported.Length, quoted.Length);
        Assert.All(reported, diagnostic => Assert.Single(quoted, each => Quotes(each, diagnostic)));
    }

    // A source record Shared holds the Lib.R of the first of two signed versions of Lib, whose float X is a problem
    // placed on Shared.First. Two contracts use Shared, and one also the second version's Lib.R: that contract labels
    // the first's X with its identity, and the other by its assembly's name. The problem is reported once at Shared.First,
    // with the identity, whichever contract is read first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_problem_two_contracts_label_differently_is_reported_once_with_the_longer_label(bool onlySharedFirst)
    {
        var one = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(float X); }",
            ValueGraphTests.SigningKey);
        var two = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(float X); }",
            ValueGraphTests.SigningKey);
        const string Shared = "[OahuContract] public interface IShared { IOahuState<Holder> Value { get; } }\n";
        const string Both = "[OahuContract] public interface IBoth { IOahuState<Holder> Value { get; } IOahuState<two::Lib.R> Other { get; } }\n";

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias one;\nextern alias two;\nusing AdamE.Oahu;\npublic sealed record Holder(one::Lib.R First);\n" +
            (onlySharedFirst ? Shared + Both : Both + Shared),
            one.WithAliases(["one"]), two.WithAliases(["two"]));

        const string One = "Lib, Version=1.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54";
        const string Two = "Lib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54";
        const string Rest = ": float is not a type a contract value may have. A value is a bool, an int, a long, a double, a " +
            "string, a DateTimeOffset, a TimeSpan, an OahuColor, an enum, a record, a union, an OahuList<T> of values, or a " +
            "nullable value of one of them.";
        Assert.Equal(
            [
                $"OAHU019 Lib.R.X, in {One}{Rest}",
                $"OAHU019 Lib.R.X, in {Two}{Rest}",
                $"OAHU022 Contract IBoth uses the types Lib.R, in {One}, and Lib.R, in {Two}, whose names are equal compared " +
                "ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
                $"OAHU043 Contract IShared uses the type Lib.R, in {One}, and contract IBoth uses the type Lib.R, in {Two}, " +
                "whose names are equal compared ignoring letter case and underscores. Native code names a type by its name " +
                "alone, and every contract's types are in one generated module: rename one.",
            ],
            diagnostics.Select(diagnostic => $"{diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}").Order(StringComparer.Ordinal));
        // At Holder.First.
        Assert.Equal(
            new LinePosition(3, 39),
            diagnostics.Single(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith($"Lib.R.X, in {One}", StringComparison.Ordinal))
                .Location.GetLineSpan().StartLinePosition);
    }

    // Each contract's error quotes the problem at Holder.First as the analyzer reports it, though only one of the two
    // contracts also uses the second version's Lib.R.
    [Fact]
    public async Task One_problem_two_contracts_reach_is_quoted_by_each_as_it_is_reported()
    {
        var one = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(float X); }",
            ValueGraphTests.SigningKey);
        var two = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(float X); }",
            ValueGraphTests.SigningKey);

        var run = Generated.Run(GeneratorCompilations.Create("extern alias one;\nextern alias two;\n" + Usings + """
            public sealed record Holder(one::Lib.R First);
            [OahuContract] public interface IShared { IOahuState<Holder> Value { get; } }
            [OahuContract] public interface IBoth { IOahuState<Holder> Value { get; } IOahuState<two::Lib.R> Other { get; } }
            """).AddReferences(one.WithAliases(["one"]), two.WithAliases(["two"])));
        var reported = await Analyzed(run.Input);

        var atFirst = Assert.Single(reported, diagnostic => diagnostic.Id == "OAHU019" &&
            diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith("Lib.R.X, in Lib, Version=1.0.0.0", StringComparison.Ordinal));
        Assert.Equal(2, run.Diagnostics.Count);
        Assert.All(run.Diagnostics, error =>
        {
            var quoted = error.GetMessage(CultureInfo.InvariantCulture).Split(" Problem ").Skip(1)
                .Select(each => each[(each.IndexOf(": ", StringComparison.Ordinal) + 2)..])
                .Where(each => each.StartsWith("OAHU019 on field First", StringComparison.Ordinal));
            var each = Assert.Single(quoted);
            Assert.True(Quotes(each, atFirst), $"Quoted: {each}\nReported: {atFirst.GetMessage(CultureInfo.InvariantCulture)}");
        });
    }

    // A referenced record holds Lib.R of two signed versions of Lib, and only the first's has a float. The one problem
    // at the contract's stream names its assembly by identity, since the compilation references another Lib.
    [Fact]
    public async Task A_problem_of_one_of_two_versions_names_its_assembly_by_identity()
    {
        var one = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(float X); }",
            ValueGraphTests.SigningKey);
        var two = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(double X); }",
            ValueGraphTests.SigningKey);
        var wrappers = ValueGraphTests.Emitted("Wrappers", "extern alias one;\nextern alias two;\npublic sealed record Wrap(one::Lib.R A, two::Lib.R B);",
            one.WithAliases(["one"]), two.WithAliases(["two"]));

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "using AdamE.Oahu;\n[OahuContract] public interface IScreen { IOahuState<Wrap> Value { get; } }",
            wrappers, one.WithAliases(["one"]), two.WithAliases(["two"]));

        Assert.Contains(
            "OAHU019 Lib.R.X, in Lib, Version=1.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54: float is not a type a " +
            "contract value may have. A value is a bool, an int, a long, a double, a string, a DateTimeOffset, a TimeSpan, an " +
            "OahuColor, an enum, a record, a union, an OahuList<T> of values, or a nullable value of one of them.",
            diagnostics.Select(diagnostic => $"{diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}"));
        Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU019");
    }

    // A referenced assembly of the project's own identity holds a record with a float. Its problem names the assembly
    // as the referenced one, by identity.
    [Fact]
    public async Task A_problem_of_a_reference_of_the_projects_identity_names_it_as_the_referenced_assembly()
    {
        var same = ValueGraphTests.Emitted("Contracts", "namespace L { public sealed record R(float X); }");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "using AdamE.Oahu;\n[OahuContract] public interface IScreen { IOahuState<L.R> Value { get; } }", same);

        Assert.Equal(
            [
                "OAHU019 L.R.X, in the referenced assembly Contracts, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null: " +
                "float is not a type a contract value may have. A value is a bool, an int, a long, a double, a string, a " +
                "DateTimeOffset, a TimeSpan, an OahuColor, an enum, a record, a union, an OahuList<T> of values, or a " +
                "nullable value of one of them.",
            ],
            diagnostics.Select(diagnostic => $"{diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}"));
    }

    // The generator's error quotes the first problems of a refused contract, and places those alone: a contract that
    // uses a chain of 300 referenced records, each with a float, has a problem in each, and the error walks the uses of
    // the problems it quotes, not of all 300.
    [Fact]
    public void The_error_walks_the_uses_of_the_problems_it_quotes_alone()
    {
        const int Length = 300;
        var chain = string.Concat(Enumerable.Range(0, Length).Select(i =>
            $"public sealed record R{i}(float F{(i + 1 < Length ? $", R{i + 1} Next" : "")});\n"));
        var compilation = GeneratorCompilations.Create(Usings + "namespace A;\n[OahuContract] public interface IScreen { IOahuState<L.R0> Value { get; } }")
            .AddReferences(ValueGraphTests.Emitted("Chain", "namespace L;\n" + chain));
        var values = ContractValues.Create(compilation)!;
        var contract = values.Contracts(TestContext.Current.CancellationToken).Single();
        var problems = ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken).Problems;
        Assert.True(problems.Length >= Length);
        var walked = 0;
        var counted = problems.Select(problem => problem with { Uses = Counted(problem.Uses) }).ToImmutableArray();

        var refused = NoExporter.Read(contract, counted, unknown: false, [], compilation, TestContext.Current.CancellationToken);

        Assert.Equal(3, refused.Problems.Count());
        Assert.True(walked <= 3 * (Length + 2), $"The error walked {walked} uses.");

        IEnumerable<ISymbol> Counted(IEnumerable<ISymbol> uses)
        {
            foreach (var use in uses)
            {
                walked++;
                yield return use;
            }
        }
    }

    // Whether the quoted problem is this diagnostic of the analyzer's: its rule first, and its place and message last.
    private static bool Quotes(string quoted, Diagnostic diagnostic)
    {
        var line = diagnostic.Location.GetMappedLineSpan();
        return quoted.StartsWith(diagnostic.Id + " on ", StringComparison.Ordinal) &&
            quoted.EndsWith(
                $" at {line.Path}({line.StartLinePosition.Line + 1},{line.StartLinePosition.Character + 1}): " +
                diagnostic.GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
    }

    // ---- A failure of the generator's own is one contract's error. A generator that lets an exception out writes no
    // file at all, so every exporter of the project would be gone for it.

    private const string GoodAndBad =
        Usings + "namespace A;\n[OahuContract] public interface IGood { void Go(); }\n[OahuContract] public interface IBad { void Go(); }";

    private const string Opening =
        "No exporter is generated for contract A.IBad, so the type BadExporter does not exist, and that is the cause of " +
        "each compiler error that names it, such as CS0246.";

    [Fact]
    public void A_failure_in_reading_one_contract_is_that_contracts_error_and_the_others_get_their_exporters()
    {
        var run = RunWith(
            new ExporterGenerator(
                (contract, values, cancellation) => contract.Name == "IBad"
                    ? throw new InvalidOperationException("The builder\r\n  broke.")
                    : ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, cancellation),
                ExporterEmitter.Emit),
            GoodAndBad);

        Assert.Equal(["GoodExporter.g.cs"], run.Files.Select(file => file.HintName));
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal((NoExporter.Id, DiagnosticSeverity.Error), (error.Id, error.Severity));
        Assert.Equal("IBad", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Equal(
            Opening + " The generator failed while it read the contract, which is a defect in Oahu's generator and may be " +
            "no problem of the contract's. The failure: InvalidOperationException: The builder broke.",
            error.GetMessage(CultureInfo.InvariantCulture));
    }

    // The error has no place in a file, so a #pragma does not reach it, and the project's options do.
    [Fact]
    public void A_failure_in_writing_one_exporter_is_that_contracts_error_and_the_others_get_their_exporters()
    {
        var run = RunWith(BadEmitter(), GoodAndBad);

        Assert.Equal(["GoodExporter.g.cs"], run.Files.Select(file => file.HintName));
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal((NoExporter.Id, DiagnosticSeverity.Error), (error.Id, error.Severity));
        Assert.Equal(Location.None, error.Location);
        Assert.Equal(
            Opening + " The generator failed while it wrote the exporter, which is a defect in Oahu's generator and may be " +
            "no problem of the contract's. The failure: InvalidOperationException: The emitter broke.",
            error.GetMessage(CultureInfo.InvariantCulture));

        error = Assert.Single(RunWith(BadEmitter(), $"#pragma warning disable {NoExporter.Id}\n" + GoodAndBad).Diagnostics);
        Assert.Equal((NoExporter.Id, DiagnosticSeverity.Error), (error.Id, error.Severity));
        Assert.False(error.IsSuppressed);

        var compilation = GeneratorCompilations.Create(GoodAndBad);
        var off = RunWith(BadEmitter(), compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(
            ImmutableDictionary<string, ReportDiagnostic>.Empty.Add(NoExporter.Id, ReportDiagnostic.Suppress))));
        Assert.Empty(off.Diagnostics);
        Assert.Equal(["GoodExporter.g.cs"], off.Files.Select(file => file.HintName));

        var warning = RunWith(BadEmitter(), compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(
            ImmutableDictionary<string, ReportDiagnostic>.Empty.Add(NoExporter.Id, ReportDiagnostic.Warn))));
        error = Assert.Single(warning.Diagnostics);
        Assert.Equal((NoExporter.Id, DiagnosticSeverity.Warning), (error.Id, error.Severity));

        static ExporterGenerator BadEmitter() => new(
            (contract, values, cancellation) => ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, cancellation),
            model => model.NativeName == "Bad" ? throw new InvalidOperationException("The emitter\nbroke.") : ExporterEmitter.Emit(model));
    }

    [Fact]
    public void A_reading_with_no_model_and_no_problem_is_that_contracts_error_and_says_so()
    {
        var run = RunWith(
            new ExporterGenerator(
                (contract, values, cancellation) => contract.Name == "IBad" ? (null, [], [], [], []) : ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, cancellation),
                ExporterEmitter.Emit),
            GoodAndBad);

        Assert.Equal(["GoodExporter.g.cs"], run.Files.Select(file => file.HintName));
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("IBad", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Equal(
            Opening + " The contract's reading gave no model and named no problem, which is a defect in Oahu's generator.",
            error.GetMessage(CultureInfo.InvariantCulture));
    }

    // A reading with no model and no problem that leaves something to the compiler, and names no type it could not
    // find, has the compiler's errors to give the cause, and the generator adds none of its own.
    [Fact]
    public void A_reading_with_no_model_and_no_problem_that_leaves_something_to_the_compiler_has_no_error()
    {
        var run = RunWith(
            new ExporterGenerator(
                (contract, values, cancellation) => contract.Name == "IBad" ? (null, [], [], [contract], []) : ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, cancellation),
                ExporterEmitter.Emit),
            GoodAndBad);

        Assert.Equal(["GoodExporter.g.cs"], run.Files.Select(file => file.HintName));
        Assert.Empty(run.Diagnostics);
    }

    // One that names a type it could not find has the error, which names the type: another generator may write it,
    // and then the compiler gives no error at all.
    [Theory]
    [InlineData(new[] { "A.Detail" }, " The contract uses A.Detail, which could not be read while the source generators ran. If the compiler reports an error on it, that error gives the cause. If not, another source generator may write it, or a using directive or alias it is named through, and Oahu's generator does not see what another writes: declare it in source, in a referenced assembly, or in that generator's post-initialization output; or, for a using directive or alias, write its full name or put the directive in source.")]
    [InlineData(new[] { "A", "B" }, " The contract uses A and B, which could not be read while the source generators ran. If the compiler reports an error on them, those errors give the cause. If not, another source generator may write them, or a using directive or alias they are named through, and Oahu's generator does not see what another writes: declare them in source, in a referenced assembly, or in that generator's post-initialization output; or, for a using directive or alias, write their full names or put the directive in source.")]
    [InlineData(new[] { "A", "B", "C", "D" }, " The contract uses A, B, C and 1 other type, which could not be read")]
    [InlineData(new[] { "A", "B", "C", "D", "E" }, " The contract uses A, B, C and 2 other types, which could not be read")]
    public void A_reading_with_no_model_that_names_a_type_it_could_not_find_is_that_contracts_error_and_names_it(string[] unfound, string named)
    {
        var run = RunWith(
            new ExporterGenerator(
                (contract, values, cancellation) => contract.Name == "IBad" ? (null, [], [], [contract], [.. unfound]) : ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, cancellation),
                ExporterEmitter.Emit),
            GoodAndBad);

        Assert.Equal(["GoodExporter.g.cs"], run.Files.Select(file => file.HintName));
        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith(Opening + named, text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_contract_whose_cause_the_compilers_errors_certainly_give_has_no_error_of_the_generators()
    {
        var run = Generated.Run(Usings + "namespace A;\n[OahuContract] public interface IScreen { void Save(int); }");

        Assert.NotEmpty(run.Input.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(run.Files);
        Assert.Empty(run.Diagnostics);
    }

    // A type the compiler cannot find is one the generator cannot either, and it cannot tell that from one another
    // generator writes: its error names the type, beside the compiler's.
    [Theory]
    [InlineData("IOahuState<Missing> Value { get; }", "Missing")]
    [InlineData("IOahuStat<int> Count { get; } void count();", "IOahuStat<int>")]
    public void A_contract_with_a_type_the_compiler_cannot_find_has_the_generators_error_naming_it(string members, string type)
    {
        var run = Generated.Run(Usings + "namespace A;\n[OahuContract] public interface IScreen { " + members + " }");

        Assert.Contains("CS0246", run.Input.GetDiagnostics(TestContext.Current.CancellationToken).Select(diagnostic => diagnostic.Id));
        Assert.Empty(run.Files);
        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains($" The contract uses {type}, which could not be read", text, StringComparison.Ordinal);
    }

    // Its names still clash with another contract's: that is its problem, and the generator quotes it.
    [Fact]
    public void A_contract_whose_cause_the_compilers_errors_give_still_has_its_clash_quoted()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IScreen { IOahuState<Missing> Value { get; } }\n[OahuContract] public interface IS_creen { void Go(); }");

        Assert.Empty(run.Files);
        var texts = run.Diagnostics.Select(error => error.GetMessage(CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(2, texts.Length);
        Assert.All(run.Diagnostics, error => Assert.Equal(NoExporter.Id, error.Id));
        Assert.Contains(
            "contract A.IScreen, so the type ScreenExporter does not exist, and that is the cause of each compiler error that names it, such as CS0246. The contract has 1 problem. Problem: OAHU043 on interface A.IScreen",
            texts.Single(text => text.Contains("contract A.IScreen,", StringComparison.Ordinal)),
            StringComparison.Ordinal);
    }

    // A cancelled run is not a failure: it is the compiler's to end, and nothing reports it as a contract's error.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cancelled_reading_or_writing_is_not_reported_as_a_contracts_error(bool reading)
    {
        var generator = new ExporterGenerator(
            (contract, values, cancellation) => reading ? throw new OperationCanceledException() : ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, cancellation),
            model => throw new OperationCanceledException());
        var compilation = GeneratorCompilations.Create(GoodAndBad);
        var driver = CSharpGeneratorDriver.Create(
                [generator.AsSourceGenerator()], parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options)
            .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics, TestContext.Current.CancellationToken);

        Assert.IsType<OperationCanceledException>(driver.GetRunResult().Results.Single().Exception);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == NoExporter.Id);
    }

    // The pipeline finds a clash by the keys of the names, and the report asks the builder for its text. This makes the
    // two disagree: a refusal that says the contract clashes, in a compilation where it is alone.
    [Fact]
    public void A_clash_the_builder_does_not_name_is_reported_with_what_is_known_and_says_that_it_is_a_defect()
    {
        var compilation = GeneratorCompilations.Create(Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }");
        var values = ContractValues.Create(compilation)!;
        var refusal = new Refusal("A.IScreen", "ScreenExporter", "A.IScreen", Clashes: 1, default, 1, null);
        var name = compilation.SyntaxTrees.Single().GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes().OfType<InterfaceDeclarationSyntax>().Single().Identifier.Span;

        var error = Assert.Single(NoExporter.Report([refusal], compilation, () => values, TestContext.Current.CancellationToken));

        Assert.Equal((NoExporter.Id, DiagnosticSeverity.Error), (error.Id, error.Severity));
        Assert.Equal(name, error.Location.SourceSpan);
        Assert.Equal(
            "No exporter is generated for contract A.IScreen, so the type ScreenExporter does not exist, and that is the " +
            "cause of each compiler error that names it, such as CS0246. The contract has 1 problem. " +
            "Problem: OAHU043 on interface A.IScreen at Source0.cs(6,33): " + UnquotedClash,
            error.GetMessage(CultureInfo.InvariantCulture));

        // Without the compilation's values, the error is on the contract's name all the same, and quotes no clash.
        error = Assert.Single(NoExporter.Report([refusal], compilation, () => null, TestContext.Current.CancellationToken));
        Assert.Equal(name, error.Location.SourceSpan);
        Assert.EndsWith(" Problem: OAHU043 on interface A.IScreen at Source0.cs(6,33): " + UnquotedClash, error.GetMessage(CultureInfo.InvariantCulture));

        // A contract the compilation does not declare has no place, and its text all the same.
        error = Assert.Single(NoExporter.Report([refusal with { Contract = "B.IMissing", Name = "B.IMissing" }], compilation, () => values, TestContext.Current.CancellationToken));
        Assert.Equal(Location.None, error.Location);
        Assert.EndsWith(" Problem: OAHU043 on interface B.IMissing: " + UnquotedClash, error.GetMessage(CultureInfo.InvariantCulture));

        // A contract's problems of its own are quoted after the clash.
        error = Assert.Single(NoExporter.Report(
            [refusal with { Problems = ImmutableArray.Create("First."), Count = 2 }],
            compilation,
            () => values,
            TestContext.Current.CancellationToken));
        Assert.Equal(name, error.Location.SourceSpan);
        Assert.EndsWith(" Problem 1 of 2: OAHU043 on interface A.IScreen at Source0.cs(6,33): " + UnquotedClash + " Problem 2 of 2: First.", error.GetMessage(CultureInfo.InvariantCulture));

        error = Assert.Single(NoExporter.Report(
            [new Refusal("B.IMissing", "MissingExporter", "B.IMissing", Clashes: 0, ImmutableArray.Create("First."), 1, null)],
            compilation,
            () => values,
            TestContext.Current.CancellationToken));
        Assert.Equal(Location.None, error.Location);
        Assert.EndsWith(" The contract has 1 problem. Problem: First.", error.GetMessage(CultureInfo.InvariantCulture));
    }

    private const string UnquotedClash =
        "The generator found that a name of this contract, its native name or the name of a type it uses, is a name of " +
        "another contract's, compared ignoring letter case and underscores, and cannot quote the problem. That is a " +
        "defect in Oahu's generator, and may be no problem of the contract's.";

    // Placing the error fails here: the compilation's values, which a clash is asked of, cannot be made.
    [Fact]
    public void A_failure_in_placing_the_error_reports_it_with_no_place_and_the_text_it_has()
    {
        var compilation = GeneratorCompilations.Create(Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }");
        var refusal = new Refusal(
            "A.IScreen", "ScreenExporter", "A.IScreen", Clashes: 1, ImmutableArray.Create("First.", "Second."), 3, "The reading failed.");

        var error = Assert.Single(NoExporter.Report(
            [refusal], compilation, () => throw new InvalidOperationException("No\n  values."), TestContext.Current.CancellationToken));

        Assert.Equal((NoExporter.Id, DiagnosticSeverity.Error), (error.Id, error.Severity));
        Assert.Equal(Location.None, error.Location);
        var text = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith(
            "No exporter is generated for contract A.IScreen, so the type ScreenExporter does not exist, and that is the " +
            "cause of each compiler error that names it, such as CS0246. The contract has 3 problems. " +
            "Problem 1 of 3: OAHU043 on interface A.IScreen: " + UnquotedClash + " Problem 2 of 3: ",
            text);
        Assert.EndsWith(
            " Problem 2 of 3: First. Problem 3 of 3: Second. The reading failed. The generator failed while it placed this " +
            "error, which is a defect in Oahu's generator and may be no problem of the contract's. The failure: " +
            "InvalidOperationException: No values.",
            text);
        Assert.DoesNotContain('\n', text);

        // The same for a contract with a model, which has no problem and no failure of its own.
        error = Assert.Single(NoExporter.Report(
            [refusal with { Problems = default, Count = 1, Failure = null }],
            compilation,
            () => throw new InvalidOperationException("No values."),
            TestContext.Current.CancellationToken));
        Assert.Equal(Location.None, error.Location);
        Assert.EndsWith(
            " and may be no problem of the contract's. The generator failed while it placed this error, which is a defect in " +
            "Oahu's generator and may be no problem of the contract's. The failure: InvalidOperationException: No values.",
            error.GetMessage(CultureInfo.InvariantCulture));
    }

    // A cancelled report is the compiler's to end.
    [Fact]
    public void A_cancelled_report_is_not_turned_into_an_error()
    {
        var compilation = GeneratorCompilations.Create(Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }");
        var refusal = new Refusal("A.IScreen", "ScreenExporter", "A.IScreen", Clashes: 1, default, 1, null);

        // With a clash, and with only problems of the contract's own, which the report asks the builder nothing for.
        foreach (var cancelled in new[] { refusal, refusal with { Clashes = 0, Problems = ImmutableArray.Create("First.") } })
        {
            Assert.ThrowsAny<OperationCanceledException>(() =>
                Assert.Single(NoExporter.Report([cancelled], compilation, () => ContractValues.Create(compilation), new CancellationToken(canceled: true))));
        }
    }

    // The report output runs on every edit while a contract has no exporter, and a clash of names asks for every
    // contract of the compilation. So the contracts are read for the clashes once in a run, for all its errors, and
    // not at all when no error has a clash. A failure in that reading is the error's that asked, and the next asks
    // again.
    [Fact]
    public void A_runs_errors_read_the_contracts_for_their_clashes_once_and_only_for_a_clash()
    {
        var compilation = GeneratorCompilations.Create(
            Usings + "namespace A;\n[OahuContract] public interface IScreen { void Go(); }\n[OahuContract] public interface IS_creen { void Go(); }");
        var values = ContractValues.Create(compilation)!;
        var first = new Refusal("A.IScreen", "ScreenExporter", "A.IScreen", Clashes: 1, default, 1, null);
        var second = new Refusal("A.IS_creen", "S_creenExporter", "A.IS_creen", Clashes: 1, default, 1, null);
        var asked = 0;

        var errors = NoExporter.Report([first, second], compilation, () => { asked++; return values; }, TestContext.Current.CancellationToken);

        Assert.Equal(1, asked);
        Assert.Contains(
            " Problem: OAHU043 on interface A.IScreen at Source0.cs(6,33): Contract A.IScreen has the native name Screen, and so does A.IS_creen, ",
            errors[0].GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains(
            " Problem: OAHU043 on interface A.IS_creen at Source0.cs(7,33): Contract A.IS_creen has the native name S_creen, and so does A.IScreen, ",
            errors[1].GetMessage(CultureInfo.InvariantCulture));

        // Errors with problems of their contracts' own only ask for nothing.
        asked = 0;
        errors = NoExporter.Report(
            [first with { Clashes = 0, Problems = ImmutableArray.Create("First.") }, second with { Clashes = 0, Problems = ImmutableArray.Create("Second.") }],
            compilation,
            () => { asked++; return values; },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, asked);
        Assert.EndsWith(" Problem: First.", errors[0].GetMessage(CultureInfo.InvariantCulture));
        Assert.EndsWith(" Problem: Second.", errors[1].GetMessage(CultureInfo.InvariantCulture));

        // The first error's reading fails, and the second's reads again.
        asked = 0;
        errors = NoExporter.Report(
            [first, second],
            compilation,
            () => ++asked == 1 ? throw new InvalidOperationException("Once.") : values,
            TestContext.Current.CancellationToken);
        Assert.Equal(2, asked);
        Assert.EndsWith(" The failure: InvalidOperationException: Once.", errors[0].GetMessage(CultureInfo.InvariantCulture));
        Assert.Contains(
            " Problem: OAHU043 on interface A.IS_creen at Source0.cs(7,33): Contract A.IS_creen has the native name S_creen, and so does A.IScreen, ",
            errors[1].GetMessage(CultureInfo.InvariantCulture));
    }

    // A compilation of the sources in which every file has one path, as files of one name in two folders have when
    // a build gives paths that way.
    private static CSharpCompilation WithOnePath(params string[] sources)
    {
        var compilation = GeneratorCompilations.Create(sources);
        foreach (var tree in compilation.SyntaxTrees)
            compilation = compilation.ReplaceSyntaxTree(tree, tree.WithFilePath("Contract.cs"));

        return compilation;
    }

    private static Generated RunWith(ExporterGenerator generator, params string[] sources) =>
        RunWith(generator, GeneratorCompilations.Create(sources));

    private static Generated RunWith(ExporterGenerator generator, CSharpCompilation compilation)
    {
        return Generated.Run(
            compilation,
            CSharpGeneratorDriver.Create(
                [generator.AsSourceGenerator()],
                parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options,
                driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true)));
    }

    // The compilation's contracts, as the analyzer lists them: an interface declared twice is one of them once.
    private static List<INamedTypeSymbol> Contracts(CSharpCompilation compilation) =>
        ContractValues.Create(compilation) is { } values ? [.. values.Contracts(TestContext.Current.CancellationToken)] : [];

    private static IReadOnlyList<T> Outputs<T>(Generated run, string step) =>
        run.Driver.GetRunResult().Results.Single().TrackedSteps.TryGetValue(step, out var runs)
            ? [.. runs.SelectMany(stepRun => stepRun.Outputs).Select(output => output.Value).OfType<T>()]
            : [];

    // Why each output that wrote a file ran. The output that reports the error writes none.
    private static IEnumerable<IncrementalStepRunReason> FileOutputReasons(Generated run) =>
        run.Driver.GetRunResult().Results.Single().TrackedOutputSteps.Values
            .SelectMany(runs => runs)
            .Where(stepRun => stepRun.Inputs.All(input => input.Source.Outputs[input.OutputIndex].Value is ContractModel))
            .SelectMany(stepRun => stepRun.Outputs).Select(output => output.Reason);

    private static async Task<ImmutableArray<Diagnostic>> Analyzed(CSharpCompilation compilation) =>
        await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    private static SyntaxTree Parse(string source, SyntaxTree like) =>
        CSharpSyntaxTree.ParseText(
            source, (CSharpParseOptions)like.Options, like.FilePath, cancellationToken: TestContext.Current.CancellationToken);
}
