using System;
using System.Collections.Immutable;
using System.Globalization;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// A contract as the generators see it: its native name, its streams and members in their numbering, and the records,
/// unions and enums it reaches, with its canonical signature and contract hash. The native code generator and the C#
/// generator read this one model: the C# generator from the contract's symbols, and the native code generator from
/// the signature. A fact that only the C# generator reads is marked <see cref="CSharpOnlyAttribute"/>. It is not in
/// the signature, and is empty or false in a model read from one. The model holds no symbol, and two models read from
/// the same contract are equal.
/// </summary>
/// <param name="NativeName">The interface's name without a leading <c>I</c> that an upper-case letter follows.</param>
/// <param name="Streams">The streams, by number: in declaration order.</param>
/// <param name="Members">The members, by number: methods and edits in declaration order, an edit at its editable's place.</param>
/// <param name="Types">Every record, union and enum the contract reaches, in the order they are first reached.</param>
/// <param name="QualifiedName">The interface as generated C# writes it, such as <c>global::App.IDownloadViewModel</c>.</param>
/// <param name="Namespace">
/// The namespace the interface is in, as generated C# writes it after <c>namespace</c>: its names joined by dots, a
/// name that is a C# keyword escaped, and no <c>global::</c>. Empty for the global namespace. The types the interface
/// is nested in are not part of it.
/// </param>
/// <param name="IsPublic">
/// Whether the interface and every type it is nested in are public, so that code generated beside it may be public too.
/// </param>
/// <param name="ExternAliases">
/// The extern aliases the qualified names of <paramref name="Types"/> start with, each once, in ordinal order: the
/// aliases generated C# declares with <c>extern alias</c>, each written with <c>@</c>. Empty when every name starts with <c>global::</c>.
/// </param>
/// <param name="ReferencedTypes">The names of the records, unions and enums read from a referenced assembly.</param>
/// <param name="ClassesWithoutBase">Partial classes in the contract's type lookup scopes that derived directly from object when read.</param>
/// <param name="GlobalAliases">The global using alias names visible when this exporter was generated, separated by spaces.</param>
/// <param name="InputFiles">The path fingerprints of generator inputs without MSBuild source markers.</param>
internal sealed record ContractModel(
    string NativeName,
    EquatableArray<StreamModel> Streams,
    EquatableArray<MemberModel> Members,
    EquatableArray<NamedTypeModel> Types,
    [property: CSharpOnly] string QualifiedName,
    [property: CSharpOnly] string Namespace,
    [property: CSharpOnly] bool IsPublic,
    [property: CSharpOnly] EquatableArray<string> ExternAliases = default,
    [property: CSharpOnly] EquatableArray<string> ReferencedTypes = default,
    [property: CSharpOnly] EquatableArray<string> ClassesWithoutBase = default,
    [property: CSharpOnly] string GlobalAliases = "",
    [property: CSharpOnly] string InputFiles = "")
{
    /// <summary>The canonical signature: what the native code is generated from, as text.</summary>
    public string Signature => ContractSignature.Of(this);

    /// <summary>The contract hash: the first 8 bytes of the signature's SHA-256, read big-endian.</summary>
    public ulong Hash => ContractSignature.Hash(Signature);
}

/// <summary>What kind of stream a contract property is.</summary>
internal enum StreamKind
{
    /// <summary><c>IOahuState&lt;T&gt;</c>.</summary>
    State,

    /// <summary><c>IOahuEditable&lt;T&gt;</c>: a state that also gives the contract an edit member.</summary>
    Editable,

    /// <summary><c>IOahuEvents&lt;T&gt;</c>.</summary>
    Events,

    /// <summary><c>IOahuKeyedList&lt;T&gt;</c>.</summary>
    KeyedList,
}

/// <summary>A stream: a contract property whose type is one of the stream interfaces.</summary>
internal sealed record StreamModel(int Number, StreamKind Kind, string Name, ValueTypeModel Type);

/// <summary>What kind of member the screen calls.</summary>
internal enum MemberKind
{
    /// <summary>A method of the contract.</summary>
    Method,

    /// <summary>An editable's edit.</summary>
    Edit,
}

/// <summary>
/// A member the screen calls: a method, with its value parameter if it takes one, or an editable's edit, with its
/// stream. Whether a method returns a <c>Task</c> and whether it takes the screen's token matter to the C# generator
/// only.
/// </summary>
internal sealed record MemberModel(
    int Number,
    MemberKind Kind,
    string Name,
    ParameterModel? Value,
    int? EditedStream,
    [property: CSharpOnly] bool ReturnsTask,
    [property: CSharpOnly] bool TakesToken);

/// <summary>A method's value parameter.</summary>
internal sealed record ParameterModel(string Name, ValueTypeModel Type);

/// <summary>What a value is on the wire.</summary>
internal enum ValueKind
{
    Bool,
    Int,
    Long,
    Double,
    String,
    Instant,
    Duration,
    Color,
    Unit,
    List,
    Named,
}

/// <summary>
/// The type of a value: a kind, whether it is nullable, a list's item type, or the name of the record, union or enum.
/// A list's item may be a list, to <see cref="MaxLists"/> lists one inside another. No deeper type can be made, so
/// whatever goes from a list to its item, as this record's equality does, goes no deeper than that.
/// </summary>
internal sealed record ValueTypeModel(ValueKind Kind, bool IsNullable, ValueTypeModel? Item = null, string? Name = null)
{
    /// <summary>
    /// The most lists a value's type has one inside another. A nullable list is a list, and a nullable value is not
    /// one more. A record or union between two lists is another type, whose lists are counted on their own.
    /// </summary>
    internal const int MaxLists = 8;

    private readonly int _lists = Counted(Item);
    private readonly ValueTypeModel? _item = Item;

    /// <summary>The rule, as each thing that refuses a deeper type says it.</summary>
    internal static string ListsRule { get; } =
        $"A value's type has at most {MaxLists.ToString(CultureInfo.InvariantCulture)} lists, one inside another.";

    /// <summary>A list's item type. Setting it counts the lists again, so a copy is held to the rule too.</summary>
    public ValueTypeModel? Item
    {
        get => _item;
        init
        {
            _lists = Counted(value);
            _item = value;
        }
    }

    /// <summary>How many lists, one inside another, the type is: 0 for a value that is not a list.</summary>
    internal int Lists => _lists;

    // An item keeps its own count, so this is one addition, and nothing is walked to refuse a type.
    private static int Counted(ValueTypeModel? item)
    {
        var lists = item is null ? 0 : item._lists + 1;
        return lists <= MaxLists ? lists : throw new ArgumentException(ListsRule, nameof(item));
    }
}

/// <summary>What a named type is.</summary>
internal enum NamedKind
{
    Record,
    Union,
    Enum,
}

// PartsRead is named below as text, not a cref: AdamE.Oahu.Build compiles this file without that class.
/// <summary>
/// A record, with its fields; a union, with its cases; or an enum, with its members' names. An enum member's numeric
/// value is not on the wire, and is not here.
/// </summary>
/// <param name="Kind">What the type is.</param>
/// <param name="Name">The type's name alone, by which native code names it.</param>
/// <param name="Fields">A record's fields.</param>
/// <param name="Cases">A union's cases.</param>
/// <param name="Members">An enum's members' names.</param>
/// <param name="IsKeyed">
/// Whether the record or union is a row: whether it implements <c>IOahuKeyed</c>. It is a fact of the type, whatever
/// uses it, and native code gives a row its identity from its key. An enum is never one.
/// </param>
/// <param name="QualifiedName">
/// The type as generated C# writes it: a qualifier and <c>::</c>, its namespaces and the types it is nested in, and its
/// name, with a name that is a C# keyword escaped, such as <c>global::App.Board.@event</c>. A type in the global
/// namespace is its qualifier, <c>::</c> and its name. The qualifier is the first under which the name binds to this
/// type, with every contract's exporter declared: <c>global</c>, then each other extern alias of the compilation's
/// references in ordinal order, then <c>@global</c> last, an alias of the references that list <c>global</c> among
/// their aliases. An alias is written with <c>@</c>, such as <c>@Models::Library.Point</c> for an assembly referenced
/// only by that alias.
/// </param>
/// <param name="IsValueType">
/// Whether the type is a record struct or an enum, and not a record class. A nullable value of a value type is a
/// <c>Nullable&lt;T&gt;</c> in C#, and of a class it is a reference that may be null.
/// </param>
/// <param name="Parts">
/// How many declarations the type has, when one of them is <c>partial</c>, and 0 when none is. Only a partial type can
/// have a part another source generator writes, which Oahu's generator does not see. The exporter carries what the
/// generator read of each partial type, and the analyzer compares that with the type as the project is built, as
/// <c>PartsRead</c> says.
/// </param>
/// <param name="Interfaces">
/// The partial interfaces the record or union implements, those it implements through other interfaces included, each
/// with how many declarations it has, in ordinal order of their names. A part of one that another source generator
/// writes can make the type a row, as a part of <c>IOahuKeyed</c>'s list of interfaces, which Oahu's generator does not
/// see.
/// </param>
/// <param name="CaseCandidates">Qualified names and written base names of nested records that could become cases after generation.</param>
internal sealed record NamedTypeModel(
    NamedKind Kind,
    string Name,
    EquatableArray<FieldModel> Fields,
    EquatableArray<CaseModel> Cases,
    EquatableArray<string> Members,
    bool IsKeyed,
    [property: CSharpOnly] string QualifiedName,
    [property: CSharpOnly] bool IsValueType,
    [property: CSharpOnly] int Parts = 0,
    [property: CSharpOnly] EquatableArray<InterfaceParts> Interfaces = default,
    [property: CSharpOnly] EquatableArray<string> CaseCandidates = default);

/// <summary>
/// A partial interface a record or union implements, by its namespaces, the types it is nested in and its metadata
/// name, such as <c>App.IRow</c> or <c>App.Board+IRow`1</c>, with how many declarations it has.
/// </summary>
internal sealed record InterfaceParts([property: CSharpOnly] string Name, [property: CSharpOnly] int Parts);

/// <summary>A field of a record or of a union's case: one of its positional parameters.</summary>
internal sealed record FieldModel(string Name, ValueTypeModel Type);

/// <summary>
/// A union's case, with its fields, and the case as generated C# writes it, as a named type's qualified name is. A
/// case has its own, so that generated C# writes it as it is and escapes nothing itself.
/// </summary>
internal sealed record CaseModel(string Name, EquatableArray<FieldModel> Fields, [property: CSharpOnly] string QualifiedName);
