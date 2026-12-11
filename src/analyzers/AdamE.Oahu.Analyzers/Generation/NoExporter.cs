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
    /// What a reading keeps of a contract the builder gave no model for: its names, its problems as text, and the
    /// types it uses that could not be found. The problems hold symbols, so they are quoted here and do not leave the
    /// reading. A type that could not be found is named, as no generator sees what another writes: the compiler may find
    /// it, and then no error of its gives the cause. A contract with no problem that leaves something else to the
    /// compiler, as a parameter with no name, has the compiler's errors to give the cause, as the builder's rule is, so
    /// it keeps nothing to say of its own; one with no problem and nothing unknown is a defect in the generator.
    /// </summary>
    internal static Refused Read(
        INamedTypeSymbol contract, ImmutableArray<ModelProblem> problems, bool unknown, ImmutableArray<string> unfound,
        Compilation compilation, CancellationToken cancellation)
    {
        // The problems are the builder's, in its order and by its count, each as the analyzer shows it.
        // They are shown together, as the analyzer shows them, so that two placed at one use read apart.
        var quoted = ImmutableArray.CreateBuilder<string>();
        var shown = ModelProblem.ShownAll(problems, contract, compilation);
        for (var i = 0; i < Math.Min(Quoted, problems.Length); i++)
        {
            cancellation.ThrowIfCancellationRequested();
            quoted.Add(Quote(problems[i], shown[i]));
        }

        // Where a type or a namespace takes the exporter's name, code that names the exporter names that instead.
        var taken = problems.Any(problem => problem.Rule == ContractRules.ExporterName) &&
            ContractModelBuilder.ExporterNameTakers(contract, exportersWritten: false, cancellation) is { IsEmpty: false } takers
                ? $"{Kind(takers[0].Taker)} {ContractModelBuilder.Exporter(contract)}"
                : null;
        return Of(
            contract,
            quoted.ToImmutable(),
            problems.Length,
            problems.IsEmpty && !unknown
                ? "The contract's reading gave no model and named no problem, which is a defect in Oahu's generator."
                : null,
            unfound,
            taken);
    }

    /// <summary>What a reading keeps of a contract whose reading failed: its names, and the failure.</summary>
    internal static Refused Unread(INamedTypeSymbol contract, Exception failure) =>
        Of(contract, default, 0, Defect("read the contract", failure), default);

    private static Refused Of(
        INamedTypeSymbol contract, EquatableArray<string> problems, int count, string? failure, EquatableArray<string> unfound,
        string? taken = null) =>
        new(contract.ToDisplayString(), ContractModelBuilder.NativeName(contract.Name), problems, count, failure, unfound, taken);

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
            Rule, Location.None, Message(contract, Exporter(model.NativeName), [], 0, [], Defect("wrote the exporter", failure)));
    }

    /// <summary>
    /// The error for a reading, or none for a contract that gets its exporter, or whose cause the compiler's errors
    /// certainly give. A contract whose names clash with another contract's is refused with or without a model, and
    /// those problems are quoted first.
    /// </summary>
    internal static Refusal? For(ContractReading reading, EquatableArray<Clash> clashing)
    {
        // A contract with no problem, no failure and no type it could not find has nothing to say: the compiler's errors
        // give the cause, as Read says. Its clash with another contract's names is still its problem, and is quoted.
        var clashes = Clash.Of(reading.Name, clashing);
        if (reading.Refused is null or { Count: 0, Failure: null, Unfound.IsEmpty: true } && clashes == 0)
            return null;

        return new Refusal(
            reading.Contract,
            Exporter(reading.NativeName),
            reading.Name,
            clashes,
            reading.Refused?.Problems ?? default,
            (reading.Refused?.Count ?? 0) + clashes,
            reading.Refused?.Failure,
            reading.Refused?.Unfound ?? default,
            reading.Refused?.Taken);
    }

    /// <summary>
    /// The errors of a run, each as a diagnostic in its contract's syntax tree, so that a <c>#pragma</c> and the
    /// project's options reach it as they reach any error. Its place is asked of the compilation the error is reported
    /// to, and is kept by nothing: the contract's name, in the declaration that has its attribute. A clash of names is
    /// the builder's problem, asked for here with all the compilation's contracts and the types each uses, as the
    /// analyzer asks, and is quoted at its own place: a type's on the stream or parameter that reaches the type.
    /// </summary>
    /// <remarks>
    /// The compilation's contracts are read for the clashes once, for all the errors, and only when one of them has a
    /// clash. A failure in that reading is the error's that asked, and the next one asks again. No exception is let
    /// out: if placing an error fails, it is reported with no place and with the text the refusal has, and says that
    /// it failed.
    /// </remarks>
    /// <param name="refusals">The errors, as text.</param>
    /// <param name="compilation">The compilation the errors are reported to.</param>
    /// <param name="values">Gives the compilation's values, or null when it has none. It is asked for a clash only.</param>
    /// <param name="cancellation">Ends the report when the run is cancelled.</param>
    /// <returns>The errors, in the order of the refusals.</returns>
    internal static ImmutableArray<Diagnostic> Report(
        ImmutableArray<Refusal> refusals, Compilation compilation, Func<ContractValues?> values, CancellationToken cancellation)
    {
        ILookup<INamedTypeSymbol, ModelProblem>? clashes = null;
        var errors = ImmutableArray.CreateBuilder<Diagnostic>(refusals.Length);
        foreach (var refusal in refusals)
            errors.Add(Report(refusal, compilation, contract => (clashes ??= ClashesIn(values(), cancellation))[contract], cancellation));

        return errors.MoveToImmutable();
    }

    private static Diagnostic Report(
        Refusal refusal, Compilation compilation, Func<INamedTypeSymbol, IEnumerable<ModelProblem>> clashesOf, CancellationToken cancellation)
    {
        try
        {
            return Placed(refusal, compilation, clashesOf, cancellation);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            var quoted = new List<string>(Quoted + 1);
            if (refusal.Clashes > 0)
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
                    refusal.Unfound,
                    refusal.Failure is null ? failures : refusal.Failure + " " + failures,
                    refusal.Taken));
        }
    }

    private static Diagnostic Placed(
        Refusal refusal, Compilation compilation, Func<INamedTypeSymbol, IEnumerable<ModelProblem>> clashesOf, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var read = compilation.Assembly.GetTypeByMetadataName(refusal.Name);
        var location = read is null ? null : NameOf(read, cancellation);
        var quoted = new List<string>(Quoted + refusal.Clashes);
        if (refusal.Clashes > 0)
        {
            var clashes = read is null ? [] : clashesOf(read).Select(clash => Quote(clash, read, compilation)).ToList();
            quoted.AddRange(clashes);

            // The pipeline found the clash by the keys of the names, and the builder, asked with the compilation's
            // contracts, names none for this one. The two compare by one key, so this is a defect. The contract has
            // no exporter all the same, and the error says what is known.
            if (clashes.Count == 0)
                quoted.Add(UnnamedClash(refusal.Contract, location));
        }

        quoted.AddRange(refusal.Problems);
        return Diagnostic.Create(
            Rule,
            location ?? Location.None,
            Message(refusal.Contract, refusal.Exporter, quoted.Take(Quoted).ToArray(), refusal.Count, refusal.Unfound, refusal.Failure, refusal.Taken));
    }

    /// <summary>
    /// The error's text. It is one line: a build log ends a message at a line's end. The types the contract uses that
    /// could not be found are named after its problems, and a failure of the generator's own, when there is one, is
    /// said last. It does not say that fixing the problems gives the contract its exporter: a rule reads nothing of what
    /// another refuses, so whether a fix is enough shows only on the next build. Where a type or a namespace of the
    /// project takes the exporter's name, the name exists, and the error says what code that names the exporter names.
    /// </summary>
    internal static string Message(
        string contract, string exporter, IReadOnlyList<string> quoted, int count, IReadOnlyList<string> unfound,
        string? failure = null, string? taken = null)
    {
        var text = new StringBuilder();
        text.Append("No exporter is generated for contract ").Append(contract);
        if (taken is null)
        {
            text.Append(", so the type ").Append(exporter)
                .Append(" does not exist, and that is the cause of each compiler error that names it, such as CS0246.");
        }
        else
        {
            text.Append(", and its name, ").Append(exporter).Append(", is the project's ").Append(taken)
                .Append(": code that names the exporter names that instead, and that is the cause of each compiler error there.");
        }

        if (count > 0)
        {
            var all = count.ToString(CultureInfo.InvariantCulture);
            if (count == 1)
                text.Append(" The contract has 1 problem.");
            else
                text.Append(" The contract has ").Append(all).Append(" problems.");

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

        // The generator cannot tell a type nothing declares from one another source generator writes, or one named
        // through a using directive or alias another generator writes: it sees only its own input, and a type it cannot
        // find carries nothing but the name it is written with. So each cause is given, and the compiler's error says
        // which where there is one, as for a type it found ambiguous or inaccessible.
        if (unfound.Count > 0)
        {
            var one = unfound.Count == 1;
            var named = unfound.Take(Quoted).ToList();
            if (unfound.Count > Quoted)
                named.Add($"{(unfound.Count - Quoted).ToString(CultureInfo.InvariantCulture)} other type{(unfound.Count - Quoted == 1 ? "" : "s")}");

            text.Append(" The contract uses ")
                .Append(named.Count == 1 ? named[0] : string.Join(", ", named.Take(named.Count - 1)) + " and " + named[named.Count - 1])
                .Append(", which could not be read while the source generators ran. If the compiler reports an error on ")
                .Append(one ? "it, that error gives" : "them, those errors give")
                .Append(" the cause. If not, another source generator may write ")
                .Append(one ? "it" : "them")
                .Append(", or a using directive or alias ")
                .Append(one ? "it is" : "they are")
                .Append(" named through, and Oahu's generator does not see what another writes: declare ")
                .Append(one ? "it" : "them")
                .Append(" in source, in a referenced assembly, or in that generator's post-initialization output; or, for a ")
                .Append("using directive or alias, write ")
                .Append(one ? "its full name" : "their full names")
                .Append(" or put the directive in source.");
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

    // The builder's problems of names, by the contract whose each is, in its order: the contract's native name first,
    // then each type it uses. The builder is asked with every contract of the compilation and the types each uses. A
    // compilation without values has no contract, and no clash.
    private static ILookup<INamedTypeSymbol, ModelProblem> ClashesIn(ContractValues? values, CancellationToken cancellation)
    {
        (INamedTypeSymbol, ImmutableArray<ContractModelBuilder.TypeUse>)[] contracts = values is null
            ? []
            : [.. values.Contracts(cancellation).Select(each => (each, ContractModelBuilder.BuildWithTypes(each, values, recordCaseCandidates: false, cancellation).Types))];
        return ContractModelBuilder.NativeNameClashes(contracts)
            .ToLookup<(INamedTypeSymbol Contract, ModelProblem Problem), INamedTypeSymbol, ModelProblem>(
                clash => clash.Contract, clash => clash.Problem, SymbolEqualityComparer.Default);
    }

    // The clash as the error quotes it when it cannot quote the builder's.
    private static string UnnamedClash(string contract, Location? location)
    {
        var at = location is { IsInSource: true } ? $" at {Place(location)}" : "";
        return $"{ContractRules.NativeNames} on interface {contract}{at}: The generator found that a name of this contract, " +
            "its native name or the name of a type it uses, is a name of another contract's, compared ignoring letter case " +
            "and underscores, and cannot quote the problem. That is a defect in Oahu's generator, and may be no problem of " +
            "the contract's.";
    }

    // One problem as the error quotes it: the analyzer's diagnostic of it, which is its rule, what it is on, where, and
    // its message, word for word. A problem of something outside the compilation is on the nearest use of it, and its
    // message names what it is of.
    private static string Quote(ModelProblem problem, INamedTypeSymbol contract, Compilation compilation) =>
        Quote(problem, problem.Shown(contract, compilation));

    // One problem as the error quotes it, as it is shown.
    private static string Quote(ModelProblem problem, (ISymbol On, Location Location, string Message) shown)
    {
        var (on, location, message) = shown;
        return $"{problem.Rule} on {Describe(on)} at {Place(location)}: {message}";
    }

    // A place as the compiler writes the place of its own errors: the path, then the line and the column in brackets.
    internal static string Place(Location location)
    {
        var line = location.GetMappedLineSpan();
        return $"{line.Path}({(line.StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}," +
            $"{(line.StartLinePosition.Character + 1).ToString(CultureInfo.InvariantCulture)})";
    }

    // What a symbol of the compilation is, in a word, and its name as the compiler's own errors write it. A record's
    // positional parameter is its field, as the contracts page calls it: the builder reads a record the compilation
    // declares from its constructor.
    private static string Describe(ISymbol symbol) => symbol switch
    {
        IParameterSymbol { ContainingSymbol: IMethodSymbol { ContainingType: { IsRecord: true } record } method } parameter
            when method.MethodKind == MethodKind.Constructor =>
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

    // What a type or a namespace is, in a word.
    internal static string Kind(ISymbol symbol) => symbol is not INamedTypeSymbol type ? "namespace" : type.TypeKind switch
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
/// <param name="NativeName">The contract's native name, as a model has it.</param>
/// <param name="Problems">The first of the contract's problems, each as the error quotes it.</param>
/// <param name="Count">How many problems the contract has.</param>
/// <param name="Failure">What the error says of a failure in reading the contract, or null when it was read.</param>
/// <param name="Unfound">The types the contract uses that could not be found, each once, as C# writes them.</param>
/// <param name="Taken">
/// What takes the exporter's name, in a word and its full name, as <c>class App.ScreenExporter</c>, or null when nothing
/// does.
/// </param>
internal sealed record Refused(
    string Contract,
    string NativeName,
    EquatableArray<string> Problems,
    int Count,
    string? Failure,
    EquatableArray<string> Unfound = default,
    string? Taken = null);

/// <summary>
/// The error for one contract with no exporter: what its text is made of, and how to find the contract in the
/// compilation. A contract with a model is without an exporter by a clash of names alone, and the builder gives the
/// clash's text when the error is reported. It compares by value.
/// </summary>
/// <param name="Contract">The interface as the compiler's errors write it.</param>
/// <param name="Exporter">The name of the exporter that does not exist.</param>
/// <param name="Name">The metadata name the compilation finds the contract by.</param>
/// <param name="Clashes">How many problems of names the contract has with the compilation's other contracts.</param>
/// <param name="Problems">The first of the contract's own problems, each as the error quotes it.</param>
/// <param name="Count">How many problems the contract has, its clashes among them.</param>
/// <param name="Failure">What the error says of a failure in reading the contract, or null when it was read.</param>
/// <param name="Unfound">The types the contract uses that could not be found, each once, as C# writes them.</param>
/// <param name="Taken">What takes the exporter's name, as <see cref="Refused"/> has it, or null when nothing does.</param>
internal sealed record Refusal(
    string Contract,
    string Exporter,
    string Name,
    int Clashes,
    EquatableArray<string> Problems,
    int Count,
    string? Failure,
    EquatableArray<string> Unfound = default,
    string? Taken = null);
