using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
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

    internal static bool HasFields(ContractModel model) =>
        model.Types.Any(type => !type.Fields.IsEmpty || type.Cases.Any(each => !each.Fields.IsEmpty));

    internal static IEnumerable<ModelProblem> Changed(
        INamedTypeSymbol exporter, ContractModel model, ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values,
        Compilation compilation, AnalyzerConfigOptionsProvider options, CancellationToken cancellationToken)
    {
        if (Constant(Signature) is not { } text || text == model.Signature || ContractSignature.Parse(text).Model is not { } read)
            yield break;

        var visible = new HashSet<string>((Constant(Aliases) ?? "").Split(' '), StringComparer.Ordinal);
        var before = read.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var uses = types.ToDictionary(use => use.Type.Name, StringComparer.Ordinal);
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

        string? Constant(string name) => exporter.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.ConstantValue as string;

        IEnumerable<ModelProblem> Fields(INamedTypeSymbol holder, ISymbol use, EquatableArray<FieldModel> oldFields, EquatableArray<FieldModel> fields)
        {
            if (oldFields.IsEmpty || fields.IsEmpty || oldFields == fields)
                yield break;

            var previous = oldFields.ToDictionary(field => field.Name, StringComparer.Ordinal);
            var parameters = values.PositionalParameters(holder, cancellationToken);
            for (var i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                if (!previous.TryGetValue(field.Name, out var old) || old.Type == field.Type)
                    continue;

                var parameter = parameters[i];
                if (parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is not ParameterSyntax { Type: { } syntax })
                    continue;

                if (UnseenAlias(syntax) is { } alias)
                {
                    yield return new ModelProblem(ContractRules.UnseenParts, parameter,
                        $"The exporter uses {ContractSignature.Type(old.Type)} for {holder.ToDisplayString()}.{field.Name}, but the built contract uses " +
                        $"{ContractSignature.Type(field.Type)}. Declare the global using alias {alias} in source, or have its generator write it in " +
                        "post-initialization output so Oahu's generator sees it.", [use]);
                }
            }
        }

        // Follow a file's own aliases too: a field can name Measure, with "using Measure = Double" inside its namespace.
        // Compile items marked false are still generator inputs, even though diagnostics go elsewhere.
        string? UnseenAlias(TypeSyntax type)
        {
            var pending = new Stack<TypeSyntax>();
            var followed = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            pending.Push(type);
            while (pending.Count > 0)
            {
                var next = pending.Pop();
                var semantic = compilation.GetSemanticModel(next.SyntaxTree);
                foreach (var name in next.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                {
                    if (semantic.GetAliasInfo(name, cancellationToken) is not { } alias || !followed.Add(alias) ||
                        alias.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is not UsingDirectiveSyntax directive)
                    {
                        continue;
                    }

                    if (directive.GlobalKeyword.RawKind != 0 && !visible.Contains(alias.Name) &&
                        !options.GetOptions(directive.SyntaxTree).TryGetValue("build_metadata.Compile.OahuProjectSource", out _))
                    {
                        return alias.Name;
                    }

                    pending.Push(directive.NamespaceOrType);
                }
            }

            return null;
        }
    }
}
