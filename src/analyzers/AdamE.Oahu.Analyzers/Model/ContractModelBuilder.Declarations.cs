using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules for the declarations of the records, unions and enums a contract uses: each is checked once, when it is
/// first reached. Some are checked only on a type the compilation declares, as a compiled assembly does not record
/// what they are about, and any other type is read as a compiled assembly shows it.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    private void CheckDeclaration(INamedTypeSymbol type, NamedKind kind)
    {
        CheckName(type, kind.ToString(), isType: true);
        CheckAccessible(type);

        // A record's base is a record, so a record that is not a case and derives from one breaks OAHU027, whatever the
        // base holds, and a field may be the base's own. One that cannot be read is then the reason given, OAHU045, in
        // place of what the rules would conclude without it. A record the compilation compiles is the compiler's to
        // report, or the analyzer's on the final compilation, where another generator's base can be read.
        if (kind != NamedKind.Enum && !_values.Compiles(type) && type.BaseType is { TypeKind: TypeKind.Error } unreadableBase)
        {
            MeetDeclaration(unreadableBase, type, baseUse: BaseUse.Record);
            return;
        }

        // The other rules of a record or a union whose fields cannot be read wait until they can be.
        if (kind != NamedKind.Enum && _values.Unreadable(type, _cancellationToken) is { } unreadable)
        {
            Problem(ContractRules.OnePrimaryConstructor, type, unreadable);
            return;
        }

        switch (kind)
        {
            case NamedKind.Enum:
                CheckEnum(type);
                break;
            case NamedKind.Record:
                if (type.BaseType is { IsRecord: true } recordBase)
                {
                    Problem(ContractRules.DerivedRecords, type,
                        $"Record {type.Name} derives from the record {recordBase.ToDisplayString()}. A contract record " +
                        "derives from no record, except a union's case from its union.");
                }

                if (type.TypeKind == TypeKind.Class && !type.IsSealed)
                {
                    Problem(ContractRules.DerivedRecords, type,
                        $"Record {type.Name} is not sealed. A contract record class is sealed: a record derived from it " +
                        "could hold state that none of its fields carries, and nothing on the wire would say which record " +
                        "it is.");
                }

                CheckRecord(type, union: null);
                break;
            default:
                CheckUnion(type);
                break;
        }

        if (kind != NamedKind.Enum && IsKeyed(type))
        {
            CheckRow(type);
        }
        else if (kind == NamedKind.Union)
        {
            // A case is a record, so a case that implements IOahuKeyed when its union does not is a row of its own. The
            // cases of a keyed union are its union's row, and CheckRow reads them there.
            foreach (var @case in ReadCases(type).Where(@case => IsKeyed(@case)))
                CheckRow(@case);
        }
    }

    // Generated code is in the contract's assembly, in a file of its own.
    private void CheckAccessible(INamedTypeSymbol type)
    {
        if (!IsAccessible(type) || !_values.IsAccessibleToGeneratedCode(type, _contract))
        {
            Problem(ContractRules.AccessibleValues, type,
                $"{type.ToDisplayString()} is not accessible to generated code. An enum, record or union a contract " +
                "uses is public or internal and not file-local, and so is every type it is nested in; an internal one " +
                "of another assembly gives the contract's assembly access with InternalsVisibleTo.");
        }
    }

    private void CheckEnum(INamedTypeSymbol type)
    {
        var members = type.GetMembers().OfType<IFieldSymbol>().Where(field => field.HasConstantValue).ToArray();
        foreach (var member in members)
            CheckName(member, "Enum member");

        // An enum with no member is reported first, and each member with a name before it in its place below.
        var shape = ContractChecks.EnumMembers([.. members.Select(member => member.Name)]);
        if (shape.Any(finding => finding.Problem == ContractChecks.ShapeProblem.EmptyEnum))
            Problem(ContractRules.Enums, type, $"Enum {type.Name} has no member. An enum has at least one.");

        if (type.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
        {
            Problem(ContractRules.Enums, type,
                $"Enum {type.Name} has [Flags]. A contract enum is one of its members: a value that combines several has no " +
                "position on the wire.");
        }

        // Each member is compared with the first one before it of each number and of each name. A name declared twice
        // is reported beside the compiler's error. A name with no key is compared with none (ContractNames).
        var numbers = new Dictionary<object, IFieldSymbol>();
        var names = shape.Where(finding => finding.Problem == ContractChecks.ShapeProblem.SameName)
            .ToDictionary(finding => finding.At, finding => members[finding.First]);
        for (var index = 0; index < members.Length; index++)
        {
            var member = members[index];
            if (numbers.TryGetValue(member.ConstantValue!, out var sameNumber))
            {
                Problem(ContractRules.Enums, member,
                    $"Enum member {type.Name}.{member.Name} has the number of {sameNumber.Name}. No two members of a " +
                    "contract enum have one number.");
            }

            if (names.TryGetValue(index, out var sameName))
            {
                Problem(ContractRules.Enums, member,
                    $"Enum member {type.Name}.{member.Name} has the name of {sameName.Name}, compared ignoring letter case " +
                    "and underscores. Native code writes member names in its own casing.");
            }

            if (!numbers.ContainsKey(member.ConstantValue!))
                numbers.Add(member.ConstantValue!, member);
        }
    }

    private void CheckUnion(INamedTypeSymbol union)
    {
        if (union.BaseType is { IsRecord: true } unionBase)
        {
            Problem(ContractRules.DerivedRecords, union,
                $"Union {union.Name} derives from the record {unionBase.ToDisplayString()}. A union's abstract record " +
                "derives from no record.");
        }

        // A union's own parameters are its fields, which each case takes: read whatever cases it has.
        foreach (var field in _values.PositionalParameters(union, _cancellationToken))
            Meet(field.Type, field);

        CheckRecord(union, union: null);

        // A union whose only cases are generic has cases, each refused as generic. Only the cases that are read are
        // checked. Any other nested type that derives from the union is no record, so no case: its author meant a case,
        // which is not known, and a value of it would reach generated code that knows no case of it. It is reported
        // wherever it is, whatever other cases the union has: beside the compiler's CS8865 where the contract's project
        // declares it, as another generator may make its base another type, and the generator then has only this to
        // say why it writes no exporter. The union is not known to have no case, and the graph takes the type for a
        // case that ends the union, as it does a generic case.
        var meant = ContractValues.MeantCases(union).ToArray();
        foreach (var nested in meant)
        {
            Problem(ContractRules.Unions, nested,
                $"{nested.ToDisplayString()} derives from the union {union.Name} but is not a record, so it is no case. A " +
                "union's case is a sealed record declared directly inside it.", of: union);
        }

        if (!ContractChecks.UnionCases(ContractValues.UnionCases(union).Count() + meant.Length).IsEmpty)
        {
            UnionProblem(ContractRules.Unions, union,
                $"Union {union.Name} has no case. A union is an abstract record with at least one case: a sealed record " +
                "declared directly inside it that derives from it.");
        }

        var cases = ReadCases(union).ToArray();
        foreach (var @case in cases)
        {
            CheckName(@case, "Case", isType: true);
            CheckAccessible(@case);
            if (!@case.IsSealed)
            {
                Problem(ContractRules.Unions, @case,
                    $"Case {union.Name}.{@case.Name} is not sealed. A union's case is a sealed record.");
            }

            CheckRecord(@case, union);
        }

        // A value of a type derived from the union elsewhere would reach generated code that knows no case of it.
        foreach (var outside in _values.DerivedTypes(union, _contract, _cancellationToken).Where(derived => !Is(derived.ContainingType, union)))
        {
            Problem(ContractRules.Unions, outside,
                $"{outside.ToDisplayString()} derives from the union {union.Name} but is not declared directly inside it. " +
                "Only the union's cases derive from it, each declared directly inside the union.", of: union);
        }

        CheckCaseOrder(union, cases);
        CheckCaseNames(union, cases);
    }

    // Of a union the compilation declares only: a compiled assembly does not record in which declaration of a partial
    // union a case was, or that a case was partial. A union's cases are all in one of its declarations, which may be any
    // of them. When they are in more than one, the declaration with the parameter list is where they belong, and every
    // case outside it is reported; a union with no parameter list has no such declaration, and every case is reported.
    // C# allows one declaration with a parameter list, so nothing here follows the order of the files.
    private void CheckCaseOrder(INamedTypeSymbol union, INamedTypeSymbol[] cases)
    {
        if (!_values.Declares(union))
            return;

        foreach (var @case in cases.Where(@case => @case.DeclaringSyntaxReferences.Length > 1))
        {
            Problem(ContractRules.CaseOrder, @case,
                $"Case {union.Name}.{@case.Name} is declared in more than one part. Each case is declared once, so that it " +
                "has one position.");
        }

        // A case of more than one part has no one place, and is reported for that above: it counts toward no declaration.
        // A declaration is told by its file and where it starts in it.
        var placed = cases
            .Where(@case => @case.DeclaringSyntaxReferences.Length == 1)
            .Select(@case => (Case: @case, Part: @case.DeclaringSyntaxReferences[0].GetSyntax(_cancellationToken).Parent))
            .Where(placed => placed.Part is not null)
            .Select(placed => (placed.Case, In: (placed.Part!.SyntaxTree, placed.Part.SpanStart)))
            .ToArray();
        if (placed.Select(placed => placed.In).Distinct().Count() < 2)
            return;

        var home = union.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax(_cancellationToken))
            .OfType<RecordDeclarationSyntax>()
            .Where(declaration => declaration.ParameterList is not null)
            .Select(declaration => ((SyntaxTree, int)?)(declaration.SyntaxTree, declaration.SpanStart))
            .FirstOrDefault();
        foreach (var (@case, _) in placed.Where(placed => placed.In != home))
        {
            Problem(ContractRules.CaseOrder, @case, home is null
                ? $"Case {union.Name}.{@case.Name} is in one of several declarations of {union.Name} that hold its cases. A " +
                  "union's cases are all in one declaration: a case's position is its place in declaration order, and " +
                  "across declarations that order follows the order of the files."
                : $"Case {union.Name}.{@case.Name} is not in the declaration of {union.Name} with its parameter list, and " +
                  "its cases are in more than one declaration. A union's cases are all in one declaration: a case's " +
                  "position is its place in declaration order.");
        }
    }

    // The rules of a record's own declaration: a record, a union's abstract record or a union's case.
    private void CheckRecord(INamedTypeSymbol record, INamedTypeSymbol? union)
    {
        if (_values.Unreadable(record, _cancellationToken) is { } unreadable)
        {
            Problem(ContractRules.OnePrimaryConstructor, record, unreadable);
            return;
        }

        var positional = _values.PositionalParameters(record, _cancellationToken);
        var unionPositional = union is null
            ? ImmutableArray<IParameterSymbol>.Empty
            : _values.PositionalParameters(union, _cancellationToken);
        var positionalNames = new HashSet<string>(positional.Concat(unionPositional).Select(parameter => parameter.Name));

        // A case's fields that repeat its union's are named, and checked, on the union.
        foreach (var field in positional.Where(parameter => !unionPositional.Any(inherited => ContractNames.Same(inherited.Name, parameter.Name))))
            CheckName(field, "Field");

        // A field-like event keeps its handlers in a field the compiler writes, named like the event. Of a compiled
        // type's private members, Roslyn gives a struct's fields and nothing else, so a build is given a private event's
        // field and not the event, and the field is shown, as all of a struct's fields are. An editor, handed the
        // referenced project, is given the event and not its field. So the event of a referenced record struct that is
        // not shown is reported as its field, in the words a build gets.
        if (!_values.Declares(record) && record.TypeKind == TypeKind.Struct)
        {
            foreach (var @event in record.GetMembers().OfType<IEventSymbol>().Where(@event => !@event.IsStatic &&
                !_values.Shows(@event) && @event.AddMethod is { } add && _values.Marks(add, _cancellationToken)))
            {
                FieldProblem(record, @event);
            }
        }

        // The compiler writes a set accessor for each field of a record struct that is not readonly, and this covers them.
        if (record.TypeKind == TypeKind.Struct && !record.IsReadOnly)
        {
            Problem(ContractRules.ReadonlyRecordStructs, record,
                $"Record struct {record.Name} is not readonly, so each of its fields can be set. A contract value never " +
                "changes once it is built: declare it a readonly record struct.");
        }

        var generated = new List<IPropertySymbol>();
        foreach (var member in _values.Members(record))
        {
            if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
            {
                Problem(ContractRules.NoRequiredMembers, member,
                    $"{member.Name} of {record.Name} is required. Generated code builds a value through its primary " +
                    "constructor, with no object initializer, so nothing would set it.");
            }

            if (member.IsStatic)
                continue;

            if (member is IPropertySymbol settable && _values.Setter(settable) is { } setter && !IsGenerated(settable, positional))
            {
                var name = settable.IsIndexer ? $"The indexer of {record.Name}" : $"{record.Name}.{settable.Name}";
                if (setter.IsInitOnly)
                {
                    Problem(ContractRules.NoDeclaredInit, settable,
                        $"{name} declares an init accessor. Only the property the compiler generates from a positional " +
                        "parameter has one: any other property of a contract value has a getter only.");
                }
                else
                {
                    Problem(ContractRules.NoSetters, settable,
                        $"{name} has a set accessor. A contract value never changes once it is built, so no instance " +
                        "property of one can be set.");
                }
            }

            switch (member)
            {
                case IFieldSymbol field when !field.IsConst && !field.IsImplicitlyDeclared && !field.Name.StartsWith("<", StringComparison.Ordinal):
                    FieldProblem(record, field);
                    break;
                case IEventSymbol { IsAbstract: false, AddMethod: { } add } @event when _values.Marks(add, _cancellationToken):
                    Problem(ContractRules.RecordState, @event,
                        $"{record.Name} declares the field-like event {@event.Name}, which keeps its handlers in a field " +
                        "that record equality compares. All of a record's state is in its primary constructor's parameters.");
                    break;
                case IPropertySymbol property when !IsCompilersEqualityContract(property) && !property.IsAbstract &&
                    !property.IsIndexer:
                    if (positionalNames.Contains(property.Name))
                    {
                        if (!IsGenerated(property, positional))
                        {
                            Problem(ContractRules.RecordState, property,
                                $"{record.Name} redeclares its positional property {property.Name}. Its property is the one " +
                                "the compiler generates from the parameter.");
                        }
                        else if (RequiredReference(property.Type))
                        {
                            generated.Add(property);
                        }
                    }
                    else if (HasStorage(property))
                    {
                        Problem(ContractRules.RecordState, property,
                            $"{record.Name} declares the stored property {property.Name}. All of a record's state is in its " +
                            "primary constructor's parameters: compute it each time it is read, with a body.");
                    }

                    break;
            }
        }

        // Of a record the compilation declares only, as a compiled assembly may omit a private constructor: the compiler
        // writes the copy constructor that `with` uses unless the record declares one, which takes its own type by value.
        // One that takes it by reference is another overload, and the compiler still writes its own.
        if (record.TypeKind == TypeKind.Class && _values.Declares(record))
        {
            foreach (var copy in record.InstanceConstructors.Where(constructor =>
                !constructor.IsImplicitlyDeclared &&
                constructor.Parameters.Length == 1 && constructor.Parameters[0].RefKind == RefKind.None &&
                Is(constructor.Parameters[0].Type, record)))
            {
                Problem(ContractRules.CopyConstructors, copy,
                    $"{record.Name} declares its own copy constructor. A contract record uses the one the compiler supplies, " +
                    "so that `with` carries every field over as it is.");
            }
        }

        CheckDeconstruct(record, positional);
        CheckAnnotations(record, positional.Select(parameter => ((ISymbol)parameter, parameter.Type)));

        // A positional parameter has no modifier, as a method's parameter has none. The compiler copies the argument into
        // the field whatever the modifier, so in and ref readonly give a record nothing, and generated code passes each
        // field as a plain argument. Of a record the compilation declares, the parameter says how it is taken. Any other
        // gives its fields from Deconstruct, so there the constructor that takes them says it: the one a plain argument
        // would choose.
        var taken = Inputs(record, positional);
        // An input refused for its modifier, below, is unknown to the checks that read it: its nullability is not read,
        // nor that of its property.
        foreach (var property in generated.Where(property =>
            !taken.Any(input => input.Name == property.Name && input.RefKind != RefKind.None)))
        {
            CheckFieldNullability(record, property, union ?? record);
        }

        // In metadata the AllowNull attribute is on the constructor input, not the out parameter of Deconstruct. An input
        // that accepts null on a field whose wire type has no ?, where generated code writes the record: the app may build
        // it with a null the writer then meets. Generated code builds it only from a value the wire always has.
        foreach (var input in taken.Where(input => input.RefKind == RefKind.None && HasAllowNull(input.GetAttributes())))
        {
            if (input.Name == "Key" && HoldsRowKey(record))
            {
                if (input.Type.SpecialType == SpecialType.System_String && input.Type.NullableAnnotation != NullableAnnotation.Annotated)
                    Problem(ContractRules.Rows, input, $"{record.Name}'s Key parameter accepts null. A row's key is a string, never null.");
            }
            else if (RequiredReference(input.Type))
            {
                AcceptedNull(input, record, union ?? record);
            }
        }

        // An input that disallows null on a field whose wire type has ?, where generated code builds the record. A row's
        // Key with ? is OAHU037 alone. [DisallowNull] on the property is on its setter, which generated code never calls.
        foreach (var input in taken.Where(input => input.RefKind == RefKind.None && NullableWire(input.Type) &&
            HasDisallowNull(input.GetAttributes()) && !(input.Name == "Key" && HoldsRowKey(record))))
        {
            DisallowedNull(input, input.Type, $"Parameter {record.Name}.{input.Name}",
                $"generated code would build {record.Name} with a null {input.Name}", union ?? record);
        }

        foreach (var input in taken.Where(input => input.RefKind is RefKind.In or RefKind.RefReadOnlyParameter))
        {
            Problem(ContractRules.OnePrimaryConstructor, input,
                $"Field {record.Name}.{input.Name} is taken by {(input.RefKind == RefKind.In ? "in" : "ref readonly")}. A " +
                "record's positional parameter has no modifier: the argument is copied into the field either way, and " +
                "generated code passes it as it is.");
        }

        // A linked module can expose fields only as constructor parameters, and its signatures are read here. Any other
        // record's call binds the constructors that could take it, and reading another can need a type the contract's
        // project cannot read: an argument's interface, say, of a field type from a reference. That holds for a record
        // the project declares as well as a referenced one. With no constructor but the one that takes the fields, and
        // the parameterless one a struct has, the call reads only the fields, which the rules read. Whatever record it
        // is, a linked module's included, the call can meet an [Obsolete] the rules do not read (Obsolete).
        var linked = !record.IsAbstract && _values.Declares(record) && !_values.Compiles(record);
        if (linked)
        {
            foreach (var constructor in record.InstanceConstructors.Where(ctor => _values.IsAccessibleToGeneratedCode(ctor, _contract)))
            {
                foreach (var input in constructor.Parameters)
                {
                    foreach (var unfound in UnfoundIn(input.Type))
                        _unfound.Add(new Unfound(unfound, input, input));
                }
            }
        }

        if (!record.IsAbstract && (!linked && record.InstanceConstructors.Any(constructor => !MatchesFieldParameters(constructor, positional) &&
            !(constructor.IsImplicitlyDeclared && constructor.Parameters.IsEmpty) &&
            _values.IsAccessibleToGeneratedCode(constructor, _contract)) || Obsolete(record, positional)))
        {
            _calledRecords.Add((union ?? record, record, positional));
        }

        // No constructor of a record, a union or a case takes a variable argument list, whether or not anything calls it.
        // Generated code builds a value through its constructors, a case's can pass __arglist on to its union's from its
        // parameter list or from a constructor of its own, and not every .NET runtime can make that call. Of a record the
        // compilation does not declare, the ones a compiled assembly shows. One so refused is unknown to the checks
        // below: its priority is not read, and a record with no parameter list is not also said to have no constructor
        // without parameters where every constructor it declares is refused, as the compiler writes that one for a
        // record that declares none.
        var refused = record.InstanceConstructors.Where(constructor =>
            constructor.IsVararg && (_values.Declares(record) || _values.Shows(constructor))).ToArray();
        foreach (var constructor in refused)
        {
            Problem(ContractRules.OnePrimaryConstructor, constructor,
                $"{record.Name} has the constructor {constructor.ToDisplayString()}, which takes a variable argument list. " +
                "No constructor of a contract record takes __arglist: generated code builds the record through its " +
                "constructors, and not every .NET runtime can call one that does.");
        }

        if (!record.IsAbstract && _values.IsAccessibleToGeneratedCode(record, _contract) && !record.InstanceConstructors.Any(constructor =>
            MatchesFieldParameters(constructor, positional) && _values.IsAccessibleToGeneratedCode(constructor, _contract)) &&
            !(positional.IsEmpty && refused.Length > 0 && _values.Declares(record) && record.InstanceConstructors.All(constructor =>
                constructor.IsImplicitlyDeclared || refused.Contains(constructor, SymbolEqualityComparer.Default))))
        {
            Problem(ContractRules.OnePrimaryConstructor, record, positional.IsEmpty
                ? $"{record.Name} has no parameter list and no accessible constructor without parameters. A record with " +
                    "no fields is built by the constructor without parameters."
                : $"{record.Name} has no accessible constructor that takes its fields, " +
                    $"({string.Join(", ", positional.Select(field => field.Name))}). Generated code builds a record by one.");
        }

        CheckPriorities(record, union, constructor => !constructor.IsVararg && MatchesFieldParameters(constructor, positional));

        if (union is not null)
            CheckCaseParameters(union, unionPositional, record, positional);

        // A parameter of a name already declared is reported beside the compiler's error.
        foreach (var finding in ContractChecks.FieldNames([.. positional.Select(parameter => parameter.Name)]))
        {
            var (first, other) = (positional[finding.First], positional[finding.At]);
            Problem(ContractRules.FieldNames, other,
                $"Field {record.Name}.{other.Name} has the name of {first.Name}, compared ignoring letter case and " +
                "underscores. Native code could not tell them apart.");
        }
    }

    private static bool MatchesFieldParameters(IMethodSymbol constructor, ImmutableArray<IParameterSymbol> positional) =>
        constructor.Parameters.Length == positional.Length &&
        constructor.Parameters.Zip(positional, (input, field) => input.Name == field.Name &&
            input.RefKind is RefKind.None or RefKind.In or RefKind.RefReadOnlyParameter &&
            SymbolEqualityComparer.IncludeNullability.Equals(input.Type, field.Type)).All(same => same);

    // The parameters that take a record's fields, each with the modifier and the attributes it is declared with. A plain
    // call binds to no constructor that also takes __arglist, so one that does gives them only where no other takes the
    // fields.
    private ImmutableArray<IParameterSymbol> Inputs(INamedTypeSymbol record, ImmutableArray<IParameterSymbol> positional) =>
        _values.Declares(record)
            ? positional
            : record.InstanceConstructors.Where(constructor => _values.Shows(constructor) && MatchesFieldParameters(constructor, positional))
                .OrderBy(constructor => constructor.IsVararg)
                .ThenBy(constructor => constructor.Parameters.Count(input => input.RefKind != RefKind.None))
                .FirstOrDefault()?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty;

    private void CheckFieldNullability(INamedTypeSymbol record, IPropertySymbol property, INamedTypeSymbol owner)
    {
        var accepts = AcceptsNull(property);
        var returns = MayReturnNull(property);
        if (!accepts && !returns)
            return;

        // CheckRow reports an invalid key once, including a shared property that a keyed case inherits.
        if (property.Name == "Key" && HoldsRowKey(record))
            return;

        ConflictingNullability(property, record, accepts, returns, owner);
    }

    // Whether the record's positional Key is a row's key: the record is a row, or it is a union with a keyed case that
    // passes its own positional Key to the union's. A null its Key accepts or returns is then a row's, OAHU037.
    private bool HoldsRowKey(INamedTypeSymbol record) =>
        IsKeyed(record) ||
        (record.IsAbstract && ReadCases(record).Any(@case => IsKeyed(@case) &&
            _values.PositionalParameters(@case, _cancellationToken).Any(parameter => parameter.Name == "Key")));

    private void FieldProblem(INamedTypeSymbol record, ISymbol field) =>
        Problem(ContractRules.RecordState, field,
            $"{record.Name} declares the field {field.Name}. All of a record's state is in its primary " +
            "constructor's parameters: compute anything else with a property that has a body.");

    // Generated code builds a record by calling the constructor that takes its fields with them, and a case passes its
    // union's parameters to the union's constructor that takes them. A constructor of a higher
    // [OverloadResolutionPriority] would take either call wherever the arguments convert to its parameters, as an int
    // does to a long: the compiler looks at no constructor of a lower priority. So no constructor that could take the
    // call has one above the constructor that takes the fields. Generated code can call those it can reach, and a case
    // any of its union's. The call passes each field as a plain argument, so the constructor it means takes them with no
    // modifier: at one priority, the compiler chooses it over one that takes them by in or ref readonly. Above it, that
    // one would take the call, and is refused like any other.
    private void CheckPriorities(INamedTypeSymbol record, INamedTypeSymbol? union, Func<IMethodSymbol, bool> takes)
    {
        var isUnion = record.IsAbstract && union is null;
        if (record.IsAbstract && !isUnion)
            return;

        var callable = (isUnion
                ? _values.Members(record).OfType<IMethodSymbol>().Where(member => member.MethodKind == MethodKind.Constructor)
                : record.InstanceConstructors.Where(constructor => _values.IsAccessibleToGeneratedCode(constructor, _contract)))
            .ToArray();
        var takers = callable.Where(takes).ToArray();
        if (takers.Length == 0)
            return;

        var intended = takers.OrderBy(constructor => constructor.Parameters.Count(input => input.RefKind != RefKind.None)).First();
        var top = ContractValues.Priority(intended);
        foreach (var other in callable.Where(constructor => !constructor.IsVararg && ContractValues.Priority(constructor) > top &&
            !SymbolEqualityComparer.Default.Equals(constructor, intended)))
        {
            var priority = $"[OverloadResolutionPriority({ContractValues.Priority(other).ToString(CultureInfo.InvariantCulture)})]";
            if (isUnion)
            {
                Problem(ContractRules.DerivedRecords, other,
                    $"Union {record.Name} has the constructor {other.ToDisplayString()} with {priority}, above the " +
                    "constructor that takes its fields. Each case passes its union's parameters to that one, and this one " +
                    "would take the call wherever they convert to its parameters: remove the attribute or lower it.");
            }
            else
            {
                Problem(ContractRules.OnePrimaryConstructor, other,
                    $"{record.Name} has the constructor {other.ToDisplayString()} with {priority}, above the constructor " +
                    "that takes its fields. Generated code builds the record by calling that one with its fields, and this " +
                    "one would take the call wherever they convert to its parameters: remove the attribute or lower it.");
            }
        }
    }

    // Whether the property is the one the compiler generated from one of the record's positional parameters. In a
    // record the compilation declares, the parameter declares it. In any other it has the shape of one, as
    // ContractValues says, and the name and type of a field; a case's is its own only if it inherits no property of that
    // name, or overrides an abstract one. One an author declared with that same shape is not told apart there.
    private bool IsGenerated(IPropertySymbol property, ImmutableArray<IParameterSymbol> positional)
    {
        if (_values.Declares(property.ContainingType))
            return property.DeclaringSyntaxReferences.All(reference => reference.GetSyntax(_cancellationToken) is ParameterSyntax);

        if (!_values.HasPositionalPropertyShape(property, _cancellationToken))
            return false;

        for (var parent = property.ContainingType.BaseType; parent is { IsRecord: true }; parent = parent.BaseType)
        {
            if (parent.GetMembers(property.Name).OfType<IPropertySymbol>().FirstOrDefault(inherited =>
                !inherited.IsStatic && inherited.DeclaredAccessibility == Accessibility.Public) is { } inheritedProperty)
            {
                if (!inheritedProperty.IsAbstract || !property.IsOverride)
                    return false;
                break;
            }
        }

        return positional.Any(parameter => parameter.Name == property.Name &&
            SymbolEqualityComparer.IncludeNullability.Equals(parameter.Type, property.Type));
    }

    // Whether a property has storage of its own. In a record the compilation declares: an accessor without a body, or
    // the field keyword, which an initializer needs too. In any other: a getter the compiler wrote. A consumer does not
    // see the private backing field, so there a property that stores through the field keyword looks computed.
    private bool HasStorage(IPropertySymbol property)
    {
        if (!_values.Declares(property.ContainingType))
            return _values.Marks(_values.Getter(property), _cancellationToken);

        // A partial property's accessors are written in its implementation: its other declaration has none with a body.
        return (property.PartialImplementationPart ?? property).DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(_cancellationToken) is PropertyDeclarationSyntax declaration &&
            (declaration.AccessorList is { } accessors &&
                accessors.Accessors.Any(accessor => accessor.Body is null && accessor.ExpressionBody is null) ||
                declaration.DescendantNodes().Any(node => node.IsKind(SyntaxKind.FieldExpression))));
    }

    // Of a record the compilation declares only. Compiled code tells a record's fields by the Deconstruct the compiler
    // writes for a record with fields, and marks [CompilerGenerated]. The compiler writes none when the record declares
    // one with the same types, whatever its parameters are named, and no Deconstruct of the author's may carry the mark.
    private void CheckDeconstruct(INamedTypeSymbol record, ImmutableArray<IParameterSymbol> positional)
    {
        if (!_values.Declares(record))
            return;

        var deconstructs = record.GetMembers("Deconstruct").OfType<IMethodSymbol>().Where(method => !method.IsStatic).ToArray();
        if (!positional.IsEmpty && !deconstructs.Any(method => method.IsImplicitlyDeclared))
        {
            var declared = deconstructs.FirstOrDefault(method => method.Parameters.Length == positional.Length &&
                method.Parameters.Zip(positional, (output, field) => output.RefKind == RefKind.Out &&
                    SymbolEqualityComparer.Default.Equals(output.Type, field.Type)).All(same => same));
            Problem(ContractRules.OnePrimaryConstructor, (ISymbol?)declared ?? record,
                $"{record.Name} declares a Deconstruct with the types of its primary constructor's parameters, so the " +
                "compiler writes none. Generated code reads a record's fields from the Deconstruct the compiler writes.");
        }

        foreach (var marked in deconstructs.Where(method => !method.IsImplicitlyDeclared && ContractValues.IsCompilerGenerated(method)))
        {
            Problem(ContractRules.OnePrimaryConstructor, marked,
                $"{record.Name} marks a Deconstruct of its own [CompilerGenerated]. Generated code reads a record's fields " +
                "from the Deconstruct the compiler writes, which a compiled assembly tells by that mark.");
        }
    }

    // The property the compiler writes for a record class's equality, which has no storage: implicitly declared in a
    // record the compilation declares, and marked in any other. A record struct has none, and a property of that name
    // declared on a record is checked like any other.
    private bool IsCompilersEqualityContract(IPropertySymbol property) =>
        property.Name == "EqualityContract" &&
        (_values.Declares(property.ContainingType) ? property.IsImplicitlyDeclared : _values.Marks(property, _cancellationToken));

    // A case takes each of its union's parameters, with its name and type, and passes exactly that parameter. Whether it
    // passes it is seen only in a case the compilation declares. A parameter with no name is no name to take or pass,
    // and none of these checks reads it: CheckName reports it, or leaves it to the compiler.
    private void CheckCaseParameters(
        INamedTypeSymbol union,
        ImmutableArray<IParameterSymbol> unionPositional,
        INamedTypeSymbol @case,
        ImmutableArray<IParameterSymbol> casePositional)
    {
        foreach (var parameter in unionPositional.Where(parameter => parameter.Name.Length > 0))
        {
            if (!casePositional.Any(own => ContractNames.Same(own.Name, parameter.Name) && SameType(own.Type, parameter.Type)))
            {
                Problem(ContractRules.DerivedRecords, @case,
                    $"Case {union.Name}.{@case.Name} has no parameter {parameter.Name} of type " +
                    $"{parameter.Type.ToDisplayString()}. A case takes each of its union's parameters, with its name and type.");
            }
        }

        // A parameter named like a property the case inherits gets no property of its own, so its argument is dropped. A
        // private member of the union counts too: a case is nested in its union, so the compiler takes it as inherited.
        foreach (var parameter in casePositional.Where(own => own.Name.Length > 0 &&
            !unionPositional.Any(inherited => ContractNames.Same(inherited.Name, own.Name))))
        {
            // An abstract one is overridden by the parameter's property, or the case does not compile.
            if (_values.Members(union).Any(member => member.Name == parameter.Name && !member.IsStatic && !member.IsAbstract &&
                member is IPropertySymbol or IFieldSymbol))
            {
                Problem(ContractRules.DerivedRecords, parameter,
                    $"Case {union.Name}.{@case.Name} has a parameter {parameter.Name}, the name of a property it inherits " +
                    $"from {union.Name}. The parameter would get no property of its own, and its value would be dropped.");
            }
        }

        // Of the union's parameters, only those the case takes are asked for: one it does not take is reported above, and
        // what it would pass is not known. A case that takes none has nothing to pass, however it calls its union.
        var names = unionPositional.Select(parameter => parameter.Name).ToArray();
        var taken = names.Where(name => name.Length > 0 && casePositional.Any(own => ContractNames.Same(own.Name, name))).ToArray();
        if (taken.Length == 0 || !_values.Declares(@case))
            return;

        foreach (var reference in @case.DeclaringSyntaxReferences)
        {
            // The part with the parameter list passes them. Without one, the case has none to pass, as reported above.
            if (reference.GetSyntax(_cancellationToken) is not RecordDeclarationSyntax { ParameterList: not null } declaration)
                continue;

            var arguments = declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault()?
                .ArgumentList.Arguments;
            // A call that passes __arglist binds to a constructor of the union that takes one, which is refused on that
            // constructor: what the call passes it is not read.
            if (arguments?.Any(argument => argument.Expression is InvocationExpressionSyntax { Expression: LiteralExpressionSyntax literal } &&
                literal.IsKind(SyntaxKind.ArgListExpression)) == true)
                continue;

            // Each argument goes to the parameter its name says, or else to the one at its position, which is how C# binds
            // it: a positional argument after a named one out of its place does not compile. Each is the case's own
            // parameter of that name, so the order the case writes them in does not matter. The names are checked against
            // the union's parameters, each taken once: the compiler checks them only against the constructor the call
            // binds to, and an argument the union's parameters have no place for, or two for one of them, takes the call
            // to another constructor.
            var passed = arguments?.Select((argument, index) =>
                (Argument: argument, To: argument.NameColon?.Name.Identifier.ValueText ?? names.ElementAtOrDefault(index))).ToArray();
            var destinations = new HashSet<string>(StringComparer.Ordinal);
            string? extra = null;
            if (passed is not null)
            {
                foreach (var (argument, to) in passed)
                {
                    if (to is "")
                        continue;
                    if (to is null || !names.Contains(to))
                        extra = $"passes the extra argument '{ArgumentOnOneLine(argument)}' to {union.Name}, whose primary constructor has no corresponding parameter";
                    else if (!destinations.Add(to))
                        extra = $"passes '{ArgumentOnOneLine(argument)}', which would supply parameter {to} of {union.Name}'s primary constructor a second time";

                    if (extra is not null)
                        break;
                }
            }

            // Only the case's own parameters are named, as in the message below: what it would pass for a union parameter
            // it does not take is not known, and that parameter is reported above.
            if (extra is not null)
            {
                Problem(ContractRules.DerivedRecords, @case, $"Case {union.Name}.{@case.Name} {extra}. " +
                    $"Pass each of its own parameters to {union.Name}'s of the same name, unchanged: ({string.Join(", ", taken)}).");
                continue;
            }

            var passes = passed is not null &&
                taken.All(destinations.Contains) &&
                passed.Where(each => taken.Contains(each.To)).All(each =>
                    each.Argument.Expression is IdentifierNameSyntax identifier &&
                    identifier.Identifier.ValueText == each.To &&
                    each.Argument.RefKindKeyword.IsKind(SyntaxKind.None));
            if (!passes)
            {
                Problem(ContractRules.DerivedRecords, @case,
                    $"Case {union.Name}.{@case.Name} does not pass each of its own parameters to {union.Name}'s of the same " +
                    $"name, unchanged: ({string.Join(", ", taken)}).");
            }
        }
    }

    // An argument over several lines is quoted up to its last token on the first, so a comment that ends that line is
    // left out. A token that itself goes on past the line, a multi-line string, is quoted up to the line's end.
    private string ArgumentOnOneLine(ArgumentSyntax argument)
    {
        var source = argument.SyntaxTree.GetText(_cancellationToken);
        var firstLineEnd = source.Lines.GetLineFromPosition(argument.SpanStart).End;
        if (argument.Span.End <= firstLineEnd)
            return argument.ToString();

        var last = argument.DescendantTokens().TakeWhile(token => token.Span.End <= firstLineEnd).LastOrDefault();
        var end = last.Span.End > argument.SpanStart ? last.Span.End : firstLineEnd;
        return source.ToString(TextSpan.FromBounds(argument.SpanStart, end)).TrimEnd() + "...";
    }

    // Whether two types are one, with their nullability where both have an annotation. A type without one is OAHU038, and
    // what its annotation would be is not known.
    private static bool SameType(ITypeSymbol one, ITypeSymbol other) =>
        Oblivious(one) || Oblivious(other)
            ? SymbolEqualityComparer.Default.Equals(one, other)
            : SymbolEqualityComparer.IncludeNullability.Equals(one, other);

    // No reference type of a contract's, record's, union's or case's streams, parameters or fields lacks a nullable
    // annotation, which is what enabling nullable reference types gives it. Only the types are read, not the setting, so
    // a type of value types only passes wherever it is declared. Seen in a compiled assembly too.
    private void CheckAnnotations(ISymbol declared, IEnumerable<(ISymbol Member, ITypeSymbol Type)> typed)
    {
        if (typed.FirstOrDefault(member => Oblivious(member.Type)) is { Member: { } member })
        {
            // A type of another assembly is not the contract's author's to change here: its own project enables them,
            // where the type is declared. That project may enable them everywhere else, with the type in a region that
            // disables them, so the message says only where the type is.
            Problem(ContractRules.NullableReferenceTypes, declared,
                declared is INamedTypeSymbol type && !_values.Declares(type)
                    ? $"{declared.Name} was declared without nullable reference types: the type of {member.Name} has no " +
                      $"nullable annotation. Enable them where {declared.Name} is declared, in the project that builds " +
                      $"{type.ContainingAssembly.Name}, with <Nullable>enable</Nullable> or #nullable enable, so that a type " +
                      "without ? is a value that is never null."
                    : $"Nullable reference types are not enabled where {declared.Name} is declared: the type of {member.Name} has " +
                      "no nullable annotation. Enable them, with <Nullable>enable</Nullable> or #nullable enable, so that a type " +
                      "without ? is a value that is never null.");
        }
    }

    // A type with no nullable annotation, or with one inside it, as in OahuList<string>, a struct. Only a reference type
    // can lack one: a value type is always annotated, in source and in a compiled assembly alike. Of a type parameter the
    // annotation is not known either.
    private static bool Oblivious(ITypeSymbol type) =>
        !IsTypeParameter(type) &&
        (type.NullableAnnotation == NullableAnnotation.None || type is INamedTypeSymbol named && named.TypeArguments.Any(Oblivious));

    // The rules of a row, which is a record or a union that implements IOahuKeyed, wherever the contract uses it: it has
    // a positional string Key, which is what IOahuKeyed returns, and no field named Id. A keyed list takes nothing else
    // for its row, and anything else may hold one.
    private void CheckRow(INamedTypeSymbol type)
    {
        // The row's own fields, and a union's cases' after them.
        var owners = type.IsAbstract ? new[] { type }.Concat(ReadCases(type)).ToArray() : new[] { type };
        var parts = owners.Select(owner => _values.PositionalParameters(owner, _cancellationToken)).ToArray();
        var findings = ContractChecks.Row([.. parts.Select(part => (IReadOnlyList<ContractChecks.RowField>)[.. part.Select(field =>
            new ContractChecks.RowField(field.Name,
                field.Type.SpecialType == SpecialType.System_String && field.Type.NullableAnnotation != NullableAnnotation.Annotated))])]);
        var keyFinding = findings.FirstOrDefault(finding => finding.Problem != ContractChecks.ShapeProblem.IdField);
        var accepted = false;
        if (keyFinding is { Problem: ContractChecks.ShapeProblem.NoKey })
        {
            Problem(ContractRules.Rows, type, type.IsAbstract
                ? $"Row {type.Name} has no positional parameter Key. A union that is a row takes the key as a parameter " +
                  "of its primary constructor, and each case passes its own Key to it."
                : $"Row {type.Name} has no positional parameter Key. A row's key is a parameter of its primary " +
                  "constructor, so that it is one of the row's fields.");
        }
        else if (keyFinding is { Problem: ContractChecks.ShapeProblem.KeyNotString })
        {
            var key = parts[0][keyFinding.At];
            Problem(ContractRules.Rows, key,
                $"Row {type.Name}'s Key is a {key.Type.ToDisplayString()}. A row's key is a string, never null.");
        }
        else
        {
            accepted = true;
        }

        // The property of the positional Key: the row's own, or, for a case that is a row of its own, its union's when
        // the union has a positional Key too. The case's parameter then gets no property, and passes its value on. A
        // union that is a row derives from no record. Without a positional Key, a string never null, there is no property
        // the key should be: a key of another type needs an implementation of its own, and the row is refused for that
        // alone.
        var holder = type.BaseType is { IsAbstract: true, IsRecord: true } union &&
            _values.PositionalParameters(union, _cancellationToken).Any(parameter => parameter.Name == "Key")
                ? union
                : type;
        // A Key redeclared in a way the analyzer can tell is OAHU025 alone. One a compiled assembly cannot tell apart from
        // the generated property, such as an auto-property with attributes on its accessors, is read as that property.
        // A Key parameter refused for its modifier is unknown to this check, as to any other that reads it.
        var holderPositional = _values.PositionalParameters(holder, _cancellationToken);
        if (accepted && holder.GetMembers("Key").OfType<IPropertySymbol>().FirstOrDefault(property => !property.IsStatic) is { } keyProperty &&
            IsGenerated(keyProperty, holderPositional) &&
            !Inputs(holder, holderPositional).Any(input => input.Name == "Key" && input.RefKind != RefKind.None))
        {
            if (MayReturnNull(keyProperty))
                Problem(ContractRules.Rows, keyProperty, $"{holder.Name}.Key may return null. A row's key is a string, never null.");
            if (AcceptsNull(keyProperty))
                Problem(ContractRules.Rows, keyProperty, $"{holder.Name}.Key accepts null. A row's key is a string, never null.");
        }

        if (accepted && _values.Keyed?.GetMembers("Key").OfType<IPropertySymbol>().FirstOrDefault() is { } keyed)
        {
            // An implementation is reported where it is declared, in words that name no row. However many rows have it,
            // as the cases of a keyed union do, or keyed cases of one that is not, which are read one by one, it is one
            // problem: Build keeps one of each rule, symbol and message.
            foreach (var owner in type.IsAbstract ? ReadCases(type).ToArray() : new[] { type })
            {
                if (owner.FindImplementationForInterfaceMember(keyed) is { } implementation &&
                    !(implementation is IPropertySymbol { ExplicitInterfaceImplementations.IsEmpty: true } property &&
                        Is(property.ContainingType, holder)))
                {
                    Problem(ContractRules.Rows, implementation,
                        $"{implementation.ContainingType.Name} implements IOahuKeyed.Key with {implementation.ToDisplayString()}. The key the " +
                        "screen sees is the property of the row's positional Key parameter, so that it is the key C# compares.");
                }
            }
        }

        foreach (var finding in findings.Where(finding => finding.Problem == ContractChecks.ShapeProblem.IdField))
        {
            var (owner, field) = (owners[finding.Part], parts[finding.Part][finding.At]);
            Problem(ContractRules.Rows, field,
                $"Row {type.Name} has the field {owner.Name}.{field.Name}. A row has no field named Id, compared " +
                "ignoring letter case and underscores: native code can identify a row by its key under the name id.");
        }
    }
}
