using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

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
    /// What a reading keeps of a contract the builder gave no model for: its names, where its name is written, and its
    /// problems as text. The problems hold symbols, so they are quoted here and do not leave the reading.
    /// </summary>
    internal static Refused Read(
        INamedTypeSymbol contract,
        InterfaceDeclarationSyntax declaration,
        ImmutableArray<ModelProblem> problems,
        Compilation compilation,
        CancellationToken cancellation)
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

        return new Refused(
            contract.ToDisplayString(),
            ContractModelBuilder.NativeName(contract.Name),
            declaration.SyntaxTree.FilePath,
            declaration.Identifier.Span.Start,
            declaration.Identifier.Span.Length,
            quoted.ToImmutable(),
            problems.Length);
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
            reading.Refused?.Path,
            reading.Refused?.Start ?? 0,
            reading.Refused?.Length ?? 0,
            clashes,
            reading.Refused?.Problems ?? default,
            (reading.Refused?.Count ?? 0) + (clashes ? 1 : 0));
    }

    /// <summary>
    /// The error as a diagnostic in the contract's syntax tree, so that a <c>#pragma</c> and the project's options
    /// reach it as they reach any error. The tree is found here, in the compilation the error is reported to, and is
    /// kept by nothing. A clash of native names is the builder's problem, asked for here with all the compilation's
    /// contracts, as the analyzer asks.
    /// </summary>
    internal static Diagnostic Report(Refusal refusal, Compilation compilation, ContractValues values, CancellationToken cancellation)
    {
        var location = refusal.Path is null ? null : Find(refusal, compilation, cancellation);
        var quoted = new List<string>(Quoted + 1);
        if (refusal.Clashes)
        {
            var clash = ContractModelBuilder.NativeNameClashes(values.Contracts(cancellation))
                .FirstOrDefault(problem => problem.Symbol.ToDisplayString() == refusal.Contract)
                ?? throw new System.InvalidOperationException(
                    $"The generator read contract {refusal.Contract} as one of several with one native name, and the " +
                    "builder names no such clash for it. The two compare native names by one key.");
            var (on, at) = clash.Place((INamedTypeSymbol)clash.Symbol, compilation);
            quoted.Add(Quote(clash, on, at));

            // A contract with a model keeps no place, so that its reading is the same wherever an edit moves it. It is
            // without an exporter only by a clash, and the clash is on its name, which is where this error goes.
            location ??= at;
        }

        quoted.AddRange(refusal.Problems);
        return Diagnostic.Create(
            Rule,
            location ?? Location.None,
            Message(refusal.Contract, refusal.Exporter, quoted.Take(Quoted).ToArray(), refusal.Count));
    }

    /// <summary>The error's text. It is one line: a build log ends a message at a line's end.</summary>
    internal static string Message(string contract, string exporter, IReadOnlyList<string> quoted, int count)
    {
        var text = new StringBuilder();
        text.Append("No exporter is generated for contract ").Append(contract)
            .Append(", so the type ").Append(exporter)
            .Append(" does not exist, and that is the cause of each compiler error that names it, such as CS0246. ");
        if (count == 1)
        {
            text.Append("The contract has 1 problem, and gets its exporter when it is fixed. Problem: ").Append(quoted[0]);
            return text.ToString();
        }

        var all = count.ToString(CultureInfo.InvariantCulture);
        text.Append("The contract has ").Append(all).Append(" problems, and gets its exporter when they are fixed.");
        for (var index = 0; index < quoted.Count; index++)
        {
            text.Append(" Problem ").Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(" of ").Append(all)
                .Append(": ").Append(quoted[index]);
        }

        var more = count - quoted.Count;
        if (more == 1)
            text.Append(" The other 1 is quoted here when these are fixed: build again.");
        else if (more > 1)
            text.Append(" The other ").Append(more.ToString(CultureInfo.InvariantCulture)).Append(" are quoted here when these are fixed: build again.");

        return text.ToString();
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

    // Where a contract with no model has its name, in the compilation's own tree. The reading says where it read the
    // name. More than one tree can have one path, so the name is looked for.
    private static Location Find(Refusal refusal, Compilation compilation, CancellationToken cancellation)
    {
        var span = new TextSpan(refusal.Start, refusal.Length);
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.FilePath != refusal.Path || tree.Length < span.End)
                continue;

            var token = tree.GetRoot(cancellation).FindToken(span.Start);
            if (token.Span == span && token.Parent is InterfaceDeclarationSyntax declaration && declaration.Identifier == token)
                return token.GetLocation();
        }

        return Location.None;
    }
}

/// <summary>
/// What a reading keeps of a contract with no model: text, and where the contract's name is. It compares by value.
/// </summary>
/// <param name="Contract">The interface as the compiler's errors write it, such as <c>App.IScreen</c>.</param>
/// <param name="NativeName">The contract's native name, as a model has it.</param>
/// <param name="Path">The path of the file that declares the contract.</param>
/// <param name="Start">Where the interface's name starts in that file.</param>
/// <param name="Length">The length of the interface's name there.</param>
/// <param name="Problems">The first of the contract's problems, each as the error quotes it.</param>
/// <param name="Count">How many problems the contract has.</param>
internal sealed record Refused(
    string Contract, string NativeName, string Path, int Start, int Length, EquatableArray<string> Problems, int Count);

/// <summary>
/// The error for one contract with no exporter: what its text is made of, and how to find the contract's name in the
/// compilation. A contract with no model says where it was read; one with a model is without an exporter by a clash
/// of native names, and is where the clash is. It compares by value.
/// </summary>
/// <param name="Contract">The interface as the compiler's errors write it.</param>
/// <param name="Exporter">The name of the exporter that does not exist.</param>
/// <param name="Path">The path of the file a contract with no model was read from, or null for one with a model.</param>
/// <param name="Start">Where the interface's name starts in that file.</param>
/// <param name="Length">The length of the interface's name there.</param>
/// <param name="Clashes">Whether another contract of the compilation has this one's native name.</param>
/// <param name="Problems">The first of the contract's own problems, each as the error quotes it.</param>
/// <param name="Count">How many problems the contract has, the clash among them.</param>
internal sealed record Refusal(
    string Contract,
    string Exporter,
    string? Path,
    int Start,
    int Length,
    bool Clashes,
    EquatableArray<string> Problems,
    int Count);
