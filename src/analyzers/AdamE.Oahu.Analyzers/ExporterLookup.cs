using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.Metadata;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AdamE.Oahu.Analyzers;

internal static class ExporterLookup
{
    internal static readonly DiagnosticDescriptor Rule = new(
        "OAHU100", "Select the registered contract interface",
        "OahuExporter.Create infers the class '{0}', which has no exporter registration. Specify the contract interface as the type argument.",
        "Hosting", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static void Check(SyntaxNodeAnalysisContext context, INamedTypeSymbol exporter, INamedTypeSymbol registration)
    {
        // An inferred Create is an identifier in both an invocation and a method-group conversion.
        // An explicit Create<TContract> is a GenericName instead.
        var name = (IdentifierNameSyntax)context.Node;
        if (name.Identifier.ValueText != "Create")
            return;

        if (context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol is IMethodSymbol
            { IsStatic: true, Arity: 1, Parameters.Length: 1 } method &&
            method.TypeArguments[0] is INamedTypeSymbol { TypeKind: TypeKind.Class } inferred &&
            SymbolEqualityComparer.Default.Equals(method.ContainingType, exporter) &&
            !HasRegistration(inferred, registration, context.Compilation, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, name.GetLocation(), inferred.ToDisplayString()));
        }
    }

    private static bool HasRegistration(INamedTypeSymbol inferred, INamedTypeSymbol registration, Compilation compilation,
        CancellationToken cancellationToken)
    {
        foreach (var attribute in inferred.ContainingAssembly.GetAttributes())
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                if (!SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, registration))
                    continue;

                var arguments = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
                if (CanMatch(inferred, type.TypeArguments[0], compilation, arguments) &&
                    arguments.All(pair => SatisfiesConstraints(pair.Key, pair.Value, compilation, arguments)) &&
                    IsEmitted(attribute, cancellationToken))
                    return true;
            }
        }

        return false;
    }

    // A type parameter can close over the registered argument. Compare the known parts of the class, including
    // its containing type. C# identity conversions also account for dynamic/object and tuple element names.
    private static bool CanMatch(ITypeSymbol inferred, ITypeSymbol registered, Compilation compilation,
        Dictionary<ITypeParameterSymbol, ITypeSymbol>? arguments)
    {
        if (inferred is ITypeParameterSymbol parameter && arguments is not null)
        {
            if (registered is IPointerTypeSymbol or IFunctionPointerTypeSymbol || registered.SpecialType == SpecialType.System_Void)
                return false;

            if (arguments.TryGetValue(parameter, out var previous))
                return CanMatch(previous, registered, compilation, arguments: null);

            arguments.Add(parameter, registered);
            return true;
        }

        if (compilation.ClassifyCommonConversion(inferred, registered).IsIdentity)
            return true;

        if (inferred is IArrayTypeSymbol array && registered is IArrayTypeSymbol otherArray)
            return array.Rank == otherArray.Rank && array.IsSZArray == otherArray.IsSZArray &&
                CanMatch(array.ElementType, otherArray.ElementType, compilation, arguments);

        if (inferred is IPointerTypeSymbol pointer && registered is IPointerTypeSymbol otherPointer)
            return CanMatch(pointer.PointedAtType, otherPointer.PointedAtType, compilation, arguments);

        if (inferred is IFunctionPointerTypeSymbol function && registered is IFunctionPointerTypeSymbol otherFunction)
            return CanMatchSignature(function.Signature, otherFunction.Signature, compilation, arguments);

        if (inferred is not INamedTypeSymbol named || registered is not INamedTypeSymbol other ||
            !SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, other.OriginalDefinition))
            return false;

        if (named.ContainingType is { } containing && !CanMatch(containing, other.ContainingType!, compilation, arguments))
            return false;

        for (var i = 0; i < named.TypeArguments.Length; i++)
        {
            if (!CanMatch(named.TypeArguments[i], other.TypeArguments[i], compilation, arguments))
                return false;
        }
        return true;
    }

    private static bool CanMatchSignature(IMethodSymbol signature, IMethodSymbol other, Compilation compilation,
        Dictionary<ITypeParameterSymbol, ITypeSymbol>? arguments)
    {
        // CLR type identity distinguishes managed/unmanaged and by-value/by-reference. The specific unmanaged
        // calling convention and the C# spelling of a by-reference parameter do not distinguish registrations.
        if ((signature.CallingConvention == SignatureCallingConvention.Default) != (other.CallingConvention == SignatureCallingConvention.Default) ||
            (signature.RefKind == RefKind.None) != (other.RefKind == RefKind.None) ||
            signature.Parameters.Length != other.Parameters.Length || !CanMatch(signature.ReturnType, other.ReturnType, compilation, arguments))
            return false;

        for (var i = 0; i < signature.Parameters.Length; i++)
        {
            var parameter = signature.Parameters[i];
            var otherParameter = other.Parameters[i];
            if ((parameter.RefKind == RefKind.None) != (otherParameter.RefKind == RefKind.None) ||
                !CanMatch(parameter.Type, otherParameter.Type, compilation, arguments))
                return false;
        }
        return true;
    }

    private static bool SatisfiesConstraints(ITypeParameterSymbol parameter, ITypeSymbol argument, Compilation compilation,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> arguments)
    {
        var nullableValue = argument.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        if ((parameter.IsReferenceType && !argument.IsReferenceType) ||
            (parameter.IsValueType && (!argument.IsValueType || nullableValue)) ||
            (parameter.HasUnmanagedTypeConstraint && !argument.IsUnmanagedType) ||
            (argument.IsRefLikeType && !parameter.AllowsRefLikeType))
            return false;

        if (parameter.HasConstructorConstraint && !SatisfiesConstructorConstraint(argument))
            return false;

        foreach (var constraint in TypeBounds(parameter, arguments))
        {
            if (CloseConstraint(constraint, compilation, arguments) is not { } bound)
            {
                if (constraint is INamedTypeSymbol open && !CanConvertOpenType(open, argument, openIsSource: false, compilation, arguments))
                    return false;

                continue;
            }

            if (!ConvertsToBound(argument, bound, compilation))
                return false;
        }
        return true;
    }

    // With T : U the caller can choose U, but T must still convert to each of U's type bounds.
    // A constructor constraint on U applies only to U itself.
    private static IEnumerable<ITypeSymbol> TypeBounds(ITypeParameterSymbol parameter,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> arguments)
    {
        var pending = new Stack<ITypeSymbol>(parameter.ConstraintTypes);
        var visited = new HashSet<ITypeParameterSymbol>(SymbolEqualityComparer.Default);
        while (pending.Count != 0)
        {
            var constraint = pending.Pop();
            if (constraint is not ITypeParameterSymbol unbound || arguments.ContainsKey(unbound))
                yield return constraint;
            else if (visited.Add(unbound))
            {
                foreach (var upper in unbound.ConstraintTypes)
                    pending.Push(upper);
            }
        }
    }

    // Compare the open and registered types in conversion order. An "in" parameter reverses that order.
    private static bool CanConvertOpenType(ITypeSymbol open, ITypeSymbol registered, bool openIsSource, Compilation compilation,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> arguments)
    {
        var closed = CloseConstraint(open, compilation, arguments);
        var source = openIsSource ? closed ?? open : registered;
        var target = openIsSource ? registered : closed ?? open;
        var conversion = compilation.ClassifyConversion(source, target);
        if (IsIdentityOrImplicitReference(conversion))
            return true;
        if (closed is not null)
            return false;

        // If the caller can choose a wider type, the registered argument must also convert to its known upper bounds.
        if (open is ITypeParameterSymbol parameter)
            return openIsSource || TypeBounds(parameter, arguments).All(constraint =>
                CloseConstraint(constraint, compilation, arguments) is not { } bound || ConvertsToBound(registered, bound, compilation));

        if (target is IArrayTypeSymbol targetArray)
        {
            if (source is not IArrayTypeSymbol sourceArray || sourceArray.Rank != targetArray.Rank || sourceArray.IsSZArray != targetArray.IsSZArray)
                return false;

            var element = ((IArrayTypeSymbol)open).ElementType;
            var actual = ((IArrayTypeSymbol)registered).ElementType;
            if (element.IsValueType || !actual.IsReferenceType)
            {
                var bindings = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(arguments, SymbolEqualityComparer.Default);
                return MatchConstraintArgument(element, actual, compilation, bindings) && NewBindingsSatisfyConstraints(bindings);
            }

            return CanConvertOpenType(element, actual, openIsSource, compilation, arguments);
        }

        if (target is not INamedTypeSymbol namedTarget)
            return false;

        for (ITypeSymbol? type = source; type is not null; type = type.BaseType)
        {
            if (type is INamedTypeSymbol named && Matches(named))
                return true;
        }
        return source.AllInterfaces.Any(Matches);

        bool Matches(INamedTypeSymbol candidate)
        {
            if (!SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, namedTarget.OriginalDefinition))
                return false;

            var pattern = openIsSource ? candidate : namedTarget;
            var actual = openIsSource ? namedTarget : candidate;
            // Bind exact positions first. Each implemented interface gets its own possible substitution.
            var bindings = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(arguments, SymbolEqualityComparer.Default);
            if (pattern.ContainingType is { } outer && !MatchConstraintArgument(outer, actual.ContainingType!, compilation, bindings))
                return false;

            bool IsExact(int i) => (pattern.TypeParameters[i].Variance == VarianceKind.None && source is not IArrayTypeSymbol) ||
                pattern.TypeArguments[i].IsValueType || actual.TypeArguments[i].IsValueType;

            for (var i = 0; i < pattern.Arity; i++)
            {
                if (IsExact(i) && !MatchConstraintArgument(pattern.TypeArguments[i], actual.TypeArguments[i], compilation, bindings))
                    return false;
            }

            for (var i = 0; i < pattern.Arity; i++)
            {
                if (IsExact(i))
                    continue;

                // Vectors also convert to IList<T> and ICollection<T> of a wider element type.
                var reversed = pattern.TypeParameters[i].Variance == VarianceKind.In;
                if (!CanConvertOpenType(pattern.TypeArguments[i], actual.TypeArguments[i], openIsSource != reversed, compilation, bindings))
                    return false;
            }

            return NewBindingsSatisfyConstraints(bindings);
        }

        bool NewBindingsSatisfyConstraints(Dictionary<ITypeParameterSymbol, ITypeSymbol> bindings) =>
            bindings.All(pair => arguments.ContainsKey(pair.Key) || SatisfiesConstraints(pair.Key, pair.Value, compilation, bindings));
    }

    // Constraint arguments use C# identity, including function-pointer conventions and ref kinds.
    private static bool MatchConstraintArgument(ITypeSymbol open, ITypeSymbol registered, Compilation compilation,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> arguments) =>
        CanMatch(open, registered, compilation, arguments) &&
        CloseConstraint(open, compilation, arguments) is { } closed &&
        compilation.ClassifyConversion(closed, registered).IsIdentity;

    private static bool IsIdentityOrImplicitReference(Conversion conversion) =>
        conversion.IsIdentity || (conversion.IsImplicit && conversion.IsReference);

    private static bool ConvertsToBound(ITypeSymbol argument, ITypeSymbol bound, Compilation compilation)
    {
        // A constrained call can use an interface implemented by a ref struct without boxing the instance.
        if (argument.IsRefLikeType && bound.TypeKind == TypeKind.Interface)
            return argument.AllInterfaces.Any(type => IsIdentityOrImplicitReference(compilation.ClassifyConversion(type, bound)));

        var conversion = compilation.ClassifyConversion(argument, bound);
        return IsIdentityOrImplicitReference(conversion) ||
            (conversion.IsBoxing && (argument.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T ||
                bound.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType));
    }

    private static bool SatisfiesConstructorConstraint(ITypeSymbol argument)
    {
        if (argument is not INamedTypeSymbol { IsAbstract: false } named)
            return argument.TypeKind == TypeKind.Dynamic;

        var constructor = named.InstanceConstructors.FirstOrDefault(ctor => ctor.Parameters.IsEmpty && ctor.DeclaredAccessibility == Accessibility.Public);
        if (constructor is null && !named.IsValueType)
            return false;

        for (var type = named; type is not null; type = type.BaseType)
        {
            if (type.GetMembers().Any(member => member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true }))
                return constructor?.GetAttributes().Any(attribute =>
                    attribute.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute") == true;
        }
        return true;
    }

    // Substitute the arguments from the whole match, including later parameters in constraints such as IComparable<U>.
    private static ITypeSymbol? CloseConstraint(ITypeSymbol type, Compilation compilation,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> arguments)
    {
        if (type is ITypeParameterSymbol parameter)
            return arguments.TryGetValue(parameter, out var argument) ? argument : null;

        if (type is IArrayTypeSymbol array)
            return CloseConstraint(array.ElementType, compilation, arguments) is { } element
                ? compilation.CreateArrayTypeSymbol(element, array.Rank) : null;

        if (type is IPointerTypeSymbol pointer)
            return CloseConstraint(pointer.PointedAtType, compilation, arguments) is { } target
                ? compilation.CreatePointerTypeSymbol(target) : null;

        if (type is IFunctionPointerTypeSymbol pointerType)
            return CloseFunctionPointer(pointerType, compilation, arguments);

        if (type is not INamedTypeSymbol { IsGenericType: true } named)
            return type;

        var definition = named.ConstructedFrom;
        if (named.ContainingType is { IsGenericType: true } outer)
        {
            if (CloseConstraint(outer, compilation, arguments) is not INamedTypeSymbol containing)
                return null;

            definition = containing.GetTypeMembers(named.Name, named.Arity)
                .FirstOrDefault(member => SymbolEqualityComparer.Default.Equals(member.OriginalDefinition, named.OriginalDefinition));
            if (definition is null)
                return null;
        }

        if (named.Arity == 0)
            return definition;

        var closed = new ITypeSymbol[named.Arity];
        for (var i = 0; i < closed.Length; i++)
        {
            if (CloseConstraint(named.TypeArguments[i], compilation, arguments) is not { } part)
                return null;

            closed[i] = part;
        }
        return definition.Construct(closed);
    }

    private static IFunctionPointerTypeSymbol? CloseFunctionPointer(IFunctionPointerTypeSymbol pointer, Compilation compilation,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> arguments)
    {
        var signature = pointer.Signature;
        if (CloseConstraint(signature.ReturnType, compilation, arguments) is not { } returnType)
            return null;

        var comparer = SymbolEqualityComparer.IncludeNullability;
        var changed = !comparer.Equals(returnType, signature.ReturnType);
        var parameterTypes = ImmutableArray.CreateBuilder<ITypeSymbol>(signature.Parameters.Length);
        foreach (var parameter in signature.Parameters)
        {
            if (CloseConstraint(parameter.Type, compilation, arguments) is not { } parameterType)
                return null;

            changed |= !comparer.Equals(parameterType, parameter.Type);
            parameterTypes.Add(parameterType);
        }

        return changed
            ? compilation.CreateFunctionPointerTypeSymbol(returnType, signature.RefKind, parameterTypes.MoveToImmutable(),
                [.. signature.Parameters.Select(parameter => parameter.RefKind)], signature.CallingConvention, signature.UnmanagedCallingConventionTypes)
            : pointer;
    }

    private static bool IsEmitted(AttributeData attribute, CancellationToken cancellationToken)
    {
        // Metadata only contains attributes that were emitted. In source, any active condition on the attribute
        // class or its bases includes the application, using the symbols in the file that applies it.
        if (attribute.ApplicationSyntaxReference?.SyntaxTree is not { Options: CSharpParseOptions options } tree)
            return true;

        var conditional = false;
        for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
        {
            foreach (var condition in type.GetAttributes())
            {
                if (condition.AttributeClass?.ToDisplayString() != "System.Diagnostics.ConditionalAttribute" ||
                    condition.ConstructorArguments.Length != 1 || condition.ConstructorArguments[0].Value is not string symbol)
                    continue;

                conditional = true;
                if (IsDefined(tree, options, symbol, cancellationToken))
                    return true;
            }
        }
        return !conditional;
    }

    private static bool IsDefined(SyntaxTree tree, CSharpParseOptions options, string symbol, CancellationToken cancellationToken)
    {
        var defined = options.PreprocessorSymbolNames.Contains(symbol);
        // C# permits #define and #undef only before the first token in a file.
        foreach (var trivia in tree.GetRoot(cancellationToken).GetLeadingTrivia())
        {
            if (trivia.GetStructure() is DefineDirectiveTriviaSyntax { IsActive: true } define && define.Name.ValueText == symbol)
                defined = true;
            else if (trivia.GetStructure() is UndefDirectiveTriviaSyntax { IsActive: true } undef && undef.Name.ValueText == symbol)
                defined = false;
        }
        return defined;
    }
}
