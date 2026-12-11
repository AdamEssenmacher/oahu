using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>
/// Generates a contract's exporter: for each <c>[OahuContract]</c> interface whose model builds, a sealed class named
/// after the contract's native name, which the app constructs from its view model.
/// </summary>
/// <remarks>
/// It reads a contract with the builder the analyzer uses, and writes code from the model alone. A contract with a
/// problem has no model, so it gets no exporter. The analyzer reports each problem where it is, and this generator
/// reports one error on the contract, <see cref="NoExporter"/>, which quotes them. Nothing of the compiler leaves a
/// step of the pipeline, only the model and that error's text, which compare by value.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class ExporterGenerator : IIncrementalGenerator
{
    /// <summary>The step that reads each contract: it runs again for every contract on every edit.</summary>
    internal const string ReadingsStep = "Readings";

    /// <summary>
    /// The step whose output is each contract with a name another contract's names clash with, and how many such
    /// problems it has.
    /// </summary>
    internal const string ClashingStep = "ClashingNames";

    /// <summary>The step whose output is the error for each contract with no exporter: none for one that has its own.</summary>
    internal const string RefusalsStep = "Refusals";

    /// <summary>The step whose output is each contract's model: equal models run nothing after it.</summary>
    internal const string ContractsStep = "Contracts";

    /// <summary>The sorted fingerprints of the unmarked input paths.</summary>
    internal const string InputFileHashesStep = "InputFileHashes";

    // The attribute that makes an interface a contract, as metadata names it.
    private const string Attribute = "AdamE.Oahu.OahuContractAttribute";

    // One set of the builder's well-known symbols for each compilation, as the analyzer has. It holds the compilation,
    // so it is used inside the reading only and is never a step's output; the table lets it go with its compilation.
    private static readonly ConditionalWeakTable<Compilation, ValuesOf> Values = new();

    private readonly Builder _build;
    private readonly Func<ContractModel, string> _emit;

    /// <summary>The generator, as the compiler makes it.</summary>
    public ExporterGenerator()
        : this(static (contract, values, cancellation) => ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, cancellation), ExporterEmitter.Emit)
    {
    }

    /// <summary>
    /// The generator with a builder and an emitter of the caller's, so that a test can make either fail as a defect
    /// in it would.
    /// </summary>
    internal ExporterGenerator(Builder build, Func<ContractModel, string> emit)
    {
        _build = build;
        _emit = emit;
    }

    /// <summary>
    /// Reads a contract's model, its problems, the types it uses and what it leaves to the compiler, as
    /// <see cref="ContractModelBuilder.BuildWithTypes"/> does.
    /// </summary>
    internal delegate (ContractModel? Model, ImmutableArray<ModelProblem> Problems, ImmutableArray<ContractModelBuilder.TypeUse> Types, ImmutableArray<ISymbol> Left, ImmutableArray<string> Unfound) Builder(
        INamedTypeSymbol contract, ContractValues values, CancellationToken cancellation);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var readings = context.SyntaxProvider.ForAttributeWithMetadataName(
                Attribute,
                static (node, _) => node is InterfaceDeclarationSyntax,
                (attributed, cancellation) => Read(attributed, cancellation))
            .WithTrackingName(ReadingsStep)
            .Where(static reading => reading is not null)
            .Select(static (reading, _) => reading!);

        // The contracts whose names clash with another contract's: every contract's native model is in one generated
        // module, with the types the contracts use, so a name there is one thing. The analyzer reports each such
        // problem, with or without a model, so a contract that has one gets no exporter.
        var clashing = readings.Select(static (reading, _) => new ModuleNames(reading.Name, reading.NameKey, reading.Types)).Collect()
            .Select(static (names, _) => Clashing(names))
            .WithTrackingName(ClashingStep);

        // A global alias already visible to this run cannot be an unseen alias, even if the editor later changes
        // a field to use it before running generators again. Alias names are identifiers, so spaces separate them.
        var globalAliases = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is CompilationUnitSyntax { Usings.Count: > 0 },
                static (syntax, _) => GlobalAliasesIn((CompilationUnitSyntax)syntax.Node).ToImmutableArray())
            .SelectMany(static (names, _) => names)
            .Collect()
            .Select(static (names, _) => FormatAliases(names));

        // Project the resolver separately so an edit can reuse the marker and path of each unchanged tree.
        // CSharpCompilation already owns this immutable array, including empty and post-initialization trees.
        var pathOptions = context.CompilationProvider.Select(static (compilation, _) => compilation.Options.SourceReferenceResolver)
            .Combine(context.AnalyzerConfigOptionsProvider);
        var inputPaths = context.CompilationProvider.SelectMany(static (compilation, _) => ((CSharpCompilation)compilation).SyntaxTrees)
            .Combine(pathOptions)
            .SelectMany(static (pair, cancellation) =>
            {
                var (tree, (resolver, options)) = pair;
                return options.GetOptions(tree).TryGetValue(GeneratorInputs.ProjectSource, out _)
                    ? ImmutableArray<string>.Empty : ImmutableArray.Create(GeneratorInputs.InputPath(resolver, tree));
            });
        var inputFiles = inputPaths.Collect().Select(static (paths, cancellation) => InputFiles(paths, cancellation))
            .WithTrackingName(InputFileHashesStep);

        ContractDiscovery.Register(context, readings.Select(static (reading, _) => reading.Name), inputFiles);

        var contracts = readings.Combine(clashing)
            .Where(static pair => pair.Left.Model is not null && Clash.Of(pair.Left.Name, pair.Right) == 0)
            .Select(static (pair, _) => pair.Left.Model!)
            .Combine(globalAliases.Combine(inputFiles))
            .Select(static (pair, _) => WithInputs(pair.Left, pair.Right.Left, pair.Right.Right))
            .WithTrackingName(ContractsStep);

        // A failure in writing one exporter is that contract's error, and the others are written.
        context.RegisterSourceOutput(contracts, (output, model) =>
        {
            try
            {
                output.AddSource(ExporterEmitter.HintName(model), _emit(model));
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                output.ReportDiagnostic(NoExporter.NotWritten(model, failure));
            }
        });

        // The error for each contract with no exporter, as text. A contract with its exporter gives none, so the
        // output below has nothing to run for it.
        var refusals = readings.Combine(clashing)
            .Select(static (pair, _) => NoExporter.For(pair.Left, pair.Right))
            .Where(static refusal => refusal is not null)
            .Select(static (refusal, _) => refusal!)
            .WithTrackingName(RefusalsStep);

        // This output writes no file. It is joined to the compilation, so it runs on every edit while a contract has
        // no exporter, and that is what lets it place the error in the contract's syntax tree, where a #pragma reaches
        // it. It takes the run's errors together, so that a clash of names, which asks for every contract of the
        // compilation, is asked for once in a run. With no error there is nothing to take, and it does not run. The
        // output that writes files is not joined to the compilation, and stays cached.
        var errors = refusals.Collect()
            .SelectMany(static (all, _) => all.IsEmpty ? ImmutableArray<ImmutableArray<Refusal>>.Empty : [all]);
        context.RegisterSourceOutput(errors.Combine(context.CompilationProvider), static (output, pair) =>
        {
            foreach (var error in NoExporter.Report(pair.Left, pair.Right, () => ValuesIn(pair.Right), output.CancellationToken))
                output.ReportDiagnostic(error);
        });
    }

    internal static EquatableArray<string> InputPaths(Compilation compilation, AnalyzerConfigOptionsProvider options, CancellationToken cancellation)
    {
        var paths = ImmutableArray.CreateBuilder<string>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!options.GetOptions(tree).TryGetValue(GeneratorInputs.ProjectSource, out _))
                paths.Add(GeneratorInputs.InputPath(compilation.Options.SourceReferenceResolver, tree));
        }
        return new EquatableArray<string>(paths.ToImmutable());
    }

    internal static string InputFiles(EquatableArray<string> paths, CancellationToken cancellation)
    {
        var files = new SortedSet<ulong>();
        foreach (var path in paths)
        {
            cancellation.ThrowIfCancellationRequested();
            files.Add(ContractSignature.Hash(path));
        }
        return GeneratorInputs.Encode(files);
    }

    internal static IEnumerable<string> GlobalAliasesIn(CompilationUnitSyntax root) =>
        root.Usings.Where(directive => directive.GlobalKeyword.RawKind != 0 && directive.Alias is not null)
            .Select(directive => directive.Alias!.Name.Identifier.ValueText);

    internal static string FormatAliases(IEnumerable<string> names) =>
        string.Join(" ", names.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal));

    // Every exporter records them, as the analyzer reads them to tell whether the generator's inputs as they are now write
    // it again: a contract with no value still names its interface and the types its methods return.
    internal static ContractModel WithInputs(ContractModel model, string aliases, string inputs) =>
        model with { GlobalAliases = aliases, InputFiles = inputs };

    // Reads one attributed interface. The result holds no symbol: the builder's problems, which do, stay here, and
    // only their text goes on. A failure in the reading is that contract's error, and the others are read.
    private ContractReading? Read(GeneratorAttributeSyntaxContext attributed, CancellationToken cancellation)
    {
        if (attributed.TargetSymbol is not INamedTypeSymbol contract || attributed.TargetNode is not InterfaceDeclarationSyntax declaration)
            return null;

        try
        {
            var compilation = attributed.SemanticModel.Compilation;
            var values = ValuesIn(compilation);
            if (values is null || !values.IsContract(contract) || !HasFirstAttribute(declaration, contract))
                return null;

            var (model, problems, types, left, unfound) = _build(contract, values, cancellation);
            return new ContractReading(
                MetadataName(contract),
                ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)),
                types.Select(static use => new UsedType(ContractNames.Key(use.Type.Name), Identity(use.Type))).ToImmutableArray(),
                model,
                model is null ? NoExporter.Read(contract, problems, !left.IsEmpty, unfound, compilation, cancellation) : null);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            return new ContractReading(
                MetadataName(contract),
                ContractNames.Key(ContractModelBuilder.NativeName(contract.Name)),
                default,
                null,
                NoExporter.Unread(contract, failure));
        }
    }

    /// <summary>
    /// Where the contract's first <c>[OahuContract]</c> attribute is written. The declaration that has it is the one
    /// the contract is read at, and the one the error for a contract with no exporter is on.
    /// </summary>
    internal static SyntaxReference? FirstAttribute(INamedTypeSymbol contract) =>
        contract.GetAttributes().FirstOrDefault(static candidate => candidate.AttributeClass?.ToDisplayString() == Attribute)
            ?.ApplicationSyntaxReference;

    // Whether the declaration is the one that has the contract's first attribute. An interface declared twice, or a
    // partial one with the attribute on two of its parts, is one contract with a compiler's error, and the compiler
    // gives each of those declarations to be read. It is read at one, so that it is not taken for two contracts
    // with one native name.
    private static bool HasFirstAttribute(InterfaceDeclarationSyntax declaration, INamedTypeSymbol contract) =>
        FirstAttribute(contract) is { } first && first.SyntaxTree == declaration.SyntaxTree &&
        declaration.AttributeLists.Any(list => list.Span.Contains(first.Span));

    /// <summary>
    /// The name a compilation finds a type by: its namespaces, the types it is nested in and itself, each as metadata
    /// names it. A compilation declares one type of such a name.
    /// </summary>
    internal static string MetadataName(INamedTypeSymbol type)
    {
        var name = new StringBuilder(type.MetadataName);
        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
            name.Insert(0, '+').Insert(0, outer.MetadataName);

        for (var space = type.ContainingNamespace; space is { IsGlobalNamespace: false }; space = space.ContainingNamespace)
            name.Insert(0, '.').Insert(0, space.MetadataName);

        return name.ToString();
    }

    // A type as text that is one text for one type, as the builder tells types apart: its full name, with its type
    // arguments, in its assembly. Two contracts that use one type have one identity for it, and two types of one name in
    // two namespaces, or of one full name in two assemblies, have two.
    private static string Identity(INamedTypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ", " + type.ContainingAssembly?.Identity.GetDisplayName();

    /// <summary>
    /// How many problems each contract has with the names of the others, as
    /// <see cref="ContractModelBuilder.NativeNameClashes"/> gives them, from the keys the names are compared by. A
    /// contract has one when another has its native name; and for each type it uses, one when another contract's
    /// native name is the type's name, and one when another contract uses another type of that name. A type with its
    /// own contract's native name is OAHU022 there, and that use is left out of both sides, as the builder leaves it
    /// out. Only the contracts that have one are given, each by its metadata name, in the order of the contracts.
    /// </summary>
    internal static EquatableArray<Clash> Clashing(ImmutableArray<ModuleNames> contracts)
    {
        // A name with no key is compared with none, as the builder compares none: no key of null is looked up.
        var natives = contracts.Select(static (contract, index) => (contract.NativeKey, index))
            .ToLookup(static native => native.NativeKey, static native => native.index, StringComparer.Ordinal);
        var named = contracts.SelectMany(static contract => Compared(contract))
            .ToLookup(static type => type.Key!, static type => type.Identity, StringComparer.Ordinal);

        var clashes = ImmutableArray.CreateBuilder<Clash>();
        for (var index = 0; index < contracts.Length; index++)
        {
            var contract = contracts[index];
            var count = contract.NativeKey is { } nativeKey && natives[nativeKey].Any(other => other != index) ? 1 : 0;
            var mine = new HashSet<string>(contract.Types.Select(static type => type.Identity), StringComparer.Ordinal);
            foreach (var type in Compared(contract))
            {
                if (natives[type.Key!].Any(other => other != index))
                    count++;

                if (named[type.Key!].Any(other => !mine.Contains(other)))
                    count++;
            }

            if (count > 0)
                clashes.Add(new Clash(contract.Name, count));
        }

        return clashes.ToImmutable();

        static IEnumerable<UsedType> Compared(ModuleNames contract) =>
            contract.Types.Where(type => type.Key is not null && !string.Equals(type.Key, contract.NativeKey, StringComparison.Ordinal));
    }

    // The compilation's values. A compilation that does not reference the core has none, and then nothing is read
    // in it, so nothing later in the pipeline asks.
    private static ContractValues? ValuesIn(Compilation compilation) =>
        Values.GetValue(compilation, static compilation => new ValuesOf(ContractValues.Create(compilation, exportersWritten: false))).Values;

    // A class to hold what may be null: a compilation that does not reference the core has no values.
    private sealed class ValuesOf(ContractValues? values)
    {
        public ContractValues? Values { get; } = values;
    }
}

/// <summary>
/// What the generator keeps of one contract: the name the compilation finds it by, the names it puts in the generated
/// module, and its model, or, when the builder found a problem, what the error for a contract with no exporter says of
/// it. It keeps no place, so its reading is the same after any edit that leaves the contract and the types it uses as
/// they were. It compares by value.
/// </summary>
/// <param name="Name">The contract's metadata name, with its namespaces and the types it is nested in.</param>
/// <param name="NameKey">The key its native name is compared by.</param>
/// <param name="Types">Each enum, record and union it uses, in the builder's order: none when the reading failed.</param>
/// <param name="Model">Its model, or null when it has a problem.</param>
/// <param name="Refused">What the error says of a contract with no model, or null when it has one.</param>
internal sealed record ContractReading(string Name, string? NameKey, EquatableArray<UsedType> Types, ContractModel? Model, Refused? Refused)
{
    private const string Global = "global::";

    /// <summary>The interface as the compiler's errors write it, such as <c>App.IScreen</c>.</summary>
    public string Contract => Model is null ? Refused!.Contract :
        Model.QualifiedName.StartsWith(Global, StringComparison.Ordinal) ? Model.QualifiedName.Substring(Global.Length) : Model.QualifiedName;

    /// <summary>The contract's native name.</summary>
    public string NativeName => Model?.NativeName ?? Refused!.NativeName;
}

/// <summary>A type a contract uses: the key its name is compared by, and what tells it from another type of that name.</summary>
internal readonly record struct UsedType(string? Key, string Identity);

/// <summary>What a contract puts in the generated module, by the keys its names are compared by.</summary>
/// <param name="Name">The contract's metadata name.</param>
/// <param name="NativeKey">The key of its native name.</param>
/// <param name="Types">The types it uses.</param>
internal sealed record ModuleNames(string Name, string? NativeKey, EquatableArray<UsedType> Types);

/// <summary>A contract whose names clash with another contract's, by its metadata name, and how many problems that is.</summary>
internal sealed record Clash(string Name, int Count)
{
    /// <summary>How many problems of names the contract has with the others: none when it is not among the clashes.</summary>
    internal static int Of(string name, EquatableArray<Clash> clashes) =>
        clashes.FirstOrDefault(clash => clash.Name == name)?.Count ?? 0;
}
