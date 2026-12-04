using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules for the declarations of the records, unions and enums a contract uses: each is checked once, when it is
/// first reached. Some can be checked in source only, as a compiled assembly does not record what they are about.
/// </summary>
internal sealed partial class ContractModelBuilder
{
    private void CheckDeclaration(INamedTypeSymbol type, NamedKind kind)
    {
        CheckName(type, kind.ToString(), isType: true);
        CheckAccessible(type);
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

                CheckRecord(type, union: null);
                break;
            default:
                CheckUnion(type);
                break;
        }
    }

    private void CheckAccessible(INamedTypeSymbol type)
    {
        if (!IsAccessible(type))
        {
            Problem(ContractRules.AccessibleValues, type,
                $"{type.ToDisplayString()} is not accessible to generated code. An enum, record or union a contract " +
                "uses is public or internal, and so is every type it is nested in.");
        }
    }

    private void CheckEnum(INamedTypeSymbol type)
    {
        var members = type.GetMembers().OfType<IFieldSymbol>().Where(field => field.HasConstantValue).ToArray();
        foreach (var member in members)
            CheckName(member, "Enum member");

        if (members.Length == 0)
            Problem(ContractRules.Enums, type, $"Enum {type.Name} has no member. An enum has at least one.");

        if (type.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
        {
            Problem(ContractRules.Enums, type,
                $"Enum {type.Name} has [Flags]. A contract enum is one of its members: a value that combines several has no " +
                "position on the wire.");
        }

        for (var i = 1; i < members.Length; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (Equals(members[i].ConstantValue, members[j].ConstantValue))
                {
                    Problem(ContractRules.Enums, members[i],
                        $"Enum member {type.Name}.{members[i].Name} has the number of {members[j].Name}. No two members of " +
                        "a contract enum have one number.");
                    break;
                }

                if (ContractNames.Key(members[i].Name) == ContractNames.Key(members[j].Name))
                {
                    Problem(ContractRules.Enums, members[i],
                        $"Enum member {type.Name}.{members[i].Name} has the name of {members[j].Name}, compared ignoring " +
                        "letter case and underscores. Native code writes member names in its own casing.");
                    break;
                }
            }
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

        CheckRecord(union, union: null);
        var cases = ContractValues.UnionCases(union).ToArray();
        if (cases.Length == 0)
        {
            Problem(ContractRules.Unions, union,
                $"Union {union.Name} has no case. A union is an abstract record with at least one case: a sealed record " +
                "declared directly inside it that derives from it.");
        }

        foreach (var @case in cases)
        {
            CheckName(@case, "Case", isType: true);
            CheckAccessible(@case);
            if (@case.IsGenericType)
            {
                Problem(ContractRules.NotGenericValues, @case,
                    $"Case {union.Name}.{@case.Name} is generic. A union's case is not generic.");
            }

            if (!@case.IsSealed)
            {
                Problem(ContractRules.Unions, @case,
                    $"Case {union.Name}.{@case.Name} is not sealed. A union's case is a sealed record.");
            }

            CheckRecord(@case, union);
            CheckDeconstructs(union, @case);
        }

        foreach (var deeper in NestedTypes(union).Where(nested =>
            Is(nested.BaseType, union) && !Is(nested.ContainingType, union)))
        {
            Problem(ContractRules.Unions, deeper,
                $"{deeper.ToDisplayString()} derives from the union {union.Name} but is not declared directly inside it. " +
                "Only the union's cases derive from it, each declared directly inside the union.");
        }

        CheckCaseOrder(union, cases);
        CheckCaseNames(union, cases);
    }

    // Every type nested in the type, at any depth.
    private static IEnumerable<INamedTypeSymbol> NestedTypes(INamedTypeSymbol type)
    {
        foreach (var nested in type.GetTypeMembers())
        {
            yield return nested;
            foreach (var deeper in NestedTypes(nested))
                yield return deeper;
        }
    }

    // From source only: a compiled assembly does not record in which declaration of a partial union a case was, or that
    // a case was partial. The cases belong in the union's declaration with its parameter list, or else in the one with
    // the most cases: a case anywhere else is the one in the wrong place.
    private void CheckCaseOrder(INamedTypeSymbol union, INamedTypeSymbol[] cases)
    {
        foreach (var @case in cases.Where(@case => @case.DeclaringSyntaxReferences.Length > 1))
        {
            Problem(ContractRules.CaseOrder, @case,
                $"Case {union.Name}.{@case.Name} is declared in more than one part. Each case is declared once, so that it " +
                "has one position.");
        }

        var byDeclaration = cases
            .Select(@case => (Case: @case, Parent: @case.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken).Parent))
            .Where(placed => placed.Parent is not null)
            .GroupBy(placed => placed.Parent!)
            .ToArray();
        if (byDeclaration.Length < 2)
            return;

        var home = byDeclaration.FirstOrDefault(group => group.Key is RecordDeclarationSyntax { ParameterList: not null }) ??
            byDeclaration.OrderByDescending(group => group.Count()).First();
        foreach (var group in byDeclaration.Where(group => !ReferenceEquals(group, home)))
        {
            foreach (var (@case, _) in group)
            {
                Problem(ContractRules.CaseOrder, @case,
                    $"Case {union.Name}.{@case.Name} is in another declaration of the union than its other cases. A union's " +
                    "cases are all in one declaration: a case's position is its place in declaration order.");
            }
        }
    }

    // The rules of a record's own declaration: a record, a union's abstract record or a union's case.
    private void CheckRecord(INamedTypeSymbol record, INamedTypeSymbol? union)
    {
        var positional = ContractValues.PositionalParameters(record, _cancellationToken);
        var unionPositional = union is null
            ? ImmutableArray<IParameterSymbol>.Empty
            : ContractValues.PositionalParameters(union, _cancellationToken);
        var positionalNames = new HashSet<string>(positional.Concat(unionPositional).Select(parameter => parameter.Name));

        // A case's fields that repeat its union's are named, and checked, on the union.
        foreach (var field in positional.Where(parameter => !unionPositional.Any(inherited => inherited.Name == parameter.Name)))
            CheckName(field, "Field");

        foreach (var member in record.GetMembers())
        {
            if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
            {
                Problem(ContractRules.NoRequiredMembers, member,
                    $"{member.Name} of {record.Name} is required. Generated code builds a value through its primary " +
                    "constructor, with no object initializer, so nothing would set it.");
            }

            if (member.IsStatic)
                continue;

            switch (member)
            {
                case IFieldSymbol field when !field.IsConst && !field.IsImplicitlyDeclared && !field.Name.StartsWith("<"):
                    Problem(ContractRules.RecordState, field,
                        $"{record.Name} declares the field {field.Name}. All of a record's state is in its primary " +
                        "constructor's parameters: compute anything else with a property that has a body.");
                    break;
                case IPropertySymbol property when property.Name != "EqualityContract" && !property.IsAbstract && !property.IsIndexer:
                    if (positionalNames.Contains(property.Name))
                    {
                        if (!IsGenerated(property))
                        {
                            Problem(ContractRules.RecordState, property,
                                $"{record.Name} redeclares its positional property {property.Name}. Its property is the one " +
                                "the compiler generates from the parameter.");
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

        if (record.TypeKind == TypeKind.Class)
        {
            // The compiler's own copy constructor has no declaration in source, and in a compiled assembly the two look
            // alike, so only a declared one is seen.
            foreach (var copy in record.InstanceConstructors.Where(constructor =>
                !constructor.DeclaringSyntaxReferences.IsEmpty && constructor.Parameters.Length == 1 &&
                Is(constructor.Parameters[0].Type, record)))
            {
                Problem(ContractRules.CopyConstructors, copy,
                    $"{record.Name} declares its own copy constructor. A contract record uses the one the compiler supplies, " +
                    "so that `with` carries every field over as it is.");
            }
        }

        CheckDeconstructs(record, record);
        CheckAnnotations(record, positional.Select(parameter => ((ISymbol)parameter, parameter.Type)));

        // A record with no fields is built with no arguments, so it has an accessible constructor that takes none.
        if (positional.IsEmpty && !record.IsAbstract && !record.InstanceConstructors.Any(constructor =>
            constructor.Parameters.IsEmpty && constructor.DeclaredAccessibility is Accessibility.Public or
                Accessibility.Internal or Accessibility.ProtectedOrInternal))
        {
            Problem(ContractRules.OnePrimaryConstructor, record,
                $"{record.Name} has no parameter list and no accessible constructor without parameters. A record with no " +
                "fields is built by the constructor without parameters.");
        }

        if (union is not null)
            CheckCaseParameters(union, unionPositional, record, positional);

        foreach (var group in positional.GroupBy(parameter => ContractNames.Key(parameter.Name)))
        {
            var first = group.First();
            foreach (var other in group.Skip(1))
            {
                Problem(ContractRules.FieldNames, other,
                    $"Field {record.Name}.{other.Name} has the name of {first.Name}, compared ignoring letter case and " +
                    "underscores. Native code could not tell them apart.");
            }
        }
    }

    // A property the compiler generated from a positional parameter: declared by the parameter in source, or with a
    // generated getter in a compiled assembly.
    private bool IsGenerated(IPropertySymbol property) =>
        property.DeclaringSyntaxReferences.IsEmpty
            ? IsCompilerGenerated(property.GetMethod)
            : property.DeclaringSyntaxReferences.All(reference => reference.GetSyntax(_cancellationToken) is ParameterSyntax);

    // Whether a property has storage of its own. In source: an accessor without a body, or the field keyword, which an
    // initializer needs too. In a compiled assembly: a generated getter. A consumer does not see the private backing field, so there a
    // property that stores through the field keyword looks computed.
    private bool HasStorage(IPropertySymbol property)
    {
        if (property.DeclaringSyntaxReferences.IsEmpty)
            return IsCompilerGenerated(property.GetMethod);

        return property.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(_cancellationToken) is PropertyDeclarationSyntax declaration &&
            (declaration.AccessorList is { } accessors &&
                accessors.Accessors.Any(accessor => accessor.Body is null && accessor.ExpressionBody is null) ||
                declaration.DescendantNodes().Any(node => node.IsKind(SyntaxKind.FieldExpression))));
    }

    private static bool IsCompilerGenerated(ISymbol? symbol) =>
        symbol is not null && symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

    // From source only: no Deconstruct declared on the owner has the parameters of an accessible constructor of the
    // record, its primary one included. A case's union is the owner of the Deconstruct the case inherits.
    private void CheckDeconstructs(INamedTypeSymbol owner, INamedTypeSymbol record)
    {
        var constructors = record.InstanceConstructors.Where(constructor =>
            constructor.DeclaredAccessibility is not Accessibility.Private &&
            !(constructor.Parameters.Length == 1 && Is(constructor.Parameters[0].Type, record))).ToArray();
        foreach (var deconstruct in owner.GetMembers("Deconstruct").OfType<IMethodSymbol>().Where(method =>
            !method.IsImplicitlyDeclared && !method.DeclaringSyntaxReferences.IsEmpty && !method.IsStatic &&
            method.DeclaredAccessibility is not Accessibility.Private))
        {
            if (constructors.FirstOrDefault(constructor => Matches(constructor, deconstruct)) is { } matched)
            {
                Problem(ContractRules.OnePrimaryConstructor, deconstruct,
                    $"{owner.Name} declares a Deconstruct with the parameters of {(matched.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(_cancellationToken) is RecordDeclarationSyntax) ? "its primary constructor" : "a constructor of " + record.Name)}. " +
                    "Generated code finds a record's fields through the Deconstruct the compiler writes for its primary " +
                    "constructor, so no other may have a constructor's parameters.");
            }
        }
    }

    private static bool Matches(IMethodSymbol constructor, IMethodSymbol deconstruct) =>
        constructor.Parameters.Length == deconstruct.Parameters.Length && constructor.Parameters.Length > 0 &&
        constructor.Parameters.Zip(deconstruct.Parameters, (input, output) =>
            output.RefKind == RefKind.Out && input.Name == output.Name &&
            SymbolEqualityComparer.IncludeNullability.Equals(input.Type, output.Type)).All(same => same);

    // A case takes each of its union's parameters, with its name and type, and passes exactly that parameter. Whether it
    // passes it is seen in source only.
    private void CheckCaseParameters(
        INamedTypeSymbol union,
        ImmutableArray<IParameterSymbol> unionPositional,
        INamedTypeSymbol @case,
        ImmutableArray<IParameterSymbol> casePositional)
    {
        foreach (var parameter in unionPositional)
        {
            if (!casePositional.Any(own => own.Name == parameter.Name &&
                SymbolEqualityComparer.IncludeNullability.Equals(own.Type, parameter.Type)))
            {
                Problem(ContractRules.DerivedRecords, @case,
                    $"Case {union.Name}.{@case.Name} has no parameter {parameter.Name} of type " +
                    $"{parameter.Type.ToDisplayString()}. A case takes each of its union's parameters, with its name and type.");
            }
        }

        // A parameter named like a property the case inherits gets no property of its own, so its argument is dropped.
        foreach (var parameter in casePositional.Where(own => !unionPositional.Any(inherited => inherited.Name == own.Name)))
        {
            // An abstract one is overridden by the parameter's property, or the case does not compile.
            if (union.GetMembers(parameter.Name).Any(member => !member.IsStatic && !member.IsAbstract &&
                member is IPropertySymbol or IFieldSymbol && member.DeclaredAccessibility is not Accessibility.Private))
            {
                Problem(ContractRules.DerivedRecords, parameter,
                    $"Case {union.Name}.{@case.Name} has a parameter {parameter.Name}, the name of a property it inherits " +
                    $"from {union.Name}. The parameter would get no property of its own, and its value would be dropped.");
            }
        }

        if (unionPositional.IsEmpty)
            return;

        foreach (var reference in @case.DeclaringSyntaxReferences)
        {
            // The part with the parameter list passes them. Without one, the case has none to pass, as reported above.
            if (reference.GetSyntax(_cancellationToken) is not RecordDeclarationSyntax { ParameterList: not null } declaration)
                continue;

            var arguments = declaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault()?
                .ArgumentList.Arguments;
            var passes = arguments is { } given && given.Count == unionPositional.Length &&
                given.Select((argument, index) =>
                    argument.Expression is IdentifierNameSyntax identifier &&
                    identifier.Identifier.ValueText == unionPositional[index].Name &&
                    (argument.NameColon is null || argument.NameColon.Name.Identifier.ValueText == unionPositional[index].Name) &&
                    argument.RefKindKeyword.IsKind(SyntaxKind.None)).All(same => same);
            if (!passes)
            {
                Problem(ContractRules.DerivedRecords, @case,
                    $"Case {union.Name}.{@case.Name} does not pass its own parameters to {union.Name}, unchanged and in " +
                    $"order: ({string.Join(", ", unionPositional.Select(parameter => parameter.Name))}).");
            }
        }
    }

    // Nullable reference types are enabled where a contract, a record, a union or a case is declared: no reference type
    // of its streams, parameters or fields lacks a nullable annotation. Seen in a compiled assembly too.
    private void CheckAnnotations(ISymbol declared, IEnumerable<(ISymbol Member, ITypeSymbol Type)> typed)
    {
        if (typed.FirstOrDefault(member => Oblivious(member.Type)) is { Member: { } member })
        {
            Problem(ContractRules.NullableReferenceTypes, declared,
                $"Nullable reference types are not enabled where {declared.Name} is declared: the type of {member.Name} has " +
                "no nullable annotation. Enable them, with <Nullable>enable</Nullable> or #nullable enable, so that a type " +
                "without ? is a value that is never null.");
        }
    }

    // A type with no nullable annotation, or with one inside it, as in OahuList<string>, a struct. Only a reference type
    // can lack one: a value type is always annotated, in source and in a compiled assembly alike.
    private static bool Oblivious(ITypeSymbol type) =>
        type.NullableAnnotation == NullableAnnotation.None ||
        type is INamedTypeSymbol named && named.TypeArguments.Any(Oblivious);

    // The rules of a keyed list's row: never nullable, a record or a union with a positional string Key, which is
    // what IOahuKeyed returns, and no field named Id. Each row is checked once.
    private readonly HashSet<INamedTypeSymbol> _rows = new(SymbolEqualityComparer.Default);

    private void CheckRow(IPropertySymbol stream, ITypeSymbol row)
    {
        if (row.NullableAnnotation == NullableAnnotation.Annotated)
        {
            Problem(ContractRules.Rows, stream,
                $"Keyed list {stream.Name}'s row is nullable. A row is never null: remove the row instead.");
            return;
        }

        if (row is not INamedTypeSymbol type || type.TypeKind == TypeKind.Enum || !_types.ContainsKey(type) ||
            !_rows.Add(type))
        {
            return;
        }

        var key = ContractValues.PositionalParameters(type, _cancellationToken).FirstOrDefault(parameter => parameter.Name == "Key");
        if (key is null)
        {
            Problem(ContractRules.Rows, type, type.IsAbstract
                ? $"Row {type.Name} has no positional parameter Key. A union that is a row takes the key as a parameter " +
                  "of its primary constructor, and each case passes its own Key to it."
                : $"Row {type.Name} has no positional parameter Key. A row's key is a parameter of its primary " +
                  "constructor, so that it is one of the row's fields.");
        }
        else if (key.Type.SpecialType != SpecialType.System_String || key.Type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            Problem(ContractRules.Rows, key,
                $"Row {type.Name}'s Key is a {key.Type.ToDisplayString()}. A row's key is a string, never null.");
        }

        if (_values.Keyed?.GetMembers("Key").OfType<IPropertySymbol>().FirstOrDefault() is { } keyed)
        {
            foreach (var owner in type.IsAbstract ? ContractValues.UnionCases(type).ToArray() : new[] { type })
            {
                if (owner.FindImplementationForInterfaceMember(keyed) is { } implementation &&
                    !(implementation is IPropertySymbol { ExplicitInterfaceImplementations.IsEmpty: true } property &&
                        Is(property.ContainingType, type)))
                {
                    Problem(ContractRules.Rows, implementation,
                        $"{owner.Name} implements IOahuKeyed.Key with {implementation.ToDisplayString()}. The key the " +
                        $"screen sees is the property of {type.Name}'s positional Key parameter, so that it is the key C# " +
                        "compares.");
                }
            }
        }

        var unionFields = type.IsAbstract
            ? ContractValues.PositionalParameters(type, _cancellationToken).Select(parameter => parameter.Name).ToArray()
            : [];
        var owners = type.IsAbstract ? new[] { type }.Concat(ContractValues.UnionCases(type)) : new[] { type };
        foreach (var owner in owners)
        {
            var own = SymbolEqualityComparer.Default.Equals(owner, type);
            foreach (var field in ContractValues.PositionalParameters(owner, _cancellationToken).Where(parameter =>
                ContractNames.Key(parameter.Name) == "id" && (own || !unionFields.Contains(parameter.Name))))
            {
                Problem(ContractRules.Rows, field,
                    $"Row {type.Name} has the field {owner.Name}.{field.Name}. A row has no field named Id, compared " +
                    "ignoring letter case and underscores: native code can identify a row by its key under the name id.");
            }
        }
    }
}
