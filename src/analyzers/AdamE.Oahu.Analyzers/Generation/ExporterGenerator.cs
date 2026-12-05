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

    /// <summary>The step whose output is the native names more than one contract has, with the contracts of each.</summary>
    internal const string ClashingStep = "ClashingNames";

    /// <summary>The step whose output is the error for each contract with no exporter: none for one that has its own.</summary>
    internal const string RefusalsStep = "Refusals";

    /// <summary>The step whose output is each contract's model: equal models run nothing after it.</summary>
    internal const string ContractsStep = "Contracts";

    // One set of the builder's well-known symbols for each compilation, as the analyzer has. It holds the compilation,
    // so it is used inside the reading only and is never a step's output; the table lets it go with its compilation.
    private static readonly ConditionalWeakTable<Compilation, ValuesOf> Values = new();

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var readings = context.SyntaxProvider.ForAttributeWithMetadataName(
                "AdamE.Oahu.OahuContractAttribute",
                static (node, _) => node is InterfaceDeclarationSyntax,
                static (attributed, cancellation) => Read(attributed, cancellation))
            .WithTrackingName(ReadingsStep)
            .Where(static reading => reading is not null)
            .Select(static (reading, _) => reading!);

        // The native names more than one contract of the compilation has. The analyzer reports each contract of such a
        // group, with or without a model, so none of the group gets an exporter.
        var clashing = readings.Select(static (reading, _) => (reading.NameKey, reading.Contract)).Collect()
            .Select(static (named, _) => Clashing(named))
            .WithTrackingName(ClashingStep);

        var contracts = readings.Combine(clashing)
            .Where(static pair => pair.Left.Model is not null && Clash.Of(pair.Right, pair.Left.NameKey) is null)
            .Select(static (pair, _) => pair.Left.Model!)
            .WithTrackingName(ContractsStep);

        context.RegisterSourceOutput(contracts, static (output, model) =>
            output.AddSource(ExporterEmitter.HintName(model), ExporterEmitter.Emit(model)));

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
            output.ReportDiagnostic(NoExporter.Report(pair.Left, pair.Right, output.CancellationToken)));
    }

    // Reads one attributed interface. The result holds no symbol: the builder's problems, which do, stay here, and
    // only their text goes on.
    private static ContractReading? Read(GeneratorAttributeSyntaxContext attributed, CancellationToken cancellation)
    {
        if (attributed.TargetSymbol is not INamedTypeSymbol contract || attributed.TargetNode is not InterfaceDeclarationSyntax declaration)
            return null;

        var compilation = attributed.SemanticModel.Compilation;
        var values = Values.GetValue(compilation, static compilation => new ValuesOf(ContractValues.Create(compilation))).Values;
        if (values is null || !values.IsContract(contract))
            return null;

        var (model, problems) = ContractModelBuilder.Build(contract, values, cancellation);
        return new ContractReading(
            ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)),
            model,
            model is null ? NoExporter.Read(contract, declaration, problems, compilation, cancellation) : null);
    }

    private static EquatableArray<Clash> Clashing(ImmutableArray<(string Key, string Contract)> named) =>
        named.GroupBy(static contract => contract.Key, System.StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .OrderBy(static group => group.Key, System.StringComparer.Ordinal)
            .Select(static group => new Clash(
                group.Key,
                group.Select(static contract => contract.Contract).OrderBy(static name => name, System.StringComparer.Ordinal).ToImmutableArray()))
            .ToImmutableArray();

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
    public string Contract => Model is not null ? Model.QualifiedName.Substring(Global.Length) : Refused!.Contract;

    /// <summary>The contract's native name.</summary>
    public string NativeName => Model?.NativeName ?? Refused!.NativeName;
}
