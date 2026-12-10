using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace AdamE.Oahu.Analyzers;

internal static class WriterConversions
{
    // A reader-only type has no writer. For each written type, compare the actual writer parameter
    // before building any speculative compilation. Most exporters match here, even in a big project.
    internal static Dictionary<string, ITypeSymbol> Find(Compilation compilation, INamedTypeSymbol? codecs,
        ImmutableArray<ContractModelBuilder.TypeUse> types, ContractValues values, CancellationToken cancellationToken)
    {
        var converted = new Dictionary<string, ITypeSymbol>(System.StringComparer.Ordinal);
        if (codecs is null)
            return converted;

        foreach (var (type, _) in types)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WriterTarget(codecs, type.Name) is { } target && !SymbolEqualityComparer.Default.Equals(type, target) &&
                compilation.ClassifyConversion(type, target) is { IsImplicit: true, IsUserDefined: true, MethodSymbol: { } conversion } &&
                !CopiesFields(compilation, conversion, values, cancellationToken))
            {
                converted.Add(type.Name, target);
            }
        }
        return converted;
    }

    internal static ITypeSymbol? WriterTarget(INamedTypeSymbol? codecs, string name) =>
        codecs?.GetMembers(ValueCode.WriterName(name)).OfType<IMethodSymbol>().FirstOrDefault() is { Parameters.Length: 2 } method
            ? method.Parameters[1].Type : null;

    internal static ITypeSymbol Underlying(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);

    // Recognize a direct copy of the positional properties into the primary constructor. An opaque
    // operator may preserve every value too. Its use is a warning and the build can still proceed.
    private static bool CopiesFields(Compilation compilation, IMethodSymbol conversion, ContractValues values, CancellationToken cancellationToken)
    {
        if (conversion.Parameters[0].Type is not INamedTypeSymbol { IsAbstract: false } sourceType || !values.IsRecord(sourceType, cancellationToken) ||
            conversion.ReturnType is not INamedTypeSymbol { IsAbstract: false } result || !values.IsRecord(result, cancellationToken) ||
            conversion.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference || !compilation.ContainsSyntaxTree(reference.SyntaxTree) ||
            reference.GetSyntax(cancellationToken) is not ConversionOperatorDeclarationSyntax declaration)
            return false;

        var semantic = compilation.GetSemanticModel(reference.SyntaxTree);
        if (semantic.GetOperation(declaration, cancellationToken) is not IMethodBodyOperation method ||
            (method.ExpressionBody ?? method.BlockBody) is not { Operations.Length: 1 } body ||
            body.Operations[0] is not IReturnOperation { ReturnedValue: { } returned })
            return false;

        // Roslyn can wrap a target-typed new() in an implicit conversion to the constructed type.
        if (returned is IConversionOperation targetTyped && targetTyped.GetConversion().IsObjectCreation)
            returned = targetTyped.Operand;
        if (returned is not IObjectCreationOperation { Constructor: { } constructor } creation || creation.Initializer is { Initializers.IsEmpty: false } ||
            !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, result))
            return false;

        // Construction runs the instance initializers from every partial declaration, even on a fieldless record.
        var declared = values.Declares(result);
        if (declared && result.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(cancellationToken) is RecordDeclarationSyntax record && record.Members.Any(HasInstanceInitializer)))
            return false;

        var fields = values.PositionalParameters(result, cancellationToken);
        // Empty parameter lists cannot distinguish a fieldless record's ordinary constructor from its primary one.
        if (fields.IsEmpty)
            return declared && constructor.Parameters.IsEmpty &&
                (constructor.IsImplicitlyDeclared || constructor.DeclaringSyntaxReferences.Any(syntax =>
                    syntax.GetSyntax(cancellationToken) is RecordDeclarationSyntax { ParameterList: not null }));

        // A source record can redeclare a positional property and store a different value. Metadata only gives us
        // Deconstruct's parameters, which can also match an overload differing by a ref modifier.
        var positional = declared
            ? Enumerable.SequenceEqual(constructor.Parameters, fields, SymbolEqualityComparer.Default) &&
                fields.All(field => result.GetMembers(field.Name).OfType<IPropertySymbol>()
                    .Any(property => ContractValues.DeclaredByParameter(property, cancellationToken)))
            : ContractValues.TakesPositionalFields(constructor, fields) && !result.InstanceConstructors.Any(other =>
                values.Shows(other) && !SymbolEqualityComparer.Default.Equals(other, constructor) && ContractValues.TakesPositionalFields(other, fields));
        return positional &&
            creation.Arguments.All(argument => argument.Parameter is { RefKind: RefKind.None } parameter &&
                argument.Value is IPropertyReferenceOperation { Instance: IParameterReferenceOperation source } property &&
                SymbolEqualityComparer.Default.Equals(source.Parameter, conversion.Parameters[0]) && property.Property.Name == parameter.Name &&
                argument.InConversion.IsIdentity);
    }

    private static bool HasInstanceInitializer(MemberDeclarationSyntax member) =>
        !member.Modifiers.Any(SyntaxKind.StaticKeyword) && member switch
        {
            PropertyDeclarationSyntax property => property.Initializer is not null,
            BaseFieldDeclarationSyntax field => !field.Modifiers.Any(SyntaxKind.ConstKeyword) &&
                field.Declaration.Variables.Any(variable => variable.Initializer is not null),
            _ => false,
        };
}
