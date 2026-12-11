using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>
/// A contract an assembly registers: the contract's full metadata name, such as <c>App.Outer+IScreen</c>, the name of
/// the assembly that defines it, as the registration names it, the signature the registration records, and the model
/// read from that signature.
/// </summary>
internal sealed record StampedContract(string FullName, string Assembly, string Signature, ContractModel Model);

/// <summary>
/// What an assembly registers: its absolute path, the contracts read from it, in ordinal order of their full names and
/// then of their assemblies' names, and the diagnostics, contract by contract in that order.
/// </summary>
internal sealed record AssemblyStamps(
    string Path, EquatableArray<StampedContract> Contracts, EquatableArray<NativeDiagnostic> Diagnostics);

/// <summary>
/// Reads the contracts an assembly registers, and the signature each registration records, from the assembly's
/// metadata. The assembly is never loaded and nothing it references is looked for, so a reference assembly and one
/// built for any target framework are read alike.
/// </summary>
/// <remarks>
/// A registration is an assembly attribute whose class is the one Oahu's generator writes in a contract's exporter:
/// a class named <c>RegistrationAttribute</c>, declared in the assembly and nested directly in a class that is not
/// nested, is not file-local, derives from <c>AdamE.Oahu.Hosting.OahuExporter</c> and is marked by
/// <c>System.CodeDom.Compiler.GeneratedCodeAttribute</c> with the tool <c>AdamE.Oahu</c>, as the analyzer tells an
/// exporter; and it derives directly from <c>AdamE.Oahu.Hosting.OahuExporterRegistrationAttribute&lt;TContract&gt;</c>.
/// Both of the core's types are told by their full names and by the reference naming the assembly
/// <c>AdamE.Oahu</c>. The contract is the type argument. A copy of a generated exporter is a registration too, as
/// metadata does not tell a copy apart. Any other attribute, one of the same shape included, is not read.
/// </remarks>
internal static class StampReader
{
    /// <summary>The name of the core's assembly, which declares the exporter's base and the registration's.</summary>
    internal const string CoreAssembly = "AdamE.Oahu";

    private const string Hosting = "AdamE.Oahu.Hosting";
    private const string ExporterBase = "OahuExporter";
    private const string RegistrationBase = "OahuExporterRegistrationAttribute`1";
    private const string Registration = "RegistrationAttribute";
    private const string SignatureArgument = "Signature";
    private const string Tool = "AdamE.Oahu";

    /// <summary>The version of AdamE.Oahu this build tool belongs to, which an assembly is to be built with.</summary>
    internal static readonly string PackageVersion =
        typeof(StampReader).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>
    /// Reads what the assembly at the path registers. An assembly that cannot be read, or whose metadata is not as a
    /// compiler writes it, is <see cref="NativeRules.UnreadableAssembly"/>, with no contracts.
    /// </summary>
    internal static AssemblyStamps Read(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        try
        {
            using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pe = new PEReader(file);
            if (!pe.HasMetadata)
                return Unreadable(full, "it is not a .NET assembly, as it has no metadata.");

            var metadata = pe.GetMetadataReader();
            if (!metadata.IsAssembly)
                return Unreadable(full, "it is a module, which has no assembly manifest.");

            return Read(full, metadata);
        }
        catch (BadImageFormatException exception)
        {
            return Unreadable(full, $"it is not a .NET assembly as a compiler writes one. {exception.Message}");
        }
        catch (NotReadable exception)
        {
            return Unreadable(full, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Unreadable(full, exception.Message);
        }
    }

    private static AssemblyStamps Read(string path, MetadataReader metadata)
    {
        var self = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var registrations = new List<(string FullName, string Assembly, string Exporter, string? Signature)>();
        foreach (var handle in metadata.GetCustomAttributes(EntityHandle.AssemblyDefinition))
        {
            // The generated registration's constructor is its own, declared in this assembly.
            var attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MethodDefinition)
                continue;

            var type = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType();
            if (ExporterOf(metadata, type) is not { } exporter)
                continue;
            if (ContractOf(metadata, metadata.GetTypeDefinition(type).BaseType, self, exporter) is not { } contract)
                continue;

            registrations.Add((contract.FullName, contract.Assembly, exporter, SignatureOf(metadata, attribute, exporter)));
        }

        var contracts = ImmutableArray.CreateBuilder<StampedContract>();
        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();
        if (registrations.Count == 0)
        {
            diagnostics.Add(new(
                NativeRules.NoContracts,
                NativeSeverity.Warning,
                "The assembly registers no contract, so there is no native code to generate from it. A contract is " +
                "registered by the exporter Oahu's generator writes for it, in a project that references AdamE.Oahu.",
                path));
        }

        var grouped = registrations
            .GroupBy(registration => (registration.FullName, registration.Assembly))
            .OrderBy(group => group.Key.FullName, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Assembly, StringComparer.Ordinal);
        foreach (var group in grouped)
        {
            var (fullName, assembly) = group.Key;
            var contract = assembly == self ? fullName : $"{fullName}, of assembly {assembly},";
            if (group.Count() > 1)
            {
                var exporters = group.Select(registration => registration.Exporter).Order(StringComparer.Ordinal);
                diagnostics.Add(Error(
                    NativeRules.RegisteredTwice,
                    $"Contract {contract} is registered {group.Count().ToString(CultureInfo.InvariantCulture)} times, by " +
                    $"{string.Join(", ", exporters)}. A contract has one exporter, the one Oahu's generator writes " +
                    "for it: remove the others.",
                    path));
                continue;
            }

            var (_, _, exporter, signature) = group.Single();
            var registered = assembly == self ? $"{fullName}, registered by {exporter}," : $"{contract} registered by {exporter},";
            if (string.IsNullOrEmpty(signature))
            {
                diagnostics.Add(Error(
                    NativeRules.NoSignature,
                    $"Contract {registered} has no signature: the assembly was built with a version of AdamE.Oahu that does " +
                    $"not record it. Rebuild the assembly with AdamE.Oahu {PackageVersion}, the version of this build tool.",
                    path));
                continue;
            }

            var (model, problem) = ContractSignature.Parse(signature);
            if (problem is { IsOtherVersion: true })
            {
                diagnostics.Add(Error(
                    NativeRules.OtherVersion,
                    $"Contract {registered} has a signature this build tool does not read. {problem.Message} Rebuild the " +
                    $"assembly with AdamE.Oahu {PackageVersion}, the version of this build tool.",
                    path));
            }
            else if (problem is not null)
            {
                diagnostics.Add(Error(
                    NativeRules.UnreadableAssembly,
                    $"The assembly cannot be read: the signature of contract {registered} " +
                    $"is refused at its line {problem.Line.ToString(CultureInfo.InvariantCulture)}. {problem.Message}",
                    path));
            }
            else
            {
                contracts.Add(new(fullName, assembly, signature, model!));
            }
        }

        return new(path, contracts.ToImmutable(), diagnostics.ToImmutable());
    }

    // The full name of the exporter the registration's class is nested in, when it is a registration as the generator
    // writes it; otherwise null.
    private static string? ExporterOf(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var registration = metadata.GetTypeDefinition(handle);
        var exporterHandle = registration.GetDeclaringType();
        if (!metadata.StringComparer.Equals(registration.Name, Registration) || exporterHandle.IsNil)
            return null;

        var exporter = metadata.GetTypeDefinition(exporterHandle);
        if (!exporter.GetDeclaringType().IsNil ||
            metadata.StringComparer.StartsWith(exporter.Name, "<") ||
            !IsCoreType(metadata, exporter.BaseType, ExporterBase) ||
            !GeneratedByOahu(metadata, exporter))
        {
            return null;
        }

        return FullName(metadata, exporterHandle);
    }

    // Whether the handle is a reference to the core's type of the name, in AdamE.Oahu.Hosting.
    private static bool IsCoreType(MetadataReader metadata, EntityHandle handle, string name)
    {
        if (handle.Kind != HandleKind.TypeReference)
            return false;

        var type = metadata.GetTypeReference((TypeReferenceHandle)handle);
        return metadata.StringComparer.Equals(type.Namespace, Hosting) &&
            metadata.StringComparer.Equals(type.Name, name) &&
            type.ResolutionScope.Kind == HandleKind.AssemblyReference &&
            metadata.StringComparer.Equals(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name, CoreAssembly);
    }

    // Whether the type has System.CodeDom.Compiler.GeneratedCodeAttribute naming Oahu's tool first, as the analyzer
    // reads it: the tool is the first argument, or the first item of a params array.
    private static bool GeneratedByOahu(MetadataReader metadata, TypeDefinition type)
    {
        foreach (var handle in type.GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(handle);
            var attributeType = attribute.Constructor.Kind switch
            {
                HandleKind.MemberReference => metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
                HandleKind.MethodDefinition => metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
                _ => default(EntityHandle),
            };
            if (!IsNamed(metadata, attributeType, "System.CodeDom.Compiler", "GeneratedCodeAttribute"))
                continue;

            var arguments = attribute.DecodeValue(AttributeTypes.Instance).FixedArguments;
            if (arguments is [{ Value: ImmutableArray<CustomAttributeTypedArgument<string>> items }])
                arguments = items;
            if (arguments is [{ Value: Tool }, ..])
                return true;
        }

        return false;
    }

    private static bool IsNamed(MetadataReader metadata, EntityHandle handle, string space, string name) => handle.Kind switch
    {
        HandleKind.TypeReference => metadata.GetTypeReference((TypeReferenceHandle)handle) is var type &&
            metadata.StringComparer.Equals(type.Namespace, space) && metadata.StringComparer.Equals(type.Name, name),
        HandleKind.TypeDefinition => metadata.GetTypeDefinition((TypeDefinitionHandle)handle) is var type &&
            metadata.StringComparer.Equals(type.Namespace, space) && metadata.StringComparer.Equals(type.Name, name),
        _ => false,
    };

    // The contract a registration's class registers, when its base is the core's registration of a type: the type's
    // full name and its assembly's name. Otherwise null.
    private static (string FullName, string Assembly)? ContractOf(MetadataReader metadata, EntityHandle baseType, string self, string exporter)
    {
        if (baseType.Kind != HandleKind.TypeSpecification)
            return null;

        var shape = metadata.GetTypeSpecification((TypeSpecificationHandle)baseType).DecodeSignature(Shapes.Instance, null);
        if (shape.Arguments is not [var argument] || !IsCoreType(metadata, shape.Type, RegistrationBase))
            return null;

        if (argument.Type.IsNil || !argument.Arguments.IsEmpty)
            throw new NotReadable($"the registration in {exporter} registers a type that is not a contract's interface.");

        return Named(metadata, argument.Type, self);
    }

    // A type's full metadata name, nested types after a +, and the name of the assembly that defines it, as the
    // reference names it. A type the reference finds in a module of this assembly is this assembly's.
    private static (string FullName, string Assembly) Named(MetadataReader metadata, EntityHandle handle, string self)
    {
        if (handle.Kind == HandleKind.TypeDefinition)
            return (FullName(metadata, (TypeDefinitionHandle)handle), self);

        var names = new Stack<string>();
        for (var steps = 0; ; steps++)
        {
            // Each step goes to the type a reference is nested in: there are no more steps than references.
            if (steps > metadata.TypeReferences.Count)
                throw new NotReadable("a type reference is nested in itself.");

            var type = metadata.GetTypeReference((TypeReferenceHandle)handle);
            var scope = type.ResolutionScope;
            if (scope.Kind == HandleKind.TypeReference)
            {
                names.Push(metadata.GetString(type.Name));
                handle = scope;
                continue;
            }

            names.Push(Qualified(metadata.GetString(type.Namespace), metadata.GetString(type.Name)));
            var fullName = string.Join("+", names);
            return scope.Kind switch
            {
                HandleKind.AssemblyReference => (fullName, metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)scope).Name)),
                HandleKind.ModuleReference or HandleKind.ModuleDefinition => (fullName, self),
                _ => throw new NotReadable($"the reference to {fullName} does not say where the type is."),
            };
        }
    }

    private static string FullName(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var names = new Stack<string>();
        for (var steps = 0; ; steps++)
        {
            // Each step goes to the type a type is nested in: there are no more steps than types.
            if (steps > metadata.TypeDefinitions.Count)
                throw new NotReadable("a type is nested in itself.");

            var type = metadata.GetTypeDefinition(handle);
            var declaring = type.GetDeclaringType();
            if (declaring.IsNil)
            {
                names.Push(Qualified(metadata.GetString(type.Namespace), metadata.GetString(type.Name)));
                return string.Join("+", names);
            }

            names.Push(metadata.GetString(type.Name));
            handle = declaring;
        }
    }

    private static string Qualified(string space, string name) => space.Length == 0 ? name : space + "." + name;

    // The registration's Signature, a string property set by name; null when it is not set. The constructor's own
    // arguments, which the generated one has none of, are read past.
    private static string? SignatureOf(MetadataReader metadata, CustomAttribute attribute, string exporter)
    {
        var value = attribute.DecodeValue(AttributeTypes.Instance);
        string? signature = null;
        var set = false;
        foreach (var argument in value.NamedArguments)
        {
            if (argument.Kind != CustomAttributeNamedArgumentKind.Property || argument.Name != SignatureArgument)
                continue;
            if (set || argument.Type != AttributeTypes.String || argument.Value is not (string or null))
                throw new NotReadable($"the registration in {exporter} sets its signature more than once, or to what is not a string.");

            set = true;
            signature = (string?)argument.Value;
        }

        return signature;
    }

    private static AssemblyStamps Unreadable(string path, string reason) =>
        new(path, ImmutableArray<StampedContract>.Empty, ImmutableArray.Create(Error(NativeRules.UnreadableAssembly, $"The assembly cannot be read: {reason}", path)));

    private static NativeDiagnostic Error(string id, string message, string path) => new(id, NativeSeverity.Error, message, path);

    // Metadata that is not as a compiler writes it, and why.
    private sealed class NotReadable(string reason) : Exception(reason);

    // A type in a signature, as far as a registration's base is told apart: the type definition or reference, and the
    // type arguments of a generic instantiation. Every other type has no handle.
    private sealed record Shape(EntityHandle Type, ImmutableArray<Shape> Arguments);

    private sealed class Shapes : ISignatureTypeProvider<Shape, object?>
    {
        public static readonly Shapes Instance = new();

        private static readonly Shape Other = new(default, []);

        public Shape GetGenericInstantiation(Shape genericType, ImmutableArray<Shape> typeArguments) =>
            genericType with { Arguments = typeArguments };

        public Shape GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => new(handle, []);

        public Shape GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => new(handle, []);

        public Shape GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => Other;

        public Shape GetPrimitiveType(PrimitiveTypeCode typeCode) => Other;

        public Shape GetArrayType(Shape elementType, ArrayShape shape) => Other;

        public Shape GetSZArrayType(Shape elementType) => Other;

        public Shape GetByReferenceType(Shape elementType) => Other;

        public Shape GetPointerType(Shape elementType) => Other;

        public Shape GetPinnedType(Shape elementType) => Other;

        public Shape GetModifiedType(Shape modifier, Shape unmodifiedType, bool isRequired) => Other;

        public Shape GetFunctionPointerType(MethodSignature<Shape> signature) => Other;

        public Shape GetGenericMethodParameter(object? genericContext, int index) => Other;

        public Shape GetGenericTypeParameter(object? genericContext, int index) => Other;
    }

    // The types of an attribute's arguments, by name, as far as the reader compares them. An enum's underlying type
    // is in an assembly that is not read, so an argument of an enum type is metadata this does not read.
    private sealed class AttributeTypes : ICustomAttributeTypeProvider<string>
    {
        public static readonly AttributeTypes Instance = new();

        public const string String = "string";

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode == PrimitiveTypeCode.String ? String : typeCode.ToString();

        public string GetSystemType() => "System.Type";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => "";

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => "";

        public string GetTypeFromSerializedName(string name) => name;

        public PrimitiveTypeCode GetUnderlyingEnumType(string type) =>
            throw new NotReadable("an attribute the reader reads has an argument of an enum type.");

        public bool IsSystemType(string type) => type == "System.Type";
    }
}
