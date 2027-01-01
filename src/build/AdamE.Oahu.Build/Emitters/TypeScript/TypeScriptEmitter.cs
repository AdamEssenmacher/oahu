using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// The TypeScript emitter: it generates, into one folder, a source file for each record, union and enum the run's
/// contracts use, each with its codec, as <see cref="TypeScriptValueTypes"/> says; for each contract its model, which
/// is also its screen provider, as <see cref="TypeScriptModel"/> says; and one file that lists every model, as
/// <see cref="TypeScriptScreens"/> says. The files build on the runtime <c>@oahu/runtime</c>, and suit any screen
/// written in TypeScript or JavaScript, with React or without.
/// </summary>
/// <remarks>
/// <para>
/// It takes one option, <see cref="RuntimeOption"/>, which a run may give: the module every file imports the runtime
/// from, <c>@oahu/runtime</c> unless it says another. A file is named after what it declares, <c>Point.ts</c> for a
/// type <c>Point</c> and <c>Download.ts</c> for a contract <c>Download</c>, in the output folder itself, and each
/// imports the others by their files' names with <c>.js</c>, as a module that Node or a bundler resolves does. The
/// list of the models is <c>oahu/screens.ts</c>.
/// </para>
/// <para>
/// <b>Names.</b> It declares in <see cref="NameTable"/> every name it generates from a contract, each in the scope
/// TypeScript declares it in: each type and each model in the folder, whose files' names a disk may compare ignoring
/// letter case; a record's fields; a union's cases, and each case's fields; an enum's values; and a model's members,
/// the properties of its streams and the functions of its methods, a <c>Task</c> method's <c>awaitX</c> among them.
/// <see cref="TypeScriptNames"/> gives each its spelling, with an underscore after a name JavaScript gives a meaning.
/// A type that two contracts both use, with one signature line, is one declaration and one file. A file is generated
/// only for a type whose names were all declared, and a model only when its names were and every type its contract
/// uses was generated.
/// </para>
/// <para>
/// Every generated file is a module of its own, so a type's name hides nothing outside its own file and the files
/// that import it, where <see cref="TypeScriptImports"/> keeps it apart from the runtime's names and the globals the
/// file refers to. So the emitter reserves no type's name: a record may be named <c>Promise</c>, <c>Object</c> or
/// <c>OahuReader</c>.
/// </para>
/// <para>
/// It plans no preview catalog: a run's previews are left to the other languages.
/// </para>
/// </remarks>
internal sealed class TypeScriptEmitter : INativeEmitter
{
    /// <summary>The option that names the module generated code imports the runtime from, such as <c>@oahu/runtime</c>.</summary>
    internal const string RuntimeOption = "runtime";

    /// <inheritdoc />
    public string Language => NativeLanguage.TypeScript.Name;

    /// <inheritdoc />
    public ImmutableArray<EmitterOption> Options { get; } =
    [
        new(RuntimeOption, Required: false, Validate: TypeScriptNames.RuntimeProblem),
    ];

    /// <inheritdoc />
    public void Emit(EmitContext context)
    {
        var runtime = context.Option(RuntimeOption) ?? TypeScriptNames.DefaultRuntime;

        // The folder: every type and every model, each a file named after it. The contracts' rules already keep two of
        // them from one name, compared ignoring letter case and underscores, so nothing clashes here today; the scope
        // is what tells it if a rule changes. Nothing is reserved, as the remarks say.
        const string folder = "the generated folder";
        context.Names.Open(folder, [], ignoreCase: true);

        var types = new List<(NamedTypeModel Type, ModelRef Origin)>();
        var seen = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            foreach (var type in contract.Stamp.Model.Types)
            {
                // A type two contracts share is declared once, and is one file.
                if (seen.TryGetValue(type.Name, out var first) && first == type)
                    continue;
                seen.TryAdd(type.Name, type);

                // A type whose name clashes declares nothing more, so that one clash is one diagnostic.
                var origin = new ModelRef(contract, type.Name);
                if (!context.Names.Declare(folder, type.Name, origin))
                    continue;
                if (DeclareMembers(context, contract, type))
                    types.Add((type, origin));
            }
        }

        // A model is generated only when every type its contract uses is, as its file imports them: the type itself,
        // not another of its name, which a clash generated in its place.
        var written = types.Select(each => each.Type).ToHashSet();
        var models = new List<(ContractModel Model, ModelRef Origin)>();
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var model = contract.Stamp.Model;
            var origin = new ModelRef(contract);
            if (!context.Names.Declare(folder, model.NativeName, origin))
                continue;
            if (DeclareModel(context, contract) && model.Types.All(written.Contains))
                models.Add((model, origin));
        }

        foreach (var (type, origin) in types)
            context.AddFile(FileOf(type.Name), origin, TypeScriptValueTypes.Source(runtime, type));
        foreach (var (model, origin) in models)
            context.AddFile(FileOf(model.NativeName), origin, TypeScriptModel.Source(runtime, model));

        // The list of the models, which is about no one contract. A run with no model has none.
        if (models.Count > 0)
        {
            context.AddFile(
                new OutputPath(ImmutableArray.Create(TypeScriptScreens.Folder), TypeScriptScreens.Name, NativeLanguage.TypeScript.Extension),
                ModelRef.Run,
                TypeScriptScreens.Source(runtime, [.. models.Select(each => each.Model.NativeName).Order(StringComparer.Ordinal)]));
        }
    }

    private static OutputPath FileOf(string name) => new([], name, NativeLanguage.TypeScript.Extension);

    // The fields of a record, the cases of a union and the fields of each, and the values of an enum, each in the
    // scope of what declares them, in the spelling generated code gives them, compared with letter case.
    private static bool DeclareMembers(EmitContext context, SetContract contract, NamedTypeModel type)
    {
        var declared = true;
        switch (type.Kind)
        {
            case NamedKind.Record:
                var fields = $"record {type.Name}";
                context.Names.Open(fields, [], ignoreCase: false);
                foreach (var field in type.Fields)
                    declared &= context.Names.Declare(fields, TypeScriptNames.Field(field.Name), new ModelRef(contract, type.Name, ImmutableArray.Create(field.Name)));
                break;
            case NamedKind.Union:
                var cases = $"union {type.Name}";
                context.Names.Open(cases, [], ignoreCase: false);
                foreach (var @case in type.Cases)
                {
                    // A case whose name clashes declares nothing more, as a type does.
                    if (!context.Names.Declare(cases, TypeScriptNames.Text(@case.Name), new ModelRef(contract, type.Name, ImmutableArray.Create(@case.Name))))
                    {
                        declared = false;
                        continue;
                    }

                    // The case's own property, kind, is in its scope first, so that a field cannot take its name: a
                    // field named Kind is kind_, and no other field of the case has that spelling.
                    var caseFields = $"case {type.Name}.{@case.Name}";
                    context.Names.Open(caseFields, [TypeScriptNames.Kind], ignoreCase: false);
                    foreach (var field in @case.Fields)
                    {
                        declared &= context.Names.Declare(
                            caseFields, TypeScriptNames.CaseField(field.Name), new ModelRef(contract, type.Name, ImmutableArray.Create(@case.Name, field.Name)));
                    }
                }

                break;
            default:
                var values = $"enum {type.Name}";
                context.Names.Open(values, [], ignoreCase: false);
                foreach (var member in type.Members)
                    declared &= context.Names.Declare(values, TypeScriptNames.Text(member), new ModelRef(contract, type.Name, ImmutableArray.Create(member)));
                break;
        }

        return declared;
    }

    // The members of a model: the property of each stream and the function of each method, and then the awaited form
    // of each Task method, awaitX, declared after every name of the contract, so that a stream or a method of its name
    // keeps it and the Task method is the one told. A method whose own name clashes declares no awaited form, so that
    // one clash is one diagnostic. The scope reserves the names that take an underscore, which no member is spelled as.
    private static bool DeclareModel(EmitContext context, SetContract contract)
    {
        var model = contract.Stamp.Model;
        var members = $"model {model.NativeName}";
        context.Names.Open(members, TypeScriptNames.ObjectMembers.Concat(TypeScriptNames.ModelMembers), ignoreCase: false);
        var declared = true;
        foreach (var stream in model.Streams)
            declared &= context.Names.Declare(members, TypeScriptNames.Member(stream.Name), new ModelRef(contract, Members: ImmutableArray.Create(stream.Name)));

        var awaited = new List<MemberModel>();
        foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method))
        {
            if (!context.Names.Declare(members, TypeScriptNames.Member(method.Name), new ModelRef(contract, Members: ImmutableArray.Create(method.Name))))
                declared = false;
            else if (method.ReturnsTask)
                awaited.Add(method);
        }

        foreach (var method in awaited)
        {
            declared &= context.Names.Declare(
                members, TypeScriptNames.Awaited(method.Name), new ModelRef(contract, Members: ImmutableArray.Create(method.Name)),
                $"the awaited form of method {method.Name}");
        }

        return declared;
    }
}
