using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>Something in a contract that the model cannot represent, with the symbol it is about.</summary>
internal sealed record ModelProblem(ISymbol Symbol, string Message);

/// <summary>
/// Reads the model of a contract from its symbols, in source or in a referenced assembly alike. It reads a contract's
/// shape only: what the model cannot represent is a problem, and then there is no model. The rules a contract follows
/// beyond that are the analyzer's to check.
/// </summary>
internal sealed class ContractModelBuilder
{
    private readonly ContractValues _values;
    private readonly CancellationToken _cancellationToken;
    private readonly List<ModelProblem> _problems = [];

    // The named types reached, in the order they were first reached, and what each is once its fields are read. A type
    // is listed when it is first reached, before its fields are, so a type that reaches itself is listed once.
    private readonly List<INamedTypeSymbol> _order = [];
    private readonly Dictionary<INamedTypeSymbol, NamedTypeModel?> _types = new(SymbolEqualityComparer.Default);

    private ContractModelBuilder(ContractValues values, CancellationToken cancellationToken)
    {
        _values = values;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Reads a contract. Returns its model, or null and the problems that prevented one.</summary>
    internal static (ContractModel? Model, ImmutableArray<ModelProblem> Problems) Build(
        INamedTypeSymbol contract, ContractValues values, CancellationToken cancellationToken = default)
    {
        var builder = new ContractModelBuilder(values, cancellationToken);
        var model = builder.Read(contract);
        return builder._problems.Count == 0 ? (model, ImmutableArray<ModelProblem>.Empty) : (null, builder._problems.ToImmutableArray());
    }

    /// <summary>The interface's name without a leading <c>I</c> that an upper-case letter follows.</summary>
    internal static string NativeName(string interfaceName) =>
        interfaceName.Length > 1 && interfaceName[0] == 'I' && interfaceName[1] is >= 'A' and <= 'Z'
            ? interfaceName.Substring(1)
            : interfaceName;

    private ContractModel Read(INamedTypeSymbol contract)
    {
        var streams = ImmutableArray.CreateBuilder<StreamModel>();

        // The members in declaration order: each method, and each editable, whose edit is a member at its place. A
        // method's value is read only after every stream's, so that the types are reached streams first, then members,
        // whichever is declared first.
        var declared = new List<(ISymbol Member, int EditedStream)>();

        if (contract.IsGenericType)
            Problem(contract, "A contract is not generic.");

        // An interface's members do not include those it inherits, and nothing orders them among its own.
        if (!contract.AllInterfaces.IsEmpty)
        {
            Problem(contract, $"Contract {contract.Name} extends {contract.AllInterfaces[0].ToDisplayString()}. A contract " +
                "extends no interface: every member is declared on the contract itself.");
        }

        // Declaration order across properties and methods is the order of the methods, a property's getter at its
        // place: in a referenced assembly, properties and methods are listed apart, and the methods in declaration
        // order. Read from source the same way, so that both give one numbering.
        foreach (var member in contract.GetMembers())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (member)
            {
                // A member with a body is not the view model's to implement, and a private one is not read from a
                // referenced assembly at all, so it would be numbered in source only.
                case IMethodSymbol { MethodKind: MethodKind.PropertyGet, IsStatic: false, IsAbstract: false, AssociatedSymbol: { } bodied }:
                    Problem(bodied, $"Property {bodied.Name} has a body. A contract's members have none.");
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary, IsStatic: false, IsAbstract: false }:
                    Problem(member, $"Method {member.Name} has a body. A contract's members have none.");
                    break;
                case IMethodSymbol { MethodKind: MethodKind.PropertyGet, AssociatedSymbol: IPropertySymbol property }:
                    if (ReadStream(property, streams) is { Kind: StreamKind.Editable } editable)
                        declared.Add((property, editable.Number));
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method:
                    declared.Add((method, -1));
                    break;
                case IMethodSymbol { MethodKind: MethodKind.PropertySet, AssociatedSymbol: { } setProperty }:
                    Problem(setProperty, $"Stream {setProperty.Name} has a setter. A stream is a get-only property.");
                    break;
                case IMethodSymbol:
                    // Event accessors and the like: the member they belong to is reported below.
                    break;
                case IPropertySymbol { GetMethod: null } property:
                    Problem(property, $"Property {property.Name} has no getter. A stream is a get-only property.");
                    break;
                case IPropertySymbol:
                    // Read through its getter, at its place in the methods' order.
                    break;
                default:
                    Problem(member, $"{member.Name} is not a stream or a method. A contract declares streams and methods only.");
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

        var types = _order.Select(type => _types[type]).Where(type => type is not null).Select(type => type!).ToImmutableArray();
        foreach (var clash in types.GroupBy(type => type.Name, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            var first = _order.First(type => type.Name == clash.Key);
            Problem(first, $"The contract uses two types named {clash.Key}. Native code names a type by its name alone.");
        }

        return new ContractModel(NativeName(contract.Name), streams.ToImmutable(), members.ToImmutable(), types);
    }

    // The stream a property is, numbered and listed; or null after reporting why it is none.
    private StreamModel? ReadStream(IPropertySymbol property, ImmutableArray<StreamModel>.Builder streams)
    {
        if (property.IsStatic || property.IsIndexer || property.Type is not INamedTypeSymbol { IsGenericType: true } type)
        {
            Problem(property, $"Property {property.Name} is not a stream. A stream is an instance property of type " +
                "IOahuState<T>, IOahuEditable<T>, IOahuEvents<T> or IOahuKeyedList<T>.");
            return null;
        }

        var definition = type.OriginalDefinition;
        StreamKind kind;
        if (Is(definition, _values.State))
            kind = StreamKind.State;
        else if (Is(definition, _values.Editable))
            kind = StreamKind.Editable;
        else if (Is(definition, _values.Events))
            kind = StreamKind.Events;
        else if (Is(definition, _values.KeyedList))
            kind = StreamKind.KeyedList;
        else
        {
            Problem(property, $"Property {property.Name} is not a stream. A stream is an instance property of type " +
                "IOahuState<T>, IOahuEditable<T>, IOahuEvents<T> or IOahuKeyedList<T>.");
            return null;
        }

        if (Value(type.TypeArguments[0], property) is not { } value)
            return null;

        var stream = new StreamModel(streams.Count, kind, property.Name, value);
        streams.Add(stream);
        return stream;
    }

    private void ReadMethod(IMethodSymbol method, ImmutableArray<MemberModel>.Builder members)
    {
        if (method.IsStatic || method.IsGenericMethod)
        {
            Problem(method, $"Method {method.Name} is {(method.IsStatic ? "static" : "generic")}. A contract's methods are " +
                "instance methods with no type parameters.");
            return;
        }

        var returnsTask = Is(method.ReturnType, _values.Task);
        if (!method.ReturnsVoid && !returnsTask)
        {
            Problem(method, $"Method {method.Name} returns {method.ReturnType.ToDisplayString()}. A contract's method " +
                "returns void or Task.");
            return;
        }

        // The token too: native code always sends the value, once, and nothing comes back through a parameter.
        foreach (var parameter in method.Parameters)
        {
            var what = parameter.RefKind != RefKind.None ? "is passed by reference"
                : parameter.IsParams ? "is params"
                : parameter.IsOptional ? "is optional"
                : null;
            if (what is not null)
            {
                Problem(parameter, $"Parameter {parameter.Name} of method {method.Name} {what}. A method's parameter has no " +
                    "modifier and no default value.");
                return;
            }
        }

        var parameters = method.Parameters;
        var takesToken = parameters.Length > 0 && Is(parameters[parameters.Length - 1].Type, _values.CancellationToken);
        if (takesToken)
            parameters = parameters.RemoveAt(parameters.Length - 1);

        if (parameters.Length > 1)
        {
            Problem(method, $"Method {method.Name} takes {parameters.Length} values. A method takes one value at most: " +
                "take a record of them.");
            return;
        }

        ParameterModel? value = null;
        if (parameters.Length == 1)
        {
            if (Value(parameters[0].Type, parameters[0]) is not { } type)
                return;
            value = new ParameterModel(parameters[0].Name, type);
        }

        members.Add(new MemberModel(members.Count, MemberKind.Method, method.Name, value, null, returnsTask, takesToken));
    }

    // The type of a value, or null when it is not one, after reporting why.
    private ValueTypeModel? Value(ITypeSymbol type, ISymbol where)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            return Nullable(Value(nullable.TypeArguments[0], where), where);

        if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated)
            return Nullable(Value(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), where), where);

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
                return Value(named.TypeArguments[0], where) is { } item ? new ValueTypeModel(ValueKind.List, false, item) : null;
            if (Named(named, where) is { } name)
                return new ValueTypeModel(ValueKind.Named, false, Name: name);
            return null;
        }

        Problem(where, $"{type.ToDisplayString()} is not a type a contract value may have.");
        return null;
    }

    private ValueTypeModel? Nullable(ValueTypeModel? value, ISymbol where)
    {
        if (value is null)
            return null;
        if (value.IsNullable)
        {
            Problem(where, "A nullable value's type is never itself nullable.");
            return null;
        }

        return value with { IsNullable = true };
    }

    // The name of an enum, a record or a union, which is read and listed the first time it is reached; or null after
    // reporting why the type is none of them.
    private string? Named(INamedTypeSymbol type, ISymbol where)
    {
        if (_types.ContainsKey(type))
            return type.Name;

        NamedKind kind;
        if (type.TypeKind == TypeKind.Enum)
            kind = NamedKind.Enum;
        else if (!type.IsGenericType && _values.IsRecord(type, _cancellationToken))
        {
            if (type.IsAbstract)
                kind = NamedKind.Union;
            else if (type.BaseType is { IsRecord: true, IsAbstract: true } union && Is(type.ContainingType, union))
            {
                Problem(where, $"{type.ToDisplayString()} is a case of the union {union.Name}. A value's type is the union, " +
                    "not one of its cases.");
                return null;
            }
            else
                kind = NamedKind.Record;
        }
        else
        {
            Problem(where, $"{type.ToDisplayString()} is not a type a contract value may have.");
            return null;
        }

        _order.Add(type);
        _types.Add(type, null);
        _types[type] = kind switch
        {
            NamedKind.Enum => new NamedTypeModel(kind, type.Name, ImmutableArray<FieldModel>.Empty,
                ImmutableArray<CaseModel>.Empty,
                type.GetMembers().OfType<IFieldSymbol>().Where(field => field.HasConstantValue).Select(field => field.Name)
                    .ToImmutableArray()),
            NamedKind.Record => new NamedTypeModel(kind, type.Name, Fields(type), ImmutableArray<CaseModel>.Empty,
                ImmutableArray<string>.Empty),
            _ => new NamedTypeModel(kind, type.Name, ImmutableArray<FieldModel>.Empty,
                ContractValues.UnionCases(type).Select(@case => new CaseModel(@case.Name, Fields(@case))).ToImmutableArray(),
                ImmutableArray<string>.Empty),
        };
        return type.Name;
    }

    // A record's or a case's fields: its positional parameters, in order.
    private ImmutableArray<FieldModel> Fields(INamedTypeSymbol record)
    {
        var fields = ImmutableArray.CreateBuilder<FieldModel>();
        foreach (var parameter in ContractValues.PositionalParameters(record, _cancellationToken))
        {
            if (Value(parameter.Type, parameter) is { } type)
                fields.Add(new FieldModel(parameter.Name, type));
        }

        return fields.ToImmutable();
    }

    private static bool Is(ITypeSymbol? type, INamedTypeSymbol? known) =>
        known is not null && SymbolEqualityComparer.Default.Equals(type, known);

    private void Problem(ISymbol symbol, string message) => _problems.Add(new ModelProblem(symbol, message));
}
