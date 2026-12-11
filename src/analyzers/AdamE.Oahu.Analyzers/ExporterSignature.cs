using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

/// <summary>Compares the wire types of streams, parameters and fields in the exporter's signature with their types in the built contract.</summary>
internal sealed class ExporterSignature(Compilation compilation, AnalyzerConfigOptionsProvider options)
{
    // An analyzer pass can see exporters generated before different edits. Reuse a compilation only when the
    // exporter recorded the same inputs.
    private readonly Dictionary<string, (Compilation Compilation, ContractValues? Values)> _generatorInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _inputFiles = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string> _inputMetadata = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _inputClashes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Contract, string Inputs), (ContractModel? Model, ImmutableArray<ContractModelBuilder.TypeUse> Types)> _inputModels = [];

    internal const string Signature = "OahuSignature";
    internal const string TokenOnlyMethods = "OahuTokenOnlyMethods";

    internal static string Recorded(INamedTypeSymbol exporter, string name) =>
        exporter.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string ?? "";

    // An edit can preserve the wire signature but change the generated C# (for instance by adding a
    // screen token). Compare the exporter that today's inputs would produce before reporting a mismatch: the same
    // text, for a contract whose names clash with no other contract's there.
    internal bool IsCurrentExporter(INamedTypeSymbol contract, INamedTypeSymbol exporter,
        string signature, string inputs, CancellationToken cancellationToken)
    {
        var (previous, _) = InputsFor(inputs);
        if (ExporterMatch.WrittenTree(exporter) is not { } tree || InputModel(contract, inputs, cancellationToken) is not { } model ||
            model.Signature != signature)
            return false;

        if (!_inputMetadata.TryGetValue(inputs, out var files))
        {
            files = ExporterGenerator.InputFiles(ExporterGenerator.InputPaths(previous, options, cancellationToken), cancellationToken);
            _inputMetadata.Add(inputs, files);
        }
        var expected = ExporterEmitter.Emit(ExporterGenerator.WithInputs(model, files));
        // The generator compares the contracts it reads, and writes none whose names clash with another's.
        return expected == tree.GetText(cancellationToken).ToString() && !ClashesInInputs(contract, inputs, cancellationToken);
    }

    // The contract's model as Oahu's generator reads it from its inputs as they are now: what it would write the exporter
    // from. Read once for each contract and snapshot.
    internal ContractModel? InputModel(INamedTypeSymbol contract, string inputs, CancellationToken cancellationToken) =>
        InputView(contract, inputs, cancellationToken).Model;

    // The model with the types it read, each as a symbol of the compilation of the generator's inputs.
    internal (ContractModel? Model, ImmutableArray<ContractModelBuilder.TypeUse> Types) InputView(
        INamedTypeSymbol contract, string inputs, CancellationToken cancellationToken)
    {
        var key = (ExporterGenerator.MetadataName(contract), inputs);
        if (!_inputModels.TryGetValue(key, out var view))
        {
            var (previous, values) = InputsFor(inputs);
            if (values is not null && previous.Assembly.GetTypeByMetadataName(key.Item1) is { } inputContract && values.IsContract(inputContract))
            {
                var read = ContractModelBuilder.BuildWithTypes(inputContract, values, cancellationToken);
                view = (read.Model, read.Types);
            }
            else
            {
                view = (null, []);
            }
            _inputModels.Add(key, view);
        }
        return view;
    }

    // Whether the contract's names clash with another contract's in the compilation of the generator's inputs, so that
    // the generator, which compares the contracts it reads, writes no exporter for it. Read once for each snapshot.
    internal bool ClashesInInputs(INamedTypeSymbol contract, string inputs, CancellationToken cancellationToken)
    {
        if (!_inputClashes.TryGetValue(inputs, out var clashing))
        {
            clashing = new HashSet<string>(StringComparer.Ordinal);
            if (InputsFor(inputs).Values is { } values)
            {
                var read = values.Contracts(cancellationToken)
                    .Select(each => (each, ContractModelBuilder.BuildWithTypes(each, values, cancellationToken).Types))
                    .ToList();
                foreach (var (each, _) in ContractModelBuilder.NativeNameClashes(read))
                    clashing.Add(ExporterGenerator.MetadataName(each));
            }
            _inputClashes.Add(inputs, clashing);
        }
        return clashing.Contains(ExporterGenerator.MetadataName(contract));
    }

    // The type the declaration of a stream, parameter or field had in the generator's inputs, with their compilation,
    // or null when they do not have its declaration.
    internal (ITypeSymbol Type, Compilation Inputs)? TypeInInputs(ISymbol symbol, string inputs, CancellationToken cancellationToken)
    {
        var (previous, _) = InputsFor(inputs);
        if (symbol.DeclaringSyntaxReferences.FirstOrDefault() is not { } declaration || !previous.ContainsSyntaxTree(declaration.SyntaxTree))
            return null;
        return previous.GetSemanticModel(declaration.SyntaxTree).GetDeclaredSymbol(declaration.GetSyntax(cancellationToken), cancellationToken) switch
        {
            IParameterSymbol parameter => (parameter.Type, previous),
            IPropertySymbol property => (property.Type, previous),
            IFieldSymbol field => (field.Type, previous),
            _ => null,
        };
    }

    internal (Compilation Compilation, ContractValues? Values) InputsFor(string inputs)
    {
        if (!_generatorInputs.TryGetValue(inputs, out var comparison))
        {
            // The generator's input, which never has the exporters it writes.
            var previous = GeneratorInputs.Current(compilation, options, InputFiles(inputs));
            comparison = (previous, ContractValues.Create(previous, exportersWritten: false));
            _generatorInputs.Add(inputs, comparison);
        }
        return comparison;
    }

    internal HashSet<string> InputFiles(string snapshot)
    {
        if (!_inputFiles.TryGetValue(snapshot, out var files))
        {
            files = GeneratorInputs.Parse(snapshot);
            _inputFiles.Add(snapshot, files);
        }
        return files;
    }

    internal static HashSet<string> RecordedSet(string text) => new(text.Split(' '), StringComparer.Ordinal);
}
