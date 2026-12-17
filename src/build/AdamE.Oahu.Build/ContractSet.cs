using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>
/// A contract of a <see cref="ContractSet"/>: the contract as read from its signature, and the absolute paths of the
/// assemblies of the set that register it, in ordinal order. Each of them records the same signature.
/// </summary>
internal sealed record SetContract(StampedContract Stamp, EquatableArray<string> RegisteredIn)
{
    /// <summary>The assembly a diagnostic about the contract names: the first that registers it.</summary>
    internal string Assembly => RegisteredIn[0];
}

/// <summary>
/// The contracts that one run of the native code generator generates from, read from the assemblies it is given, each
/// once, and checked again by the rules of contracts; and the diagnostics of reading and checking them.
/// </summary>
/// <param name="Assemblies">
/// The absolute paths of the assemblies read, in ordinal order: each path given once, and of two that hold one build of
/// an assembly, by its module version ID, the first, a preferred path before any other. An assembly that cannot be read
/// is its path.
/// </param>
/// <param name="Contracts">
/// The contracts the emitters generate from, in ordinal order of their native names, then of the names of the
/// assemblies that define them, then of their full names: each contract once, however many assemblies register it, and
/// none whose signatures differ or that breaks a rule.
/// </param>
/// <param name="Diagnostics">
/// In this order: the stamp reader's, unchanged, assembly by assembly in the order of <paramref name="Assemblies"/>;
/// then each contract registered with different signatures, in ordinal order of its full name and then of its
/// assembly's name; then each rule a contract's signature breaks, contract by contract in the set's order, each
/// contract's in the order its checks give them; then each clash of the contracts left with each other, OAHU043,
/// contract by contract in the set's order.
/// </param>
/// <param name="Refused">
/// Each contract an assembly registers that is not one of the set, by its full name and its assembly's name, once, in
/// ordinal order: refused by the stamp reader, registered with different signatures, breaking a rule, or clashing with
/// another. What depends on one of them is not reported: its own diagnostic is its one problem.
/// </param>
/// <param name="Unnamed">
/// Whether an assembly or one of its attributes cannot be read as far as the name of a contract it may register, so the
/// set may lack a contract that neither it nor <paramref name="Refused"/> names.
/// </param>
/// <remarks>
/// Nothing here depends on the order the paths are given in, nor on the order a file system lists files in: two sets of
/// the same paths, in any order and with any repeats, are equal.
/// </remarks>
internal sealed record ContractSet(
    EquatableArray<string> Assemblies, EquatableArray<SetContract> Contracts, EquatableArray<NativeDiagnostic> Diagnostics,
    EquatableArray<(string FullName, string Assembly)> Refused = default, bool Unnamed = false)
{
    /// <summary>Whether any diagnostic is an error, which fails the run.</summary>
    internal bool HasErrors => Diagnostics.Any(diagnostic => diagnostic.Severity == NativeSeverity.Error);

    /// <summary>
    /// Reads the assemblies at the paths with <see cref="StampReader"/>, and makes them one set. It never throws for
    /// what a path or a file holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each path is made absolute and read once, however often it is given. Two paths that hold one build of an
    /// assembly, as a copy of the file does, are one assembly: the first path's in ordinal order, and the other's
    /// diagnostics, which are the same, are not given again. They are one build when they have one module version ID and read alike: the same
    /// contracts, each with the same full name, assembly name and signature, and the same diagnostics but for the path
    /// each names. A file changed after its build without a new module version ID, as by hand or by a tool that rewrites
    /// it, reads otherwise, and is an assembly of its own.
    /// </para>
    /// <para>
    /// A contract is its full name and the name of the assembly that defines it. Two assemblies that register one
    /// contract with one signature, as an assembly and another build of it do, register one contract of the set. With
    /// two signatures, the assemblies were built against different builds of the contract, or one was changed after its
    /// build: that is <see cref="NativeRules.SignaturesDiffer"/>, and the contract is not one of the set.
    /// </para>
    /// <para>
    /// A signature the stamp reader reads keeps the grammar of signatures, and not always the other rules of
    /// contracts, which only the analyzer's model of a contract's symbols is known to keep. So each contract is checked
    /// again with the rule kernels the analyzer checks it with, first <see cref="ContractChecks.CheckShape"/>, and then,
    /// when its shape breaks no rule, the graph's; and then the names' (<see cref="ContractChecks.CheckNames"/>), OAHU042
    /// and OAHU022. Each rule it breaks is a diagnostic with the rule's own ID, and the contract is not one of the set;
    /// the others are.
    /// </para>
    /// <para>
    /// The contracts left are then compared with each other by <see cref="ContractChecks.CheckAcrossContracts"/>, OAHU043:
    /// each party to a clash is an error naming the contract or type it clashes with, and is not one of the set either.
    /// A contract refused by its own rules is not compared, so it clashes with none: its own error is its one problem.
    /// Comparing is linear in the contracts' types where no line is in two contracts, and otherwise at worst k² n for k
    /// contracts of n types.
    /// </para>
    /// </remarks>
    /// <param name="paths">The paths of the assemblies to read.</param>
    /// <param name="cancellationToken">
    /// Cancels the set: it is checked before each path is read and before each contract is checked, and the graph's
    /// check and the check across contracts take it. A read of one assembly runs to its end.
    /// </param>
    internal static ContractSet Read(IEnumerable<string> paths, CancellationToken cancellationToken = default) =>
        Read(paths, [], StampReader.Read, cancellationToken);

    /// <summary>
    /// <see cref="Read(IEnumerable{string}, CancellationToken)"/>, where of paths that hold one build the one kept is a
    /// preferred one when any is, the first of those in ordinal order: the run keeps the path it was given as an
    /// assembly, and a diagnostic names that path, over a reference that is a copy of it.
    /// </summary>
    /// <param name="paths">The paths of the assemblies to read.</param>
    /// <param name="preferred">Paths, some of <paramref name="paths"/>, to keep before a copy of theirs.</param>
    /// <param name="cancellationToken">As <see cref="Read(IEnumerable{string}, CancellationToken)"/> takes it.</param>
    internal static ContractSet Read(IEnumerable<string> paths, IEnumerable<string> preferred, CancellationToken cancellationToken = default) =>
        Read(paths, preferred, StampReader.Read, cancellationToken);

    /// <summary>
    /// <see cref="Read(IEnumerable{string}, CancellationToken)"/>, with what reads one assembly given: a test counts
    /// the reads with it.
    /// </summary>
    internal static ContractSet Read(
        IEnumerable<string> paths, Func<string, AssemblyStamps> read, CancellationToken cancellationToken) =>
        Read(paths, [], read, cancellationToken);

    private static ContractSet Read(
        IEnumerable<string> paths, IEnumerable<string> preferred, Func<string, AssemblyStamps> read, CancellationToken cancellationToken)
    {
        var distinct = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            distinct.Add(Absolute(path));
        }

        // The preferred paths are read first, so that of one build's paths the one kept is a preferred one; the inputs
        // are then in ordinal order again.
        var first = preferred.Select(Absolute).Where(distinct.Contains).ToHashSet(StringComparer.Ordinal);
        var inputs = new List<AssemblyStamps>();
        var builds = new Dictionary<Guid, List<AssemblyStamps>>();
        foreach (var path in distinct.OrderBy(path => !first.Contains(path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stamps = read(path);
            if (stamps.Mvid is { } mvid)
            {
                if (!builds.TryGetValue(mvid, out var build))
                    builds.Add(mvid, build = []);
                if (build.Any(kept => ReadAlike(kept, stamps)))
                    continue;

                build.Add(stamps);
            }

            inputs.Add(stamps);
        }

        inputs.Sort((left, right) => StringComparer.Ordinal.Compare(left.Path, right.Path));
        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();
        var refused = new SortedSet<(string FullName, string Assembly)>(Comparer<(string FullName, string Assembly)>.Create((left, right) =>
            StringComparer.Ordinal.Compare(left.FullName, right.FullName) is var byName and not 0 ? byName : StringComparer.Ordinal.Compare(left.Assembly, right.Assembly)));
        foreach (var input in inputs)
        {
            diagnostics.AddRange(input.Diagnostics);
            refused.UnionWith(input.Refused);
        }

        // Each contract with the assemblies that register it, which are in ordinal order as the inputs are.
        var registered = new Dictionary<(string FullName, string Assembly), List<(StampedContract Stamp, string Path)>>();
        foreach (var input in inputs)
        {
            foreach (var stamp in input.Contracts)
            {
                var key = (stamp.FullName, stamp.Assembly);
                if (!registered.TryGetValue(key, out var registrations))
                    registered.Add(key, registrations = []);
                registrations.Add((stamp, input.Path));
            }
        }

        var contracts = new List<SetContract>();
        foreach (var ((fullName, assembly), registrations) in registered
            .OrderBy(pair => pair.Key.FullName, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Assembly, StringComparer.Ordinal))
        {
            var signatures = registrations.Select(registration => registration.Stamp.Signature).Distinct(StringComparer.Ordinal).Count();
            if (signatures == 1)
            {
                contracts.Add(new SetContract(registrations[0].Stamp, registrations.Select(registration => registration.Path).ToImmutableArray()));
                continue;
            }

            refused.Add((fullName, assembly));
            diagnostics.Add(new NativeDiagnostic(
                NativeRules.SignaturesDiffer,
                NativeSeverity.Error,
                $"Contract {fullName}, of assembly {assembly}, is registered with {Count(signatures)} different signatures, by " +
                $"{string.Join(", ", registrations.Select(registration => registration.Path))}, which were built from different " +
                "versions of the contract, or changed after they were built. Build each of them from the same version, or give " +
                "only one of them.",
                registrations[0].Path));
        }

        var ordered = contracts
            .OrderBy(contract => contract.Stamp.Model.NativeName, StringComparer.Ordinal)
            .ThenBy(contract => contract.Stamp.Assembly, StringComparer.Ordinal)
            .ThenBy(contract => contract.Stamp.FullName, StringComparer.Ordinal);
        var usable = ImmutableArray.CreateBuilder<SetContract>();
        foreach (var contract in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var broken = RulesBroken(contract.Stamp.Model, cancellationToken);
            if (broken.Count == 0)
            {
                usable.Add(contract);
                continue;
            }

            refused.Add((contract.Stamp.FullName, contract.Stamp.Assembly));
            foreach (var (rule, finding) in broken)
            {
                diagnostics.Add(new NativeDiagnostic(
                    rule,
                    NativeSeverity.Error,
                    $"Contract {contract.Stamp.FullName}, of assembly {contract.Stamp.Assembly}, has a signature that breaks a " +
                    $"rule of contracts: {finding}. Its assembly was built with another version of AdamE.Oahu, or its " +
                    $"signature was changed after the build. Rebuild the assembly with AdamE.Oahu {StampReader.PackageVersion}, " +
                    "the version of this build tool.",
                    contract.Assembly));
            }
        }

        var clashing = AcrossContracts(usable, diagnostics, cancellationToken);
        refused.UnionWith(clashing.Select(contract => (contract.Stamp.FullName, contract.Stamp.Assembly)));
        return new ContractSet(
            inputs.Select(input => input.Path).ToImmutableArray(),
            usable.Where(contract => !clashing.Contains(contract)).ToImmutableArray(),
            diagnostics.ToImmutable(),
            refused.ToImmutableArray(),
            inputs.Any(input => input.Unnamed));
    }

    // The rules a contract's model breaks, each with its ID and what breaks it, in words. The shape's first, and the
    // graph's only when the shape breaks none, as a rule reads only what the rules beneath it accept; then the names',
    // OAHU042 for each union's cases and OAHU022 for the types, which read only names and are checked whatever the
    // others find, as the analyzer checks them.
    private static List<(string Rule, string Finding)> RulesBroken(ContractModel model, CancellationToken cancellationToken)
    {
        var said = new Said(model);
        var broken = ContractChecks.CheckShape(model)
            .Select(finding => (finding.Finding.Rule, said.Shape(finding)))
            .ToList();
        if (broken.Count == 0)
        {
            var graph = ContractChecks.GraphOf(model);
            broken.AddRange(ContractChecks.CheckGraph(graph, cancellationToken)
                .Select(finding => (finding.Rule, said.Graph(graph, finding))));
        }

        broken.AddRange(ContractChecks.CheckNames(model).Select(finding => (finding.Finding.Rule, said.Name(finding))));
        return broken;
    }

    // OAHU043, the rule across the contracts of an app: no two contracts have one native name, no type a contract uses
    // has another contract's native name, and no two types that two contracts use have one name unless they are one
    // type: for signatures, types whose lines, and the lines of all they reach, read alike. Given the contracts that
    // break no rule of their own, in the set's order: each finding is an error about its contract, contract by contract
    // in that order, each contract's in the kernel's order, and every contract with one is left out of the set, as the
    // analyzer refuses each party to a clash. Returns those contracts.
    // The kernel takes the token, and checks it as it goes from contract to contract and from pair to pair of models,
    // as it can take time of the square of the contracts. Internal for a test that cancels it here.
    internal static HashSet<SetContract> AcrossContracts(
        IReadOnlyList<SetContract> contracts, ImmutableArray<NativeDiagnostic>.Builder diagnostics, CancellationToken cancellationToken)
    {
        var across = ContractChecks.CheckAcrossContracts(
            [.. contracts.Select(contract => (contract.Stamp.Assembly, contract.Stamp.FullName, contract.Stamp.Model))], cancellationToken);
        var clashing = new HashSet<SetContract>(ReferenceEqualityComparer.Instance);
        foreach (var finding in across.Findings.OrderBy(finding => finding.Contract))
        {
            var contract = contracts[finding.Contract];
            clashing.Add(contract);
            diagnostics.Add(new NativeDiagnostic(ContractRules.NativeNames, NativeSeverity.Error, Clash(across, finding), contract.Assembly));
        }

        return clashing;
    }

    // An OAHU043 finding in words: the contract, the one other contract or type it names, the first of the rest in the
    // kernel's order, and the number of the rest, so that its words are bounded however many clash.
    private static string Clash(ContractChecks.AcrossContracts across, ContractChecks.AcrossFinding finding)
    {
        const string Compared = "compared ignoring letter case and underscores";
        string Named(int contract) => $"{across.Contracts[contract].FullName}, of assembly {across.Contracts[contract].Assembly}";
        // The rest of the contracts of one native name, which share it with the one named.
        string Rest(int count, string what) => count == 0 ? "" : $", and {Count(count)} other {what}{(count == 1 ? "" : "s")}";
        var contract = Named(finding.Contract);
        var other = Named(finding.OtherContract);
        switch (finding.Problem)
        {
            case ContractChecks.AcrossProblem.SameNativeName:
                return $"Contract {contract}, has the native name {across.Contracts[finding.Contract].Model.NativeName}, as " +
                    $"{(finding.Count == 1 ? "does" : "do")} contract {other}{Rest(finding.Count - 1, "contract")}, {Compared}. Every contract's native model is in one generated " +
                    "module: rename all but one of the interfaces.";
            case ContractChecks.AcrossProblem.OthersNativeName:
                return $"Contract {contract}, uses the type {Type(finding.Use)}, whose name is the native name of contract " +
                    $"{other}{Rest(finding.Count - 1, "contract")}, {Compared}. Every contract's native model and the types the " +
                    "contracts use are in one generated module: rename the type or the interface.";
            case ContractChecks.AcrossProblem.OthersTypeName:
                var more = finding.Count - 1;
                return $"Contract {contract}, uses the type {Type(finding.Use)}, and contract {other}, uses another type " +
                    $"{across.Types[finding.OtherType].Name}" +
                    (more == 0 ? "" : $", and contracts use {Count(more)} other type{(more == 1 ? "" : "s")} of that name") +
                    $", {Compared}: they read otherwise, or hold types that do. Every contract's types are in one generated " +
                    "module: rename one.";
            default:
                throw new InvalidOperationException($"No words are said for {finding.Problem}.");
        }

        string Type(int use) => across.Types[across.Uses[finding.Contract][use]].Name;
    }

    // Whether two reads of one module version ID are of one build: the same contracts, by full name, assembly name,
    // signature and the model read from it, and the same diagnostics, by ID, severity and message, whatever path each
    // names.
    private static bool ReadAlike(AssemblyStamps kept, AssemblyStamps other) =>
        kept.Contracts == other.Contracts &&
        kept.Diagnostics.Select(diagnostic => diagnostic with { Assembly = null })
            .SequenceEqual(other.Diagnostics.Select(diagnostic => diagnostic with { Assembly = null }));

    // The path made absolute, or as given when it has no absolute form: the stamp reader reports that one as given.
    private static string Absolute(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or
            System.Security.SecurityException)
        {
            return path;
        }
    }

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    // What a kernel's finding says of one contract model, in words that name the streams, methods, types, cases and
    // fields its indexes stand for. Each finding is said with lookups by index or by name, and so in time of its own
    // words' length, however many findings the model has; and a finding's words are bounded where its indexes are not,
    // as a long way back is.
    private sealed class Said(ContractModel model)
    {
        private const string Compared = "compared ignoring letter case and underscores";

        // The most steps of a way back a message names before it skips to the last: the analyzer's for OAHU035.
        private const int Shown = 8;

        // A model read from a signature lists each type once, by its name.
        private readonly Dictionary<string, NamedTypeModel> _types =
            model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);

        private string[]? _methods;

        internal string Shape(ContractChecks.ModelShapeFinding found)
        {
            var (place, finding) = (found.Place, found.Finding);
            var type = place.Type == ContractChecks.Nothing ? null : model.Types[place.Type];
            switch (finding.Problem)
            {
                case ContractChecks.ShapeProblem.SameName:
                    Func<int, string> name = finding.Rule switch
                    {
                        ContractRules.MemberNames => MemberName,
                        ContractRules.Enums => index => type!.Members[index],
                        _ => index => Fields(type!, place.Case)[index].Name,
                    };
                    var what = finding.Rule switch
                    {
                        ContractRules.MemberNames => $"stream or method {name(finding.At)}",
                        ContractRules.Enums => $"member {name(finding.At)} of enum {type!.Name}",
                        _ => $"field {name(finding.At)} of {Of(type!, place.Case)}",
                    };
                    return $"{what} has the name of {name(finding.First)}, {Compared}";
                case ContractChecks.ShapeProblem.EmptyEnum:
                    return $"enum {type!.Name} has no member";
                case ContractChecks.ShapeProblem.EmptyUnion:
                    return $"union {type!.Name} has no case";
                case ContractChecks.ShapeProblem.UnitOutsideEvents:
                    return $"{ShapePlace(place)} has OahuUnit in its value, where only the whole value of an events stream may be OahuUnit";
                case ContractChecks.ShapeProblem.NullableRow:
                    return $"the row of keyed list {model.Streams[place.Stream].Name} is nullable";
                case ContractChecks.ShapeProblem.NotARow:
                    return $"the row of keyed list {model.Streams[place.Stream].Name} is not a keyed record or union";
                case ContractChecks.ShapeProblem.NoKey:
                    return $"row {type!.Name} has no field Key";
                case ContractChecks.ShapeProblem.KeyNotString:
                    return type!.Kind == NamedKind.Record
                        ? $"field {type.Fields[finding.At].Name} of row {type.Name} is not a string that is never null"
                        : $"field Key of row {type.Name}, which each of its cases has, is not a string that is never null in each";
                default:
                    const string NoId = "a row has no field Id, " + Compared;
                    return finding.Part > 0
                        ? $"case {type!.Cases[finding.Part - 1].Name} of row {type.Name} has a field {type.Cases[finding.Part - 1].Fields[finding.At].Name}: {NoId}"
                        : type!.Kind == NamedKind.Record
                            ? $"row {type.Name} has a field {type.Fields[finding.At].Name}: {NoId}"
                            : $"the cases of row {type.Name} each have a field Id: {NoId}";
            }
        }

        internal string Graph(ContractChecks.ModelGraph graph, ContractChecks.GraphFinding finding)
        {
            var name = graph.Names[finding.Node];
            switch (finding.Rule)
            {
                case ContractRules.MinimumWireDepth:
                    return $"the value of {ValuePlace(graph, graph.Required[finding.Use])}, {name}, is nested at least " +
                        $"{Count(finding.Depth)} deep on the wire, past the {Count(ContractChecks.MaxWireDepth)} the wire allows";
                case ContractRules.Cycles:
                    return Cycle(graph, finding);
                case ContractRules.Buildable:
                    var union = _types[name];
                    var blocked = Enumerable.Range(0, union.Cases.Length)
                        .Where(@case => finding.Blocking[@case] != ContractChecks.Nothing)
                        .Select(@case => $"{union.Cases[@case].Name}.{union.Cases[@case].Fields[finding.Blocking[@case]].Name}");
                    return $"union {name} has no case that can be built: each holds a value that cannot be built, through " +
                        string.Join(", ", blocked);
                case ContractRules.ZeroByteConstruction:
                    return $"reading record {name} from no bytes constructs more than {Count(ContractChecks.MaxZeroByteConstructions)} records";
                default:
                    return $"{ValuePlace(graph, graph.Lists[finding.Use])} has a list whose item is record {name}, which is no bytes";
            }
        }

        internal string Name(ContractChecks.ModelNameFinding found)
        {
            var (place, finding) = (found.Place, found.Finding);
            if (place.Type == ContractChecks.Nothing)
            {
                var type = model.Types[finding.At].Name;
                return finding.Problem switch
                {
                    ContractChecks.NameProblem.SameName => $"type {type} has the name of type {model.Types[finding.First].Name}, {Compared}",
                    ContractChecks.NameProblem.ContractsNativeName => $"type {type} has the contract's native name {model.NativeName}, {Compared}",
                    _ => throw new InvalidOperationException($"No words are said for {finding.Problem} of a type."),
                };
            }

            var union = model.Types[place.Type];
            var @case = $"case {union.Cases[finding.At].Name} of union {union.Name}";
            return finding.Problem switch
            {
                ContractChecks.NameProblem.UnionsName => $"{@case} has its union's name, {Compared}",
                ContractChecks.NameProblem.UnionsFieldName => $"{@case} has the name of the union's field Key, which each of its cases has, {Compared}",
                ContractChecks.NameProblem.SameName => $"{@case} has the name of case {union.Cases[finding.First].Name}, {Compared}",
                _ => throw new InvalidOperationException($"No words are said for {finding.Problem} of a case."),
            };
        }

        // The way back as the analyzer's OAHU035 says it, of a model whose records each have a name of their own: each
        // step while there are no more than twice the steps shown, and otherwise the first steps shown, the number of
        // fields between, and the last step; then the records of the set the way does not go through, by their number.
        // ContractModelBuilder.Graph.cs's Describe and its Cycles case write the same words from symbols.
        private string Cycle(ContractChecks.ModelGraph graph, ContractChecks.GraphFinding finding)
        {
            var path = finding.WayBack;
            string Step(ContractChecks.GraphStep step) =>
                $"{graph.Names[step.Node]}.{_types[graph.Names[step.Node]].Fields[step.Field].Name} holds {graph.Names[step.Holds]}";
            var whole = path.Length <= 2 * Shown;
            var way = string.Join(", ", (whole ? path : path.Take(Shown)).Select(Step));
            var others = finding.SetSize - path.Length;
            return $"record {graph.Names[path[^1].Holds]} holds itself through record fields alone: " +
                (whole ? way : $"{way}, then {Count(path.Length - Shown - 1)} fields more, then {Step(path[^1])}") +
                (others > 0
                    ? $". It and {Count(others)} more record{(others == 1 ? "" : "s")} not on this way hold each other through " +
                        "record fields alone: once this way is fixed, a way back left among them is reported"
                    : "");
        }

        // A stream's or method's name, by its index among the streams and then the methods, as OAHU018's findings count.
        private string MemberName(int index) =>
            index < model.Streams.Length
                ? model.Streams[index].Name
                : (_methods ??= [.. model.Members.Where(member => member.Kind == MemberKind.Method).Select(member => member.Name)])[index - model.Streams.Length];

        private string ShapePlace(ContractChecks.ShapePlace place) =>
            place.Stream != ContractChecks.Nothing ? $"stream {model.Streams[place.Stream].Name}"
            : place.Member != ContractChecks.Nothing ? $"method {model.Members[place.Member].Name}"
            : $"field {Fields(model.Types[place.Type], place.Case)[place.Field].Name} of {Of(model.Types[place.Type], place.Case)}";

        private string ValuePlace(ContractChecks.ModelGraph graph, ContractChecks.ValuePlace place)
        {
            if (place.Stream != ContractChecks.Nothing)
                return $"stream {model.Streams[place.Stream].Name}";
            if (place.Member != ContractChecks.Nothing)
                return $"method {model.Members[place.Member].Name}";

            var type = _types[graph.Names[place.Node]];
            var @case = type.Kind == NamedKind.Union ? place.Part : ContractChecks.Nothing;
            return $"field {Fields(type, @case)[place.Field].Name} of {Of(type, @case)}";
        }

        // A record, a union, or a union's case: "record Point", "case Circle of union Shape".
        private static string Of(NamedTypeModel type, int @case) =>
            @case == ContractChecks.Nothing
                ? $"{(type.Kind == NamedKind.Record ? "record" : "union")} {type.Name}"
                : $"case {type.Cases[@case].Name} of union {type.Name}";

        private static EquatableArray<FieldModel> Fields(NamedTypeModel type, int @case) =>
            @case == ContractChecks.Nothing ? type.Fields : type.Cases[@case].Fields;
    }
}
