using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Swift;

/// <summary>
/// The Swift emitter: it generates, into one flat folder of one Swift module, a source file for each record, union and
/// enum the run's contracts use, each with its codec, as <see cref="SwiftValueTypes"/> says, and for each contract its
/// model, with its preview handle, as <see cref="SwiftModel"/> says, and its screen provider, as
/// <see cref="SwiftScreenProvider"/> says.
/// </summary>
/// <remarks>
/// <para>
/// <b>The module.</b> It takes one option, <c>module</c>, the name of the Swift module the folder is in, which a run
/// must give. Nothing it writes names the module; the option is checked, with <see cref="SwiftRules.ModuleRefused"/>,
/// to be a name the generated code can be in, as <see cref="SwiftNames.ModuleProblem"/> says.
/// </para>
/// <para>
/// <b>Files.</b> A file is named after its type or its contract's native name, as <c>Owner.swift</c> and
/// <c>DownloadViewModel.swift</c>, or for a provider <c>DownloadViewModelScreenProvider.swift</c>, in the folder itself. A type that two contracts
/// use with one signature line is one type and one file, generated for the first contract in the set's order that uses
/// it. Every declaration is <c>internal</c>, Swift's default, so no access keyword is written.
/// </para>
/// <para>
/// <b>Names.</b> It declares in <see cref="NameTable"/>, compared with letter case, as Swift does: each type, and each
/// alias of <see cref="SwiftNames.Alias"/> it writes, in the scope of the module, which holds the names of every
/// contract and each model, and of each contract's screen, <c>&lt;N&gt;Screen</c>, which the app writes, and its provider,
/// <c>&lt;N&gt;ScreenProvider</c>; a record's fields, an enum's members and a union's cases each in a scope of their type; a
/// case's fields in a scope of the case; a model's streams and methods in a scope of the model; and the members of its
/// preview handle in a scope of the handle. Before it declares a name it checks the ones Swift refuses, as
/// <see cref="SwiftRules"/> lists, reports each, and declares nothing for it, so that one problem is one diagnostic; a
/// type or model whose own name is refused or clashes declares nothing more. A file is generated only for a type whose
/// names were all declared, and a model's and its provider's only when its names, its screen's and its provider's
/// included, were all declared and each of its types is generated.
/// </para>
/// <para>
/// <b>Storage.</b> Swift refuses a value type that stores itself inline, also through an optional. The emitter finds
/// the cycles of inline storage over every type of the run, a field or payload of a type or of its optional being
/// stored inline and a list not, and stores each field or payload whose type is in its own type's cycle out of line.
/// </para>
/// <para>
/// A contract with previews in the run, captured from its C# preview fixtures, also has its preview catalog, as
/// <see cref="SwiftCatalog"/> says: <c>{Model}Previews.swift</c> in the same folder, a name of the module as the model's
/// is, whose cases are its previews' methods' names as members are named.
/// </para>
/// </remarks>
internal sealed class SwiftEmitter : INativeEmitter
{
    /// <summary>The scope of the module's names, as a diagnostic names it.</summary>
    internal const string ModuleScope = "the Swift module";

    /// <inheritdoc />
    public string Language => NativeLanguage.Swift.Name;

    /// <summary>The option that names the Swift module of the generated files, such as <c>AppScreens</c>.</summary>
    internal const string ModuleOption = "module";

    /// <inheritdoc />
    public ImmutableArray<EmitterOption> Options { get; } =
    [
        new(ModuleOption, Required: true, Validate: value => SwiftNames.ModuleProblem(value) is { } problem ? (SwiftRules.ModuleRefused, problem) : null),
    ];

    /// <inheritdoc />
    public void Emit(EmitContext context)
    {
        context.Names.Open(ModuleScope, SwiftNames.RefusedTypes, ignoreCase: false);

        var types = new List<(NamedTypeModel Type, ModelRef Origin)>();
        var seen = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            foreach (var type in contract.Stamp.Model.Types)
            {
                if (seen.TryGetValue(type.Name, out var first) && first == type)
                    continue;
                seen.TryAdd(type.Name, type);

                var origin = new ModelRef(contract, type.Name);
                if (SwiftNames.TypeRefusal(type.Name) is { } refused)
                {
                    context.Report(refused.Id, origin, refused.Message);
                    continue;
                }

                if (context.Names.Declare(ModuleScope, type.Name, origin) && DeclareMembers(context, contract, type))
                    types.Add((type, origin));
            }
        }

        // A model is generated when its names were declared and each of its types is generated.
        var written = new HashSet<NamedTypeModel>(types.Select(each => each.Type));
        var models = new List<(SwiftModel Model, string Name, ModelRef Origin, SetContract Contract)>();
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var model = contract.Stamp.Model;
            var origin = new ModelRef(contract);
            if (SwiftNames.TypeRefusal(model.NativeName, contract.Stamp.FullName) is { } refused)
            {
                context.Report(refused.Id, origin, refused.Message);
                continue;
            }

            // The screen and the provider are declared with the model, as the provider's file writes both names.
            if (context.Names.Declare(ModuleScope, model.NativeName, origin) &&
                context.Names.Declare(
                    ModuleScope, SwiftScreenProvider.ScreenName(model.NativeName), origin, $"the screen the app writes for contract {model.NativeName}") &&
                context.Names.Declare(
                    ModuleScope, SwiftScreenProvider.ClassName(model.NativeName), origin, $"the screen provider of contract {model.NativeName}") &&
                DeclareModel(context, contract) && model.Types.All(written.Contains))
                models.Add((new SwiftModel(model), model.NativeName, origin, contract));
        }

        // Each type's and model's text is written first, and records the aliases it names; a type's file declares its
        // alias when some text names it. So an alias is declared exactly where one is used, whatever place in a row or a
        // model names the type.
        var cycleOf = Cycles(types.Select(each => each.Type).ToList());
        var bodies = types.Select(each => new SwiftValueTypes(
            each.Type, held => cycleOf.TryGetValue(held, out var component) && component == cycleOf[each.Type.Name])).ToList();
        var catalogs = Catalogs(context, models.Select(each => (each.Contract, each.Origin)));
        var aliased = new HashSet<string>(
            bodies.SelectMany(body => body.Aliased).Concat(models.SelectMany(each => each.Model.Aliased)).Concat(catalogs.SelectMany(each => each.Catalog.Aliased)),
            StringComparer.Ordinal);
        foreach (var (model, name, origin, _) in models)
        {
            // A model that names itself through its alias declares it; the module has no type of its name.
            if (model.NamesItself)
                context.Names.Declare(ModuleScope, SwiftNames.Alias(name), origin);
        }

        for (var at = 0; at < types.Count; at++)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var (type, origin) = types[at];
            var declares = aliased.Contains(type.Name) && context.Names.Declare(ModuleScope, SwiftNames.Alias(type.Name), origin);
            context.AddFile(new OutputPath([], type.Name, NativeLanguage.Swift.Extension), origin, bodies[at].Source(declares));
        }

        foreach (var (model, name, origin, contract) in models)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            context.AddFile(new OutputPath([], name, NativeLanguage.Swift.Extension), origin, model.Source());
            context.AddFile(
                new OutputPath([], SwiftScreenProvider.ClassName(name), NativeLanguage.Swift.Extension), origin, new SwiftScreenProvider(contract.Stamp.Model).Source());
        }

        foreach (var (catalog, contract, origin) in catalogs)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            if (catalog.NamesModel)
                context.Names.Declare(ModuleScope, SwiftNames.Alias(contract.Stamp.Model.NativeName), origin);
            context.AddFile(new OutputPath([], SwiftCatalog.Name(contract.Stamp.Model.NativeName), NativeLanguage.Swift.Extension), origin, catalog.Source());
        }
    }

    // The preview catalog of each generated model whose contract has previews: its name, in the scope of the module, and
    // its cases, each a preview's method's name as a member's, which two previews of the contract cannot share and which
    // cannot be a member the enum has; and its IDs, which no other preview of the catalogs may have as Swift compares
    // strings. A catalog with any of these problems is not generated.
    private static List<(SwiftCatalog Catalog, SetContract Contract, ModelRef Origin)> Catalogs(
        EmitContext context, IEnumerable<(SetContract Contract, ModelRef Origin)> models)
    {
        var generated = models.ToList();
        var clashing = SameIds(context, generated);
        var catalogs = new List<(SwiftCatalog Catalog, SetContract Contract, ModelRef Origin)>();
        foreach (var (contract, origin) in generated)
        {
            var previews = context.Previews.Where(preview => ReferenceEquals(preview.Contract, contract)).ToList();
            if (previews.Count == 0 || clashing.Contains(contract))
                continue;

            var name = SwiftCatalog.Name(contract.Stamp.Model.NativeName);
            if (!context.Names.Declare(ModuleScope, name, origin, $"the preview catalog of contract {contract.Stamp.Model.NativeName}"))
                continue;
            var cases = context.CatalogCases(origin, name, previews, SwiftNames.Member, SwiftCatalog.Reserved);
            if (cases is not null)
                catalogs.Add((new SwiftCatalog(contract.Stamp.Model, cases), contract, origin));
        }

        return catalogs;
    }

    // Swift compares strings by canonical equivalence, so two IDs that C# tells apart, as "\u00E9" and "e\u0301", can be
    // one Swift string: two cases of one raw value, of which init(rawValue:) finds the first, or two catalogs' previews
    // that the app cannot tell apart by ID. Each preview whose ID, composed (NFC), is an earlier one's, in ordinal order,
    // is a clash naming both, and its catalog is not generated. Without the composition, as with invariant
    // globalization, whose normalization does nothing, an ID that is not ASCII cannot be compared, which is said once.
    // Returns the contracts whose catalogs are not generated.
    private static HashSet<SetContract> SameIds(EmitContext context, List<(SetContract Contract, ModelRef Origin)> models)
    {
        var origins = new Dictionary<SetContract, ModelRef>(ReferenceEqualityComparer.Instance);
        foreach (var (contract, origin) in models)
            origins.Add(contract, origin);
        var previews = context.Previews.Where(preview => origins.ContainsKey(preview.Contract)).ToList();
        var clashing = new HashSet<SetContract>(ReferenceEqualityComparer.Instance);
        var first = new Dictionary<string, CapturedPreview>(StringComparer.Ordinal);
        foreach (var preview in previews)
        {
            if (SwiftCatalog.Composed(preview.Id) is not { } composed)
            {
                if (previews.Count > 1)
                {
                    context.Report(EmitRules.NameClash, origins[preview.Contract],
                        $"the preview {preview.Source} has the ID {SwiftCatalog.Literal(preview.Id)}, which is not ASCII, and Swift compares " +
                        "IDs by canonical equivalence, which this run cannot, as its .NET has no Unicode normalization, as with " +
                        "invariant globalization: run the build with ICU, or give the preview an ASCII ID");
                    clashing.Add(preview.Contract);
                }

                continue;
            }

            if (first.TryGetValue(composed, out var earlier))
            {
                context.Report(EmitRules.NameClash, origins[preview.Contract],
                    $"the previews {earlier.Source}, of ID {SwiftCatalog.Literal(earlier.Id)}, and {preview.Source}, of ID " +
                    $"{SwiftCatalog.Literal(preview.Id)}, have one Swift string as their IDs, as Swift compares strings by canonical " +
                    "equivalence: give one of them another ID");
                clashing.Add(preview.Contract);
            }
            else
            {
                first.Add(composed, preview);
            }
        }

        return clashing;
    }

    // The model's streams and methods, in the scope of the model, and the names of its preview handle, in the scope of
    // the handle; a name Swift refuses is reported and not declared. An edit has its editable's name, and declares none.
    private static bool DeclareModel(EmitContext context, SetContract contract)
    {
        var model = contract.Stamp.Model;
        var members = $"model {model.NativeName}";
        var handle = $"preview {model.NativeName}.Preview";
        context.Names.Open(members, ["self"], ignoreCase: false);
        context.Names.Open(handle, [], ignoreCase: false);
        var declared = true;
        foreach (var stream in model.Streams)
        {
            var origin = new ModelRef(contract, Members: ImmutableArray.Create(stream.Name));
            declared &= DeclareMember(context, members, origin, "stream", stream.Name, model.NativeName);
            switch (stream.Kind)
            {
                case StreamKind.Events:
                    declared &= context.Names.Declare(handle, SwiftNames.Handle("emit", stream.Name), origin);
                    break;
                case StreamKind.KeyedList:
                    declared &= context.Names.Declare(handle, SwiftNames.Handle("set", stream.Name), origin);
                    declared &= context.Names.Declare(handle, SwiftNames.Handle("update", stream.Name), origin);
                    break;
                default:
                    declared &= context.Names.Declare(handle, SwiftNames.Handle("set", stream.Name), origin);
                    break;
            }
        }

        foreach (var member in model.Members)
        {
            var origin = new ModelRef(contract, Members: ImmutableArray.Create(member.Name));
            if (member.Kind == MemberKind.Method)
                declared &= DeclareMember(context, members, origin, "method", member.Name, model.NativeName);
            declared &= context.Names.Declare(handle, SwiftNames.Handle("on", member.Name), origin);
        }

        return declared;
    }

    // The fields of a record, the members of an enum, and the cases of a union and the fields of each, each in the scope
    // of what declares it, in its logical spelling; a name Swift refuses is reported and not declared.
    private static bool DeclareMembers(EmitContext context, SetContract contract, NamedTypeModel type)
    {
        var declared = true;
        switch (type.Kind)
        {
            case NamedKind.Record:
                declared &= DeclareFields(context, $"record {type.Name}", ["self"], contract, type.Name, [], type.Fields, refuseSelf: true);
                break;
            case NamedKind.Enum:
                var members = $"enum {type.Name}";
                context.Names.Open(members, ["self"], ignoreCase: false);
                foreach (var member in type.Members)
                    declared &= DeclareMember(context, members, new ModelRef(contract, type.Name, ImmutableArray.Create(member)), "enum member", member, type.Name);
                break;
            case NamedKind.Union:
                var cases = $"union {type.Name}";
                context.Names.Open(cases, type.IsKeyed ? ["self", "key"] : ["self"], ignoreCase: false);
                foreach (var @case in type.Cases)
                {
                    var origin = new ModelRef(contract, type.Name, ImmutableArray.Create(@case.Name));
                    if (type.IsKeyed && SwiftNames.Member(@case.Name) == "key")
                    {
                        context.Report(SwiftRules.CaseNamedKey, origin, SwiftNames.NamedKey(@case.Name, type.Name));
                        declared = false;
                    }
                    else
                    {
                        declared &= DeclareMember(context, cases, origin, "union case", @case.Name, type.Name);
                    }

                    declared &= DeclareFields(context, $"case {type.Name}.{@case.Name}", [], contract, type.Name, [@case.Name], @case.Fields, refuseSelf: false);
                }

                break;
        }

        return declared;
    }

    private static bool DeclareMember(EmitContext context, string scope, ModelRef origin, string kind, string name, string type)
    {
        var member = SwiftNames.Member(name);
        if (member != "self")
            return context.Names.Declare(scope, member, origin);

        context.Report(SwiftRules.MemberNamedSelf, origin, SwiftNames.NamedSelf(kind, name, type));
        return false;
    }

    // A record's fields, or a case's: a case's are payload labels, which may be any name, `self` too.
    private static bool DeclareFields(
        EmitContext context, string scope, ImmutableArray<string> reserved, SetContract contract, string type, ImmutableArray<string> path,
        EquatableArray<FieldModel> fields, bool refuseSelf)
    {
        context.Names.Open(scope, reserved, ignoreCase: false);
        var declared = true;
        foreach (var field in fields)
        {
            var origin = new ModelRef(contract, type, path.Add(field.Name));
            declared &= refuseSelf
                ? DeclareMember(context, scope, origin, "field", field.Name, type)
                : context.Names.Declare(scope, SwiftNames.Member(field.Name), origin);
        }

        return declared;
    }

    // The value types of a record's fields or of a union's cases' fields; none for an enum.
    private static IEnumerable<ValueTypeModel> Values(NamedTypeModel type) =>
        type.Kind == NamedKind.Record ? type.Fields.Select(field => field.Type) : type.Cases.SelectMany(@case => @case.Fields).Select(field => field.Type);

    // The cycles of inline storage, as the strongly connected components of the graph "type A stores type B inline",
    // where a field or payload of type B or B? is stored inline and a list is not: each type's component, by a number,
    // found by Tarjan's algorithm over the types in order and their edges in field order, so the numbers are the same in
    // every run. A type stores a type of its own component inline only when it is in a cycle.
    internal static Dictionary<string, int> Cycles(IReadOnlyList<NamedTypeModel> types)
    {
        var byName = types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var component = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var components = 0;

        void Visit(string name)
        {
            index[name] = low[name] = index.Count;
            stack.Push(name);
            onStack.Add(name);
            foreach (var held in Values(byName[name]).Select(SwiftValueTypes.Inline).OfType<string>().Where(byName.ContainsKey))
            {
                if (!index.ContainsKey(held))
                {
                    Visit(held);
                    low[name] = Math.Min(low[name], low[held]);
                }
                else if (onStack.Contains(held))
                {
                    low[name] = Math.Min(low[name], index[held]);
                }
            }

            if (low[name] != index[name])
                return;

            var number = components++;
            string popped;
            do
            {
                popped = stack.Pop();
                onStack.Remove(popped);
                component[popped] = number;
            }
            while (popped != name);
        }

        foreach (var type in types)
        {
            if (!index.ContainsKey(type.Name))
                Visit(type.Name);
        }

        return component;
    }
}
