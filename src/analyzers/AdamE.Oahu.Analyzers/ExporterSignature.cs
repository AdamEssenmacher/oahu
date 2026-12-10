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

/// <summary>Compares stream, method argument and positional field codecs, and row identity in the exporter's signature with the built contract.</summary>
internal sealed class ExporterSignature(Compilation compilation, AnalyzerConfigOptionsProvider options)
{
    // An analyzer pass can see exporters generated before different edits. Reuse a compilation only when the
    // exporter recorded the same inputs (and, when removing aliases, the same visible alias names).
    private readonly Dictionary<(string Aliases, string Inputs), (Compilation Compilation, string Aliases, ContractValues? Values)> _withoutAliases = [];
    private readonly Dictionary<string, (Compilation Compilation, ContractValues? Values)> _generatorInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _inputFiles = new(StringComparer.Ordinal);

    internal const string Signature = "OahuSignature";
    internal const string Aliases = "OahuGlobalAliases";
    internal const string TokenOnlyMethods = "OahuTokenOnlyMethods";

    internal static bool NeedsSignature(ContractModel model) =>
        !model.Streams.IsEmpty || model.Members.Any(member => member.Value is not null || member.TakesToken);

    internal static string Recorded(INamedTypeSymbol exporter, string name) =>
        exporter.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string ?? "";

    // The named definition quoted by a codec diagnostic can be several fields below its contract member.
    internal readonly record struct Change(ModelProblem Problem, string? Definition = null);

    internal IEnumerable<Change> Changed(
        INamedTypeSymbol exporter, INamedTypeSymbol contract, ContractModel model, ContractModel read, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        string inputs, bool sameSignature, CancellationToken cancellationToken)
    {
        var codecs = exporter.GetTypeMembers(ValueCode.Codecs).FirstOrDefault();
        var conversions = WriterConversions.Find(compilation, codecs, types, values, cancellationToken);
        if (sameSignature && conversions.Count == 0)
            yield break;

        var (withoutAliases, alias, unaliasedValues) = Comparison(Recorded(exporter, Aliases), inputs, cancellationToken);
        var previousValues = withoutAliases == compilation ? values : unaliasedValues;
        if (previousValues is null || withoutAliases.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } previousContract)
            yield break;

        var built = model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var before = read.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var uses = types.ToDictionary(use => use.Type.Name, StringComparer.Ordinal);
        if (withoutAliases != compilation)
        {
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

            // The wire signature alone cannot distinguish a token-only method from a parameterless one.
            var tokenOnly = RecordedSet(Recorded(exporter, TokenOnlyMethods));
            var oldMethods = read.Members.Where(member => member.Value is not null || tokenOnly.Contains(member.Name))
                .ToDictionary(member => member.Name, StringComparer.Ordinal);
            foreach (var member in model.Members)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (member.Kind != MemberKind.Method || !oldMethods.TryGetValue(member.Name, out var old))
                    continue;

                // A token becoming a wire value (or the reverse) leaves exactly one parameter. Adding a
                // separate value beside a token in the editor is a source edit.
                var name = (member.Value ?? old.Value)?.Name;
                if (name is null || (old.Value is null && member.TakesToken) || (old.Value is { } prior && prior.Name != name))
                    continue;

                IParameterSymbol? Parameter(INamedTypeSymbol owner) => owner.GetMembers(member.Name).OfType<IMethodSymbol>()
                    .SelectMany(method => method.Parameters).FirstOrDefault(parameter => parameter.Name == name);
                if (Parameter(contract) is { } parameter && Parameter(previousContract) is { } previous &&
                    ChangedValue(parameter, previous, old.Value?.Type, member.Value?.Type, $"{contract.ToDisplayString()}.{member.Name} parameter {name}", contract) is { } problem)
                    yield return problem;
            }
        }

        foreach (var type in model.Types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var use = uses[type.Name];
            if (!values.Declares(use.Type) || !before.TryGetValue(type.Name, out var original) || original.Kind != type.Kind)
                continue;

            if (original.IsKeyed != type.IsKeyed)
            {
                // Project files known to MSBuild or present at generation keep their current edits here.
                // A newly added, unmarked project file is indistinguishable from ordinary generator output.
                var (inputsOnly, inputsOnlyValues) = InputsFor(inputs);
                if (inputsOnly.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(use.Type)) is { } inputType &&
                    inputsOnlyValues?.Keyed is { } keyed &&
                    inputType.AllInterfaces.Contains(keyed, SymbolEqualityComparer.Default) == original.IsKeyed)
                {
                    var row = type.IsKeyed ? "keyed" : "unkeyed";
                    var previous = original.IsKeyed ? "keyed" : "unkeyed";
                    yield return new Change(new ModelProblem(ContractRules.UnseenParts, use.Type,
                        $"The exporter treats {use.Type.ToDisplayString()} as {previous}, but the built contract treats it as {row}. " +
                        "Regenerate the exporter after a source edit. If another generator supplies the interface or alias that changes its row identity, use project source or post-initialization output.", [use.Use]));
                }
            }

            if (withoutAliases == compilation)
                continue;

            foreach (var problem in Fields(use.Type, use.Use, original.Fields, type.Fields, use.Type))
                yield return problem;

            if (type.Cases.IsEmpty)
                continue;

            var cases = original.Cases.ToDictionary(each => each.Name, StringComparer.Ordinal);
            var symbols = ContractValues.UnionCases(use.Type).ToDictionary(each => each.Name, StringComparer.Ordinal);
            foreach (var each in type.Cases)
            {
                if (cases.TryGetValue(each.Name, out var oldCase))
                {
                    foreach (var problem in Fields(symbols[each.Name], use.Use, oldCase.Fields, each.Fields, use.Type))
                        yield return problem;
                }
            }
        }

        IEnumerable<Change> Fields(INamedTypeSymbol holder, ISymbol use, EquatableArray<FieldModel> oldFields, EquatableArray<FieldModel> fields, INamedTypeSymbol writerType)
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

        Change? ChangedValue(ISymbol current, ISymbol previous, ValueTypeModel? old, ValueTypeModel? now, string name, ISymbol use, INamedTypeSymbol? writerType = null)
        {
            if (ContractModelBuilder.ContractValueType(current) is not { } currentType ||
                ContractModelBuilder.ContractValueType(previous) is not { } previousType ||
                SameBinding(previousType, currentType))
                return null;

            if (sameSignature || Difference(old, before, now, built, cancellationToken) is not { } difference)
            {
                if (writerType is null || old != now || now?.Name is null || !conversions.TryGetValue(now.Name, out var target) ||
                    !SymbolEqualityComparer.Default.Equals(writerType, WriterConversions.WriterTarget(codecs, writerType.Name)))
                    return null;

                // Ordinary output can hide the original type even after its alias is removed.
                if (!SameBinding(WriterConversions.Underlying(previousType), target))
                {
                    var (generatorInputs, _) = InputsFor(inputs);
                    if (Rebind(generatorInputs, current) is not IParameterSymbol input || !SameBinding(WriterConversions.Underlying(input.Type), target))
                        return null;
                }

                return new Change(new ModelProblem(ContractRules.ConvertedField, current,
                    $"The writer for {name} converts {currentType.ToDisplayString()} to {target.ToDisplayString()} using a user-defined conversion. " +
                    $"The wire definitions match, but the conversion can change the value. If another generator supplies {alias}, " +
                    "use project source or post-initialization output so Oahu sees the same aliases.", [use]));
            }

            // Use current edits to the generator's inputs. Removing only the alias can leave an ordinary
            // generated part on the original record, giving it the same fields or row identity as the new one.
            // A declaration unavailable in those inputs can still be compared with just the alias removed.
            var unaliased = CodecInGeneratorInputs(current)
                ?? ContractModelBuilder.ValueCodec(previousContract, previous, previousValues, cancellationToken);
            if (unaliased is null || (unaliased.Value.Type is null) != (old is null) ||
                Difference(unaliased.Value.Type, unaliased.Value.Definitions, now, built, cancellationToken) is null)
                return null;

            return new Change(new ModelProblem(ContractRules.UnseenParts, current,
                $"The exporter uses {difference.Old} for {name}, but the built contract uses " +
                $"{difference.New}. Regenerate the exporter after a source edit. If another generator supplies {alias}, " +
                "use project source or post-initialization output so Oahu sees the same aliases.", [use]), difference.Definition);
        }

        // Removing just an alias can leave two imported types ambiguous when an ordinary output also declares
        // a competing type. Recover the binding in the generator's inputs, keeping current edits to those files.
        (ValueTypeModel? Type, Dictionary<string, NamedTypeModel> Definitions)? CodecInGeneratorInputs(ISymbol parameter)
        {
            var (generatorInputs, inputValues) = InputsFor(inputs);
            if (inputValues is null || generatorInputs.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } inputContract ||
                Rebind(generatorInputs, parameter) is not { } input)
                return null;

            return ContractModelBuilder.ValueCodec(inputContract, input, inputValues, cancellationToken);
        }

        ISymbol? Rebind(Compilation generatorInputs, ISymbol symbol) =>
            symbol.DeclaringSyntaxReferences.FirstOrDefault() is { } declaration && generatorInputs.ContainsSyntaxTree(declaration.SyntaxTree)
                ? generatorInputs.GetSemanticModel(declaration.SyntaxTree).GetDeclaredSymbol(declaration.GetSyntax(cancellationToken), cancellationToken) : null;
    }

    /// <summary>
    /// Whether a declaration of the type that the generator did not see, in neither project source nor its inputs, lists
    /// a base type that is IOahuKeyed or extends it: then that part, and not an interface or alias another generator
    /// supplies, is what made the type a row.
    /// </summary>
    internal bool UnseenPartListsRow(INamedTypeSymbol exporter, INamedTypeSymbol type, INamedTypeSymbol keyed, CancellationToken cancellationToken)
    {
        var inputs = InputFiles(GeneratorInputs.Read(exporter));
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (GeneratorInputs.IsInput(compilation, reference.SyntaxTree, inputs, options) ||
                reference.GetSyntax(cancellationToken) is not TypeDeclarationSyntax { BaseList: { } bases })
                continue;

            var semantic = compilation.GetSemanticModel(reference.SyntaxTree);
            foreach (var each in bases.Types)
            {
                if (semantic.GetTypeInfo(each.Type, cancellationToken).Type is INamedTypeSymbol named &&
                    (SymbolEqualityComparer.Default.Equals(named, keyed) || named.AllInterfaces.Contains(keyed, SymbolEqualityComparer.Default)))
                    return true;
            }
        }
        return false;
    }

    internal bool IsInput(SyntaxTree tree, HashSet<string> inputs) => GeneratorInputs.IsInput(compilation, tree, inputs, options);

    // Only file-scope directives can be global. Keep the rest of each generated file, including its declarations
    // and preprocessing directives. Compile items marked false are still inputs that the generator sees.
    private (Compilation Compilation, string Aliases) WithoutUnseenAliases(
        HashSet<string> visible, HashSet<string> inputs, CancellationToken cancellationToken)
    {
        var result = compilation;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = tree.GetCompilationUnitRoot(cancellationToken);
            var unseen = root.Usings.Where(directive => directive.GlobalKeyword.RawKind != 0 &&
                directive.Alias is { } alias && !visible.Contains(alias.Name.Identifier.ValueText)).ToArray();
            if (unseen.Length == 0 || GeneratorInputs.IsInput(compilation, tree, inputs, options))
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
    private static (string Old, string New, string? Definition)? Difference(ValueTypeModel? old, Dictionary<string, NamedTypeModel> before,
        ValueTypeModel? now, Dictionary<string, NamedTypeModel> built, CancellationToken cancellationToken)
    {
        const string token = "the screen's cancellation token";
        if (old is null)
            return now is null ? null : (token, ContractSignature.Type(now), null);
        if (now is null)
            return (ContractSignature.Type(old), token, null);
        if (old != now)
            return (ContractSignature.Type(old), ContractSignature.Type(now), null);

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
                return (previous, current, name);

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
            var (previous, removed) = WithoutUnseenAliases(RecordedSet(aliases), InputFiles(inputs), cancellationToken);
            comparison = (previous, removed, previous == compilation ? null : ContractValues.Create(previous));
            _withoutAliases.Add(key, comparison);
        }
        return comparison;
    }

    internal (Compilation Compilation, ContractValues? Values) InputsFor(string inputs)
    {
        if (!_generatorInputs.TryGetValue(inputs, out var comparison))
        {
            var previous = GeneratorInputs.Current(compilation, options, InputFiles(inputs));
            comparison = (previous, ContractValues.Create(previous));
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
