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

/// <summary>Compares field codecs and row identity in the exporter's signature with the built contract.</summary>
internal static class ExporterSignature
{
    internal const string Signature = "OahuSignature";
    internal const string Aliases = "OahuGlobalAliases";
    internal const string InputFiles = "OahuInputFiles";

    // Both hosts see the compiler's path map. Keep the compact identity in generated metadata, never the path.
    internal static string FileId(Compilation compilation, SyntaxTree tree)
    {
        var path = compilation.Options.SourceReferenceResolver?.NormalizePath(tree.FilePath, baseFilePath: null) ?? tree.FilePath;
        return ContractSignature.HashText(ContractSignature.Hash(path));
    }

    internal static bool HasFields(ContractModel model) =>
        model.Types.Any(type => !type.Fields.IsEmpty || type.Cases.Any(each => !each.Fields.IsEmpty));

    internal static IEnumerable<ModelProblem> Changed(
        INamedTypeSymbol exporter, INamedTypeSymbol contract, ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        Compilation compilation, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        if (Constant(Signature) is not { } text || text == model.Signature || ContractSignature.Parse(text).Model is not { } read)
            yield break;

        var visible = new HashSet<string>((Constant(Aliases) ?? "").Split(' '), StringComparer.Ordinal);
        var inputs = Inputs(exporter);
        var (withoutAliases, alias) = WithoutUnseenAliases(compilation, visible, inputs, options, cancellationToken);
        var previousValues = withoutAliases == compilation ? values : ContractValues.Create(withoutAliases);
        if (previousValues is null ||
            withoutAliases.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } previousContract)
            yield break;

        (Compilation Compilation, ContractValues? Values)? generatorInputs = null;
        var built = model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var before = read.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var uses = types.ToDictionary(use => use.Type.Name, StringComparer.Ordinal);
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
                var (inputsOnly, inputsOnlyValues) = GeneratorInputs();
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

            if (withoutAliases == compilation)
                continue;

            foreach (var problem in Fields(use.Type, use.Use, original.Fields, type.Fields))
                yield return problem;

            if (type.Cases.IsEmpty)
                continue;

            var cases = original.Cases.ToDictionary(each => each.Name, StringComparer.Ordinal);
            var symbols = ContractValues.UnionCases(use.Type).ToDictionary(each => each.Name, StringComparer.Ordinal);
            foreach (var each in type.Cases)
            {
                if (cases.TryGetValue(each.Name, out var oldCase))
                {
                    foreach (var problem in Fields(symbols[each.Name], use.Use, oldCase.Fields, each.Fields))
                        yield return problem;
                }
            }
        }

        string? Constant(string name) => ExporterSignature.Constant(exporter, name);

        IEnumerable<ModelProblem> Fields(INamedTypeSymbol holder, ISymbol use, EquatableArray<FieldModel> oldFields, EquatableArray<FieldModel> fields)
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

                // Removing using directives keeps each record declaration and its parameter order. If the parameter
                // still binds to the same type, an edit or a change inside that type owns the signature difference.
                var parameter = parameters[i];
                if (SameBinding(rebound[i].Type, parameter.Type) ||
                    Difference(old.Type, before, field.Type, built, cancellationToken) is not { } difference)
                    continue;

                // Two distinct C# types can have the same wire definition. Confirm the aliases change this field's
                // encoding even with any pending editor edits applied on both sides.
                var unaliased = ContractModelBuilder.FieldCodec(previousContract, rebound[i], previousValues, cancellationToken)
                    ?? CodecInGeneratorInputs(parameter);
                if (unaliased is null || Difference(unaliased.Value.Type, unaliased.Value.Definitions, field.Type, built, cancellationToken) is null)
                    continue;

                yield return new ModelProblem(ContractRules.UnseenParts, parameter,
                    $"The exporter uses {difference.Old} for {holder.ToDisplayString()}.{field.Name}, but the built contract uses " +
                    $"{difference.New}. Regenerate the exporter after a source edit. If another generator supplies {alias}, " +
                    "use project source or post-initialization output so Oahu sees the same aliases.", [use]);
            }
        }

        // The generator's inputs and their values are built once for the contract, and only when a comparison needs them.
        (Compilation Compilation, ContractValues? Values) GeneratorInputs()
        {
            if (generatorInputs is { } cached)
                return cached;
            var inputsOnly = compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => !IsInput(compilation, tree, inputs, options)));
            generatorInputs = (inputsOnly, ContractValues.Create(inputsOnly));
            return generatorInputs.Value;
        }

        // Removing just an alias can leave two imported types ambiguous when an ordinary output also declares
        // a competing type. Recover the binding in the generator's inputs, keeping current edits to those files.
        (ValueTypeModel Type, Dictionary<string, NamedTypeModel> Definitions)? CodecInGeneratorInputs(IParameterSymbol parameter)
        {
            var (generatorInputs, inputValues) = GeneratorInputs();
            if (parameter.DeclaringSyntaxReferences.FirstOrDefault() is not { } declaration || !generatorInputs.ContainsSyntaxTree(declaration.SyntaxTree) ||
                generatorInputs.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } inputContract ||
                inputValues is null)
                return null;

            var semantic = generatorInputs.GetSemanticModel(declaration.SyntaxTree);
            return semantic.GetDeclaredSymbol(declaration.GetSyntax(cancellationToken), cancellationToken) is IParameterSymbol input
                ? ContractModelBuilder.FieldCodec(inputContract, input, inputValues, cancellationToken) : null;
        }
    }

    /// <summary>
    /// Whether a declaration of the type that the generator did not see, in neither project source nor its inputs, lists
    /// a base type that is IOahuKeyed or extends it: then that part, and not an interface or alias another generator
    /// supplies, is what made the type a row.
    /// </summary>
    internal static bool UnseenPartListsRow(
        INamedTypeSymbol exporter, INamedTypeSymbol type, INamedTypeSymbol keyed, Compilation compilation, AnalyzerConfigOptionsProvider options,
        CancellationToken cancellationToken)
    {
        var inputs = Inputs(exporter);
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            if (IsInput(compilation, reference.SyntaxTree, inputs, options) ||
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

    private static string? Constant(INamedTypeSymbol exporter, string name) =>
        exporter.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;

    private static HashSet<string> Inputs(INamedTypeSymbol exporter) =>
        new((Constant(exporter, InputFiles) ?? "").Split(' '), StringComparer.Ordinal);

    private static bool IsInput(Compilation compilation, SyntaxTree tree, HashSet<string> inputs, AnalyzerConfigOptionsProvider options) =>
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
}
