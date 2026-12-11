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
            var checkedImports = false;
            foreach (var name in next.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (model.GetAliasInfo(name, cancellationToken)?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is UsingDirectiveSyntax alias)
                    pending.Push(alias.NamespaceOrType);
                else if (!checkedImports && name.Parent is not AliasQualifiedNameSyntax && !(name.Parent is QualifiedNameSyntax path && path.Right == name))
                {
                    // An import which supplies nothing today may acquire a nested type before compilation.
                    // All names within this type syntax share its using scopes.
                    checkedImports = true;
                    foreach (var scope in model.GetImportScopes(name.SpanStart, cancellationToken))
                    {
                        foreach (var import in scope.Imports)
                        {
                            if (import.NamespaceOrType is INamedTypeSymbol &&
                                import.DeclaringSyntaxReference?.GetSyntax(cancellationToken) is UsingDirectiveSyntax directive)
                                pending.Push(directive.NamespaceOrType);
                        }
                    }
                }
                yield return (name, model);
            }
        }
    }
}
