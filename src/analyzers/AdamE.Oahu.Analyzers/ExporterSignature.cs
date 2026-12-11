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
    // exporter recorded the same inputs (and, when removing aliases, the same visible alias names).
    private readonly Dictionary<(string Aliases, string Inputs), (Compilation Compilation, string Aliases, ContractValues? Values)> _withoutAliases = [];
    private readonly Dictionary<string, (Compilation Compilation, ContractValues? Values)> _generatorInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Compilation Compilation, ContractValues? Values)> _withoutBindings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _inputFiles = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (string Aliases, string Files)> _inputMetadata = new(StringComparer.Ordinal);

    internal const string Signature = "OahuSignature";
    internal const string Aliases = "OahuGlobalAliases";
    internal const string TokenOnlyMethods = "OahuTokenOnlyMethods";

    internal static string Recorded(INamedTypeSymbol exporter, string name) =>
        exporter.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string ?? "";

    internal sealed record CodecChange(ISymbol Use, ISymbol Declaration, string Message, string WireUse, string? Holder,
        ValueTypeModel? Before, ValueTypeModel? After, Dictionary<string, NamedTypeModel>? SelectedInInputs, string? Definition = null, string Rule = ContractRules.UnseenParts);

    internal IEnumerable<CodecChange> Changed(
        INamedTypeSymbol exporter, INamedTypeSymbol contract, ContractModel model, ContractModel read, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        string inputs, bool sameSignature, CancellationToken cancellationToken, WireComparison comparison)
    {
        var codecs = exporter.GetTypeMembers(ValueCode.Codecs).FirstOrDefault();
        var conversions = WriterConversions.Find(compilation, codecs, types, cancellationToken);
        if (sameSignature && conversions.Count == 0)
            yield break;

        var (withoutAliases, alias, aliasValues) = Comparison(Recorded(exporter, Aliases), inputs, cancellationToken);
        var bases = sameSignature ? null : GeneratedBases.Read(compilation, Recorded(exporter, ExporterEmitter.ClassesWithoutBase), this, InputFiles(inputs), cancellationToken);
        if (aliasValues is null && bases is not { IsEmpty: false })
            yield break;

        var built = model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var before = read.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var uses = types.ToDictionary(use => use.Type.Name, StringComparer.Ordinal);
        var selectedCodecs = new Dictionary<string, Dictionary<string, NamedTypeModel>>(StringComparer.Ordinal);
        if (bases is { IsEmpty: false })
        {
            var withoutBases = bases.WithoutAll();
            foreach (var change in Compare(withoutBases, ContractValues.Create(withoutBases), checkBases: true))
                yield return change;
        }
        if (withoutAliases != compilation)
        {
            foreach (var change in Compare(withoutAliases, aliasValues, checkBases: false))
                yield return change;
        }

        IEnumerable<CodecChange> Compare(Compilation previousCompilation, ContractValues? previousValues, bool checkBases)
        {
            if (previousValues is null ||
                previousCompilation.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } previousContract)
                yield break;

            if (checkBases)
            {
                var methods = read.Members.ToDictionary(member => member.Name, StringComparer.Ordinal);
                foreach (var member in model.Members)
                {
                    if (member.Value is not { } value || !methods.TryGetValue(member.Name, out var old) || old.Value is not { } oldValue)
                        continue;
                    var method = contract.GetMembers(member.Name).OfType<IMethodSymbol>().Single(each => each.MethodKind == MethodKind.Ordinary);
                    var parameter = method.Parameters[0];
                    var former = PreviousParameter(previousContract, parameter, previousValues, cancellationToken);
                    if (former is not null && CompareValue(parameter, former, oldValue.Type, value.Type, $"{method.Name}.{parameter.Name}", method.Name, null) is { } change)
                        yield return change;
                }
            }
            else if (!sameSignature)
            {
                var oldStreams = read.Streams.ToDictionary(stream => stream.Name, StringComparer.Ordinal);
                foreach (var stream in model.Streams)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (oldStreams.TryGetValue(stream.Name, out var old) && old.Kind == stream.Kind &&
                        contract.GetMembers(stream.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } property &&
                        previousContract.GetMembers(stream.Name).OfType<IPropertySymbol>().FirstOrDefault() is { } previous &&
                        CompareValue(property, previous, old.Type, stream.Type, property.ToDisplayString(), stream.Name, null) is { } problem)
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
                        CompareValue(parameter, previous, old.Value?.Type, member.Value?.Type, $"{contract.ToDisplayString()}.{member.Name} parameter {name}", member.Name, null) is { } problem)
                        yield return problem;
                }
            }

            foreach (var type in model.Types)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var use = uses[type.Name];
                if (!values.Declares(use.Type) || !before.TryGetValue(type.Name, out var original) || original.Kind != type.Kind)
                    continue;

                foreach (var problem in Fields(use.Type, type.Name, type.Name, original.Fields, type.Fields))
                    yield return problem;

                if (type.Cases.IsEmpty)
                    continue;

                var cases = original.Cases.ToDictionary(each => each.Name, StringComparer.Ordinal);
                var symbols = ContractValues.UnionCases(use.Type).ToDictionary(each => each.Name, StringComparer.Ordinal);
                foreach (var each in type.Cases)
                {
                    if (cases.TryGetValue(each.Name, out var oldCase))
                    {
                        foreach (var problem in Fields(symbols[each.Name], type.Name, $"{type.Name}.{each.Name}", oldCase.Fields, each.Fields))
                            yield return problem;
                    }
                }
            }

            IEnumerable<CodecChange> Fields(INamedTypeSymbol holder, string rootType, string wireOwner, EquatableArray<FieldModel> oldFields, EquatableArray<FieldModel> fields)
            {
                if (oldFields.IsEmpty || fields.IsEmpty ||
                    previousCompilation.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(holder)) is not { } previousHolder)
                    yield break;

                var byName = oldFields.ToDictionary(field => field.Name, StringComparer.Ordinal);
                var parameters = values.PositionalParameters(holder, cancellationToken);
                var rebound = previousValues.PositionalParameters(previousHolder, cancellationToken);
                for (var i = 0; i < fields.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var field = fields[i];
                    if (!byName.TryGetValue(field.Name, out var old) || i >= rebound.Length || rebound[i].Name != field.Name)
                        continue;

                    if (CompareValue(parameters[i], rebound[i], old.Type, field.Type, $"{holder.ToDisplayString()}.{field.Name}", $"{wireOwner}.{field.Name}", rootType) is { } change)
                        yield return change;
                }
            }

            CodecChange? CompareValue(ISymbol current, ISymbol former, ValueTypeModel? old, ValueTypeModel? now,
                string location, string wireUse, string? rootType)
            {
                if (ContractModelBuilder.ContractValueType(current) is not { } currentType ||
                    ContractModelBuilder.ContractValueType(former) is not { } formerType ||
                    SameBinding(formerType, currentType))
                    return null;

                if (!checkBases && rootType is not null && old == now && now?.Name is { } fieldType &&
                    conversions.TryGetValue(fieldType, out var target) &&
                    SymbolEqualityComparer.Default.Equals(uses[rootType].Type, WriterConversions.WriterTarget(codecs, rootType)) &&
                    (sameSignature || Difference(old, before, now, built, cancellationToken) is null))
                {
                    if (!SameBinding(WriterConversions.Underlying(formerType), target))
                    {
                        var (generatorInputs, _) = InputsFor(inputs);
                        if (Rebind(generatorInputs, current) is not IParameterSymbol input || !SameBinding(WriterConversions.Underlying(input.Type), target))
                            return null;
                    }

                    return new CodecChange(current, current,
                        $"The writer for {location} converts {currentType.ToDisplayString()} to {target.ToDisplayString()} using a user-defined conversion. " +
                        $"The wire definitions match. The conversion can change the value or throw. If another generator supplies {alias}, " +
                        "use project source or post-initialization output so Oahu sees the same aliases.", wireUse, rootType, old, now, null, Rule: ContractRules.ConvertedField);
                }
                if (sameSignature)
                    return null;

                // Removing a base isolates its effect. For an alias, a second generated declaration can
                // also change the original codec, so prefer the inputs that the generator could see.
                var previousCodec = checkBases ? null : CodecInGeneratorInputs(current);
                previousCodec ??= ContractModelBuilder.ValueCodec(previousContract, former, previousValues, cancellationToken);
                if (previousCodec is not { } codec || (codec.Type is null) != (old is null) ||
                    Difference(codec.Type, codec.Definitions, now, built, cancellationToken) is null ||
                    Difference(old, before, now, built, cancellationToken, checkBases ? null : ExplainedByAlias) is not { } difference)
                    return null;

                if (checkBases)
                {
                    // Removing only the base can expose a generated alias the generator never saw.
                    // If today's inputs already match the built codec, regeneration will include the edit.
                    if (CodecInGeneratorInputs(current) is { } inputCodec &&
                        Difference(inputCodec.Type, inputCodec.Definitions, now, built, cancellationToken) is null)
                        return null;

                    var responsible = bases!.ResponsibleFor((IParameterSymbol)former);
                    var declarations = string.Join(", ", responsible.Select(type => $"{type.Name} : {type.BaseType!.Name}"));
                    var message = $"The exporter of {model.NativeName} was written for {formerType.ToDisplayString()} at {location}, " +
                        $"but the built contract uses {currentType.ToDisplayString()}. The wire definition at this use differs from the exporter's. " +
                        $"Declare the base {(responsible.Count == 1 ? "class" : "classes")} ({declarations}) in source or post-initialization output so Oahu sees the same field type.";
                    return new CodecChange(current, responsible[0], message, wireUse, rootType, old, now, SelectedInInputs());
                }

                return new CodecChange(current, current,
                    $"The exporter uses {difference.Old} for {location}, but the built contract uses " +
                    $"{difference.New}. Regenerate the exporter after a source edit. If another generator supplies {alias}, " +
                    "use project source or post-initialization output so Oahu sees the same aliases.", wireUse, rootType, old, now, SelectedInInputs(), difference.Definition);

                bool ExplainedByAlias(string name, string recordedLine, string builtLine)
                {
                    if (WireComparison.NamedItem(old) is not { } root || !codec.Definitions.TryGetValue(name, out var original))
                        return false;
                    var selected = SelectedInInputs();
                    var selectedMatches = WireComparison.ContainsLine(selected, name, builtLine);
                    // At the contract member the alias diagnostic itself describes this difference.
                    // On a field, leave a separate child change for the enclosing stream or method.
                    if (rootType is not null && !WireComparison.BindingCanExplain(selected, WireComparison.NamedItem(now), name, builtLine))
                        return false;
                    return (comparison.RestoredCodec(root) is { } restored && WireComparison.ContainsLine(restored, name, recordedLine)) ||
                        (selectedMatches && ContractSignature.Line(original) == recordedLine);
                }

                Dictionary<string, NamedTypeModel> SelectedInInputs() =>
                    WireComparison.NamedItem(now) is { } name ? SelectedCodecInInputs(name) : [];
            }
        }

        Dictionary<string, NamedTypeModel> SelectedCodecInInputs(string root)
        {
            if (!selectedCodecs.TryGetValue(root, out var codec))
            {
                var (generatorInputs, inputValues) = InputsFor(inputs);
                codec = inputValues is not null && ResolveType(contract, generatorInputs) is { } inputContract &&
                    ResolveType(uses[root].Type, generatorInputs) is { } selected
                    ? ContractModelBuilder.SelectedDefinitions(inputContract, selected, inputValues, cancellationToken) : [];
                selectedCodecs.Add(root, codec);
            }
            return codec;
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

    internal static IParameterSymbol? PreviousParameter(INamedTypeSymbol holder, IParameterSymbol parameter, ContractValues values, CancellationToken cancellationToken)
    {
        if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
            return holder.GetMembers(method.Name).OfType<IMethodSymbol>().FirstOrDefault(each => each.MethodKind == MethodKind.Ordinary)?.Parameters.FirstOrDefault();
        return values.PositionalParameters(holder, cancellationToken).FirstOrDefault(field => field.Name == parameter.Name);
    }

    internal IEnumerable<ModelProblem> ChangedRows(ContractModel model, ContractModel read,
        ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values, string inputs)
    {
        var before = read.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var uses = types.ToDictionary(use => use.Type.Name, StringComparer.Ordinal);
        foreach (var type in model.Types)
        {
            var use = uses[type.Name];
            if (before.TryGetValue(type.Name, out var original) && original.Kind == type.Kind && original.IsKeyed != type.IsKeyed && values.Declares(use.Type))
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
                    yield return new ModelProblem(ContractRules.UnseenParts, use.Type,
                        $"The exporter treats {use.Type.ToDisplayString()} as {previous}, but the built contract treats it as {row}. " +
                        "Regenerate the exporter after a source edit. If another generator supplies the interface or alias that changes its row identity, use project source or post-initialization output.", [use.Use]);
                }
            }
        }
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

    internal Dictionary<string, NamedTypeModel>? DefinitionsWithoutUnseenBindings(INamedTypeSymbol contract, INamedTypeSymbol selected,
        string inputs, CancellationToken cancellationToken)
    {
        if (!_withoutBindings.TryGetValue(inputs, out var comparison))
        {
            // Keep the generated replacement declaration so its fields still have a binding. Remove
            // late bases and aliases together because either one may supply the same child type.
            var files = InputFiles(inputs);
            var withoutBases = GeneratedBases.ReadAddedToInputs(compilation, this, files, cancellationToken).WithoutAll();
            var (previous, _) = WithoutUnseenAliases(withoutBases, [], files, cancellationToken);
            comparison = (previous, previous == compilation ? null : ContractValues.Create(previous));
            _withoutBindings.Add(inputs, comparison);
        }
        if (comparison.Compilation == compilation)
            return null;
        return comparison.Values is { } values && ResolveType(contract, comparison.Compilation) is { } previousContract &&
            ResolveType(selected, comparison.Compilation) is { } previousType
            ? ContractModelBuilder.SelectedDefinitions(previousContract, previousType, values, cancellationToken) : [];
    }

    // Only file-scope directives can be global. Keep the rest of each generated file, including its declarations
    // and preprocessing directives. Compile items marked false are still inputs that the generator sees.
    private (Compilation Compilation, string Aliases) WithoutUnseenAliases(
        Compilation source, HashSet<string> visible, HashSet<string> inputs, CancellationToken cancellationToken)
    {
        var result = source;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var tree in source.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = tree.GetCompilationUnitRoot(cancellationToken);
            var unseen = root.Usings.Where(directive => directive.GlobalKeyword.RawKind != 0 &&
                directive.Alias is { } alias && !visible.Contains(alias.Name.Identifier.ValueText)).ToArray();
            if (unseen.Length == 0 || GeneratorInputs.IsInput(source, tree, inputs, options))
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
    internal static bool SameBinding(ITypeSymbol left, ITypeSymbol right)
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
    // definition its codec reaches, visiting recursive types once. For an alias, keep looking
    // if another generated change explains the first differing line.
    private static (string Old, string New, string? Definition)? Difference(ValueTypeModel? old, Dictionary<string, NamedTypeModel> before,
        ValueTypeModel? now, Dictionary<string, NamedTypeModel> built, CancellationToken cancellationToken, Func<string, string, string, bool>? explains = null)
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
            if (before.TryGetValue(name, out var original))
            {
                var previous = ContractSignature.Line(original);
                var current = ContractSignature.Line(type);
                if (previous != current && (explains is null || explains(name, previous, current)))
                    return (previous, current, name);
            }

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
            var (previous, removed) = WithoutUnseenAliases(compilation, RecordedSet(aliases), InputFiles(inputs), cancellationToken);
            comparison = (previous, removed, previous == compilation ? null : ContractValues.Create(previous));
            _withoutAliases.Add(key, comparison);
        }
        return comparison;
    }

    // An edit can preserve the wire signature but change the generated C# (for instance by adding a
    // screen token). Compare the exporter that today's inputs would produce before reporting a mismatch.
    internal Dictionary<string, INamedTypeSymbol>? TypesOfCurrentExporter(INamedTypeSymbol contract, INamedTypeSymbol exporter,
        string signature, string inputs, CancellationToken cancellationToken)
    {
        var (previous, values) = InputsFor(inputs);
        if (values is null || exporter.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree is not { } tree ||
            previous.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } inputContract)
            return null;

        var input = ContractModelBuilder.BuildWithTypes(inputContract, values, recordCaseCandidates: true, cancellationToken);
        if (input.Model is not { } model || model.Signature != signature)
            return null;

        if (!_inputMetadata.TryGetValue(inputs, out var metadata))
        {
            var aliases = ExporterGenerator.FormatAliases(previous.SyntaxTrees.SelectMany(input =>
                ExporterGenerator.GlobalAliasesIn(input.GetCompilationUnitRoot(cancellationToken))));
            var paths = ExporterGenerator.InputPaths(previous, options, cancellationToken);
            metadata = (aliases, ExporterGenerator.InputFiles(paths, cancellationToken));
            _inputMetadata.Add(inputs, metadata);
        }
        var expected = ExporterEmitter.Emit(ExporterGenerator.WithInputs(model, metadata.Aliases, metadata.Files));
        if (expected != tree.GetText(cancellationToken).ToString())
            return null;

        // Read the original declaration in the final compilation even if the contract now uses
        // another type with the same name. A forwarded type belongs to its defining assembly.
        var types = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);
        foreach (var (original, _) in input.Types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ResolveType(original, compilation) is { } current)
                types.Add(original.Name, current);
        }
        return types;
    }

    private static INamedTypeSymbol? ResolveType(INamedTypeSymbol original, Compilation target) =>
        target.GetTypesByMetadataName(ExporterGenerator.MetadataName(original)).FirstOrDefault(type =>
            Equals(type.ContainingAssembly.Identity, original.ContainingAssembly.Identity) && type.ContainingModule.MetadataName == original.ContainingModule.MetadataName);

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
