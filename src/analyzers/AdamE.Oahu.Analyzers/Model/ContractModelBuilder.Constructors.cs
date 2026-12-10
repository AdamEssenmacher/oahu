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
            .First(name => !scope.GetMembers(name).Any() && !model.ExternAliases.Contains("@" + name));
        var records = _referencedRecords.ToLookup(entry => entry.Owner, SymbolEqualityComparer.Default);
        var sites = new List<ConstructorSite>();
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
                    "CS0012" or "CS0246" or "CS0570" or "CS0648" or "CS7069" or "CS7079")
                .Where(error => site.Tree.GetRoot(_cancellationToken).FindNode(error.Location.SourceSpan)
                    .FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } creation &&
                    creation.Type.Span == error.Location.SourceSpan && creation.Type.ToString() == site.Name)
                .ToArray();
            if (errors.Length == 0 && !_values.FromProject(site.Record))
                continue;

            var signatures = SignatureCauses(site).ToArray();
            var candidates = errors.Length == 0 ? signatures : signatures.Concat(InterfaceCauses(site)).ToArray();
            foreach (var error in errors)
            {
                // Roslyn exposes the missing assembly identity for CS0012. Where several symbols remain, compare the
                // diagnostic Roslyn formats for each symbol. The resulting cause keeps the declaration and definition.
                var assemblies = bound.GetUnreferencedAssemblyIdentities(error);
                var matches = candidates.Where(cause => Matches(error, assemblies, cause.Type)).ToArray();
                // A short compiler name can describe two distinct definitions in the same assembly. In that
                // case retain the one compiler error, without assigning it to either declaration by guesswork.
                var cause = matches.Length > 0 && matches.All(match => Definition(match.Type) == Definition(matches[0].Type))
                    ? matches[0]
                    : new Unfound(site.Record, site.Record, site.Record, Reader: site.Reader);
                _unfound.Add(cause with { Call = error });
            }

            // A CompilationReference can reuse its original symbols. Roslyn then need not repeat a declaration error
            // at the call. Keep the evidence from the declaring project's candidate signature in either representation.
            if (_values.FromProject(site.Record))
                _unfound.AddRange(signatures.Where(cause => OriginalType(cause) is IErrorTypeSymbol));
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
                var source = ExporterEmitter.ConstructorReader(model, helper, target, fieldTypes);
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
            // Normal-form arity governs declaration errors. Optional trailing arguments may be omitted, and
            // __arglist takes a slot absent from Parameters. The compiler checks expanded-form conversions itself.
            var parameters = constructor.Parameters;
            var readsSignature = constructor.IsVararg ? arity == parameters.Length + 1 :
                arity <= parameters.Length && parameters.Skip(arity).All(p => p.IsOptional);
            if (!readsSignature || !_values.IsAccessibleToGeneratedCode(constructor, _contract))
                continue;
            foreach (var input in parameters)
                foreach (var (type, path) in UnfoundParts(input.Type))
                    yield return new Unfound(type, site.Record, input, path, Reader: site.Reader);
        }
    }

    private IEnumerable<Unfound> InterfaceCauses(ConstructorSite site)
    {
        foreach (var field in site.Parameters)
        {
            var type = field.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0] : field.Type;
            foreach (var writer in type.AllInterfaces.Cast<ITypeSymbol>().Prepend(type))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                for (var i = 0; i < writer.Interfaces.Length; i++)
                    if (writer.Interfaces[i] is IErrorTypeSymbol missing)
                        yield return new Unfound(missing, site.Record, writer, InterfaceIndex: i, Reader: site.Reader);
            }
        }
    }

    private static bool Matches(Diagnostic error, ImmutableArray<AssemblyIdentity> assemblies, ITypeSymbol type)
    {
        var identity = type.ContainingAssembly?.Identity;
        if (!assemblies.IsEmpty && (identity is null || !assemblies.Contains(identity)))
            return false;
        var shortName = type.OriginalDefinition.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
        object?[]? arguments = error.Id switch
        {
            "CS0012" when identity is not null => [shortName, identity.ToString()],
            "CS7069" when identity is not null => [shortName, identity.Name],
            "CS0246" => [shortName],
            _ => null,
        };
        return arguments is not null && error.GetMessage(CultureInfo.InvariantCulture) ==
            Diagnostic.Create(error.Descriptor, Location.None, arguments).GetMessage(CultureInfo.InvariantCulture);
    }
}
