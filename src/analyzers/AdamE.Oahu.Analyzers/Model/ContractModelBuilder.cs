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
/// Reads the model of a contract from its symbols, in the compilation that declares the contract. The records, unions
/// and enums the contract uses are read from source or from a referenced assembly alike. It reads a contract's shape
/// only: what the model cannot represent is a problem, and then there is no model. The rules a contract follows beyond
/// that are the analyzer's to check.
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

    // The records and unions whose fields are being read, the innermost on top: each was reached through a field of the
    // one below it. The types are walked with this stack, not with one call inside another for each type, so that a
    // long chain of types cannot run the thread out of stack.
    private readonly Stack<Reading> _reading = new();

    private ContractModelBuilder(ContractValues values, CancellationToken cancellationToken)
    {
        _values = values;
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Reads a contract that the compilation declares. Returns its model, or null and the problems that prevented one.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The compilation does not declare the contract. Only the compilation that declares a contract reads it: what else
    /// needs the contract reads its signature.
    /// </exception>
    internal static (ContractModel? Model, ImmutableArray<ModelProblem> Problems) Build(
        INamedTypeSymbol contract, ContractValues values, CancellationToken cancellationToken = default)
    {
        if (!values.Declares(contract))
        {
            throw new ArgumentException(
                $"Contract {contract.ToDisplayString()} is declared in the assembly {contract.ContainingAssembly?.Name}, " +
                "not in the compilation being read. A contract is read in the compilation that declares it.",
                nameof(contract));
        }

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
        // place.
        foreach (var member in contract.GetMembers())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (member)
            {
                // A member with a body is not the view model's to implement.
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
                case IMethodSymbol { MethodKind: MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise }:
                    // An event's accessors: the event they belong to is reported below.
                    break;
                case IMethodSymbol { IsImplicitlyDeclared: true }:
                    // What the compiler adds for a member that is reported itself, such as a static field's
                    // constructor.
                    break;
                case IMethodSymbol other:
                    // An operator, a conversion, a static constructor: no accessor of a member read elsewhere.
                    Problem(other, $"{other.ToDisplayString()} is not a stream or a method. A contract declares streams " +
                        "and methods only.");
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

        return new ContractModel(NativeName(contract.Name), streams.ToImmutable(), members.ToImmutable(), types, QualifiedName(contract),
            Namespace(contract), IsPublic(contract));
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

        // Whether the property may be null is on the property's type as it is written, which the stream's kind above
        // does not look at.
        if (property.Type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            // What to write in its place has to be a stream, so the message says to make the value nullable only where
            // that gives one. It does not for a keyed list, whose value is its row and never null, nor for OahuUnit,
            // which is never nullable, and where the value is nullable already there is nothing to make.
            var of = type.TypeArguments[0];
            var nullable = of is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } ||
                (of.IsReferenceType && of.NullableAnnotation == NullableAnnotation.Annotated);
            Problem(property, $"Stream {property.Name} is nullable. A stream is never null: " +
                (kind == StreamKind.KeyedList || nullable || Is(of, _values.Unit)
                    ? $"write {definition.Name}<T>, without the `?`."
                    : $"for a value that may be absent, make the value nullable, as in {definition.Name}<T?>."));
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

        // Whether a method returns by reference, and whether its Task may be null, are on the method and not on the
        // type it returns, so the type alone would pass both for a Task.
        var byReference = method.ReturnsByRef || method.ReturnsByRefReadonly;
        var returnsTask = Is(method.ReturnType, _values.Task) && method.ReturnNullableAnnotation != NullableAnnotation.Annotated;
        if (byReference || (!method.ReturnsVoid && !returnsTask))
        {
            Problem(method, $"Method {method.Name} returns {(byReference ? "by reference" : method.ReturnType.ToDisplayString())}. " +
                "A contract's method returns void or Task.");
            return;
        }

        // A variable argument list is on the method and is none of its parameters, so they alone would pass it.
        if (method.IsVararg)
        {
            Problem(method, $"Method {method.Name} takes a variable argument list. A method's parameters are the ones it " +
                "declares, each with no modifier.");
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
        _reading.Push(new Reading(type, kind, IsKeyed(type)));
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
                if (Value(parameter.Type, parameter) is { } type)
                    reading.Add(new FieldModel(parameter.Name, type));
            }
            else
            {
                _types[reading.Type] = reading.Model();
                _reading.Pop();
            }
        }
    }

    // A record or a union part of the way through its fields. A record's fields are its positional parameters, in
    // order, and a union's are those of each of its cases, in order.
    private sealed class Reading(INamedTypeSymbol type, NamedKind kind, bool keyed)
    {
        // What has the fields: the record itself, or each of the union's cases.
        private readonly ImmutableArray<INamedTypeSymbol> _holders =
            kind == NamedKind.Record ? [type] : [.. ContractValues.UnionCases(type)];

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
                    _parameters = ContractValues.PositionalParameters(_holders[_read.Count], cancellationToken);
                    _next = 0;
                }

                if (_next < _parameters.Length)
                    return _parameters[_next++];

                var holder = _holders[_read.Count];
                _read.Add(new CaseModel(holder.Name, _fields.ToImmutable(), QualifiedName(holder)));
                _fields.Clear();
                _parameters = default;
            }
        }

        // Adds the field NextField gave last, once its type is read.
        internal void Add(FieldModel field) => _fields.Add(field);

        internal NamedTypeModel Model() => kind == NamedKind.Record
            ? new NamedTypeModel(kind, type.Name, _read[0].Fields, ImmutableArray<CaseModel>.Empty, ImmutableArray<string>.Empty,
                keyed, QualifiedName(type), type.IsValueType)
            : new NamedTypeModel(kind, type.Name, ImmutableArray<FieldModel>.Empty, _read.ToImmutable(), ImmutableArray<string>.Empty,
                keyed, QualifiedName(type), type.IsValueType);
    }

    // Whether the type implements IOahuKeyed. Of the values a contract may have, only a record or a union can.
    private bool IsKeyed(ITypeSymbol type) =>
        _values.Keyed is { } keyed && type.AllInterfaces.Contains(keyed, SymbolEqualityComparer.Default);

    // A type as generated C# writes it: global::, its namespaces and containing types, and its name, a keyword escaped.
    private static string QualifiedName(INamedTypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    // The namespace a type is in as generated C# writes it after "namespace", a keyword escaped; empty for the global one.
    private static string Namespace(INamedTypeSymbol type) => type.ContainingNamespace is { IsGlobalNamespace: false } space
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
        known is not null && SymbolEqualityComparer.Default.Equals(type, known);

    private void Problem(ISymbol symbol, string message) => _problems.Add(new ModelProblem(symbol, message));
}
