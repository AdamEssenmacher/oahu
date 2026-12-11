using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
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
        if (_calledRecords.Count == 0)
            return;

        var compilation = _values.Compilation;
        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var scope = compilation.GetCompilationNamespace(_contract.ContainingNamespace)!;
        var helper = Enumerable.Range(0, int.MaxValue).Select(i => "OahuCalls" + i.ToString(CultureInfo.InvariantCulture))
            .First(name => !scope.GetMembers(name).Any());
        var records = _calledRecords.ToLookup(entry => entry.Owner, SymbolEqualityComparer.Default);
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

        // Each file-local helper has its own field codecs. A referenced record's calls are bound with the project's
        // references alone, which an edit to the project's source leaves as they are, so the bind costs the same however
        // large the project is. A record the project declares is bound with the project's source, in one fork of the
        // compilation, as is every call where the project's source could change how a referenced record's call binds.
        var alone = sites.Where(site => !_values.Compiles(site.Record)).Select(site => site.Tree).ToArray();
        var bound = new Dictionary<SyntaxTree, Compilation>();
        if (alone.Length > 0 && ReferencesAlone(compilation, alone, _cancellationToken) is { } references)
        {
            foreach (var tree in alone)
                bound[tree] = references;
        }

        var forked = sites.Select(site => site.Tree).Where(tree => !bound.ContainsKey(tree)).ToArray();
        if (forked.Length > 0)
        {
            var fork = compilation.AddSyntaxTrees(forked);
            foreach (var tree in forked)
                bound[tree] = fork;
        }

        var byRules = _unfound.Count;
        foreach (var site in sites)
        {
            if (AlreadyReported(site.Record, byRules))
                continue;

            // An error is the call's where it lies in the name of the type the call constructs, any part of it, as a
            // containing type's CS0619 on the qualifier, or on the whole creation, as a constructor's CS0619; nothing in
            // the arguments is.
            var semantic = bound[site.Tree].GetSemanticModel(site.Tree);
            var errors = semantic.GetDiagnostics(cancellationToken: _cancellationToken)
                .Where(error => error.Severity == DiagnosticSeverity.Error)
                .Where(error => site.Tree.GetRoot(_cancellationToken).FindNode(error.Location.SourceSpan, getInnermostNodeForTie: true)
                    .FirstAncestorOrSelf<ObjectCreationExpressionSyntax>() is { } creation &&
                    (creation.Type.Span.Contains(error.Location.SourceSpan) || creation.Span == error.Location.SourceSpan) &&
                    creation.Type.ToString() == site.Name)
                // In the order of the generated file, and at one place by the compiler's words: the first is the one a
                // cause that several errors share is reported with, whatever order the compiler gives them in.
                .OrderBy(error => error.Location.SourceSpan.Start)
                .ThenBy(error => error.GetMessage(CultureInfo.InvariantCulture), StringComparer.Ordinal)
                .ToArray();
            if (errors.Length == 0 && !_values.FromProject(site.Record))
                continue;

            // A project's compilation can lend the call its own symbols, and the call then shows no error for a
            // signature that failed to bind in the project. So the signature is read in the declaring project, in
            // either representation, and is the project's cause, ahead of the call's errors: one among them that says a
            // name could not be found has the project's key, and is then not reported again. Any other error is the
            // call's own cause, in the compiler's words: no rule here says which declaration the compiler needed.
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

    // A call's error is reported unless something already reports the record's cause, and then neither the call's
    // errors nor a project's signature it reads, a lost type included, are: they are that cause seen again, and an error
    // the call still gives once it is fixed is reported then. A rule of the builder reports it with a problem, or a type
    // it cannot find (the first byRules of _unfound), on the record or any of its members, constructors or parameters:
    // every rule of the declaration has run when calls are bound, and either refuses the exporter (BuildWithTypes gives
    // no model beside one). So a linked module's lost parameter type is reported once, not again as the call's CS0012.
    // A compiler error in the record's own declaration is not taken as reporting the call's error: it need not be the
    // call's cause, and an exporter written without the call's error would not compile.
    private bool AlreadyReported(INamedTypeSymbol record, int byRules) =>
        _problems.Any(problem => Is(problem.Symbol as INamedTypeSymbol ?? problem.Symbol.ContainingType, record)) ||
        _unfound.Take(byRules).Any(unfound => Is(unfound.Where as INamedTypeSymbol ?? unfound.Where.ContainingType, record));

    // Whether the call that builds the record can meet an [Obsolete] the rules do not read: on the record, a type that
    // contains it, or the constructor that takes its fields. The attribute only says to bind the call; whether it is an
    // error there, CS0619, the compiler says, as for any other error of the call.
    private static bool Obsolete(INamedTypeSymbol record, ImmutableArray<IParameterSymbol> positional) =>
        new ISymbol[] { record }.Concat(record.InstanceConstructors.Where(constructor => MatchesFieldParameters(constructor, positional)))
            .Concat(Containing(record)).Any(symbol => symbol.GetAttributes()
                .Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute"));

    private static IEnumerable<INamedTypeSymbol> Containing(INamedTypeSymbol type)
    {
        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
            yield return outer;
    }

    // The compilation of the project's references, options, language version and assembly name, with the files given
    // and no source of the project's. A call that names only referenced types, each as global:: or an extern alias names
    // it, binds there as in the project: the names the generated file uses bind to the same types with fewer candidates,
    // and what a call reads without naming it, a parameter's type or an argument's interface, a referenced assembly names
    // by its assembly. The project's source can still change that in two ways, and then there is none: a reference
    // refers to an assembly of the project's own name, whose types the project's source declares; and the project's
    // source can give its assembly a public key, by an attribute, which InternalsVisibleTo reads.
    private static Compilation? ReferencesAlone(Compilation compilation, SyntaxTree[] trees, CancellationToken cancellationToken)
    {
        if (compilation is not CSharpCompilation { Options: var options } ||
            compilation.References.Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>()
                .SelectMany(assembly => assembly.Modules).SelectMany(module => module.ReferencedAssemblies)
                .Any(identity => AssemblyIdentityComparer.SimpleNameComparer.Equals(identity.Name, compilation.AssemblyName)))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        var references = CSharpCompilation.Create(compilation.AssemblyName, trees, compilation.References, options);
        return references.Assembly.Identity.PublicKey.SequenceEqual(compilation.Assembly.Identity.PublicKey) ? references : null;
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
