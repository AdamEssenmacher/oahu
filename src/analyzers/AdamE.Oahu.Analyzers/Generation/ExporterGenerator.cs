using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>
/// Generates a contract's exporter: for each <c>[OahuContract]</c> interface whose model builds, a sealed class named
/// after the contract's native name, which the app constructs from its view model.
/// </summary>
/// <remarks>
/// It reads a contract with the builder the analyzer uses, and writes code from the model alone. A contract with a
/// problem has no model, so it gets no exporter. The analyzer reports each problem where it is, and this generator
/// reports one error on the contract, <see cref="NoExporter"/>, which quotes them. Nothing of the compiler leaves a
/// step of the pipeline, only the model and that error's text, which compare by value.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class ExporterGenerator : IIncrementalGenerator
{
    /// <summary>The step that reads each contract: it runs again for every contract on every edit.</summary>
    internal const string ReadingsStep = "Readings";

    /// <summary>The step whose output is the native names more than one contract has, each as the key it is compared by.</summary>
    internal const string ClashingStep = "ClashingNames";

    /// <summary>The step whose output is the error for each contract with no exporter: none for one that has its own.</summary>
    internal const string RefusalsStep = "Refusals";

    /// <summary>The step whose output is each contract's model: equal models run nothing after it.</summary>
    internal const string ContractsStep = "Contracts";

    // The attribute that makes an interface a contract, as metadata names it.
    private const string Attribute = "AdamE.Oahu.OahuContractAttribute";

    // One set of the builder's well-known symbols for each compilation, as the analyzer has. It holds the compilation,
    // so it is used inside the reading only and is never a step's output; the table lets it go with its compilation.
    private static readonly ConditionalWeakTable<Compilation, ValuesOf> Values = new();

    private readonly Builder _build;
    private readonly Func<ContractModel, string> _emit;

    /// <summary>The generator, as the compiler makes it.</summary>
    public ExporterGenerator()
        : this(static (contract, values, cancellation) => ContractModelBuilder.Build(contract, values, cancellation), ExporterEmitter.Emit)
    {
    }

    /// <summary>
    /// The generator with a builder and an emitter of the caller's, so that a test can make either fail as a defect
    /// in it would.
    /// </summary>
    internal ExporterGenerator(Builder build, Func<ContractModel, string> emit)
    {
        _build = build;
        _emit = emit;
    }

    /// <summary>Reads a contract's model and its problems, as <see cref="ContractModelBuilder.Build"/> does.</summary>
    internal delegate (ContractModel? Model, ImmutableArray<ModelProblem> Problems) Builder(
        INamedTypeSymbol contract, ContractValues values, CancellationToken cancellation);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var readings = context.SyntaxProvider.ForAttributeWithMetadataName(
                Attribute,
                static (node, _) => node is InterfaceDeclarationSyntax,
                (attributed, cancellation) => Read(attributed, cancellation))
            .WithTrackingName(ReadingsStep)
            .Where(static reading => reading is not null)
            .Select(static (reading, _) => reading!);

        // The native names more than one contract of the compilation has. The analyzer reports each contract of such a
        // group, with or without a model, so none of the group gets an exporter.
        var clashing = readings.Select(static (reading, _) => reading.NameKey).Collect()
            .Select(static (keys, _) => Clashing(keys))
            .WithTrackingName(ClashingStep);

        var contracts = readings.Combine(clashing)
            .Where(static pair => pair.Left.Model is not null && !pair.Right.Contains(pair.Left.NameKey))
            .Select(static (pair, _) => pair.Left.Model!)
            .WithTrackingName(ContractsStep);

        // A failure in writing one exporter is that contract's error, and the others are written.
        context.RegisterSourceOutput(contracts, (output, model) =>
        {
            try
            {
                output.AddSource(ExporterEmitter.HintName(model), _emit(model));
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                output.ReportDiagnostic(NoExporter.NotWritten(model, failure));
            }
        });

        // The error for each contract with no exporter, as text. A contract with its exporter gives none, so the
        // output below has nothing to run for it.
        var refusals = readings.Combine(clashing)
            .Select(static (pair, _) => NoExporter.For(pair.Left, pair.Right))
            .Where(static refusal => refusal is not null)
            .Select(static (refusal, _) => refusal!)
            .WithTrackingName(RefusalsStep);

        // This output writes no file. It is joined to the compilation, so it runs on every edit while a contract has
        // no exporter, and that is what lets it place the error in the contract's syntax tree, where a #pragma reaches
        // it. The output that writes files is not joined to the compilation, and stays cached.
        context.RegisterSourceOutput(refusals.Combine(context.CompilationProvider), static (output, pair) =>
            output.ReportDiagnostic(NoExporter.Report(pair.Left, pair.Right, () => ValuesIn(pair.Right), output.CancellationToken)));
    }

    // Reads one attributed interface. The result holds no symbol: the builder's problems, which do, stay here, and
    // only their text goes on. A failure in the reading is that contract's error, and the others are read.
    private ContractReading? Read(GeneratorAttributeSyntaxContext attributed, CancellationToken cancellation)
    {
        if (attributed.TargetSymbol is not INamedTypeSymbol contract || attributed.TargetNode is not InterfaceDeclarationSyntax declaration)
            return null;

        try
        {
            var compilation = attributed.SemanticModel.Compilation;
            var values = ValuesIn(compilation);
            if (values is null || !values.IsContract(contract) || !HasFirstAttribute(declaration, contract))
                return null;

            var (model, problems) = _build(contract, values, cancellation);
            return new ContractReading(
                ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)),
                model,
                model is null ? NoExporter.Read(contract, problems, compilation, cancellation) : null);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            return new ContractReading(
                ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)),
                null,
                NoExporter.Unread(contract, failure));
        }
    }

    /// <summary>
    /// Where the contract's first <c>[OahuContract]</c> attribute is written. The declaration that has it is the one
    /// the contract is read at, and the one the error for a contract with no exporter is on.
    /// </summary>
    internal static SyntaxReference? FirstAttribute(INamedTypeSymbol contract) =>
        contract.GetAttributes().FirstOrDefault(static candidate => candidate.AttributeClass?.ToDisplayString() == Attribute)
            ?.ApplicationSyntaxReference;

    // Whether the declaration is the one that has the contract's first attribute. An interface declared twice, or a
    // partial one with the attribute on two of its parts, is one contract with a compiler's error, and the compiler
    // gives each of those declarations to be read. It is read at one, so that it is not taken for two contracts
    // with one native name.
    private static bool HasFirstAttribute(InterfaceDeclarationSyntax declaration, INamedTypeSymbol contract) =>
        FirstAttribute(contract) is { } first && first.SyntaxTree == declaration.SyntaxTree &&
        declaration.AttributeLists.Any(list => list.Span.Contains(first.Span));

    private static EquatableArray<string> Clashing(ImmutableArray<string> keys) =>
        keys.GroupBy(static key => key, System.StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static key => key, System.StringComparer.Ordinal)
            .ToImmutableArray();

    // The compilation's values. A compilation that does not reference the core has none, and then nothing is read
    // in it, so nothing later in the pipeline asks.
    private static ContractValues? ValuesIn(Compilation compilation) =>
        Values.GetValue(compilation, static compilation => new ValuesOf(ContractValues.Create(compilation))).Values;

    // A class to hold what may be null: a compilation that does not reference the core has no values.
    private sealed class ValuesOf(ContractValues? values)
    {
        public ContractValues? Values { get; } = values;
    }
}

/// <summary>
/// What the generator keeps of one contract: the key its native name is compared by, and its model, or, when the
/// builder found a problem, what the error for a contract with no exporter says of it. A contract with a model keeps
/// nothing else, so its reading is the same after any edit that leaves the contract as it was. It compares by value.
/// </summary>
internal sealed record ContractReading(string NameKey, ContractModel? Model, Refused? Refused)
{
    private const string Global = "global::";

    /// <summary>The interface as the compiler's errors write it, such as <c>App.IScreen</c>.</summary>
    public string Contract => Model is null ? Refused!.Contract :
        Model.QualifiedName.StartsWith(Global, StringComparison.Ordinal) ? Model.QualifiedName.Substring(Global.Length) : Model.QualifiedName;

    /// <summary>The contract's native name.</summary>
    public string NativeName => Model?.NativeName ?? Refused!.NativeName;
}
