using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using AdamE.Oahu.Analyzers.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers.Model;

internal sealed partial class ContractModelBuilder
{
    private sealed record ConstructorSite(INamedTypeSymbol Record, ImmutableArray<IParameterSymbol> Parameters,
        BoundValue Reader, string Name, SyntaxTree Tree);

    private void MeetDecodedConstructors(ContractModel model)
    {
        if (_referencedRecords.Count == 0)
            return;

        var compilation = _values.Compilation;
        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var scope = compilation.GetCompilationNamespace(_contract.ContainingNamespace)!;
        var helper = Enumerable.Range(0, int.MaxValue).Select(i => "OahuCalls" + i.ToString(CultureInfo.InvariantCulture))
            .First(name => !scope.GetMembers(name).Any());
        var records = _referencedRecords.ToLookup(entry => entry.Owner, SymbolEqualityComparer.Default);
        var sites = new List<ConstructorSite>();
        // The readers decide where to keep fields from the components of the whole contract's graph, found once when
        // the first of them keeps fields aside. A type's component is the same in the exporter's graph of the types it
        // reads, which holds everything they hold. These readers' owners are found through the bindings, from values
        // the model may have refused, so the whole contract, which holds each of them, is the graph here.
        var components = new Lazy<Dictionary<string, int>>(
            () => CodecUsage.Components(model.Types), System.Threading.LazyThreadSafetyMode.None);
        CodecUsage.Reached<INamedTypeSymbol>(_decoded,
            value => _bindings.TryGetValue(value, out var binding) ? binding.Type : null,
            symbol => _types[symbol]!, SymbolEqualityComparer.Default, AddReaders, _cancellationToken);
        if (sites.Count == 0)
            return;

        // Add every file in one fork of the consumer compilation. Each file-local helper has its own field codecs.
        var bound = compilation.AddSyntaxTrees(sites.Select(site => site.Tree));
        foreach (var site in sites)
        {
            var semantic = bound.GetSemanticModel(site.Tree);
            var errors = semantic.GetDiagnostics(cancellationToken: _cancellationToken)
                .Where(error => error.Severity == DiagnosticSeverity.Error && error.Id is
                    "CS0012" or "CS0246" or "CS0570" or "CS0648" or "CS0731" or "CS7068" or "CS7069" or "CS7079")
                .Where(error => site.Tree.GetRoot(_cancellationToken).FindNode(error.Location.SourceSpan)
                    .FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } creation &&
                    creation.Type.Span == error.Location.SourceSpan && creation.Type.ToString() == site.Name)
                .ToArray();
            if (errors.Length == 0 && !_values.FromProject(site.Record))
                continue;

            // A project's compilation can lend the call its own symbols, and the call then shows no error for a
            // signature that failed to bind in the project. So the signature is read in the declaring project, in
            // either representation, and is the project's cause, ahead of the call's errors: a CS0246 among them
            // has the project's key, and is then not reported again. Any other error is the call's own cause, in the
            // compiler's words: no rule here says which declaration the compiler needed.
            if (_values.FromProject(site.Record))
                _unfound.AddRange(SignatureCauses(site).Where(cause => OriginalType(cause) is IErrorTypeSymbol));
            foreach (var error in errors)
                _unfound.Add(new Unfound(site.Record, site.Record, site.Record, Reader: site.Reader, Call: error));
        }

        void AddReaders(INamedTypeSymbol owner, ValueTypeModel root)
        {
            if (!_bindings.TryGetValue(root, out var binding) || _types[owner] is not { } read)
                return;
            foreach (var (_, record, parameters) in records[owner])
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var target = read;
                var fields = read.Fields;
                var name = read.QualifiedName;
                if (read.Kind == NamedKind.Union)
                {
                    var item = read.Cases.FirstOrDefault(each => each.Name == record.Name);
                    if (item is null)
                        continue;
                    target = read with { Cases = ImmutableArray.Create(item) };
                    fields = item.Fields;
                    name = item.QualifiedName;
                }

                // Only this call depends on these field bindings. A collision elsewhere in the contract cannot
                // invalidate them. An omitted field would change the arity and check a different call.
                if (read.QualifiedName.Length == 0 || fields.Length != parameters.Length || FieldTypes(fields) is not { } fieldTypes)
                    continue;
                var source = ExporterEmitter.ConstructorReader(model, components, helper, target, fieldTypes);
                sites.Add(new(record, parameters, binding, name, CSharpSyntaxTree.ParseText(source, options, cancellationToken: _cancellationToken)));
            }
        }
    }

    private NamedTypeModel[]? FieldTypes(EquatableArray<FieldModel> fields)
    {
        var result = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (!_bindings.TryGetValue(field.Type, out var binding) || binding.Type is not { } named)
                continue;
            if (_types[named] is not { QualifiedName.Length: > 0 } type ||
                (result.TryGetValue(type.Name, out var previous) && previous.QualifiedName != type.QualifiedName))
                return null;
            result[type.Name] = type;
        }
        return [.. result.Values];
    }

    private IEnumerable<Unfound> SignatureCauses(ConstructorSite site)
    {
        var arity = site.Parameters.Length;
        foreach (var constructor in site.Record.InstanceConstructors)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!ReadsSignature(constructor, arity) || !_values.IsAccessibleToGeneratedCode(constructor, _contract))
                continue;
            foreach (var input in constructor.Parameters)
                foreach (var (type, path) in UnfoundParts(input.Type))
                    yield return new Unfound(type, site.Record, input, path, Reader: site.Reader);
        }
    }

    // Optional trailing arguments may be omitted. The required __arglist slot is absent from Parameters.
    private static bool ReadsSignature(IMethodSymbol constructor, int arity) =>
        constructor.IsVararg ? arity == constructor.Parameters.Length + 1 :
        arity <= constructor.Parameters.Length && constructor.Parameters.Skip(arity).All(p => p.IsOptional);
}
