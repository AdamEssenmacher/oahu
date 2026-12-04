using System.Collections.Immutable;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// A contract as the generators see it: its native name, its streams and members in their numbering, and the records,
/// unions and enums it reaches, with its canonical signature and contract hash.
/// </summary>
internal sealed class ContractModel(
    string nativeName,
    ImmutableArray<StreamModel> streams,
    ImmutableArray<MemberModel> members,
    ImmutableArray<NamedTypeModel> types)
{
    /// <summary>The interface's name without a leading <c>I</c> that an upper-case letter follows.</summary>
    public string NativeName { get; } = nativeName;

    /// <summary>The streams, by number: in declaration order.</summary>
    public ImmutableArray<StreamModel> Streams { get; } = streams;

    /// <summary>The members, by number: methods and edits in declaration order, an edit at its editable's place.</summary>
    public ImmutableArray<MemberModel> Members { get; } = members;

    /// <summary>Every record, union and enum the contract reaches, in the order they are first reached.</summary>
    public ImmutableArray<NamedTypeModel> Types { get; } = types;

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
/// stream. Whether a method returns a <c>Task</c> and takes the screen's token matters to the C# generator only, and
/// is not in the signature.
/// </summary>
internal sealed record MemberModel(
    int Number,
    MemberKind Kind,
    string Name,
    ParameterModel? Value,
    int? EditedStream,
    bool ReturnsTask,
    bool TakesToken);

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
/// </summary>
internal sealed record ValueTypeModel(ValueKind Kind, bool IsNullable, ValueTypeModel? Item = null, string? Name = null);

/// <summary>What a named type is.</summary>
internal enum NamedKind
{
    Record,
    Union,
    Enum,
}

/// <summary>
/// A record, with its fields; a union, with its cases; or an enum, with its members' names. Whether a record is a
/// class or a struct, and an enum member's numeric value, are not on the wire, and are not here.
/// </summary>
internal sealed record NamedTypeModel(
    NamedKind Kind,
    string Name,
    ImmutableArray<FieldModel> Fields,
    ImmutableArray<CaseModel> Cases,
    ImmutableArray<string> Members);

/// <summary>A field of a record or of a union's case: one of its positional parameters.</summary>
internal sealed record FieldModel(string Name, ValueTypeModel Type);

/// <summary>A union's case, with its fields.</summary>
internal sealed record CaseModel(string Name, ImmutableArray<FieldModel> Fields);
