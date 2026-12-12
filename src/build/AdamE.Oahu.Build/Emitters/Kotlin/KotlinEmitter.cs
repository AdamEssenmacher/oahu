using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The Kotlin emitter: it generates, into one package that a run names, a source file for each record, union and enum
/// the run's contracts use, each with its codec, as <see cref="KotlinValueTypes"/> says.
/// </summary>
/// <remarks>
/// <para>
/// It takes one option, <see cref="PackageOption"/>, which a run must give: the package of every file it generates. A
/// file is in its package's folders, as Kotlin tools expect, and is named after its type: <c>a/b/c/Point.kt</c> for a
/// type <c>Point</c> and the package <c>a.b.c</c>.
/// </para>
/// <para>
/// <b>Names.</b> It declares in <see cref="NameTable"/>, compared with letter case, as Kotlin and the JVM do: each type
/// and its codec, <c>TCodec</c>, in the scope of the package, which holds the names of every contract; a union's cases
/// in the union's scope; and the fields of a record or a case, and an enum's members, each in a scope of its own, in
/// the spelling generated code gives them. A type that two contracts both use, with one signature line, is one
/// declaration and one file; two types of one name and other lines are a clash of names, and so is a type named as
/// another's codec. A file is generated only for a type whose names were all declared.
/// </para>
/// </remarks>
internal sealed class KotlinEmitter : INativeEmitter
{
    /// <summary>The option that names the package of the generated files, such as <c>com.example.app</c>.</summary>
    internal const string PackageOption = "package";

    /// <inheritdoc />
    public string Language => NativeLanguage.Kotlin.Name;

    /// <inheritdoc />
    public ImmutableArray<EmitterOption> Options { get; } =
    [
        new(PackageOption, Required: true, Validate: value => KotlinNames.PackageProblem(value) is { } problem ? (NativeRules.OptionInvalid, problem) : null),
    ];

    /// <inheritdoc />
    public void Emit(EmitContext context)
    {
        var package = context.Option(PackageOption)!;
        var directories = package.Split('.').ToImmutableArray();
        var packageScope = $"package {package}";
        context.Names.Open(packageScope, [], ignoreCase: false);

        // Every name the package generates is declared before any file is made, as each file's imports depend on them all.
        var generated = new HashSet<string>(StringComparer.Ordinal);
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

                // A type whose name clashes declares nothing more, so that one clash is one diagnostic.
                var origin = new ModelRef(contract, type.Name);
                if (!Declare(context, packageScope, type.Name, origin, generated))
                    continue;
                var declared = Declare(context, packageScope, type.Name + "Codec", origin, generated);
                declared &= DeclareMembers(context, $"{package}.{type.Name}", contract, type);
                if (declared)
                    types.Add((type, origin));
            }
        }

        foreach (var (type, origin) in types)
            context.AddFile(new OutputPath(directories, type.Name, NativeLanguage.Kotlin.Extension), origin, KotlinValueTypes.Source(package, generated, type));
    }

    private static bool Declare(EmitContext context, string scope, string name, ModelRef origin, HashSet<string> generated)
    {
        if (!context.Names.Declare(scope, name, origin))
            return false;
        generated.Add(name);
        return true;
    }

    // The fields of a record, the cases of a union and the fields of each, and the members of an enum, each in the
    // scope of what declares them, in the spelling generated code gives them.
    private static bool DeclareMembers(EmitContext context, string qualified, SetContract contract, NamedTypeModel type)
    {
        var declared = true;
        switch (type.Kind)
        {
            case NamedKind.Record:
                declared &= DeclareFields(context, $"record {qualified}", contract, type.Name, [], type.Fields);
                break;
            case NamedKind.Union:
                var scope = $"union {qualified}";
                context.Names.Open(scope, [], ignoreCase: false);
                foreach (var @case in type.Cases)
                {
                    declared &= context.Names.Declare(scope, @case.Name, new ModelRef(contract, type.Name, ImmutableArray.Create(@case.Name)));
                    declared &= DeclareFields(context, $"case {qualified}.{@case.Name}", contract, type.Name, [@case.Name], @case.Fields);
                }

                break;
            case NamedKind.Enum:
                var entries = $"enum {qualified}";
                context.Names.Open(entries, [], ignoreCase: false);
                foreach (var member in type.Members)
                    declared &= context.Names.Declare(entries, member, new ModelRef(contract, type.Name, ImmutableArray.Create(member)));
                break;
        }

        return declared;
    }

    private static bool DeclareFields(
        EmitContext context, string scope, SetContract contract, string type, ImmutableArray<string> path, EquatableArray<FieldModel> fields)
    {
        context.Names.Open(scope, [], ignoreCase: false);
        var declared = true;
        foreach (var field in fields)
            declared &= context.Names.Declare(scope, KotlinNames.Member(field.Name), new ModelRef(contract, type, path.Add(field.Name)));
        return declared;
    }
}
