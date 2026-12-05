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
/// problem has no model, so it gets no exporter, and this generator reports nothing: the analyzer reports the problem.
/// Nothing of the compiler leaves a step of the pipeline, only the model, which compares by value.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class ExporterGenerator : IIncrementalGenerator
{
    /// <summary>The step that reads each contract: it runs again for every contract on every edit.</summary>
    internal const string ReadingsStep = "Readings";

    /// <summary>The step whose output is the native names more than one contract has.</summary>
    internal const string ClashingStep = "ClashingNames";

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
        var clashing = readings.Select(static (reading, _) => reading.NameKey).Collect()
            .Select(static (keys, _) => Clashing(keys))
            .WithTrackingName(ClashingStep);

        var contracts = readings.Combine(clashing)
            .Where(static pair => pair.Left.Model is not null && !pair.Right.Contains(pair.Left.NameKey))
            .Select(static (pair, _) => pair.Left.Model!)
            .WithTrackingName(ContractsStep);

        context.RegisterSourceOutput(contracts, static (output, model) =>
        {
            if (ExporterEmitter.CanEmit(model))
                output.AddSource(ExporterEmitter.HintName(model), ExporterEmitter.Emit(model));
        });
    }

    // Reads one attributed interface. The result holds no symbol: the builder's problems, which do, stay here.
    private static ContractReading? Read(GeneratorAttributeSyntaxContext attributed, CancellationToken cancellation)
    {
        if (attributed.TargetSymbol is not INamedTypeSymbol contract)
            return null;

        var compilation = attributed.SemanticModel.Compilation;
        var values = Values.GetValue(compilation, static compilation => new ValuesOf(ContractValues.Create(compilation))).Values;
        if (values is null || !values.IsContract(contract))
            return null;

        var (model, _) = ContractModelBuilder.Build(contract, values, cancellation);
        return new ContractReading(ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)), model);
    }

    private static EquatableArray<string> Clashing(ImmutableArray<string> keys)
    {
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        var clashing = new SortedSet<string>(System.StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!seen.Add(key))
                clashing.Add(key);
        }

        return clashing.ToImmutableArray();
    }

    // A class to hold what may be null: a compilation that does not reference the core has no values.
    private sealed class ValuesOf(ContractValues? values)
    {
        public ContractValues? Values { get; } = values;
    }
}

/// <summary>
/// What the generator keeps of one contract: the key its native name is compared by, and its model, or none when the
/// builder found a problem. It compares by value.
/// </summary>
internal sealed record ContractReading(string NameKey, ContractModel? Model);
