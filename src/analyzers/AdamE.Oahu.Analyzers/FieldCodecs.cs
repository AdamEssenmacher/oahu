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

/// <summary>Compares the exporter's stream, method argument and positional field codecs with the built contract.</summary>
internal sealed class FieldCodecs(Compilation compilation, AnalyzerConfigOptionsProvider options)
{
    // An analyzer pass can see exporters generated before different edits. Reuse a compilation only when the
    // exporter recorded the same inputs (and, when removing aliases, the same visible alias names).
    private readonly Dictionary<(string Aliases, string Inputs), (Compilation Compilation, string Aliases, ContractValues? Values)> _withoutAliases = [];
    private readonly Dictionary<string, (Compilation Compilation, ContractValues? Values)> _generatorInputs = new(StringComparer.Ordinal);

    internal const string Signature = "OahuSignature";
    internal const string Aliases = "OahuGlobalAliases";
    internal const string InputFiles = "OahuInputFiles";

    // Both hosts see the compiler's path map. Keep the compact identity in generated metadata, never the path.
    private static string FileId(Compilation compilation, SyntaxTree tree) => FileId(InputPath(compilation, tree));

    internal static string InputPath(Compilation compilation, SyntaxTree tree) =>
        compilation.Options.SourceReferenceResolver?.NormalizePath(tree.FilePath, baseFilePath: null) ?? tree.FilePath;

    internal static string FileId(string path) => ContractSignature.HashText(ContractSignature.Hash(path));

    internal static bool HasValues(ContractModel model) =>
        !model.Streams.IsEmpty || model.Members.Any(member => member.Value is not null);

    internal IEnumerable<ModelProblem> Changed(
        INamedTypeSymbol exporter, INamedTypeSymbol contract, ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        CancellationToken cancellationToken)
    {
        if (Constant(Signature) is not { } text)
            yield break;

        var codecs = exporter.GetTypeMembers(ValueCode.Codecs).FirstOrDefault();
        var conversions = WriterConversions.Find(compilation, codecs, types, values, cancellationToken);
        var sameSignature = text == model.Signature;
        if (sameSignature && conversions.Count == 0)
            yield break;

        // With equal signatures the current model already holds every recorded wire definition.
        var read = sameSignature ? model : ContractSignature.Parse(text).Model;
        if (read is null)
            yield break;

        var inputs = Constant(InputFiles) ?? "";
        var (withoutAliases, alias, previousValues) = Comparison(Constant(Aliases) ?? "", inputs, cancellationToken);
        if (previousValues is null || withoutAliases.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } previousContract)
            yield break;

        var built = model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var before = read.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var uses = types.ToDictionary(use => use.Type.Name, StringComparer.Ordinal);
        var oldStreams = read.Streams.ToDictionary(stream => stream.Name, StringComparer.Ordinal);
        foreach (var stream in model.Streams)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (oldStreams.TryGetValue(stream.Name, out var old) && old.Kind == stream.Kind &&
                contract.GetMembers(stream.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } property &&
                previousContract.GetMembers(stream.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } previous &&
                ChangedValue(property, previous, old.Type, stream.Type, property.ToDisplayString(), contract) is { } problem)
                yield return problem;
        }

        var oldMethods = read.Members.Where(member => member.Value is not null).ToDictionary(member => member.Name, StringComparer.Ordinal);
        foreach (var member in model.Members)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member.Value is not { } value || !oldMethods.TryGetValue(member.Name, out var old) || old.Value!.Name != value.Name)
                continue;

            IParameterSymbol? Parameter(INamedTypeSymbol owner) => owner.GetMembers(member.Name).OfType<IMethodSymbol>()
                .SelectMany(method => method.Parameters).FirstOrDefault(parameter => parameter.Name == value.Name);
            if (Parameter(contract) is { } parameter && Parameter(previousContract) is { } previous &&
                ChangedValue(parameter, previous, old.Value.Type, value.Type, $"{contract.ToDisplayString()}.{member.Name} parameter {value.Name}", contract) is { } problem)
                yield return problem;
        }

        foreach (var type in model.Types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var use = uses[type.Name];
            if (!values.Declares(use.Type) || !before.TryGetValue(type.Name, out var original) || original.Kind != type.Kind)
                continue;

            foreach (var problem in Fields(use.Type, use.Use, original.Fields, type.Fields, type.Name))
                yield return problem;

            if (type.Cases.IsEmpty)
                continue;

            var cases = original.Cases.ToDictionary(each => each.Name, StringComparer.Ordinal);
            var symbols = ContractValues.UnionCases(use.Type).ToDictionary(each => each.Name, StringComparer.Ordinal);
            foreach (var each in type.Cases)
            {
                if (cases.TryGetValue(each.Name, out var oldCase))
                {
                    foreach (var problem in Fields(symbols[each.Name], use.Use, oldCase.Fields, each.Fields, type.Name))
                        yield return problem;
                }
            }
        }

        string? Constant(string name) => exporter.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;

        IEnumerable<ModelProblem> Fields(INamedTypeSymbol holder, ISymbol use, EquatableArray<FieldModel> oldFields, EquatableArray<FieldModel> fields, string writerType)
        {
            if (oldFields.IsEmpty || fields.IsEmpty ||
                withoutAliases.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(holder)) is not { } previousHolder)
                yield break;

            var previous = oldFields.ToDictionary(field => field.Name, StringComparer.Ordinal);
            var parameters = values.PositionalParameters(holder, cancellationToken);
            var rebound = previousValues.PositionalParameters(previousHolder, cancellationToken);
            for (var i = 0; i < fields.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var field = fields[i];
                if (!previous.TryGetValue(field.Name, out var old) || i >= rebound.Length || rebound[i].Name != field.Name)
                    continue;

                if (ChangedValue(parameters[i], rebound[i], old.Type, field.Type, $"{holder.ToDisplayString()}.{field.Name}", use, writerType) is { } problem)
                    yield return problem;
            }
        }

        ModelProblem? ChangedValue(ISymbol current, ISymbol previous, ValueTypeModel old, ValueTypeModel now, string name, ISymbol use, string? writerType = null)
        {
            if (ContractModelBuilder.ContractValueType(current) is not { } currentType ||
                ContractModelBuilder.ContractValueType(previous) is not { } previousType ||
                SameBinding(previousType, currentType))
                return null;

            if (sameSignature || Difference(old, before, now, built, cancellationToken) is not { } difference)
            {
                if (writerType is null || old != now || now.Name is null || !conversions.TryGetValue(now.Name, out var target) ||
                    codecs!.GetMembers("Write" + writerType).Length == 0)
                    return null;

                // Ordinary output can hide the original type even after its alias is removed.
                if (!SameBinding(WriterConversions.Underlying(previousType), target))
                {
                    var (generatorInputs, _) = GeneratorInputs(inputs);
                    if (Rebind(generatorInputs, current) is not IParameterSymbol input || !SameBinding(WriterConversions.Underlying(input.Type), target))
                        return null;
                }

                return new ModelProblem(ContractRules.ConvertedField, current,
                    $"The writer for {name} converts {currentType.ToDisplayString()} to {target.ToDisplayString()} using a user-defined conversion. " +
                    $"The wire definitions match, but the conversion can change the value. If another generator supplies {alias}, " +
                    "use project source or post-initialization output so Oahu sees the same aliases.", [use]);
            }

            // Apply current editor edits on both sides so a previously generated signature alone cannot cause an error.
            var unaliased = ContractModelBuilder.ValueCodec(previousContract, previous, previousValues, cancellationToken)
                ?? CodecInGeneratorInputs(current);
            if (unaliased is null || Difference(unaliased.Value.Type, unaliased.Value.Definitions, now, built, cancellationToken) is null)
                return null;

            return new ModelProblem(ContractRules.UnseenParts, current,
                $"The exporter uses {difference.Old} for {name}, but the built contract uses " +
                $"{difference.New}. Regenerate the exporter after a source edit. If another generator supplies {alias}, " +
                "use project source or post-initialization output so Oahu sees the same aliases.", [use]);
        }

        // Removing just an alias can leave two imported types ambiguous when an ordinary output also declares
        // a competing type. Recover the binding in the generator's inputs, keeping current edits to those files.
        (ValueTypeModel Type, Dictionary<string, NamedTypeModel> Definitions)? CodecInGeneratorInputs(ISymbol parameter)
        {
            var (generatorInputs, inputValues) = GeneratorInputs(inputs);
            if (inputValues is null || generatorInputs.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } inputContract ||
                Rebind(generatorInputs, parameter) is not { } input)
                return null;

            return ContractModelBuilder.ValueCodec(inputContract, input, inputValues, cancellationToken);
        }

        ISymbol? Rebind(Compilation generatorInputs, ISymbol symbol) =>
            symbol.DeclaringSyntaxReferences.FirstOrDefault() is { } declaration && generatorInputs.ContainsSyntaxTree(declaration.SyntaxTree)
                ? generatorInputs.GetSemanticModel(declaration.SyntaxTree).GetDeclaredSymbol(declaration.GetSyntax(cancellationToken), cancellationToken) : null;
    }

    internal static bool IsInput(Compilation compilation, SyntaxTree tree, HashSet<string> inputs, AnalyzerConfigOptionsProvider options) =>
        options.GetOptions(tree).TryGetValue("build_metadata.Compile.OahuProjectSource", out _) || inputs.Contains(FileId(compilation, tree));

    // Only file-scope directives can be global. Keep the rest of each generated file, including its declarations
    // and preprocessing directives. Compile items marked false are still inputs that the generator sees.
    private static (Compilation Compilation, string Aliases) WithoutUnseenAliases(
        Compilation compilation, HashSet<string> visible, HashSet<string> inputs, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        var result = compilation;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = tree.GetCompilationUnitRoot(cancellationToken);
            var unseen = root.Usings.Where(directive => directive.GlobalKeyword.RawKind != 0 &&
                directive.Alias is { } alias && !visible.Contains(alias.Name.Identifier.ValueText)).ToArray();
            if (unseen.Length == 0 || IsInput(compilation, tree, inputs, options))
                continue;

            foreach (var directive in unseen)
                names.Add(directive.Alias!.Name.Identifier.ValueText);
            result = result.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(root.RemoveNodes(unseen, SyntaxRemoveOptions.KeepDirectives)!, tree.Options));
        }
        return (result, names.Count switch
        {
            0 => "",
            1 => $"the global using alias {names.Min}",
            _ => $"any of these global using aliases ({string.Join(", ", names)})"
        });
    }

    // Source symbols belong to different compilations. Compare each named definition by its metadata name and
    // assembly, including the arguments of OahuList and Nullable. Only annotated references are nullable on the wire.
    private static bool SameBinding(ITypeSymbol left, ITypeSymbol right)
    {
        if (left is not INamedTypeSymbol a || right is not INamedTypeSymbol b ||
            (a.NullableAnnotation == NullableAnnotation.Annotated) != (b.NullableAnnotation == NullableAnnotation.Annotated) ||
            !Equals(a.ContainingAssembly?.Identity, b.ContainingAssembly?.Identity) ||
            ExporterGenerator.MetadataName(a) != ExporterGenerator.MetadataName(b) || a.TypeArguments.Length != b.TypeArguments.Length)
            return false;

        for (var i = 0; i < a.TypeArguments.Length; i++)
        {
            if (!SameBinding(a.TypeArguments[i], b.TypeArguments[i]))
                return false;
        }
        return true;
    }

    // A named field keeps its wire name when an alias selects another record of the same name. Compare every
    // definition its codec reaches, visiting recursive types once. The first difference gives the diagnostic its text.
    private static (string Old, string New)? Difference(ValueTypeModel old, Dictionary<string, NamedTypeModel> before,
        ValueTypeModel now, Dictionary<string, NamedTypeModel> built, CancellationToken cancellationToken)
    {
        if (old != now)
            return (ContractSignature.Type(old), ContractSignature.Type(now));

        var pending = new Stack<ValueTypeModel>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(now);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = pending.Pop();
            while (value.Item is { } item)
                value = item;
            if (value.Name is not { } name || !visited.Add(name))
                continue;

            var type = built[name];
            var previous = ContractSignature.Line(before[name]);
            var current = ContractSignature.Line(type);
            if (previous != current)
                return (previous, current);

            foreach (var field in type.Fields.Concat(type.Cases.SelectMany(each => each.Fields)))
                pending.Push(field.Type);
        }
        return null;
    }

    private (Compilation Compilation, string Aliases, ContractValues? Values) Comparison(string aliases, string inputs, CancellationToken cancellationToken)
    {
        var key = (aliases, inputs);
        if (!_withoutAliases.TryGetValue(key, out var comparison))
        {
            var (previous, removed) = WithoutUnseenAliases(compilation, RecordedSet(aliases), RecordedSet(inputs), options, cancellationToken);
            comparison = (previous, removed, previous == compilation ? null : ContractValues.Create(previous));
            _withoutAliases.Add(key, comparison);
        }
        return comparison;
    }

    private (Compilation Compilation, ContractValues? Values) GeneratorInputs(string inputs)
    {
        if (!_generatorInputs.TryGetValue(inputs, out var comparison))
        {
            var files = RecordedSet(inputs);
            var previous = compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => !IsInput(compilation, tree, files, options)));
            comparison = (previous, ContractValues.Create(previous));
            _generatorInputs.Add(inputs, comparison);
        }
        return comparison;
    }

    private static HashSet<string> RecordedSet(string text) => new(text.Split(' '), StringComparer.Ordinal);
}
