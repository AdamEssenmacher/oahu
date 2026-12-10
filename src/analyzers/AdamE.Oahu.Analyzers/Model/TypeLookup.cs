using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers.Model;

// A field or base list and the using directives that supply its type names can be in different trees.
// Keep the semantic models for this lookup so each name is bound where it was written.
internal sealed class TypeLookup(Compilation compilation, CancellationToken cancellationToken)
{
    private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];

    internal SemanticModel Model(SyntaxTree tree)
    {
        if (!_models.TryGetValue(tree, out var model))
        {
#pragma warning disable RS1030 // The tree can belong to a field, a base declaration, or an alias in another file.
            model = compilation.GetSemanticModel(tree);
#pragma warning restore RS1030
            _models.Add(tree, model);
        }
        return model;
    }

    internal TypeSyntax? AliasTarget(SimpleNameSyntax name, SemanticModel model) =>
        model.GetAliasInfo(name, cancellationToken)?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
            is UsingDirectiveSyntax directive ? directive.NamespaceOrType : null;

    // Include names inside a list or nullable field, including when an alias stands for the whole field type.
    internal IEnumerable<(SimpleNameSyntax Name, SemanticModel Model)> Names(TypeSyntax type)
    {
        var pending = new Stack<TypeSyntax>();
        var seen = new HashSet<TypeSyntax>();
        pending.Push(type);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (!seen.Add(next))
                continue;
            var model = Model(next.SyntaxTree);
            foreach (var name in next.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (AliasTarget(name, model) is { } target)
                    pending.Push(target);
                yield return (name, model);
            }
        }
    }
}
