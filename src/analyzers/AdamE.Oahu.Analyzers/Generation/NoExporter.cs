using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers.Generation;

/// <summary>
/// The generator's one error: a contract has no exporter. It is on the contract, names the exporter that does not
/// exist, and quotes the contract's problems as text, each with its rule, what it is on and where.
/// </summary>
/// <remarks>
/// The analyzer reports each problem where it is. A command-line build prints no analyzer's errors when a declaration
/// has an error, and a field whose type is the missing exporter is one. A generator's error is printed whatever else
/// fails, so this one is what such a build's log has, and it is written for a reader who has only the log. A contract
/// with an exporter has no part in any of this: nothing here is made for it and nothing here is kept of it.
/// <para>
/// Nothing the generator runs lets an exception out. A generator that throws writes no file at all, so every
/// exporter of the project would be gone for a failure in one contract. A failure in reading a contract, in writing
/// its exporter or in placing this error is a defect in the generator, and is reported as this error on that contract
/// with what there is to say, the failure's own text included.
/// </para>
/// </remarks>
internal static class NoExporter
{
    /// <summary>The error's ID. It is the generator's, and no rule of a contract: the rules' IDs are one run.</summary>
    internal const string Id = "OAHU900";

    /// <summary>How many of a contract's problems the error quotes. It says how many more there are.</summary>
    internal const int Quoted = 3;

    /// <summary>
    /// An ordinary error, which a project can turn off as it can any other. It must stay one: an error that cannot be
    /// turned off stops a command-line build before it prints the analyzer's errors, as a compiler's error does.
    /// </summary>
    internal static readonly DiagnosticDescriptor Rule = new(
        Id, "A contract has no generated exporter", "{0}", "Generator", DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <summary>The exporter's name for a contract's native name, whether or not it is written.</summary>
    internal static string Exporter(string nativeName) => nativeName + "Exporter";

    /// <summary>
    /// What a reading keeps of a contract the builder gave no model for: its names, and its problems as text. The
    /// problems hold symbols, so they are quoted here and do not leave the reading.
    /// </summary>
    internal static Refused Read(
        INamedTypeSymbol contract, ImmutableArray<ModelProblem> problems, Compilation compilation, CancellationToken cancellation)
    {
        // The problems are the builder's, in its order and by its count. Each is placed where its own Place says, as
        // the analyzer places it.
        var quoted = ImmutableArray.CreateBuilder<string>();
        foreach (var problem in problems.Take(Quoted))
        {
            cancellation.ThrowIfCancellationRequested();
            var (on, location) = problem.Place(contract, compilation);
            quoted.Add(Quote(problem, on, location));
        }

        return Of(
            contract,
            quoted.ToImmutable(),
            problems.Length,
            problems.IsEmpty ? "The contract's reading gave no model and named no problem, which is a defect in Oahu's generator." : null);
    }

    /// <summary>What a reading keeps of a contract whose reading failed: its names, and the failure.</summary>
    internal static Refused Unread(INamedTypeSymbol contract, Exception failure) =>
        Of(contract, default, 0, Defect("read the contract", failure));

    private static Refused Of(INamedTypeSymbol contract, EquatableArray<string> problems, int count, string? failure) =>
        new(contract.ToDisplayString(), MetadataName(contract), ContractModelBuilder.NativeName(contract.Name), problems, count, failure);

    // The name a compilation finds the contract by: its namespaces, the types it is nested in and itself, each as
    // metadata names it. A compilation declares one type of such a name.
    private static string MetadataName(INamedTypeSymbol contract)
    {
        var name = new StringBuilder(contract.MetadataName);
        for (var outer = contract.ContainingType; outer is not null; outer = outer.ContainingType)
            name.Insert(0, '+').Insert(0, outer.MetadataName);

        for (var space = contract.ContainingNamespace; space is { IsGlobalNamespace: false }; space = space.ContainingNamespace)
            name.Insert(0, '.').Insert(0, space.MetadataName);

        return name.ToString();
    }

    /// <summary>
    /// The error for a contract whose exporter the emitter failed to write. The output that writes files has no
    /// compilation, so the error has no place in a file.
    /// </summary>
    internal static Diagnostic NotWritten(ContractModel model, Exception failure)
    {
        const string Global = "global::";
        var contract = model.QualifiedName.StartsWith(Global, StringComparison.Ordinal)
            ? model.QualifiedName.Substring(Global.Length)
            : model.QualifiedName;
        return Diagnostic.Create(
            Rule, Location.None, Message(contract, Exporter(model.NativeName), [], 0, Defect("wrote the exporter", failure)));
    }

    /// <summary>
    /// The error for a reading, or none for a contract that gets its exporter. A contract whose native name another
    /// has is refused with or without a model, and that problem is quoted first.
    /// </summary>
    internal static Refusal? For(ContractReading reading, EquatableArray<string> clashing)
    {
        var clashes = clashing.Contains(reading.NameKey);
        if (reading.Refused is null && !clashes)
            return null;

        return new Refusal(
            reading.Contract,
            Exporter(reading.NativeName),
            reading.Refused?.Name,
            clashes,
            reading.Refused?.Problems ?? default,
            (reading.Refused?.Count ?? 0) + (clashes ? 1 : 0),
            reading.Refused?.Failure);
    }

    /// <summary>
    /// The error as a diagnostic in the contract's syntax tree, so that a <c>#pragma</c> and the project's options
    /// reach it as they reach any error. Its place is asked of the compilation the error is reported to, and is kept
    /// by nothing: the contract's name, in the declaration that has its attribute. A clash of native names is the
    /// builder's problem, asked for here with all the compilation's contracts, as the analyzer asks.
    /// </summary>
    /// <remarks>
    /// It lets no exception out. If placing the error fails, the error is reported with no place and with the text
    /// the refusal has, and says that it failed.
    /// </remarks>
    /// <param name="refusal">The error, as text.</param>
    /// <param name="compilation">The compilation the error is reported to.</param>
    /// <param name="values">Gives the compilation's values, or null when it has none. It is asked for a clash only.</param>
    /// <param name="cancellation">Ends the report when the run is cancelled.</param>
    /// <returns>The error.</returns>
    internal static Diagnostic Report(Refusal refusal, Compilation compilation, Func<ContractValues?> values, CancellationToken cancellation)
    {
        try
        {
            return Placed(refusal, compilation, values, cancellation);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            var quoted = new List<string>(Quoted + 1);
            if (refusal.Clashes)
                quoted.Add(UnnamedClash(refusal.Contract, null));

            quoted.AddRange(refusal.Problems);
            var failures = Defect("placed this error", failure);
            return Diagnostic.Create(
                Rule,
                Location.None,
                Message(
                    refusal.Contract,
                    refusal.Exporter,
                    quoted.Take(Quoted).ToArray(),
                    refusal.Count,
                    refusal.Failure is null ? failures : refusal.Failure + " " + failures));
        }
    }

    private static Diagnostic Placed(Refusal refusal, Compilation compilation, Func<ContractValues?> values, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var location = refusal.Name is not null && compilation.Assembly.GetTypeByMetadataName(refusal.Name) is { } read
            ? NameOf(read, cancellation)
            : null;
        var quoted = new List<string>(Quoted + 1);
        if (refusal.Clashes)
        {
            var contracts = values()?.Contracts(cancellation).ToArray() ?? [];
            var clash = ContractModelBuilder.NativeNameClashes(contracts)
                .FirstOrDefault(problem => problem.Symbol.ToDisplayString() == refusal.Contract);
            if (clash is { Symbol: INamedTypeSymbol contract })
            {
                var (on, at) = clash.Place(contract, compilation);
                quoted.Add(Quote(clash, on, at));

                // A contract with a model keeps no name to be found by. It is one declaration, as no other has a
                // model, and is without an exporter only by a clash: the clash is on its name, which is where this
                // error goes.
                location ??= at;
            }
            else
            {
                // The pipeline found the clash by the contracts' keys, and the builder, asked with the compilation's
                // contracts, names none for this one. The two compare by one key, so this is a defect. The contract
                // has no exporter all the same, and the error says what is known.
                location ??= contracts.FirstOrDefault(candidate => candidate.ToDisplayString() == refusal.Contract) is { } found
                    ? NameOf(found, cancellation)
                    : null;
                quoted.Add(UnnamedClash(refusal.Contract, location));
            }
        }

        quoted.AddRange(refusal.Problems);
        return Diagnostic.Create(
            Rule,
            location ?? Location.None,
            Message(refusal.Contract, refusal.Exporter, quoted.Take(Quoted).ToArray(), refusal.Count, refusal.Failure));
    }

    /// <summary>
    /// The error's text. It is one line: a build log ends a message at a line's end. A failure of the generator's
    /// own, when there is one, is said last.
    /// </summary>
    internal static string Message(string contract, string exporter, IReadOnlyList<string> quoted, int count, string? failure = null)
    {
        var text = new StringBuilder();
        text.Append("No exporter is generated for contract ").Append(contract)
            .Append(", so the type ").Append(exporter)
            .Append(" does not exist, and that is the cause of each compiler error that names it, such as CS0246.");
        if (count > 0)
        {
            var all = count.ToString(CultureInfo.InvariantCulture);
            if (count == 1)
                text.Append(" The contract has 1 problem, and gets its exporter when it is fixed.");
            else
                text.Append(" The contract has ").Append(all).Append(" problems, and gets its exporter when they are fixed.");

            for (var index = 0; index < quoted.Count; index++)
            {
                if (count == 1)
                {
                    text.Append(" Problem: ").Append(quoted[index]);
                }
                else
                {
                    text.Append(" Problem ").Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(" of ").Append(all)
                        .Append(": ").Append(quoted[index]);
                }
            }

            var more = count - quoted.Count;
            if (more == 1)
                text.Append(" The other 1 is quoted here when these are fixed: build again.");
            else if (more > 1)
                text.Append(" The other ").Append(more.ToString(CultureInfo.InvariantCulture)).Append(" are quoted here when these are fixed: build again.");
        }

        if (failure is not null)
            text.Append(' ').Append(failure);

        return text.ToString();
    }

    // What the error says of a failure of the generator's own. The failure's text is last and on one line, whatever it
    // holds.
    private static string Defect(string doing, Exception failure) =>
        $"The generator failed while it {doing}, which is a defect in Oahu's generator and may be no problem of the " +
        $"contract's. The failure: {failure.GetType().Name}: {OneLine(failure.Message)}";

    private static string OneLine(string text) =>
        string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()));

    // The clash as the error quotes it when the builder names none for the contract.
    private static string UnnamedClash(string contract, Location? location)
    {
        var at = location is { IsInSource: true } ? $" at {Place(location)}" : "";
        return $"{ContractRules.NativeNames} on interface {contract}{at}: The generator read this contract as one of several " +
            "with one native name, compared ignoring letter case and underscores, and found no other contract with that " +
            "name in the project. That is a defect in Oahu's generator, and may be no problem of the contract's.";
    }

    // One problem as the error quotes it: the rule, what the problem is of, where, and the builder's message. A problem
    // of something outside the compilation is placed on the nearest use of it, and the text says so and names the use.
    private static string Quote(ModelProblem problem, ISymbol on, Location location)
    {
        var place = Place(location);
        var where = SymbolEqualityComparer.Default.Equals(on, problem.Symbol)
            ? $"on {Describe(problem.Symbol)} at {place}"
            : $"on {Describe(problem.Symbol)}, which this project reaches through {Describe(on)} at {place}";
        return $"{problem.Rule} {where}: {problem.Message}";
    }

    // A place as the compiler writes the place of its own errors: the path, then the line and the column in brackets.
    private static string Place(Location location)
    {
        var line = location.GetMappedLineSpan();
        return $"{line.Path}({(line.StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}," +
            $"{(line.StartLinePosition.Character + 1).ToString(CultureInfo.InvariantCulture)})";
    }

    // What a symbol is, in a word, and its name as the compiler's own errors write it. A record's positional parameter
    // is its field, as the contracts page calls it: the builder reads it from the record's constructor in source and
    // from its Deconstruct in a compiled assembly, and the text is the same for both.
    private static string Describe(ISymbol symbol) => symbol switch
    {
        IParameterSymbol { ContainingSymbol: IMethodSymbol { ContainingType: { IsRecord: true } record } method } parameter
            when method.MethodKind == MethodKind.Constructor || method.Name == "Deconstruct" =>
            $"field {parameter.Name} of {Kind(record)} {record.ToDisplayString()}",
        IParameterSymbol parameter => $"parameter {parameter.Name} of {parameter.ContainingSymbol.ToDisplayString()}",
        INamedTypeSymbol type => $"{Kind(type)} {type.ToDisplayString()}",
        IMethodSymbol { MethodKind: MethodKind.Constructor } => $"constructor {symbol.ToDisplayString()}",
        IMethodSymbol => $"method {symbol.ToDisplayString()}",
        IPropertySymbol { IsIndexer: true } => $"indexer {symbol.ToDisplayString()}",
        IPropertySymbol => $"property {symbol.ToDisplayString()}",
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => $"enum member {symbol.ToDisplayString()}",
        IFieldSymbol => $"field {symbol.ToDisplayString()}",
        IEventSymbol => $"event {symbol.ToDisplayString()}",
        _ => symbol.ToDisplayString(),
    };

    private static string Kind(INamedTypeSymbol type) => type.TypeKind switch
    {
        TypeKind.Interface => "interface",
        TypeKind.Enum => "enum",
        TypeKind.Struct => type.IsRecord ? "record struct" : "struct",
        TypeKind.Class => type.IsRecord ? "record" : "class",
        TypeKind.Delegate => "delegate",
        _ => "type",
    };

    // Where the error goes: the contract's name, in the declaration that has the contract's first [OahuContract]
    // attribute, which is the declaration the contract is read at. A partial contract has other parts, and an
    // interface declared twice has another declaration: the error is on none of those, and a #pragma before one of
    // them does not reach it. The compilation says where the attribute is written, so nothing is looked for by a
    // path or by a place in a file, which two files can share.
    private static Location? NameOf(INamedTypeSymbol contract, CancellationToken cancellation) =>
        ExporterGenerator.FirstAttribute(contract)?.GetSyntax(cancellation) is { Parent.Parent: InterfaceDeclarationSyntax declaration }
            ? declaration.Identifier.GetLocation()
            : null;
}

/// <summary>
/// What a reading keeps of a contract with no model: text. It keeps no place, so it is the same wherever an edit moves
/// the contract, unless the edit moves a problem it quotes. It compares by value.
/// </summary>
/// <param name="Contract">The interface as the compiler's errors write it, such as <c>App.IScreen</c>.</param>
/// <param name="Name">The interface as a compilation finds it: its metadata name, with its namespaces and the types it is nested in.</param>
/// <param name="NativeName">The contract's native name, as a model has it.</param>
/// <param name="Problems">The first of the contract's problems, each as the error quotes it.</param>
/// <param name="Count">How many problems the contract has.</param>
/// <param name="Failure">What the error says of a failure in reading the contract, or null when it was read.</param>
internal sealed record Refused(
    string Contract,
    string Name,
    string NativeName,
    EquatableArray<string> Problems,
    int Count,
    string? Failure);

/// <summary>
/// The error for one contract with no exporter: what its text is made of, and how to find the contract in the
/// compilation. A contract with no model has the name the compilation finds it by; one with a model is without an
/// exporter by a clash of native names, and the builder gives it with the clash. It compares by value.
/// </summary>
/// <param name="Contract">The interface as the compiler's errors write it.</param>
/// <param name="Exporter">The name of the exporter that does not exist.</param>
/// <param name="Name">The metadata name a contract with no model is found by, or null for one with a model.</param>
/// <param name="Clashes">Whether another contract of the compilation has this one's native name.</param>
/// <param name="Problems">The first of the contract's own problems, each as the error quotes it.</param>
/// <param name="Count">How many problems the contract has, the clash among them.</param>
/// <param name="Failure">What the error says of a failure in reading the contract, or null when it was read.</param>
internal sealed record Refusal(
    string Contract,
    string Exporter,
    string? Name,
    bool Clashes,
    EquatableArray<string> Problems,
    int Count,
    string? Failure);
