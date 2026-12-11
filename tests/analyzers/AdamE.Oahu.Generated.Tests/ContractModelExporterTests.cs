using System.CodeDom.Compiler;
using System.Globalization;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The contracts of the contract model's vectors, compiled together into an assembly of their own: the generator wrote
/// an exporter for each, and constructing it gives the base the vector's native name, which the base checks, and the
/// vector's hash. Its registration records the vector's signature, which the build reads from the compiled assembly.
/// </summary>
public sealed class ContractModelExporterTests
{
    private static readonly string Directory = Path.Combine(AppContext.BaseDirectory, "ContractModel");

    private const string VectorsName = "AdamE.Oahu.Generated.Vectors";

    // Loaded where a test asks for it: the test of the assembly's metadata reads its file instead.
    private static Assembly Vectors => Assembly.Load(new AssemblyName(VectorsName));

    /// <summary>The vectors' folders.</summary>
    public static TheoryData<string> Folders =>
        [.. System.IO.Directory.GetDirectories(Directory).Select(folder => Path.GetFileName(folder)!).Order(StringComparer.Ordinal)];

    [Fact]
    public void There_are_vectors()
    {
        Assert.True(Folders.Count >= 7);
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public void The_exporter_of_a_vector_s_contract_is_constructed_with_the_vector_s_name_and_hash(string vector)
    {
        // The signature's first line ends with the native name.
        var nativeName = File.ReadLines(Path.Combine(Directory, vector, "signature.txt")).First().Split(' ')[^1];
        var hash = ulong.Parse(File.ReadAllText(Path.Combine(Directory, vector, "hash.txt")).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var type = Assert.Single(
            Vectors.GetTypes(),
            candidate => candidate.Name == nativeName + "Exporter" && candidate.Namespace?.StartsWith("Vectors.", StringComparison.Ordinal) == true);
        var contract = Assert.Single(Assert.Single(type.GetConstructors()).GetParameters()).ParameterType;
        using var loop = new OahuTestLoop();

        var exporter = (OahuExporter)Activator.CreateInstance(type, StandInViewModel.Of(contract).ViewModel)!;

        Assert.Equal(nativeName, exporter.ContractName);
        Assert.Equal(hash, exporter.ContractHash);
        Assert.True(contract.IsInterface);
        Assert.Equal(contract.IsPublic, type.IsPublic);
        Assert.Equal(contract.Namespace, type.Namespace);
        Assert.NotNull(type.GetCustomAttribute<GeneratedCodeAttribute>());
    }

    // The native code generator reads the signature from the assembly's file, without loading it, as this test does.
    [Theory]
    [MemberData(nameof(Folders))]
    public void The_registration_of_a_vector_s_contract_records_the_vector_s_signature_in_the_assembly_s_metadata(string vector)
    {
        var (nativeName, signature) = Signature(vector);
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, VectorsName + ".dll"));
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();

        var recorded = metadata.GetCustomAttributes(EntityHandle.AssemblyDefinition)
            .Select(metadata.GetCustomAttribute)
            .Where(attribute => ContractOf(metadata, attribute) is { } contract && NativeName(metadata.GetString(contract.Name)) == nativeName)
            .Select(attribute => attribute.DecodeValue(TypeNames.Instance))
            .ToArray();

        var value = Assert.Single(recorded);
        Assert.Empty(value.FixedArguments);
        var argument = Assert.Single(value.NamedArguments);
        Assert.Equal((CustomAttributeNamedArgumentKind.Property, "Signature", "String"), (argument.Kind, argument.Name, argument.Type));
        Assert.Equal(signature, argument.Value);
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public void The_registration_of_a_vector_s_contract_has_the_vector_s_signature_once_loaded(string vector)
    {
        var (nativeName, signature) = Signature(vector);
        var registration = Assert.Single(
            Vectors.GetCustomAttributes(),
            attribute => attribute.GetType().DeclaringType?.Name == nativeName + "Exporter");
        var contract = registration.GetType().BaseType!.GetGenericArguments()[0];
        Assert.Equal(typeof(OahuExporterRegistrationAttribute<>).MakeGenericType(contract), registration.GetType().BaseType);

        Assert.Equal(signature, registration.GetType().GetProperty(nameof(OahuExporterRegistrationAttribute<object>.Signature))!.GetValue(registration));
    }

    private static (string NativeName, string Signature) Signature(string vector)
    {
        var signature = File.ReadAllText(Path.Combine(Directory, vector, "signature.txt")).TrimEnd('\n');
        return (signature.Split('\n')[0].Split(' ')[^1], signature);
    }

    private const string RegistrationBase = "AdamE.Oahu.Hosting.OahuExporterRegistrationAttribute`1";

    // The contract a registration registers an exporter for: the attribute's class derives from
    // OahuExporterRegistrationAttribute`1 of the contract. The generated class is declared in the contract's assembly,
    // so its constructor is a definition there; a registration of a class from another assembly is not one this finds.
    private static TypeDefinition? ContractOf(MetadataReader metadata, CustomAttribute attribute)
    {
        if (attribute.Constructor.Kind != HandleKind.MethodDefinition)
            return null;

        var constructor = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
        var registration = metadata.GetTypeDefinition(constructor.GetDeclaringType());
        if (registration.BaseType.Kind != HandleKind.TypeSpecification)
            return null;

        var baseType = metadata.GetTypeSpecification((TypeSpecificationHandle)registration.BaseType).DecodeSignature(SignatureTypes.Instance, null);
        return baseType is { Name: RegistrationBase, Arguments: [{ Definition.IsNil: false } contract] }
            ? metadata.GetTypeDefinition(contract.Definition)
            : null;
    }

    // A contract's native name: its interface's name without a leading I that an upper-case letter follows.
    private static string NativeName(string contract) =>
        contract.Length > 1 && contract[0] == 'I' && char.IsAsciiLetterUpper(contract[1]) ? contract[1..] : contract;

    // A type in a signature: its full name, the definition when it is one of the assembly's own types, and its type
    // arguments when it is a generic instantiation. Nothing else of a signature is told apart.
    private sealed record SignatureType(string Name, TypeDefinitionHandle Definition = default, SignatureType[]? Arguments = null);

    private sealed class SignatureTypes : ISignatureTypeProvider<SignatureType, object?>
    {
        public static readonly SignatureTypes Instance = new();

        private static readonly SignatureType Other = new("");

        public SignatureType GetGenericInstantiation(SignatureType genericType, ImmutableArray<SignatureType> typeArguments) =>
            genericType with { Arguments = [.. typeArguments] };

        public SignatureType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeDefinition(handle);
            return new(FullName(reader.GetString(type.Namespace), reader.GetString(type.Name)), handle);
        }

        public SignatureType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeReference(handle);
            return new(FullName(reader.GetString(type.Namespace), reader.GetString(type.Name)));
        }

        public SignatureType GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public SignatureType GetPrimitiveType(PrimitiveTypeCode typeCode) => Other;

        public SignatureType GetArrayType(SignatureType elementType, ArrayShape shape) => Other;

        public SignatureType GetSZArrayType(SignatureType elementType) => Other;

        public SignatureType GetByReferenceType(SignatureType elementType) => Other;

        public SignatureType GetPointerType(SignatureType elementType) => Other;

        public SignatureType GetPinnedType(SignatureType elementType) => Other;

        public SignatureType GetModifiedType(SignatureType modifier, SignatureType unmodifiedType, bool isRequired) => unmodifiedType;

        public SignatureType GetFunctionPointerType(MethodSignature<SignatureType> signature) => Other;

        public SignatureType GetGenericMethodParameter(object? genericContext, int index) => Other;

        public SignatureType GetGenericTypeParameter(object? genericContext, int index) => Other;

        private static string FullName(string space, string name) => space.Length == 0 ? name : space + "." + name;
    }

    private sealed class TypeNames : ICustomAttributeTypeProvider<string>
    {
        public static readonly TypeNames Instance = new();

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetSystemType() => "Type";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeDefinition(handle).Name);

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeReference(handle).Name);

        public string GetTypeFromSerializedName(string name) => name;

        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => throw new NotSupportedException(type);

        public bool IsSystemType(string type) => type == "Type";
    }
}
