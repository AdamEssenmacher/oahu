using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>A rule of the contracts page that a contract breaks, with the symbol that breaks it.</summary>
/// <param name="Rule">The rule: the ID of the analyzer's diagnostic for it, from <see cref="ContractRules"/>.</param>
/// <param name="Symbol">What breaks the rule: the contract, a member, a parameter, a field or a type.</param>
/// <param name="Message">What is wrong, and what to do instead.</param>
/// <param name="Uses">
/// How the contract reaches the type that the symbol is or is in: the field, stream or parameter each type on the way
/// was first reached through, the nearest first and the contract's own stream or parameter last. Empty for a problem
/// of the contract itself. Each use is found when it is asked for, so a problem costs the same however deep in the
/// contract's types it is.
/// </param>
/// <param name="Also">
/// Other places in the compilation that the problem is about, which a diagnostic shows beside its own: none for most
/// problems.
/// </param>
internal sealed record ModelProblem(
    string Rule, ISymbol Symbol, string Message, IEnumerable<ISymbol> Uses, ImmutableArray<Location> Also = default)
{
    /// <summary>
    /// The union's nested types whose base the compiler cannot bind in this compilation's source. Any one of them may
    /// be the missing case or the case that ends the union. Oahu's generator cannot tell a base that is mistyped from
    /// one that another generator writes, such as an alias of the union, so it reports the problem and names them. The
    /// analyzer sees the build with every generator's output, where such a base is the compiler's error, the one cause:
    /// it does not report the problem. Empty for every other problem.
    /// </summary>
    internal ImmutableArray<INamedTypeSymbol> Unbound { get; init; } = [];

    /// <summary>
    /// Where the contract's compilation shows the problem. A diagnostic can only be on the compilation's own source, so
    /// this is what breaks the rule when that is declared there, and otherwise the nearest use of it that is: the field
    /// of a record there, or the contract's stream or parameter, or at last the contract. Everything that reports a
    /// problem places it here, so that a problem is in one place whoever reports it. A symbol is declared there when it
    /// is the compilation's own, and not only its source: a referenced project can be compiled from a file the
    /// compilation also has, and its symbols are then in that file too, but they are the project's.
    /// </summary>
    /// <param name="contract">The contract the problem was read from, which the compilation declares.</param>
    /// <param name="compilation">The compilation that declares the contract.</param>
    /// <returns>What the problem is placed on, and that symbol's first location in the compilation.</returns>
    internal (ISymbol On, Location Location) Place(INamedTypeSymbol contract, Compilation compilation)
    {
        foreach (var symbol in Uses.Prepend(Symbol).Append(contract))
        {
            if (!SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly))
                continue;

            if (symbol.Locations.FirstOrDefault(location => location.SourceTree is { } tree && compilation.ContainsSyntaxTree(tree)) is { } location)
                return (symbol, location);
        }

        throw new ArgumentException(
            $"Contract {contract.ToDisplayString()} has no declaration in the compilation. A problem is placed in the " +
            "compilation that declares its contract.",
            nameof(contract));
    }

    /// <summary>
    /// What the contract's compilation shows of the problem alone, as <see cref="ShownAll"/> shows it among the problems
    /// shown with it.
    /// </summary>
    /// <param name="contract">The contract the problem was read from, which the compilation declares.</param>
    /// <param name="compilation">The compilation that declares the contract.</param>
    /// <returns>What the problem is placed on, that symbol's first location in the compilation, and the message there.</returns>
    internal (ISymbol On, Location Location, string Message) Shown(INamedTypeSymbol contract, Compilation compilation) =>
        ShownAll([this], contract, compilation, CancellationToken.None).First();

    /// <summary>
    /// What the contract's compilation shows of each of the contract's problems: where each is
    /// placed, as <see cref="Place"/> says, and its message. A problem placed on a use of what breaks the rule says first
    /// what that is and where it is declared, as in <c>Widget.Ratio, in Library:</c>, so that two problems at one use are
    /// told apart, and each is found where it is fixed. The assembly is labelled as <see cref="AssemblyLabels.Of"/> says,
    /// from the compilation alone. Everything that shows problems shows them here, so that the analyzer's diagnostics and
    /// the generator's error quote them alike.
    /// </summary>
    /// <param name="problems">The contract's problems, in their order.</param>
    /// <param name="contract">The contract the problems were read from, which the compilation declares.</param>
    /// <param name="compilation">The compilation that declares the contract.</param>
    /// <param name="cancellation">Stops the work.</param>
    /// <returns>
    /// For each problem, in order, what it is placed on, that symbol's first location, and the message there, each placed
    /// only when it is asked for.
    /// </returns>
    internal static IEnumerable<(ISymbol On, Location Location, string Message)> ShownAll(
        IReadOnlyList<ModelProblem> problems, INamedTypeSymbol contract, Compilation compilation, CancellationToken cancellation)
    {
        // Each problem's uses are walked only when it is shown, so that showing the first few of many walks those alone.
        foreach (var problem in problems)
        {
            cancellation.ThrowIfCancellationRequested();
            var (on, location) = problem.Place(contract, compilation);
            yield return SymbolEqualityComparer.Default.Equals(on, problem.Symbol)
                ? (on, location, problem.Message)
                : (on, location, $"{AssemblyLabels.In(Named(problem.Symbol), AssemblyLabels.Of(problem.Symbol.ContainingAssembly, compilation))}: {problem.Message}");
        }

        // A type and a method as C# writes them, as Widget and Widget.Widget(long), and anything else by its type's name
        // and its own: a record's field as Widget.Ratio.
        static string Named(ISymbol symbol) => symbol switch
        {
            INamedTypeSymbol or IMethodSymbol => symbol.ToDisplayString(),
            _ => symbol.ContainingType is { } holder ? $"{holder.ToDisplayString()}.{symbol.Name}" : symbol.Name,
        };
    }
}

/// <summary>
/// Reads the model of a contract from its symbols, in the compilation that declares the contract, and checks the rules
/// of the contracts page as it reads. The records, unions and enums the contract uses are read from source or from a
/// referenced assembly alike. Each rule the contract breaks is a problem, and then there is no model: the analyzer
/// reports the problems, and the generators do not run on such a contract.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    private const string StreamTypes = "IOahuState<T>, IOahuEditable<T>, IOahuEvents<T> or IOahuKeyedList<T>";

    private readonly ContractValues _values;
    private readonly CancellationToken _cancellationToken;
    // Each referenced project's words for a name it could not find (NameNotFound), and the projects whose builds give
    // them, read once for the model (Saying).
    private Dictionary<string, List<IAssemblySymbol>>? _saying;
    private readonly List<ModelProblem> _problems = [];

    // The most nested types whose base the compiler cannot bind that one problem names; the rest are counted.
    private const int NamedUnbound = 3;

    // The named types reached, in the order they were first reached, and what each is once its fields are read. A type
    // is listed when it is first reached, before its fields are, so a type that reaches itself is listed once.
    private readonly List<INamedTypeSymbol> _order = [];
    private readonly Dictionary<INamedTypeSymbol, NamedTypeModel?> _types = new(SymbolEqualityComparer.Default);

    // What each of those types was first reached through: a stream, a method's parameter or a field. With a field, also
    // the type whose fields were being read, which is always listed before the type it reached. That type is kept here
    // and not found again from the field, so that the way from a type to the contract ends whatever the symbols are.
    private readonly Dictionary<INamedTypeSymbol, (ISymbol Through, INamedTypeSymbol? Reader)> _reachedThrough =
        new(SymbolEqualityComparer.Default);
    private readonly INamedTypeSymbol _contract;
    private readonly HashSet<INamedTypeSymbol> _qualifiedScopes = new(SymbolEqualityComparer.Default);
    private readonly TypeLookup _lookup;
    private readonly bool _recordCaseCandidates;

    // The records and unions whose fields are being read, the innermost on top: each was reached through a field of the
    // one below it. The types are walked with this stack, not with one call inside another for each type, so that a
    // long chain of types cannot run the thread out of stack.
    private readonly Stack<Reading> _reading = new();

    // What the contract leaves to the compiler, as LeaveToCompiler says. Then there is no model, though there may be no
    // problem: the compiler reports why, in the declaration of each of these.
    private readonly List<ISymbol> _left = [];

    // The types that cannot be found that the rules met, in the order they met them, as Meet says.
    private readonly List<Unfound> _unfound = [];

    // The records the exporter may build whose call can read more than their fields, referenced or the project's own,
    // each with the union of a case, or itself, and the bound positional parameters the call passes.
    private readonly List<(INamedTypeSymbol Owner, INamedTypeSymbol Record, ImmutableArray<IParameterSymbol> Fields)> _calledRecords = [];

    // Each value the exporter would build from native code, in the order it is read: an editable's edit and each value a
    // method takes. A member refused for another reason is listed too, so that a constructor's type that cannot be read
    // is reported before that reason, as a field's is.
    private readonly List<ValueTypeModel> _decoded = [];

    // Each value the exporter writes to native code, in the order it is read: every stream's value. A method takes its
    // value and returns none.
    private readonly List<ValueTypeModel> _encoded = [];

    // The types refused as values, and the nullability attributes met on a required reference value, each with the
    // value's type. A refused type is unknown as a whole, so an attribute on a value of one is not reported. A record's
    // attributes are met before its fields' types are read, so they are reported once every value is read. A record's
    // input or property matters only in the direction generated code can break it, so its conflict names that record, or
    // its union, as Owner, and whether it matters where the record is Written or where it is built: it is reported only
    // if a value the exporter writes, or one it decodes, reaches the owner.
    private readonly HashSet<ITypeSymbol> _refusedValues = new(SymbolEqualityComparer.Default);
    private readonly List<(ITypeSymbol Type, ISymbol Symbol, string Message, INamedTypeSymbol? Owner, bool Written)> _nullabilityConflicts = [];

    // For tests: what the builder has recorded of the values it read.
    internal int RequiredValueCount => _requiredValues.Count;
    internal int NullabilityConflictCount => _nullabilityConflicts.Count;
    internal bool IsRefusedValue(ITypeSymbol type) => _refusedValues.Contains(type);

    // Two equal wire values can refer to different C# declarations while name conflicts are still being diagnosed.
    // Keep the binding of each occurrence in the builder only. The incremental model remains symbol-free.
    private sealed record BoundValue(INamedTypeSymbol Type, ISymbol Use, int UnfoundCount);
    private readonly ConditionalWeakTable<ValueTypeModel, BoundValue> _bindings = new();

    internal ContractModelBuilder(INamedTypeSymbol contract, ContractValues values, bool recordCaseCandidates, CancellationToken cancellationToken)
    {
        _contract = contract;
        _lookup = values.TypeLookup(cancellationToken);
        _recordCaseCandidates = recordCaseCandidates;
        _values = values;
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Reads a contract that the compilation declares. Returns its model, or null and the problems that the contract has,
    /// each once.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The compilation does not declare the contract. Only the compilation that declares a contract reads it: what else
    /// needs the contract reads its signature.
    /// </exception>
    internal static (ContractModel? Model, ImmutableArray<ModelProblem> Problems) Build(
        INamedTypeSymbol contract, ContractValues values, CancellationToken cancellationToken = default)
    {
        var (model, problems, _, _, _) = BuildWithTypes(contract, values, recordCaseCandidates: true, cancellationToken);
        return (model, problems);
    }

    /// <summary>
    /// As <see cref="Build"/>, and also the enums, records and unions the contract uses, which the generated module
    /// declares beside its native model, each with the contract's own stream or parameter through which it is first
    /// reached. What compares the contracts of a compilation with each other asks for these: a contract whose rules met
    /// a type that cannot be found uses none, as what they read of it is not known. Left gives what the contract has no
    /// model for that the compiler reports, each a symbol in whose declaration the compiler reports it: with no problem,
    /// the compiler's errors there give the cause, and nothing of the analyzer's does. Unfound names the types the rules
    /// met that cannot be found and that the compiler reports, each once, in the order they were met. Only an
    /// exporter needs to record candidate case bases, so each caller says whether to. The analyzer reads the exporter's record of them.
    /// </summary>
    internal static (ContractModel? Model, ImmutableArray<ModelProblem> Problems, ImmutableArray<TypeUse> Types, ImmutableArray<ISymbol> Left, ImmutableArray<string> Unfound) BuildWithTypes(
        INamedTypeSymbol contract, ContractValues values, bool recordCaseCandidates, CancellationToken cancellationToken = default)
    {
        if (!values.Declares(contract))
        {
            throw new ArgumentException(
                $"Contract {contract.ToDisplayString()} is declared in the assembly {contract.ContainingAssembly?.Name}, " +
                "not in the compilation being read. A contract is read in the compilation that declares it.",
                nameof(contract));
        }

        var builder = new ContractModelBuilder(contract, values, recordCaseCandidates, cancellationToken);
        var model = builder.Read(contract);
        if (builder._unfound.Count > 0)
        {
            // A type that cannot be found leaves the contract's other problems unread, as they may depend on it. Its
            // exporter's name taken depends on nothing it uses, and is kept.
            var (problems, names, writers) = builder.Unknown(values);
            return (null, [.. builder._problems.Where(problem => problem.Rule == ContractRules.ExporterName), .. problems],
                ImmutableArray<TypeUse>.Empty, [.. builder._left, .. writers], names);
        }

        var reachedFrom = builder.ReachedFrom();
        var types = builder._order.Select(type => new TypeUse(type, reachedFrom[type])).ToImmutableArray();
        return builder._problems.Count == 0 && builder._left.Count == 0
            ? (model, ImmutableArray<ModelProblem>.Empty, types, ImmutableArray<ISymbol>.Empty, ImmutableArray<string>.Empty)
            : (null, Once(builder._problems), types, builder._left.ToImmutableArray(), ImmutableArray<string>.Empty);
    }

    internal static ITypeSymbol? ContractValueType(ISymbol symbol) => symbol switch
    {
        IParameterSymbol parameter => parameter.Type,
        IPropertySymbol { Type: INamedTypeSymbol { TypeArguments.Length: 1 } stream } => stream.TypeArguments[0],
        _ => null
    };

    // Read just the value being rebound. Other generated declarations may depend on a removed global alias, so
    // requiring the whole contract to validate in this comparison compilation would hide independent codec changes.
    internal static (ValueTypeModel? Type, Dictionary<string, NamedTypeModel> Definitions)? ValueCodec(
        INamedTypeSymbol contract, ISymbol use, ContractValues values, CancellationToken cancellationToken)
    {
        // A token has no wire value. A missing tuple means the binding could not be read.
        if (use is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Ordinary } } parameter &&
            Is(parameter.Type, values.CancellationToken))
            return (null, []);

        var builder = new ContractModelBuilder(contract, values, recordCaseCandidates: false, cancellationToken);
        var unitAllowed = use is IPropertySymbol { Type: INamedTypeSymbol stream } && builder.StreamKindOf(stream.OriginalDefinition) == StreamKind.Events;
        if (ContractValueType(use) is not { } value || builder.Value(value, use, unitAllowed) is not { } type)
            return null;

        // A conflict that matters only in one direction depends on the whole contract: on whether any of its streams
        // writes the record, or any of its methods or editables builds it. Read gives it. Here, a use that is itself one
        // of the contract's streams is written, and one that is a method's value or an editable's edit is decoded, so
        // such a conflict in its direction leaves it no codec, as any other conflict does. Any other use, a record's
        // field, is read for its wire definition only: that conflict does not change the definition, and is not asked of
        // it, whatever else of the contract writes or decodes the record. A method's argument is also asked its own
        // attribute, as ReadMethod asks it.
        if (use is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Ordinary } method } argument &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType, contract))
        {
            builder._decoded.Add(type);
            builder.DisallowedNullArgument(method, argument);
        }
        else if (use is IPropertySymbol { Type: INamedTypeSymbol streamed } property &&
            SymbolEqualityComparer.Default.Equals(property.ContainingType, contract) &&
            builder.StreamKindOf(streamed.OriginalDefinition) is { } kind)
        {
            builder._encoded.Add(type);
            if (kind == StreamKind.Editable)
                builder._decoded.Add(type);
        }
        builder.ReportNullabilityConflicts();
        if (builder.CodecDefinitions() is not { } definitions)
            return null;
        return (type, definitions);
    }

    private Dictionary<string, NamedTypeModel>? CodecDefinitions()
    {
        if (_problems.Count > 0 || _unfound.Count > 0 || _left.Count > 0)
            return null;
        var definitions = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var definition in _types.Values)
        {
            if (definition is null || definitions.ContainsKey(definition.Name))
                return null;
            definitions.Add(definition.Name, definition);
        }
        return definitions;
    }

    // Each cause is one problem, on the symbol that declares it, in words about that symbol, not about what reached it.
    // A rule reads only what the rules beneath it accept. What one of them refuses is unknown to every rule that reads
    // it, and those report nothing that depends on it; every other rule still reads the rest of that declaration. A
    // check that would conclude something of what is unknown takes it to be what reports nothing. The compiler is a rule
    // beneath only where it certainly reports the error, in the compilation's own source: where the analyzer cannot be
    // sure that the compiler refuses something, it reports it, even beside the compiler's error. So a contract with no
    // model always has a diagnostic, the compiler's or the analyzer's.
    //
    // A refused type, one that is not a value, is unknown as a whole: nothing in its declaration is read. A refused
    // member, name, annotation or key is unknown only to the checks that read it. Here:
    // - A type that cannot be found makes its whole contract unknown. Each rule reads a type through Meet, which notes
    //   one that is or holds a type that cannot be found, where the rule's verdict depends on the whole type, or through
    //   MeetDeclaration, which notes one that is such a type, where the verdict depends only on which declaration it is.
    //   A contract whose rules met one has no model, and none of its other problems is reported: it is OAHU045 where the
    //   compiler does not report the type, as Unknown says. A rule that refuses a type reads no further, so a type behind
    //   it is met once that problem is fixed; the contract has a diagnostic all the while.
    // - A type that is refused as a value is not read further: Value and Named return null, and a generic record or
    //   union is refused before its fields are read. A union's generic case is refused, once, whether reached through
    //   its union or alone (NotGeneric), and no rule reads it: ReadCases gives the cases that are read, to the fields,
    //   the rows and the case checks. The graph takes it as a case with no fields, which ends its union (Parts).
    // - A type parameter is refused by OAHU017 or OAHU004, where the generic method or contract is declared, the only
    //   places one can be met: a generic record, union or case is refused before it is read. Nothing else reads it: not
    //   a value's rules, a stream's, OAHU008, a parameter's name or OAHU013's count (IsTypeParameter).
    // - What the compiler certainly reports is left to it through LeaveToCompiler, which asks whether the compilation
    //   declares the symbol, as ModelProblem.Place does: is it in the compilation's own assembly? There, an empty name
    //   and a token's empty name are the compiler's. Anywhere else, as in a referenced project that does not compile or
    //   a file linked into one, each is the analyzer's, reported at the use.
    // - A name CheckName refuses by what it is made of, missing, not ASCII or not starting with a letter, takes part in
    //   no comparison: it has no key (ContractNames.Key), every grouping and lookup leaves it out, and a check that
    //   matches a C# name matches no missing one (ContractNames.Same). A token's empty name is not compared either
    //   (ReadMethod). A name declared twice is compared, and
    //   reported beside the compiler's error, as two streams, methods, fields or enum members, or a case with its
    //   union's name or its union's field's name: which of two members the compiler takes for one is its comparison,
    //   which this does not repeat, and the same names are reported where the compiler does not see them.
    // - CheckName reports the first rule a name breaks, and no other.
    // - Nullability is compared only where both sides have an annotation (SameType), and Held takes a field without one
    //   to hold nothing: OAHU038 reports the type that has none.
    // - CheckRow asks how a row implements its key only of a key it accepts.
    // - A type with its own contract's native name is OAHU022 there, and NativeNameClashes leaves that use out of both
    //   sides of its comparisons.
    // That leaves the duplicates: a symbol can have two declarations, as a partial type has and as source that does not
    // compile can give any type, and a rule that reads each declaration finds the same thing wrong at both. Each problem
    // is kept here once: one rule, on one symbol, with one message. So a message never names what reached the symbol.
    private static ImmutableArray<ModelProblem> Once(List<ModelProblem> problems)
    {
        var given = new Dictionary<ISymbol, HashSet<(string Rule, string Message)>>(SymbolEqualityComparer.Default);
        var once = ImmutableArray.CreateBuilder<ModelProblem>(problems.Count);
        foreach (var problem in problems)
        {
            if (!given.TryGetValue(problem.Symbol, out var ofSymbol))
                given.Add(problem.Symbol, ofSymbol = []);
            if (ofSymbol.Add((problem.Rule, problem.Message)))
                once.Add(problem);
        }

        return once.ToImmutable();
    }

    /// <summary>The interface's name without a leading <c>I</c> that an upper-case letter follows.</summary>
    internal static string NativeName(string interfaceName) =>
        interfaceName.Length > 1 && interfaceName[0] == 'I' && interfaceName[1] is >= 'A' and <= 'Z'
            ? interfaceName.Substring(1)
            : interfaceName;

    private ContractModel Read(INamedTypeSymbol contract)
    {
        CheckInterface(contract);

        var streams = ImmutableArray.CreateBuilder<StreamModel>();

        // The members in declaration order: each method, and each editable, whose edit is a member at its place. A
        // method's value is read only after every stream's, so that the types are reached streams first, then members,
        // whichever is declared first.
        var declared = new List<(ISymbol Member, int EditedStream)>();

        // The names of the streams and methods, for the rule that no two are equal. An editable and its own edit are
        // one name.
        var named = new List<ISymbol>();

        // Declaration order across properties and methods is the order of the methods, a property's getter at its
        // place.
        foreach (var member in contract.GetMembers())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (member)
            {
                case IMethodSymbol { MethodKind: MethodKind.PropertyGet, AssociatedSymbol: IPropertySymbol property }:
                    if (ReadStream(property, streams, declared))
                        named.Add(property);
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method:
                    named.Add(method);
                    declared.Add((method, -1));
                    break;
                case IMethodSymbol
                {
                    MethodKind: MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or
                    MethodKind.EventRaise
                }:
                    // Reported with the property or the event.
                    break;
                case IMethodSymbol { IsImplicitlyDeclared: true }:
                    // The compiler's own, such as the static constructor it writes for a static field's initializer:
                    // the member it is for is reported.
                    break;
                case IMethodSymbol other:
                    Problem(ContractRules.StreamsAndMethodsOnly, other,
                        $"{other.ToDisplayString()} is not a stream or a method. A contract declares streams and methods only.");
                    break;
                case IPropertySymbol { GetMethod: null } property:
                    Problem(ContractRules.StreamShape, property,
                        $"Stream {property.Name} has no getter. A stream is a get-only property.");
                    break;
                case IPropertySymbol:
                    // Read through its getter, at its place in the methods' order.
                    break;
                case INamedTypeSymbol:
                    // Reported with the interface.
                    break;
                case IEventSymbol:
                    Problem(ContractRules.StreamsAndMethodsOnly, member,
                        $"{member.Name} is not a stream or a method. A contract declares streams and methods only: use " +
                        "an IOahuEvents<T> stream instead of a C# event.");
                    break;
                default:
                    Problem(ContractRules.StreamsAndMethodsOnly, member,
                        $"{member.Name} is not a stream or a method. A contract declares streams and methods only.");
                    break;
            }
        }

        var members = ImmutableArray.CreateBuilder<MemberModel>();
        foreach (var (member, editedStream) in declared)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (member is IMethodSymbol method)
                ReadMethod(method, members);
            else
                members.Add(new MemberModel(members.Count, MemberKind.Edit, member.Name, null, editedStream, false, false));
        }

        CheckMemberNames(named);
        CheckAnnotations(contract, contract.GetMembers().SelectMany(member => member switch
        {
            IPropertySymbol property => [(property, property.Type)],
            IMethodSymbol { MethodKind: MethodKind.Ordinary } method =>
                method.Parameters.Select(parameter => ((ISymbol)parameter, parameter.Type)),
            _ => Enumerable.Empty<(ISymbol, ITypeSymbol)>(),
        }));

        ReportNullabilityConflicts();

        var types = _order.Select(type => _types[type]).Where(type => type is not null).Select(type => type!).ToImmutableArray();
        CheckTypeNames();
        CheckAcrossTypes();
        var qualifiedName = QualifiedName(contract);
        CheckQualifiedNames(contract, qualifiedName);
        var referencedTypes = _order.Where(type => !_values.Declares(type)).Select(type => type.Name).ToImmutableArray();
        var model = new ContractModel(NativeName(contract.Name), streams.ToImmutable(), members.ToImmutable(), types, qualifiedName,
            Namespace(contract), IsPublic(contract), ExternAliases(types), referencedTypes, ClassesWithoutBase());
        MeetDecodedConstructors(model);
        return model;
    }

    // A base added to a partial class can change the lookup of a name inside a record or its containing types.
    // Record where a base chain could grow, including a partial ancestor reached through a source-declared base.
    private ImmutableArray<string> ClassesWithoutBase()
    {
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var names = new List<string>();
        var scopes = new Stack<INamedTypeSymbol>(_qualifiedScopes);
        foreach (var used in _order.Append(_contract))
        {
            if (used.ContainingType is { } scope)
                scopes.Push(scope);
        }

        while (scopes.Count > 0)
        {
            var type = scopes.Pop().OriginalDefinition;
            if (!visited.Add(type) || !_values.Declares(type))
                continue;

            // Lookup in a handwritten base list can itself inherit a name from an enclosing class.
            if (type.ContainingType is { } outer)
                scopes.Push(outer);
            if (type.BaseType is { SpecialType: not SpecialType.System_Object } parent)
            {
                scopes.Push(parent);
                foreach (var part in type.DeclaringSyntaxReferences)
                {
                    if (part.GetSyntax(_cancellationToken) is TypeDeclarationSyntax { BaseList.Types: { Count: > 0 } bases })
                    {
                        foreach (var qualifier in Qualifiers(bases[0].Type))
                            scopes.Push(qualifier);
                    }
                }
            }
            else if (type.TypeKind == TypeKind.Class && !type.IsStatic && type.BaseType?.SpecialType == SpecialType.System_Object &&
                IsPartial(type) && CanHaveUnseenParts(type, _values, _cancellationToken))
                names.Add(ExporterGenerator.MetadataName(type));
        }

        return [.. names.OrderBy(name => name, StringComparer.Ordinal)];
    }

    // A qualified name can inherit a member through a class outside the field's enclosing types.
    private IEnumerable<INamedTypeSymbol> Qualifiers(TypeSyntax type)
    {
        foreach (var (name, model) in _lookup.Names(type))
        {
            if (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name &&
                model.GetSymbolInfo(qualified.Left, _cancellationToken).Symbol is INamedTypeSymbol scope)
                yield return scope;
        }
    }

    private void CheckInterface(INamedTypeSymbol contract)
    {
        CheckName(contract, "Contract", isType: true);
        if (contract.IsGenericType)
        {
            Problem(ContractRules.NotGeneric, contract,
                $"Contract {contract.Name} is generic, or declared in a generic type. Neither a contract nor a type it is nested " +
                "in has type parameters: declare one for each type.");
        }

        if (!IsAccessible(contract))
        {
            Problem(ContractRules.Accessible, contract,
                $"Contract {contract.Name} is not accessible to generated code. A contract is public or internal and not " +
                "file-local, and so is every type it is nested in: generated code is in a file of its own.");
        }

        foreach (var nested in contract.GetTypeMembers())
        {
            Problem(ContractRules.NoNestedTypes, nested,
                $"Contract {contract.Name} declares the type {nested.Name}. A contract declares no type inside it: " +
                "declare its records, unions and enums beside it.");
        }

        if (IsPartial(contract))
        {
            Problem(ContractRules.OneDeclaration, contract,
                $"Contract {contract.Name} is partial. A contract is one declaration, so that its members have one order.");
        }

        foreach (var extended in contract.Interfaces)
        {
            // Listing a base interface breaks this rule even if its declaration cannot be found.
            Problem(ContractRules.OneDeclaration, contract,
                $"Contract {contract.Name} extends {extended.ToDisplayString()}. A contract extends no interface: " +
                "declare every member on the contract itself.");
        }

        if (ExporterNameProblem(contract, ExporterNameTakers(contract, _values.ExportersWritten, _cancellationToken)) is { } taken)
            _problems.Add(taken);
    }

    /// <summary>
    /// The problem that what is given takes the contract's exporter's name, as <see cref="ExporterNameTakers"/> finds
    /// them, or null when nothing does. It names the first, and shows each that is declared in source.
    /// </summary>
    internal static ModelProblem? ExporterNameProblem(INamedTypeSymbol contract, ImmutableArray<(ISymbol Taker, Location At)> takers)
    {
        if (takers.IsEmpty)
            return null;

        var (taker, at) = takers[0];
        var exporter = Exporter(contract);
        var where = at.IsInSource ? $"at {NoExporter.Place(at)}" : $"in its module {ModuleOf(taker, at)}";
        return new ModelProblem(ContractRules.ExporterName, contract,
            $"Contract {contract.ToDisplayString()}'s exporter is {exporter}, and the project declares the " +
            $"{NoExporter.Kind(taker)} {exporter} as well, {where}. The app constructs the exporter " +
            $"by that name, so the generator does not choose another: rename the {NoExporter.Kind(taker)} or the interface.",
            [], [.. takers.Select(each => each.At).Where(location => location.IsInSource)]);
    }

    /// <summary>
    /// The exporter's full name: the contract's namespace, then its native name and <c>Exporter</c>, as
    /// <c>App.ScreenExporter</c>.
    /// </summary>
    internal static string Exporter(INamedTypeSymbol contract) =>
        Namespace(contract) is { Length: > 0 } space
            ? $"{space}.{NoExporter.Exporter(NativeName(contract.Name))}"
            : NoExporter.Exporter(NativeName(contract.Name));

    /// <summary>
    /// What takes the contract's exporter's full name in the contract's assembly, each with a place it is declared, in
    /// the order of those places, those in source first, then those of a module linked into the assembly, by the
    /// module's name: a namespace of that name, or a type of it that the exporter's file sees, one with no
    /// type parameters that is not file-local. Where the compilation can have the exporters the generator wrote, as the
    /// analyzer's has, the exporter as the generator writes it is not one of them. The generator's own input has no
    /// exporter, so there a class that looks like one, as a generated file copied into source, takes the name. The
    /// exporter is a class that is not partial, so any of these is the compiler's error, CS0101 or CS0260, beside it, whatever
    /// another generator adds, and the generator writes no exporter there. A type or namespace of a referenced assembly
    /// is not the assembly's: the exporter hides it, which is no error. The generator does not
    /// see a declaration that another generator writes in its ordinary output. The analyzer does, beside the exporter
    /// the generator wrote: the compiler makes one class of the two, with two declarations, and the place given is the
    /// one that is not in the exporter's file.
    /// </summary>
    internal static ImmutableArray<(ISymbol Taker, Location At)> ExporterNameTakers(
        INamedTypeSymbol contract, bool exportersWritten, CancellationToken cancellationToken)
    {
        var own = OwnFile(contract);
        var takers = new List<(ISymbol Taker, Location At)>();
        foreach (var member in ExporterNameMembers(contract))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (exportersWritten && member is INamedTypeSymbol { DeclaringSyntaxReferences.Length: 1 } type && ExporterEmitter.IsExporter(type))
                continue;

            // A member of the assembly's namespace is declared in its source or in a linked module, whose place is in
            // metadata. Of a namespace in both, the place in source is given.
            var places = member.Locations;
            takers.Add((member, places.FirstOrDefault(location => location.SourceTree is { } tree && !IsOwnFile(tree, own)) ?? places[0]));
        }

        return
        [
            .. takers.OrderBy(taker => taker.At.IsInSource ? 0 : 1)
                .ThenBy(taker => taker.At.SourceTree?.FilePath ?? ModuleOf(taker.Taker, taker.At), StringComparer.Ordinal)
                .ThenBy(taker => taker.At.SourceSpan.Start),
        ];
    }

    /// <summary>
    /// What the contract's assembly declares with the full name of the contract's exporter, which the exporter's file
    /// would see beside it: a namespace of that name, or a type of it with no type parameters that is not file-local,
    /// the exporter itself among them where it is written. A generic type's name has its arity, and a file-local type
    /// is seen in its own file alone. The contract's namespace is read as its assembly has it, across the assembly's
    /// modules: the source module's alone does not have what a linked module declares. A type or namespace of a
    /// referenced assembly is not the assembly's.
    /// </summary>
    internal static IEnumerable<ISymbol> ExporterNameMembers(INamedTypeSymbol contract)
    {
        var spaces = new Stack<string>();
        for (var space = contract.ContainingNamespace; space is { IsGlobalNamespace: false }; space = space.ContainingNamespace)
            spaces.Push(space.Name);
        INamespaceSymbol? assembly = contract.ContainingAssembly.GlobalNamespace;
        while (assembly is not null && spaces.Count > 0)
        {
            var part = spaces.Pop();
            assembly = assembly.GetNamespaceMembers().FirstOrDefault(each => each.Name == part);
        }

        return assembly?.GetMembers(NoExporter.Exporter(NativeName(contract.Name)))
            .Where(member => member is INamespaceSymbol or INamedTypeSymbol { Arity: 0, IsFileLocal: false }) ?? [];
    }

    /// <summary>
    /// The end of the path of the file Oahu's generator writes the contract's exporter in: its generator's name and the
    /// file's name, as the compiler names a generated file.
    /// </summary>
    internal static string OwnFile(INamedTypeSymbol contract) =>
        "/" + typeof(ExporterGenerator).FullName + "/" + NoExporter.Exporter(NativeName(contract.Name)) + ".g.cs";

    /// <summary>Whether the file's path ends as the one Oahu's generator writes the exporter in.</summary>
    internal static bool IsOwnFile(SyntaxTree tree, string own) =>
        tree.FilePath.Replace('\\', '/').EndsWith(own, StringComparison.Ordinal);

    // The name of the module that declares what has no place in source: its place's module, which a namespace in
    // more than one module has as well.
    private static string ModuleOf(ISymbol symbol, Location at) => at.MetadataModule?.Name ?? symbol.ContainingModule?.Name ?? "";

    // Whether the type and every type it is nested in are public or internal, and not file-local.
    private static bool IsAccessible(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal) || current.IsFileLocal)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Whether another source generator can write a part of the type that Oahu's generator does not see: whether the
    /// compilation being read declares it, it is not file-local or in a file-local type, and every type it is nested in
    /// is partial. A type of a referenced project has syntax too, in that project's compilation, where no generator of
    /// this one writes. A file-local type's parts are all in one file, which no generator writes, and its metadata name
    /// has its file's path in it. A part of a type nested in one that is not partial is in that type's one declaration,
    /// which no generator writes either. The builder counts the interfaces this says, and the analyzer names them, and
    /// compares a type's own declarations only where this says so.
    /// </summary>
    internal static bool CanHaveUnseenParts(INamedTypeSymbol type, ContractValues values, CancellationToken cancellationToken)
    {
        if (!values.Declares(type) || InFileLocalType(type))
            return false;

        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            if (!IsPartial(outer, cancellationToken))
                return false;
        }

        return true;
    }

    // Whether one of the type's declarations is partial. A type of a referenced assembly has no syntax, and is not.
    private bool IsPartial(INamedTypeSymbol type) => IsPartial(type, _cancellationToken);

    private static bool IsPartial(INamedTypeSymbol type, CancellationToken cancellationToken) =>
        type.DeclaringSyntaxReferences.Length > 1 || type.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax declaration &&
            declaration.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PartialKeyword)));

    // The rules every member keeps, whatever it is. Returns whether it keeps them.
    private bool CheckMember(ISymbol member, string what)
    {
        var kept = true;
        if (member.IsStatic)
        {
            Problem(ContractRules.StreamsAndMethodsOnly, member,
                $"{what} {member.Name} is static. A contract has no static members.");
            kept = false;
        }
        else if (!member.IsAbstract)
        {
            Problem(ContractRules.NoDefaultImplementations, member,
                $"{what} {member.Name} has a body. A contract's members have no default implementations: the view model " +
                "implements every member.");
            kept = false;
        }

        if (member.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
        {
            Problem(ContractRules.AccessibleMembers, member,
                $"{what} {member.Name} is not accessible to generated code. A member is public, internal or protected " +
                "internal.");
            kept = false;
        }

        return kept;
    }

    // Reads a stream, and lists an editable's edit among the members. Returns whether it is known to be a stream,
    // whatever its value: only then is its name one of the members' names.
    private bool ReadStream(
        IPropertySymbol property, ImmutableArray<StreamModel>.Builder streams, List<(ISymbol Member, int EditedStream)> declared)
    {
        if (property.IsIndexer)
        {
            Problem(ContractRules.StreamsAndMethodsOnly, property,
                "A contract declares no indexer. Use a keyed list or a method.");
            return false;
        }

        // A type parameter is refused where it is declared, and not judged: neither its name nor its name beside the
        // other members' is read. What every member keeps does not depend on the type, and is still read. The stream's
        // kind is which declaration its type is, and its value is read as a value.
        MeetDeclaration(property.Type, property);
        if (IsTypeParameter(property.Type))
        {
            CheckMember(property, "Property");
            return false;
        }

        StreamKind? kind = property.Type is INamedTypeSymbol { IsGenericType: true } type ? StreamKindOf(type.OriginalDefinition) : null;
        if (kind is null)
        {
            Problem(ContractRules.StreamsAndMethodsOnly, property,
                $"Property {property.Name} is not a stream. A contract's property is a stream: its type is {StreamTypes}. " +
                "For something the screen asks for, declare a method.");
            return false;
        }

        var kept = CheckMember(property, "Stream");
        CheckName(property, "Stream");

        if (property.SetMethod is { } setter)
        {
            Problem(ContractRules.StreamShape, property,
                $"Stream {property.Name} has {(setter.IsInitOnly ? "an init accessor" : "a setter")}. A stream is a get-only property.");
            kept = false;
        }

        var of = ((INamedTypeSymbol)property.Type).TypeArguments[0];
        var nullable = of is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } ||
            (of.IsReferenceType && of.NullableAnnotation == NullableAnnotation.Annotated);
        var maybeNull = MayReturnNull(property);
        var nullableStream = property.Type.NullableAnnotation == NullableAnnotation.Annotated;
        if (nullableStream || maybeNull)
        {
            // A row and OahuUnit are never nullable, and a value that is nullable already cannot be made so. Such a
            // stream is not told to make its value nullable.
            Problem(ContractRules.StreamShape, property,
                $"Stream {property.Name} is nullable. A stream is never null: " +
                (maybeNull
                    ? "remove [MaybeNull]" + (nullableStream ? " and the `?` on the stream." : ".")
                    : kind == StreamKind.KeyedList || nullable || Is(of, _values.Unit)
                    ? $"write {property.Type.Name}<T>, without the `?`."
                    : $"for a value that may be absent, make the value nullable, as in {property.Type.Name}<T?>."));
            kept = false;
        }

        // A keyed list's row is never null either. Only the compiler's warning keeps a reference row from being nullable,
        // and a project may turn that warning off or not see it, with nullable reference types disabled. The row is not
        // read yet: whether it is a row is asked below, once it is.
        if (kind == StreamKind.KeyedList && !ContractChecks.KeyedListRow(rowNullable: nullable, rowRead: false, rowIsRow: false).IsEmpty)
        {
            Problem(ContractRules.StreamShape, property,
                $"Keyed list {property.Name}'s row is nullable. A row is never null: write the row's type without the `?`, " +
                "and remove a row from the list rather than make it null.");
            kept = false;
        }

        // Whether a property returns by reference is on the property, not on its type, so the stream's kind passes it.
        if (property.ReturnsByRef || property.ReturnsByRefReadonly)
        {
            Problem(ContractRules.StreamShape, property,
                $"Stream {property.Name} returns by reference. A stream's property returns the stream itself: write it " +
                $"without `{(property.ReturnsByRefReadonly ? "ref readonly" : "ref")}`.");
            kept = false;
        }

        var value = MemberValue(of, property, unitAllowed: kind == StreamKind.Events);
        if (value is not null)
            _encoded.Add(value);
        if (kind == StreamKind.Editable && value is not null)
            _decoded.Add(value);

        // A keyed list's row is a row, a record or a union that implements IOahuKeyed. The keyed list's own constraint
        // tells the compiler so of a struct, and of a class. The model is also read from source that breaks the
        // constraint, which does not compile, so it checks it itself. A nullable row is the stream's shape, refused above,
        // so the row is asked of its type without the ?. A value that is not one at all is already a problem, and only
        // that: its rules as a row are not asked. The row's own rules are its type's, as CheckRow says.
        if (kind == StreamKind.KeyedList)
        {
            var row = of is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapped
                ? wrapped.TypeArguments[0]
                : of.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (ContractChecks.KeyedListRow(rowNullable: nullable, rowRead: value is not null, rowIsRow: IsKeyed(row))
                .Any(finding => finding.Problem == ContractChecks.ShapeProblem.NotARow))
            {
                MeetInterfaces(row);
                Problem(ContractRules.Rows, property,
                    $"Keyed list {property.Name}'s row is {row.ToDisplayString()}, which is not a row. A keyed list's row " +
                    "is a record or a union that implements IOahuKeyed, whose Key tells one row from another.");
            }
        }

        if (!kept || value is null)
            return true;

        var number = streams.Count;
        streams.Add(new StreamModel(number, kind.Value, property.Name, value));
        if (kind == StreamKind.Editable)
            declared.Add((property, number));
        return true;
    }

    private StreamKind? StreamKindOf(INamedTypeSymbol definition)
    {
        if (Is(definition, _values.State))
            return StreamKind.State;
        if (Is(definition, _values.Editable))
            return StreamKind.Editable;
        if (Is(definition, _values.Events))
            return StreamKind.Events;
        if (Is(definition, _values.KeyedList))
            return StreamKind.KeyedList;
        return null;
    }

    private static bool MayReturnNull(IPropertySymbol property) =>
        HasMaybeNull(property.GetAttributes()) ||
        (property.GetMethod is { } getter && HasMaybeNull(getter.GetReturnTypeAttributes()));

    private static bool AcceptsNull(IPropertySymbol property) =>
        HasAllowNull(property.GetAttributes()) ||
        (property.SetMethod is { Parameters.Length: 1 } setter && HasAllowNull(setter.Parameters[0].GetAttributes()));

    private static bool RequiredReference(ITypeSymbol type) =>
        type.IsReferenceType && !IsTypeParameter(type) && type.NullableAnnotation == NullableAnnotation.NotAnnotated;

    // Whether the value's wire type has a presence byte: a nullable reference type or a nullable value type.
    private static bool NullableWire(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } ||
        (type.IsReferenceType && !IsTypeParameter(type) && type.NullableAnnotation == NullableAnnotation.Annotated);

    // Called once every value is read, by whatever then asks whether there is a problem.
    private void ReportNullabilityConflicts()
    {
        Dictionary<INamedTypeSymbol, (ISymbol Use, INamedTypeSymbol? From)>? decoded = null, written = null;
        foreach (var (type, symbol, message, owner, writes) in _nullabilityConflicts.Where(conflict => !_refusedValues.Contains(conflict.Type)))
        {
            if (owner is null)
            {
                Problem(ContractRules.NullableReferenceTypes, symbol, message);
                continue;
            }

            var ways = writes ? written ??= Ways(_encoded) : decoded ??= Ways(_decoded);
            if (ways.ContainsKey(owner))
                _problems.Add(new ModelProblem(ContractRules.NullableReferenceTypes, symbol, message, Way(ways, owner)));
        }

        _nullabilityConflicts.Clear();

        // A conflict of a record's input is placed on a way in its direction, not on the first use of the record, which
        // may be one that goes only the other way.
        static IEnumerable<ISymbol> Way(Dictionary<INamedTypeSymbol, (ISymbol Use, INamedTypeSymbol? From)> ways, INamedTypeSymbol? type)
        {
            while (type is not null)
            {
                (var use, type) = ways[type];
                yield return use;
            }
        }
    }

    // The records and unions the given values reach, the ones the exporter decodes or the ones it writes, each with the
    // use it is first reached through and the type that holds that use, or null for a member's own value. The values
    // are taken in the contract's declaration order, not the order they are read in, which reads every stream before
    // any method: the members in order, a stream at its getter's place, a method's parameters in order. Each one's
    // types are taken breadth first, so the way to a type is the first use in that direction in the source.
    private Dictionary<INamedTypeSymbol, (ISymbol Use, INamedTypeSymbol? From)> Ways(List<ValueTypeModel> roots)
    {
        var places = new Dictionary<ISymbol, int>(SymbolEqualityComparer.Default);
        var members = _contract.GetMembers();
        for (var index = 0; index < members.Length; index++)
        {
            if (members[index] is IMethodSymbol { MethodKind: MethodKind.PropertyGet, AssociatedSymbol: { } property })
                places[property] = index;
            else if (members[index] is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
                places[method] = index;
        }

        var ways = new Dictionary<INamedTypeSymbol, (ISymbol Use, INamedTypeSymbol? From)>(SymbolEqualityComparer.Default);
        var pending = new Queue<INamedTypeSymbol>();
        foreach (var root in roots.OrderBy(Place))
        {
            Visit(root, null);
            while (pending.Count > 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var from = pending.Dequeue();
                var read = _types[from]!;
                foreach (var field in read.Fields.Concat(read.Cases.SelectMany(@case => @case.Fields)))
                    Visit(field.Type, from);
            }
        }

        return ways;

        void Visit(ValueTypeModel value, INamedTypeSymbol? from)
        {
            if (_bindings.TryGetValue(value, out var binding) && _types.TryGetValue(binding.Type, out var read) && read is not null &&
                !ways.ContainsKey(binding.Type))
            {
                ways.Add(binding.Type, (binding.Use, from));
                pending.Enqueue(binding.Type);
            }
        }

        // A value bound to no member of the contract comes last, in the order it was read.
        (int Member, int Parameter) Place(ValueTypeModel value) =>
            !_bindings.TryGetValue(value, out var binding) ? (int.MaxValue, 0) : binding.Use switch
            {
                IParameterSymbol parameter when places.TryGetValue(parameter.ContainingSymbol, out var place) => (place, parameter.Ordinal),
                IPropertySymbol property when places.TryGetValue(property, out var place) => (place, 0),
                _ => (int.MaxValue, 0),
            };
    }

    // Reported once every value is read, and not for a value whose type is refused, as _nullabilityConflicts says. A
    // record's positional property that accepts or may return null, of a value whose wire type has no presence byte: the
    // writer reads the property and refuses the null. Only where generated code writes the record, its owner: a record
    // the exporter only decodes is built by its constructor, and generated code never reads or sets its properties.
    private void ConflictingNullability(IPropertySymbol property, INamedTypeSymbol record, bool accepts, bool returns, INamedTypeSymbol owner) =>
        _nullabilityConflicts.Add((property.Type, property,
            $"Field {record.Name}.{property.Name} " +
            (accepts && returns
                ? $"accepts and may return null, but its wire type has no ?, so a stream that writes {record.Name} would fault when {property.Name} is null. "
                : accepts
                ? $"accepts null, but its wire type has no ?, so the app can set {property.Name} to null, and a stream that writes {record.Name} would fault. "
                : $"may return null, but its wire type has no ?, so a stream that writes {record.Name} would fault when {property.Name} returns null. ") +
            "Declare a nullable type to carry null, or remove " +
            (accepts && returns ? "[AllowNull] and [MaybeNull]." : accepts ? "[AllowNull]." : "[MaybeNull]."),
            owner, Written: true));

    // A record's input that accepts null, of a value whose wire type has no presence byte: the app can build the record
    // with null, and the writer refuses it. Only where generated code writes the record, its owner: a record the exporter
    // only decodes is built from a value the wire always has, and never written.
    private void AcceptedNull(IParameterSymbol input, INamedTypeSymbol record, INamedTypeSymbol owner) =>
        _nullabilityConflicts.Add((input.Type, input,
            $"Parameter {record.Name}.{input.Name} accepts null, but its wire type has no ?, so the app can build " +
            $"{record.Name} with a null {input.Name}, and a stream that writes {record.Name} would fault. Declare a " +
            "nullable type to carry null, or remove [AllowNull].",
            owner, Written: true));

    // An input that disallows null, of a value whose wire type has a presence byte: native code can send no value, and
    // generated code passes the null it decodes. Of a record's input, only where generated code builds the record, its
    // owner: a record the exporter only writes is never built from the wire.
    private void DisallowedNull(ISymbol symbol, ITypeSymbol type, string subject, string consequence, INamedTypeSymbol? owner) =>
        _nullabilityConflicts.Add((type, symbol,
            $"{subject} disallows null, but its wire type has ?, so native code can send no value and {consequence}. " +
            "Remove the ? to require a value, or remove [DisallowNull].", owner, Written: false));

    // A method's argument that disallows null on a nullable value: the method would get the null native code sends. Read
    // by ReadMethod, and by ValueCodec for an argument read alone. [NotNull] on a value parameter is a postcondition: the
    // method itself refuses null, so it is not read. A parameter refused for its modifier is not read either.
    private void DisallowedNullArgument(IMethodSymbol method, IParameterSymbol parameter)
    {
        if (parameter.RefKind == RefKind.None && !parameter.IsParams &&
            NullableWire(parameter.Type) && HasDisallowNull(parameter.GetAttributes()))
            DisallowedNull(parameter, parameter.Type, $"Parameter {method.Name}.{parameter.Name}", "the method would get null", owner: null);
    }

    private static bool HasMaybeNull(ImmutableArray<AttributeData> attributes) =>
        HasAttribute(attributes, "System.Diagnostics.CodeAnalysis.MaybeNullAttribute");

    private static bool HasAllowNull(ImmutableArray<AttributeData> attributes) =>
        HasAttribute(attributes, "System.Diagnostics.CodeAnalysis.AllowNullAttribute");

    private static bool HasDisallowNull(ImmutableArray<AttributeData> attributes) =>
        HasAttribute(attributes, "System.Diagnostics.CodeAnalysis.DisallowNullAttribute");

    private static bool HasAttribute(ImmutableArray<AttributeData> attributes, string name) =>
        attributes.Any(attribute => attribute.AttributeClass?.ToDisplayString() == name &&
            attribute.AttributeConstructor is { Parameters.Length: 0 });

    // Reads a method, and lists it among the members if it keeps every rule.
    private void ReadMethod(IMethodSymbol method, ImmutableArray<MemberModel>.Builder members)
    {
        var kept = CheckMember(method, "Method");
        CheckName(method, "Method");
        if (method.IsGenericMethod)
        {
            Problem(ContractRules.NoGenericMethods, method,
                $"Method {method.Name} is generic. Every type a method takes is known when the contract is generated: " +
                "declare one method for each type, or take a union.");
            kept = false;
        }

        // What a method returns is void, Task or something else, which declaration it is. Its values are read as values.
        MeetDeclaration(method.ReturnType, method);

        var isTask = Is(method.ReturnType, _values.Task);
        var maybeNullTask = isTask && HasMaybeNull(method.GetReturnTypeAttributes());
        var returnsTask = isTask && method.ReturnNullableAnnotation != NullableAnnotation.Annotated && !maybeNullTask;
        if (method.ReturnsByRef || method.ReturnsByRefReadonly || (!method.ReturnsVoid && !returnsTask && !IsTypeParameter(method.ReturnType)))
        {
            Problem(ContractRules.MethodReturns, method, maybeNullTask && !method.ReturnsByRef && !method.ReturnsByRefReadonly
                ? $"Method {method.Name} may return null. A Task method returns a non-nullable Task: remove [MaybeNull]" +
                    (method.ReturnNullableAnnotation == NullableAnnotation.Annotated ? " and the `?` on Task." : ".")
                : $"Method {method.Name} returns {(method.ReturnsByRef || method.ReturnsByRefReadonly ? "by reference" : method.ReturnType.ToDisplayString())}. " +
                "A method returns void or Task: publish a result through a stream.");
            kept = false;
        }

        var parameters = method.Parameters;
        var tokens = parameters.Where(parameter => Is(parameter.Type, _values.CancellationToken)).ToArray();
        // A token with no name, as in `Task Save(CancellationToken);`, is the compiler's to report: a contract is always
        // the compilation's own. No rule of names reads a token's name, which native code never sees, so this is what
        // withholds the model from a method whose one token keeps every other rule. Beside a second token it is left to
        // the compiler all the same, and the count of tokens is reported on the method.
        foreach (var unnamed in tokens.Where(token => token.Name.Length == 0))
            LeaveToCompiler(unnamed);

        // Each cause is reported, in one build: none of them reads another. Several tokens are a problem of the method.
        // A void method that takes a token is one problem, on its token, or on the method when it takes several. A token
        // that a value follows, or that has a default value, is a problem of that token, each once. A token that only
        // another token follows is not before a value: that it is not last is the count's problem, and reported as that.
        if (tokens.Length > 1)
            TokenProblem(method, "takes more than one token");

        foreach (var token in tokens)
        {
            if (parameters.Skip(token.Ordinal + 1).Any(parameter => !Is(parameter.Type, _values.CancellationToken)))
                TokenProblem(token, "takes its token before its value");
        }

        if (method.ReturnsVoid && tokens.Length > 0)
            TokenProblem(tokens.Length == 1 ? tokens[0] : method,
                "returns void and takes a token: its work is over when it returns, so there is nothing to cancel");

        foreach (var token in tokens)
        {
            if (token.HasExplicitDefaultValue || token.IsOptional)
                TokenProblem(token, "gives its token a default value");
        }

        if (method.IsVararg)
        {
            Problem(ContractRules.NoParameterModifiers, method,
                $"Method {method.Name} takes a variable argument list. A method's parameters are the ones it declares, " +
                "each with no modifier: native code sends one value at most.");
            kept = false;
        }

        var values = parameters.Where(parameter => !Is(parameter.Type, _values.CancellationToken)).ToArray();
        foreach (var parameter in parameters)
        {
            if (parameter.RefKind != RefKind.None || parameter.IsParams)
            {
                Problem(ContractRules.NoParameterModifiers, parameter,
                    $"Parameter {parameter.Name} of {method.Name} is {(parameter.IsParams ? "params" : parameter.RefKind.ToString().ToLowerInvariant())}. " +
                    "A parameter has no modifier: nothing comes back through a parameter, and the value is sent once.");
                kept = false;
            }
        }

        foreach (var parameter in values)
        {
            if (!IsTypeParameter(parameter.Type))
                CheckName(parameter, "Parameter");

            // A parameter refused for its modifier is unknown to the checks that read it: its nullability is not read.
            // Nor is that of one whose type is refused, which is known once the type is read, below. [AllowNull] on a
            // required argument is not read: the exporter only decodes it, and the wire always has a value for it.
            DisallowedNullArgument(method, parameter);

            if (parameter.HasExplicitDefaultValue || parameter.IsOptional)
            {
                Problem(ContractRules.NoOptionalParameters, parameter,
                    $"Parameter {parameter.Name} of {method.Name} is optional. Native code always sends the value: take a " +
                    "nullable value and treat null as not given, or declare a second method.");
                kept = false;
            }
        }

        var known = values.Count(parameter => !IsTypeParameter(parameter.Type));
        if (known > 1)
        {
            Problem(ContractRules.OneValue, method,
                $"Method {method.Name} takes {known} values. A method takes one value at most: take a record of them.");
            kept = false;
        }

        // Every value is read, so that each one that is not a value is reported, whatever else is wrong.
        var types = values.Select(parameter => MemberValue(parameter.Type, parameter, unitAllowed: false)).ToArray();
        if (types.Any(type => type is null))
            kept = false;
        _decoded.AddRange(types.OfType<ValueTypeModel>());

        var value = values.Length == 1 && types[0] is { } only ? new ParameterModel(values[0].Name, only) : null;

        if (kept)
        {
            members.Add(new MemberModel(members.Count, MemberKind.Method, method.Name, value, null, returnsTask,
                tokens.Length == 1));
        }

        void TokenProblem(ISymbol on, string problem)
        {
            Problem(ContractRules.Token, on,
                $"Method {method.Name} {problem}. A Task method may take one CancellationToken, as its last parameter, " +
                "with no default value.");
            kept = false;
        }
    }

    // No two streams or methods have equal names, compared ignoring letter case and underscores. Two the compiler
    // refuses as one member declared twice are reported too, beside its error: overloads, which compile, are reported
    // all the same, and telling them from a duplicate is the compiler's comparison, which this does not repeat.
    private void CheckMemberNames(List<ISymbol> named)
    {
        foreach (var finding in ContractChecks.MemberNames([.. named.Select(member => member.Name)]))
        {
            var (first, other) = (named[finding.First], named[finding.At]);
            Problem(ContractRules.MemberNames, other,
                $"{Describe(other)} {other.Name} has the name of {Describe(first)} {first.Name}, compared ignoring letter " +
                "case and underscores. Native code calls and names each by its name alone: give each its own name.");
        }
    }

    private static string Describe(ISymbol member) => member is IPropertySymbol ? "Stream" : "Method";

    // No two of the enums, records and unions a contract uses have equal names, and none has the contract's native name,
    // compared ignoring letter case and underscores: the contract's native model and its types are in one generated
    // module. Neither type breaks the rule alone: the contract does, by using both, so the problem is on the stream or
    // parameter through which it reaches the second. A type with the contract's native name is the first of its name to
    // be reached, and the problem is on the stream or parameter through which the contract reaches it. The messages name
    // the contract and the types in full, through ShownMessages, which names any two that the contract's messages of
    // the rule show alike with their assemblies.
    private void CheckTypeNames()
    {
        var native = NativeName(_contract.Name);
        Dictionary<INamedTypeSymbol, ISymbol>? reachedFrom = null;
        var messages = new ShownMessages<ISymbol>();
        foreach (var finding in ContractChecks.TypeNames(native, [.. _order.Select(type => type.Name)]))
        {
            reachedFrom ??= ReachedFrom();
            var at = _order[finding.At];
            if (finding.Problem == ContractChecks.NameProblem.ContractsNativeName)
            {
                messages.Add(reachedFrom[at], [_contract, at], shown =>
                    $"Contract {shown[0].Closed} uses the type {shown[1].Name}, whose name is the contract's native " +
                    $"name {native} compared ignoring letter case and underscores. The contract's native model and the types " +
                    "it uses are in one generated module: rename the type or the interface.");
            }
            else if (finding.Problem == ContractChecks.NameProblem.SameName)
            {
                messages.Add(reachedFrom[at], [_contract, _order[finding.First], at], shown =>
                    $"Contract {shown[0].Closed} uses the types {shown[1].Closed} and {shown[2].Name}, " +
                    "whose names are equal compared ignoring letter case and underscores. Native code names a type by its " +
                    "name alone: rename one.");
            }
            else
            {
                throw new InvalidOperationException($"No message is written for {finding.Problem} of a type.");
            }
        }

        foreach (var (on, message) in messages.Written(_contract.ContainingAssembly))
            Problem(ContractRules.TypeNames, on, message);
    }

    // The contract's own stream or parameter through which each type is reached. A type is listed after the type that
    // was being read when it was first reached, so one pass in that order finds them all.
    private Dictionary<INamedTypeSymbol, ISymbol> ReachedFrom()
    {
        var reachedFrom = new Dictionary<INamedTypeSymbol, ISymbol>(SymbolEqualityComparer.Default);
        foreach (var type in _order)
        {
            var (through, reader) = _reachedThrough[type];
            reachedFrom.Add(type, reader is null ? through : reachedFrom[reader]);
        }

        return reachedFrom;
    }

    private ValueTypeModel? Value(ITypeSymbol type, ISymbol where, bool unitAllowed)
    {
        if (where is IParameterSymbol parameter && _values.Declares(parameter.ContainingType) &&
            parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken) is ParameterSyntax { Type: { } field })
            _qualifiedScopes.UnionWith(Qualifiers(field));

        Meet(type, where);
        var value = ReadValue(type, where, 0, out var named);

        // OahuUnit is read wherever it is, and refused here, where whether it is the whole of an events stream's value
        // is known. Nothing between it and here records anything of a value that holds it: a list, a nullable value and
        // OahuUnit itself have no definition, and are no required value.
        if (value is not null && !ContractChecks.UnitOutsideEvents(value, wholeOfEvents: unitAllowed).IsEmpty)
        {
            Problem(ContractRules.NoValueOutsideEvents, where,
                "OahuUnit is only ever the whole type of an events stream. A method with no value declares no " +
                "parameter, and a value with no fields is a record with none.");
            value = null;
        }

        if (value is null)
            _refusedValues.Add(type);
        else if (named is not null)
            _bindings.Add(value, new BoundValue(named, where, _unfound.Count));
        return value;
    }

    // One list too many is reported where it is met, and what it holds is not read.
    private ValueTypeModel? ReadValue(ITypeSymbol type, ISymbol where, int lists, out INamedTypeSymbol? definition)
    {
        definition = null;
        _cancellationToken.ThrowIfCancellationRequested();
        if (IsTypeParameter(type))
            return null;

        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            return Nullable(ReadValue(nullable.TypeArguments[0], where, lists, out definition));

        if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated)
            return Nullable(ReadValue(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), where, lists, out definition));

        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                return new ValueTypeModel(ValueKind.Bool, false);
            case SpecialType.System_Int32:
                return new ValueTypeModel(ValueKind.Int, false);
            case SpecialType.System_Int64:
                return new ValueTypeModel(ValueKind.Long, false);
            case SpecialType.System_Double:
                return new ValueTypeModel(ValueKind.Double, false);
            case SpecialType.System_String:
                return new ValueTypeModel(ValueKind.String, false);
        }

        if (type is INamedTypeSymbol named)
        {
            if (Is(named, _values.DateTimeOffset))
                return new ValueTypeModel(ValueKind.Instant, false);
            if (Is(named, _values.TimeSpan))
                return new ValueTypeModel(ValueKind.Duration, false);
            if (Is(named, _values.Color))
                return new ValueTypeModel(ValueKind.Color, false);
            if (Is(named, _values.Unit))
                return new ValueTypeModel(ValueKind.Unit, false);

            if (named.IsGenericType && Is(named.OriginalDefinition, _values.List))
            {
                if (lists == ValueTypeModel.MaxLists)
                {
                    Problem(ContractRules.ListDepth, where, ValueTypeModel.ListsRule);
                    return null;
                }

                _lists.Add((named.TypeArguments[0], where));
                return ReadValue(named.TypeArguments[0], where, lists + 1, out definition) is { } item
                    ? new ValueTypeModel(ValueKind.List, false, item)
                    : null;
            }

            if (Named(named, where) is { } name)
            {
                definition = named;
                return new ValueTypeModel(ValueKind.Named, false, Name: name);
            }
            return null;
        }

        NotAValue(type, where);
        return null;
    }

    // Leaves what is wrong with a symbol to the compiler, which reports it, where the compiler checks the symbol: in the
    // contract's own source module, not in a module linked into its assembly, which was compiled on its own. The contract
    // then has no model, and the compiler's error says why. Every check that defers to the compiler asks here, and one
    // that is told no reports the problem itself.
    private bool LeaveToCompiler(ISymbol symbol)
    {
        if (!_values.Compiles(symbol))
            return false;

        _left.Add(symbol);
        return true;
    }

    // Whether a type is a type parameter, which a rule beneath every rule that would read it refuses, so that none of
    // them reads it: OAHU017 where a generic method declares it, and OAHU004 where a generic contract does.
    private static bool IsTypeParameter(ITypeSymbol type) => type.TypeKind == TypeKind.TypeParameter;

    // Notes each type that cannot be found that a type a rule reads is or has inside it, for a rule whose verdict
    // depends on the whole type: a value's, a union's own parameter's, or a constructor's parameter's. Where is the symbol the rule
    // read the type of.
    private void Meet(ITypeSymbol type, ISymbol where)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        foreach (var (unfound, path) in UnfoundParts(type, _values.List))
            _unfound.Add(new Unfound(unfound, where, where, path));
    }

    // Reads only the declaration of a stream type, method return type or potential row base or interface. Its type
    // arguments cannot change which declaration it is. Writer names the declaration that refers to the type when it
    // differs from the symbol being checked, such as an interface that extends another interface.
    private void MeetDeclaration(ITypeSymbol type, ISymbol where, ISymbol? writer = null, int? interfaceIndex = null,
        BaseUse baseUse = BaseUse.None)
    {
        if (type.TypeKind == TypeKind.Error)
            _unfound.Add(new Unfound(type, where, writer ?? where, InterfaceIndex: interfaceIndex, Base: baseUse));
    }

    // A nullable value of the type given. A nullable value's type cannot itself be nullable in C#.
    private static ValueTypeModel? Nullable(ValueTypeModel? value) => value is null ? null : value with { IsNullable = true };

    private void NotAValue(ITypeSymbol type, ISymbol where) =>
        Problem(ContractRules.NotAValue, where,
            $"{type.ToDisplayString()} is not a type a contract value may have. A value is a bool, an int, a long, a " +
            "double, a string, a DateTimeOffset, a TimeSpan, an OahuColor, an enum, a record, a union, an OahuList<T> of " +
            "values, or a nullable value of one of them.");

    // A record, a union, a union's case and an enum are not generic. An enum cannot be, but Roslyn calls a type
    // declared in a generic type generic, and that is what both branches ask. The declaration breaks the rule, however
    // many uses reach it: one the compilation declares is reported there, once. Any other is reported at each use, as a
    // problem of what is not in the compilation is, so that a referenced project and its reference assembly agree.
    private void NotGeneric(INamedTypeSymbol type, ISymbol where)
    {
        var declaration = type.OriginalDefinition;
        if (_values.Declares(declaration))
        {
            Problem(ContractRules.NotGenericValues, declaration,
                $"{declaration.ToDisplayString()} is generic, or declared in a generic type. A record, a union, a union's " +
                "case and an enum are neither: declare one for each type.");
        }
        else
        {
            Problem(ContractRules.NotGenericValues, where,
                $"{type.ToDisplayString()} is generic, or declared in a generic type. A record, a union, a union's case and " +
                "an enum are neither: declare one for each type.");
        }
    }

    // The name of an enum, a record or a union, which is read and listed the first time it is reached; or null after
    // reporting why the type is none of them.
    private string? Named(INamedTypeSymbol type, ISymbol where)
    {
        if (_types.ContainsKey(type))
            return type.Name;

        NamedKind kind;
        if (type.TypeKind == TypeKind.Enum)
        {
            if (type.IsGenericType)
            {
                NotGeneric(type, where);
                return null;
            }

            kind = NamedKind.Enum;
        }
        else if (_values.IsRecord(type, _cancellationToken))
        {
            if (type.IsGenericType)
            {
                NotGeneric(type, where);
                return null;
            }

            // Whether the record is a union's case is asked first. A case that is itself abstract is a case all the
            // same, and read as a union of its own it would be a type that its own field reaches.
            if (type.BaseType is { IsRecord: true, IsAbstract: true } union && Is(type.ContainingType, union))
            {
                Problem(ContractRules.CaseAlone, where,
                    $"{type.ToDisplayString()} is a case of the union {union.Name}. A case is never used on its own: use " +
                    "the union, or a separate record with the same fields.");
                return null;
            }

            kind = type.IsAbstract ? NamedKind.Union : NamedKind.Record;
        }
        else
        {
            NotAValue(type, where);
            return null;
        }

        _order.Add(type);
        _types.Add(type, null);
        _reachedThrough.Add(type, (where, _reading.Count > 0 ? _reading.Peek().Type : null));
        if (kind == NamedKind.Union)
        {
            foreach (var @case in ContractValues.UnionCases(type))
            {
                // One message, as when the case is reached alone, so that the two are one problem.
                if (@case.IsGenericType)
                    NotGeneric(@case, where);
            }
        }

        CheckDeclaration(type, kind);

        if (kind == NamedKind.Enum)
        {
            _types[type] = new NamedTypeModel(kind, type.Name, ImmutableArray<FieldModel>.Empty, ImmutableArray<CaseModel>.Empty,
                type.GetMembers().OfType<IFieldSymbol>().Where(field => field.HasConstantValue).Select(field => field.Name)
                    .ToImmutableArray(),
                IsKeyed: false, QualifiedName(type), IsValueType: true);
            return type.Name;
        }

        // A record's or a union's fields are read by ReadFields, and here only when nothing is reading yet: a type
        // reached through a field is left on the stack for the ReadFields that is reading that field.
        // A partial type's own declarations are counted even where none can be unseen, as in a type that is not partial:
        // the count is what an edit that makes that type partial is compared with. The analyzer compares it only where
        // another generator can write a part.
        var parts = _values.Declares(type) && IsPartial(type) ? type.DeclaringSyntaxReferences.Length : 0;
        var interfaces = type.AllInterfaces.Select(each => each.OriginalDefinition).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .Where(each => CanHaveUnseenParts(each, _values, _cancellationToken) && IsPartial(each))
            .Select(each => new InterfaceParts(ExporterGenerator.MetadataName(each), each.DeclaringSyntaxReferences.Length))
            .OrderBy(each => each.Name, StringComparer.Ordinal).ToImmutableArray();
        _reading.Push(new Reading(type, kind, IsKeyed(type), parts, interfaces, _values, QualifiedName(type)));
        if (_reading.Count == 1)
            ReadFields();
        return type.Name;
    }

    // Reads the fields of the types on the stack until none is left. A field's type, when it is first reached there,
    // is put on top by Named, and its fields are read before the next field of the type below it. So a type is listed
    // before the types its fields reach, and a field's type and all it reaches before the type of the next field.
    private void ReadFields()
    {
        while (_reading.Count > 0)
        {
            var reading = _reading.Peek();
            if (reading.NextField(_cancellationToken) is { } parameter)
            {
                if (Value(parameter.Type, parameter, unitAllowed: false) is { } type)
                    reading.Add(new FieldModel(parameter.Name, type));
            }
            else
            {
                _types[reading.Type] = reading.Model(_recordCaseCandidates, _cancellationToken);
                _reading.Pop();
            }
        }
    }

    // A record or a union part of the way through its fields. A record's fields are its positional parameters, in
    // order, and a union's are those of each of its cases, in order. Its name is the type's in generated C#, and a
    // case is named from it, where it is a member, so a case has a name when its union has.
    private sealed class Reading(
        INamedTypeSymbol type, NamedKind kind, bool keyed, int parts, ImmutableArray<InterfaceParts> interfaces, ContractValues values, string name)
    {
        // What has the fields: the record itself, or each of the union's cases that is read.
        private readonly ImmutableArray<INamedTypeSymbol> _holders =
            kind == NamedKind.Record ? [type] : [.. ReadCases(type)];

        private readonly ImmutableArray<CaseModel>.Builder _read = ImmutableArray.CreateBuilder<CaseModel>();
        private readonly ImmutableArray<FieldModel>.Builder _fields = ImmutableArray.CreateBuilder<FieldModel>();

        // The fields of the holder being read, and how many of them have been handed out. Default between holders.
        private ImmutableArray<IParameterSymbol> _parameters;
        private int _next;

        internal INamedTypeSymbol Type => type;

        // The next field to read, or null when every field of every holder has been.
        internal IParameterSymbol? NextField(CancellationToken cancellationToken)
        {
            while (true)
            {
                if (_parameters.IsDefault)
                {
                    if (_read.Count == _holders.Length)
                        return null;
                    _parameters = values.PositionalParameters(_holders[_read.Count], cancellationToken);
                    _next = 0;
                }

                if (_next < _parameters.Length)
                    return _parameters[_next++];

                var holder = _holders[_read.Count];
                // A case's name starts with an upper-case letter, so it is no keyword. Of a record's read, the model
                // keeps only the fields.
                _read.Add(new CaseModel(holder.Name, _fields.ToImmutable(), name + "." + holder.Name));
                _fields.Clear();
                _parameters = default;
            }
        }

        // Adds the field NextField gave last, once its type is read.
        internal void Add(FieldModel field) => _fields.Add(field);

        internal NamedTypeModel Model(bool recordCaseCandidates, CancellationToken cancellationToken) => kind == NamedKind.Record
            ? new NamedTypeModel(kind, type.Name, _read[0].Fields, ImmutableArray<CaseModel>.Empty, ImmutableArray<string>.Empty,
                keyed, name, type.IsValueType, parts, interfaces)
            : new NamedTypeModel(kind, type.Name, ImmutableArray<FieldModel>.Empty, _read.ToImmutable(), ImmutableArray<string>.Empty,
                keyed, name, type.IsValueType, parts, interfaces, recordCaseCandidates ? CaseCandidates(cancellationToken) : []);

        // A late alias can replace an already bound base as well as supply a missing one. Record only nested
        // declarations the generator saw and omitted, so an entirely new case in the editor does not match.
        private ImmutableArray<string> CaseCandidates(CancellationToken cancellationToken) => !values.Declares(type) ? [] :
            [.. type.GetTypeMembers().Where(nested => nested is { IsRecord: true, TypeKind: TypeKind.Class, IsSealed: true, Arity: 0 } &&
                    !SymbolEqualityComparer.Default.Equals(nested.BaseType, type))
                .Select(nested => values.ReadCaseBase(name, nested, cancellationToken)?.Entry).OfType<string>()];
    }

    // A union's cases that are read. A generic case is refused, OAHU023, as Named refuses a generic record, and is then
    // unknown as a whole: no rule reads its fields, its key or its name.
    private static IEnumerable<INamedTypeSymbol> ReadCases(INamedTypeSymbol union) =>
        ContractValues.UnionCases(union).Where(@case => !@case.IsGenericType);

    // Whether the type implements IOahuKeyed. Of the values a contract may have, only a record or a union can.
    private bool IsKeyed(ITypeSymbol type) =>
        _values.Keyed is { } keyed && type.AllInterfaces.Contains(keyed, SymbolEqualityComparer.Default);

    private static IEnumerable<ITypeSymbol> BaseTypesAndSelf(ITypeSymbol type)
    {
        for (var at = type; at is not null; at = at.BaseType)
            yield return at;
    }

    // Notes each interface a type implements that cannot be found, where a rule refuses the type for not implementing
    // IOahuKeyed, which such an interface might extend. Each is written by the type or interface that names it. The
    // first type a declaration's base list names is its base when it cannot be found, though it may be an interface, so
    // a base that cannot be found is noted too.
    private void MeetInterfaces(ITypeSymbol type)
    {
        foreach (var at in BaseTypesAndSelf(type))
        {
            if (at.BaseType is { } next)
                MeetDeclaration(next, type, at, baseUse: BaseUse.KeyedRow);
        }

        foreach (var writer in BaseTypesAndSelf(type).Concat(type.AllInterfaces))
        {
            for (var i = 0; i < writer.Interfaces.Length; i++)
                MeetDeclaration(writer.Interfaces[i], type, writer, i);
        }
    }

    // A type as generated C# writes it, as ContractValues.QualifiedName finds it for the scope the contract's file
    // declares extern aliases in; empty when nothing names it, which CheckQualifiedNames reports.
    private string QualifiedName(INamedTypeSymbol type) =>
        _values.QualifiedName(type, atFileScope: _contract.ContainingNamespace.IsGlobalNamespace, _cancellationToken) ?? "";

    // Each type the model names has a name in the generated file. A case is named from its union's name, so a case
    // has one when its union has: Reading builds it so, and binds no case of its own.
    private void CheckQualifiedNames(INamedTypeSymbol contract, string qualifiedName)
    {
        var named = _order.Where(type => _types[type] is not null).Select(type => (type, _types[type]!.QualifiedName))
            .Prepend((contract, qualifiedName));
        // A file-local type, or one in a file-local type, is out of the generated file's reach whatever the aliases,
        // and the rule of access reports it.
        foreach (var (type, name) in named.Where(each => each.Item2.Length == 0 && !InFileLocalType(each.Item1)))
        {
            // The project's own type is under no extern alias, and under global:: its name is the project's before a
            // reference's: what it binds to alongside it is the project's as well, which the compiler reports.
            if (_values.Declares(type))
            {
                Problem(ContractRules.QualifiedNames, type,
                    $"{type.ToDisplayString()} has no name the generated exporter can use: under global:: its name binds to " +
                    "another type or namespace the project declares with its full name, or with a name it is in, as well. No " +
                    "extern alias reaches the project's own source: rename the one or the other.");
                continue;
            }

            Problem(ContractRules.QualifiedNames, type,
                $"{type.ToDisplayString()} has no name the generated exporter can use: under neither global:: nor an extern " +
                "alias of the project's references does its name bind to it alone. Give the reference to its assembly an alias " +
                "that reaches no other type or namespace of that name, or of a name it is in, a generated exporter's included" +
                (contract.ContainingNamespace.IsGlobalNamespace ? ", and no global using alias has, or declare the contract in a namespace." : ".") +
                $" Then name it from that alias where the contract's source names it, as extern alias Models; and Models::{type.ToDisplayString()} do: " +
                "the exporter, once generated, can hide the name the source has as well.");
        }
    }

    private static bool InFileLocalType(INamedTypeSymbol type) =>
        type.IsFileLocal || type.ContainingType is { } outer && InFileLocalType(outer);

    // The extern aliases the types' qualified names start with, each once, in ordinal order. A case's name starts with
    // its union's, and the contract's own with global::, as no extern alias reaches the project's source, or it is empty.
    private static ImmutableArray<string> ExternAliases(ImmutableArray<NamedTypeModel> types) =>
        [.. types.Select(type => type.QualifiedName)
            .Select(name => name.Substring(0, Math.Max(name.IndexOf("::", StringComparison.Ordinal), 0)))
            .Where(alias => alias.Length > 0 && alias != "global").Distinct(StringComparer.Ordinal).OrderBy(alias => alias, StringComparer.Ordinal)];

    // The namespace a type is in as generated C# writes it after "namespace", a keyword escaped; empty for the global one.
    internal static string Namespace(INamedTypeSymbol type) => type.ContainingNamespace is { IsGlobalNamespace: false } space
        ? space.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted))
        : "";

    // Whether a type and every type it is nested in are public.
    private static bool IsPublic(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? at = type; at is not null; at = at.ContainingType)
        {
            if (at.DeclaredAccessibility != Accessibility.Public)
                return false;
        }

        return true;
    }

    private static bool Is(ITypeSymbol? type, INamedTypeSymbol? known) =>
        known is not null && SymbolEqualityComparer.Default.Equals(type?.OriginalDefinition ?? type, known.OriginalDefinition);

    // A problem of a symbol the contract did not reach itself is used where the type it is a problem of is.
    private void Problem(string rule, ISymbol symbol, string message, INamedTypeSymbol? of = null) =>
        _problems.Add(new ModelProblem(rule, symbol, message, Uses(of ?? symbol)));

    // That a union has no case, or none that can be built, as ModelProblem.Unbound says, with the union's nested types
    // the verdict may rest on named, and what makes one a case, which holds whatever its base is: a mistyped name, or
    // one another generator declares, which is no error in the build, so the message says only what Oahu's generator
    // cannot do. Only the union's own nested types count: a union that cannot be built because
    // one it holds has such a type is reported as any other, beside the compiler's error. Only the first few are named,
    // and the rest counted, so a message stays short however many the union has.
    private void UnionProblem(string rule, INamedTypeSymbol union, string message)
    {
        ImmutableArray<INamedTypeSymbol> unbound = [.. union.GetTypeMembers().Where(nested =>
            nested is { BaseType.TypeKind: TypeKind.Error } && _values.Compiles(nested))];
        if (unbound.Length > 0)
        {
            var one = unbound.Length == 1;
            var each = unbound.Take(NamedUnbound).Select(nested =>
                $"{union.Name}.{nested.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}, which derives from " +
                WrittenBase(nested)).ToList();
            var more = unbound.Length - each.Count;
            if (more > 0)
                each.Add($"{more} more nested type{(more == 1 ? "" : "s")}");
            var names = one ? each[0] : string.Join(", ", each.Take(each.Count - 1)) + ", and " + each[each.Count - 1];
            // The comma closes the last name's clause of what it derives from; a count has none.
            message += $" {names}{(more > 0 ? "" : ",")} {(one ? "is" : "are")} not read as {(one ? "a case" : "cases")}: " +
                $"Oahu's generator cannot resolve {(one ? "its base" : "their bases")}. A nested record is a case once its " +
                "base names the union in source or in a generator's post-initialization output, which Oahu's generator sees.";
        }

        _problems.Add(new ModelProblem(rule, union, message, Uses(union)) { Unbound = unbound });
    }

    // A nested type's base as its declaration writes it, which the compiler reports its error at: a name it cannot
    // find, one it finds but cannot use, or an alias of either, each as the author wrote it. Its declarations' base
    // lists may give more than one name, and more than one the compiler cannot bind, as an interface may be listed too.
    // The base is the one of the base type's name: first among the names that cannot be bound, then among every name,
    // as a base that is an error only for deriving from itself is one the compiler binds. Where none has that name, as
    // an alias has its own, it is the first that cannot be bound.
    private string WrittenBase(INamedTypeSymbol nested)
    {
        var written = nested.DeclaringSyntaxReferences.Select(declaration => declaration.GetSyntax(_cancellationToken))
            .OfType<TypeDeclarationSyntax>().SelectMany(declaration => declaration.BaseList?.Types ?? default)
            .Select(listed => listed.Type).ToArray();
        var unbound = written.Where(listed => _values.Unbound(listed, _cancellationToken)).ToArray();
        bool Named(TypeSyntax listed) => listed switch
        {
            QualifiedNameSyntax qualified => qualified.Right,
            AliasQualifiedNameSyntax aliased => aliased.Name,
            _ => listed as SimpleNameSyntax,
        } is { } name && name.Identifier.ValueText == nested.BaseType!.Name;
        return (unbound.FirstOrDefault(Named) ?? written.FirstOrDefault(Named) ?? unbound.FirstOrDefault())?.ToString()
            ?? nested.BaseType!.ToDisplayString();
    }

    // How the contract reaches the type the symbol is or is in, the nearest use first: what that type was first reached
    // through, then what the type being read then was, and so on to the contract's own stream or parameter.
    private IEnumerable<ISymbol> Uses(ISymbol symbol)
    {
        // The type is found now, and the way to it when it is asked for: what reached a type never changes.
        return Reached(symbol) is { } reached ? Way(reached) : [];

        IEnumerable<ISymbol> Way(INamedTypeSymbol? type)
        {
            while (type is not null)
            {
                (var through, type) = _reachedThrough[type];
                yield return through;
            }
        }
    }

    // The type the contract reached that is the symbol or holds it, or null for the contract and its own members.
    private INamedTypeSymbol? Reached(ISymbol symbol)
    {
        for (var type = symbol as INamedTypeSymbol ?? symbol.ContainingType; type is not null && !Is(type, _contract);
            type = type.ContainingType)
        {
            if (_reachedThrough.ContainsKey(type))
                return type;
        }

        return null;
    }
}
