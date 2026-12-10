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

/// <summary>Compares the wire types of fields in the exporter's signature with their types in the built contract.</summary>
internal static class FieldCodecs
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

    internal sealed record FieldChange(IParameterSymbol Field, ModelProblem Problem, ITypeSymbol? BaseChangedType = null);

    internal static IEnumerable<FieldChange> Changed(
        INamedTypeSymbol exporter, INamedTypeSymbol contract, ContractModel model, ContractModel read, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        Compilation compilation, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        var visible = new HashSet<string>((Constant(Aliases) ?? "").Split(' '), StringComparer.Ordinal);
        var inputs = InputsOf(exporter);
        var (withoutAliases, alias) = HasFields(read) ? WithoutUnseenAliases(compilation, visible, inputs, options, cancellationToken) : (compilation, "");
        var bases = GeneratedBases.Read(compilation, Constant(ExporterEmitter.ClassesWithoutBase), options, inputs, cancellationToken);
        if (withoutAliases == compilation && bases.IsEmpty)
            yield break;

        Compilation? generatorInputs = null;
        var built = model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var before = read.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var uses = types.ToDictionary(use => use.Type.Name, StringComparer.Ordinal);
        if (!bases.IsEmpty)
        {
            foreach (var change in Compare(bases.WithoutAll(), checkBases: true))
                yield return change;
        }
        if (withoutAliases != compilation)
        {
            foreach (var change in Compare(withoutAliases, checkBases: false))
                yield return change;
        }

        string? Constant(string name) => exporter.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;

        IEnumerable<FieldChange> Compare(Compilation previous, bool checkBases)
        {
            if (ContractValues.Create(previous) is not { } previousValues ||
                previous.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } previousContract)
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
                    if (former is not null && CompareParameter(parameter, former, oldValue.Type, value.Type, parameter, method.Name) is { } change)
                        yield return change;
                }
            }

            foreach (var type in model.Types)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var use = uses[type.Name];
                if (!values.Declares(use.Type) || !before.TryGetValue(type.Name, out var original) || original.Kind != type.Kind)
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

            IEnumerable<FieldChange> Fields(INamedTypeSymbol holder, ISymbol use, EquatableArray<FieldModel> oldFields, EquatableArray<FieldModel> fields)
            {
                if (oldFields.IsEmpty || fields.IsEmpty ||
                    previous.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(holder)) is not { } previousHolder)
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

                    if (CompareParameter(parameters[i], rebound[i], old.Type, field.Type, use, holder.ToDisplayString()) is { } change)
                        yield return change;
                }
            }

            FieldChange? CompareParameter(IParameterSymbol parameter, IParameterSymbol former, ValueTypeModel oldType, ValueTypeModel now,
                ISymbol use, string owner)
            {
                if (SameBinding(former.Type, parameter.Type) || Difference(oldType, before, now, built, cancellationToken) is not { } difference)
                    return null;

                // Check the codec after removing the declarations as well. An unrelated pending edit
                // can change the saved signature while the two bindings here still encode the same value.
                var previousCodec = ContractModelBuilder.FieldCodec(previousContract, former, previousValues, cancellationToken);
                if (previousCodec is null && !checkBases)
                    previousCodec = CodecInGeneratorInputs(parameter);
                if (previousCodec is null || Difference(previousCodec.Value.Type, previousCodec.Value.Definitions, now, built, cancellationToken) is null)
                    return null;

                if (checkBases)
                {
                    var responsible = bases.ResponsibleFor(former);
                    var declarations = string.Join(", ", responsible.Select(type => $"{type.Name} : {type.BaseType!.Name}"));
                    var message = $"The exporter of {model.NativeName} was written for {former.Type.ToDisplayString()} at {owner}.{parameter.Name}, " +
                        $"but the built contract uses {parameter.Type.ToDisplayString()}. The wire definition at this use differs from the exporter's. " +
                        $"Declare the base {(responsible.Count == 1 ? "class" : "classes")} ({declarations}) in source or post-initialization output so Oahu sees the same field type.";
                    ITypeSymbol named = parameter.Type;
                    while (named is INamedTypeSymbol { TypeArguments.Length: 1 } wrapper)
                        named = wrapper.TypeArguments[0];
                    return new FieldChange(parameter, new ModelProblem(ContractRules.UnseenParts, responsible[0], message, [use]), named);
                }

                return new FieldChange(parameter, new ModelProblem(ContractRules.UnseenParts, parameter,
                    $"The exporter uses {difference.Old} for {owner}.{parameter.Name}, but the built contract uses " +
                    $"{difference.New}. Regenerate the exporter after a source edit. If another generator supplies {alias}, " +
                    "use project source or post-initialization output so Oahu sees the same aliases.", [use]));
            }
        }

        // Removing just an alias can leave two imported types ambiguous when an ordinary output also declares
        // a competing type. Recover the binding in the generator's inputs, keeping current edits to those files.
        (ValueTypeModel Type, Dictionary<string, NamedTypeModel> Definitions)? CodecInGeneratorInputs(IParameterSymbol parameter)
        {
            generatorInputs ??= compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => !IsInput(compilation, tree, inputs, options)));
            if (parameter.DeclaringSyntaxReferences.FirstOrDefault() is not { } declaration || !generatorInputs.ContainsSyntaxTree(declaration.SyntaxTree) ||
                generatorInputs.Assembly.GetTypeByMetadataName(ExporterGenerator.MetadataName(contract)) is not { } inputContract ||
                ContractValues.Create(generatorInputs) is not { } inputValues)
                return null;

            var semantic = generatorInputs.GetSemanticModel(declaration.SyntaxTree);
            return semantic.GetDeclaredSymbol(declaration.GetSyntax(cancellationToken), cancellationToken) is IParameterSymbol input
                ? ContractModelBuilder.FieldCodec(inputContract, input, inputValues, cancellationToken) : null;
        }
    }

    internal static IParameterSymbol? PreviousParameter(INamedTypeSymbol holder, IParameterSymbol parameter, ContractValues values, CancellationToken cancellationToken)
    {
        if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
            return holder.GetMembers(method.Name).OfType<IMethodSymbol>().FirstOrDefault(each => each.MethodKind == MethodKind.Ordinary)?.Parameters.FirstOrDefault();
        return values.PositionalParameters(holder, cancellationToken).FirstOrDefault(field => field.Name == parameter.Name);
    }

    internal static HashSet<string> InputsOf(INamedTypeSymbol exporter) =>
        exporter.GetMembers(InputFiles).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue is string files
            ? new HashSet<string>(files.Split(' '), StringComparer.Ordinal) : [];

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
