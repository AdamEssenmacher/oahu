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
/// What an assembly registers: its absolute path; its module version ID, the GUID the compiler gives each build of a
/// module, which tells two copies of one build apart from two builds, or null when the assembly cannot be read; the
/// contracts read from it, in ordinal order of their full names and then of their assemblies' names; and the
/// diagnostics: those of attributes that cannot be read, in the order of the assembly's attributes, then those of the
/// contracts, contract by contract in their order.
/// </summary>
/// <param name="Path">The assembly's absolute path.</param>
/// <param name="Mvid">Its module version ID, or null when it cannot be read.</param>
/// <param name="Contracts">The contracts read from it.</param>
/// <param name="Diagnostics">The diagnostics of reading it.</param>
/// <param name="Refused">
/// Each contract the assembly registers and that is not read, by its full name and its assembly's name, in the order
/// of <paramref name="Contracts"/>: one registered twice, or whose signature is missing, of another version or refused.
/// </param>
/// <param name="Unnamed">
/// Whether something the assembly may register cannot be read as far as its contract's name: the whole assembly, or an
/// assembly attribute.
/// </param>
internal sealed record AssemblyStamps(
    string Path, Guid? Mvid, EquatableArray<StampedContract> Contracts, EquatableArray<NativeDiagnostic> Diagnostics,
    EquatableArray<(string FullName, string Assembly)> Refused = default, bool Unnamed = false);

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
    /// Reads what the assembly at the path registers. It never throws for what the path or the file holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The whole assembly is <see cref="NativeRules.UnreadableAssembly"/>, with no contracts, when the path is not
    /// one, the file cannot be opened, or what every attribute is read through cannot be read: the PE headers, the
    /// metadata and its tables, the assembly's own row, its module's row with the module version ID, and the list
    /// of its attributes. Its diagnostic names the absolute path, or the path as given when it has none.
    /// </para>
    /// <para>
    /// Anything else that cannot be read is one assembly attribute's, and the others are read: the attribute's
    /// constructor, its class and the class that one is nested in, by name, base and marker, the registered type and
    /// the signature. That attribute is <see cref="NativeRules.UnreadableAssembly"/> on its own, naming its class
    /// where the class's name can be read, and registers nothing. So is a signature the reader refuses other than for
    /// its version.
    /// </para>
    /// </remarks>
    internal static AssemblyStamps Read(string path)
    {
        var full = path;
        FileStream file;
        try
        {
            full = System.IO.Path.GetFullPath(path);
            file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or
            UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Unreadable(full, exception.Message);
        }

        try
        {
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Unreadable(full, exception.Message);
        }
        finally
        {
            file.Dispose();
        }
    }

    private static AssemblyStamps Read(string path, MetadataReader metadata)
    {
        // The module table's one row, which every assembly has: its manifest module's.
        var mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        var self = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var registrations = new List<(string FullName, string Assembly, string Exporter, string? Signature)>();
        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();
        var refused = ImmutableArray.CreateBuilder<(string FullName, string Assembly)>();
        var unnamed = false;
        foreach (var handle in metadata.GetCustomAttributes(EntityHandle.AssemblyDefinition))
        {
            string? attributeClass = null;
            try
            {
                // The generated registration's constructor is its own, declared in this assembly.
                var attribute = metadata.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MethodDefinition)
                    continue;

                var type = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType();
                attributeClass = FullName(metadata, type);
                if (ExporterOf(metadata, type) is not { } exporter)
                    continue;
                if (ContractOf(metadata, metadata.GetTypeDefinition(type).BaseType, self) is not { } contract)
                    continue;

                registrations.Add((contract.FullName, contract.Assembly, exporter, SignatureOf(metadata, attribute)));
            }
            catch (Exception exception) when (exception is NotReadable or BadImageFormatException)
            {
                unnamed = true;
                diagnostics.Add(Error(
                    NativeRules.UnreadableAssembly,
                    attributeClass is null
                        ? $"An assembly attribute cannot be read, so it registers nothing: {exception.Message}"
                        : $"The assembly attribute of class {attributeClass} cannot be read, so it registers nothing: {exception.Message}",
                    path));
            }
        }

        var contracts = ImmutableArray.CreateBuilder<StampedContract>();
        if (registrations.Count == 0 && diagnostics.Count == 0)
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
                refused.Add((fullName, assembly));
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
                refused.Add((fullName, assembly));
                diagnostics.Add(Error(
                    NativeRules.NoSignature,
                    $"Contract {registered} has no signature: the assembly was built with a version of AdamE.Oahu that does " +
                    $"not record it. Rebuild the assembly with AdamE.Oahu {PackageVersion}, the version of this build tool.",
                    path));
                continue;
            }

            var (model, problem) = ContractSignature.Parse(signature);
            if (problem is not null)
                refused.Add((fullName, assembly));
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
                    $"The signature of contract {registered} cannot be read: it is refused at its line " +
                    $"{problem.Line.ToString(CultureInfo.InvariantCulture)}. {problem.Message}",
                    path));
            }
            else
            {
                contracts.Add(new(fullName, assembly, signature, model!));
            }
        }

        return new(path, mvid, contracts.ToImmutable(), diagnostics.ToImmutable(), refused.ToImmutable(), unnamed);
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
            if (IsNamed(metadata, attributeType, "System.CodeDom.Compiler", "GeneratedCodeAttribute") && ToolOf(metadata, attribute) == Tool)
                return true;
        }

        return false;
    }

    // The tool a GeneratedCodeAttribute names, as the analyzer reads it from the constructor's arguments: the first
    // argument when it is a string, declared as a string or an object; or, when the constructor has one argument and
    // that is an array, declared as one or as an object, its first item when that is a string. Null otherwise. Nothing
    // past that is read: no argument after the first, no item after the first, and no array inside one, which cannot
    // be the tool. There is no recursion, and nothing is allocated but the strings read.
    private static string? ToolOf(MetadataReader metadata, CustomAttribute attribute)
    {
        var (count, first) = Parameters(metadata, attribute.Constructor);
        if (count == 0)
            return null;

        var blob = Prolog(metadata, attribute);
        SerializationTypeCode items;
        switch (first)
        {
            case Parameter.String:
                return blob.ReadSerializedString();
            case Parameter.Object:
                var tag = (SerializationTypeCode)blob.ReadByte();
                if (tag == SerializationTypeCode.String)
                    return blob.ReadSerializedString();
                if (tag != SerializationTypeCode.SZArray)
                    return null;
                items = (SerializationTypeCode)blob.ReadByte();
                break;
            case Parameter.StringArray:
                items = SerializationTypeCode.String;
                break;
            case Parameter.ObjectArray:
                items = SerializationTypeCode.TaggedObject;
                break;
            default:
                return null;
        }

        // An array is read for its first item only when it is the constructor's one argument; an item that is an
        // object is read for its tag, and only a string is read further.
        if (count != 1 || blob.ReadUInt32() is 0 or uint.MaxValue)
            return null;
        if (items == SerializationTypeCode.TaggedObject)
            items = (SerializationTypeCode)blob.ReadByte();
        return items == SerializationTypeCode.String ? blob.ReadSerializedString() : null;
    }

    // A constructor's parameter count, and what its first parameter is, as far as ToolOf tells it apart. Only the
    // signature's header, its return type and its first parameter are read, each with its modifiers, and an array's
    // item type: no type inside another is read.
    private static (int Count, Parameter First) Parameters(MetadataReader metadata, EntityHandle constructor)
    {
        var blob = metadata.GetBlobReader(constructor.Kind == HandleKind.MethodDefinition
            ? metadata.GetMethodDefinition((MethodDefinitionHandle)constructor).Signature
            : metadata.GetMemberReference((MemberReferenceHandle)constructor).Signature);
        var header = blob.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method)
            throw new BadImageFormatException("An attribute's constructor has no method signature.");
        if (header.IsGeneric)
            blob.ReadCompressedInteger();

        var count = blob.ReadCompressedInteger();
        if (ReadType(ref blob) != SignatureTypeCode.Void || count == 0)
            return (count, Parameter.Other);

        return (count, ReadType(ref blob) switch
        {
            SignatureTypeCode.String => Parameter.String,
            SignatureTypeCode.Object => Parameter.Object,
            SignatureTypeCode.SZArray => ReadType(ref blob) switch
            {
                SignatureTypeCode.String => Parameter.StringArray,
                SignatureTypeCode.Object => Parameter.ObjectArray,
                _ => Parameter.Other,
            },
            _ => Parameter.Other,
        });
    }

    // A type's code in a signature, past its modifiers. Each modifier takes bytes of the blob, so the loop ends with
    // the blob at the latest.
    private static SignatureTypeCode ReadType(ref BlobReader blob)
    {
        while (true)
        {
            var code = blob.ReadSignatureTypeCode();
            if (code is not (SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier))
                return code;
            blob.ReadTypeHandle();
        }
    }

    // An attribute's value, past its prolog.
    private static BlobReader Prolog(MetadataReader metadata, CustomAttribute attribute)
    {
        var blob = metadata.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1)
            throw new BadImageFormatException("An attribute's value does not start with its prolog.");
        return blob;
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
    // full name and its assembly's name. Otherwise null. The base's signature is read for the generic type, the count
    // of its arguments and the first argument's code: a type that is not a named one is not read into.
    private static (string FullName, string Assembly)? ContractOf(MetadataReader metadata, EntityHandle baseType, string self)
    {
        if (baseType.Kind != HandleKind.TypeSpecification)
            return null;

        var blob = metadata.GetBlobReader(metadata.GetTypeSpecification((TypeSpecificationHandle)baseType).Signature);
        if (ReadType(ref blob) != SignatureTypeCode.GenericTypeInstance ||
            blob.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle ||
            !IsCoreType(metadata, blob.ReadTypeHandle(), RegistrationBase) ||
            blob.ReadCompressedInteger() != 1)
        {
            return null;
        }

        var argument = ReadType(ref blob) == SignatureTypeCode.TypeHandle ? blob.ReadTypeHandle() : default;
        if (argument.Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference))
            throw new NotReadable("it registers a type that is not a named type, as a contract's interface is.");

        return Named(metadata, argument, self);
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

    // The registration's Signature, a string property set by name; null when it is not set. The generated registration's
    // constructor takes nothing, so there is nothing before the named arguments: one that takes arguments is not read.
    // The other named arguments are read past, each a value or an array of values, a value being a number, a string,
    // a type's name or an object tagged with one of those; anything inside that, which no registration sets, is not
    // read. Each argument takes bytes of the blob, so the loops end with the blob at the latest.
    private static string? SignatureOf(MetadataReader metadata, CustomAttribute attribute)
    {
        if (Parameters(metadata, attribute.Constructor).Count != 0)
            throw new NotReadable("its constructor takes arguments, and the generated one takes none.");

        var blob = Prolog(metadata, attribute);
        string? signature = null;
        var set = false;
        for (int named = blob.ReadUInt16(); named > 0; named--)
        {
            var kind = (CustomAttributeNamedArgumentKind)blob.ReadByte();
            if (kind is not (CustomAttributeNamedArgumentKind.Field or CustomAttributeNamedArgumentKind.Property))
                throw new BadImageFormatException("An attribute's named argument is neither a field nor a property.");

            var type = (SerializationTypeCode)blob.ReadByte();
            var item = type == SerializationTypeCode.SZArray ? (SerializationTypeCode)blob.ReadByte() : SerializationTypeCode.Invalid;
            if (type == SerializationTypeCode.Enum || item == SerializationTypeCode.Enum)
                throw new NotReadable("it has an argument of an enum type, whose size is in an assembly that is not read.");

            var name = blob.ReadSerializedString();
            if (kind == CustomAttributeNamedArgumentKind.Property && name == SignatureArgument)
            {
                if (set || type != SerializationTypeCode.String)
                    throw new NotReadable("it sets its signature more than once, or to what is not a string.");

                set = true;
                signature = blob.ReadSerializedString();
            }
            else if (type == SerializationTypeCode.SZArray)
            {
                var count = blob.ReadUInt32();
                if (count != uint.MaxValue && count > blob.RemainingBytes)
                    throw new BadImageFormatException("An attribute's array is longer than its value.");
                for (var index = 0u; count != uint.MaxValue && index < count; index++)
                    SkipTagged(ref blob, item);
            }
            else
            {
                SkipTagged(ref blob, type);
            }
        }

        return signature;
    }

    // Reads past a value of the type, or, for an object, its tag and a value of the tag's type.
    private static void SkipTagged(ref BlobReader blob, SerializationTypeCode type)
    {
        if (type == SerializationTypeCode.TaggedObject)
            type = (SerializationTypeCode)blob.ReadByte();
        Skip(ref blob, type);
    }

    // Reads past a value that is a number, a string or a type's name, with the read of its width or by moving past its
    // length: nothing is allocated.
    private static void Skip(ref BlobReader blob, SerializationTypeCode type)
    {
        var size = type switch
        {
            SerializationTypeCode.Boolean or SerializationTypeCode.SByte or SerializationTypeCode.Byte => 1,
            SerializationTypeCode.Char or SerializationTypeCode.Int16 or SerializationTypeCode.UInt16 => 2,
            SerializationTypeCode.Int32 or SerializationTypeCode.UInt32 or SerializationTypeCode.Single => 4,
            SerializationTypeCode.Int64 or SerializationTypeCode.UInt64 or SerializationTypeCode.Double => 8,
            SerializationTypeCode.String or SerializationTypeCode.Type => 0,
            SerializationTypeCode.Enum => throw new NotReadable("it has an argument of an enum type, whose size is in an assembly that is not read."),
            _ => throw new NotReadable("it has an argument inside another, as no registration has."),
        };
        switch (size)
        {
            case 1:
                blob.ReadByte();
                break;
            case 2:
                blob.ReadUInt16();
                break;
            case 4:
                blob.ReadUInt32();
                break;
            case 8:
                blob.ReadUInt64();
                break;
            default:
                SkipString(ref blob);
                break;
        }
    }

    // Reads past a serialized string, null or not, without reading its text. Moving past the value's end is refused as
    // every read past it is.
    private static void SkipString(ref BlobReader blob)
    {
        if (blob.ReadByte() == 0xFF)
            return;

        blob.Offset--;
        var length = blob.ReadCompressedInteger();
        blob.Offset += length;
    }

    private static AssemblyStamps Unreadable(string path, string reason) =>
        new(path, null, ImmutableArray<StampedContract>.Empty, ImmutableArray.Create(Error(NativeRules.UnreadableAssembly, $"The assembly cannot be read: {reason}", path)), Unnamed: true);

    private static NativeDiagnostic Error(string id, string message, string path) => new(id, NativeSeverity.Error, message, path);

    // Metadata that is not as a compiler writes it, and why. Each is thrown while one assembly attribute is read.
    private sealed class NotReadable(string reason) : Exception(reason);

    // A constructor's first parameter, as far as ToolOf tells it apart.
    private enum Parameter
    {
        Other,
        String,
        Object,
        StringArray,
        ObjectArray,
    }
}
