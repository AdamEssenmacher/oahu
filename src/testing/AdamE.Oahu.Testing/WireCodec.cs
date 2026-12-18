using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Wire;

namespace AdamE.Oahu.Testing;

/// <summary>
/// Writes and reads one kind of contract value in the wire format, as the generated codecs do, for the C# type the
/// contract declares it with. Built by reflection over the contract's types, guided by the signature's model.
/// </summary>
internal abstract class WireCodec
{
    /// <summary>Reads one value. The reader's own checks refuse malformed bytes.</summary>
    public abstract object? Read(ref OahuReader reader);

    /// <summary>Writes one value. A use that holds no null refuses one before this is called.</summary>
    public abstract void Write(OahuWriter writer, object? value);

    /// <summary>Reads a whole message: one value, and nothing after it.</summary>
    public object? ReadMessage(ReadOnlySpan<byte> message)
    {
        var reader = new OahuReader(message);
        var value = Read(ref reader);
        reader.EnsureEnd();
        return value;
    }

    /// <summary>Writes a whole message of one value, and returns a copy of its bytes.</summary>
    public byte[] WriteMessage(object? value) => new OahuWriter().WriteMessage(value, Write).ToArray();
}

/// <summary>
/// Builds the codecs of one contract's values. A record, union or enum has one codec, made once and shared by every
/// use, so a type that holds itself is built as it is reached.
/// </summary>
[RequiresDynamicCode("Builds codecs of generic types made at run time.")]
[RequiresUnreferencedCode("Reads the constructors and properties of a contract's types by reflection.")]
internal sealed class WireCodecs(ContractModel contract)
{
    // The values that are not a list or a named type: the one place a new kind is added, with its C# type, its read and
    // its write. A kind of the signature that is not here is refused by name when a screen is opened.
    private static readonly Dictionary<ValueKind, (Type Type, Func<WireCodec> Create)> Scalars = new()
    {
        [ValueKind.Bool] = Scalar(static (ref OahuReader reader) => reader.ReadBool(), static (writer, value) => writer.WriteBool(value)),
        [ValueKind.Int] = Scalar(static (ref OahuReader reader) => reader.ReadInt(), static (writer, value) => writer.WriteInt(value)),
        [ValueKind.Long] = Scalar(static (ref OahuReader reader) => reader.ReadLong(), static (writer, value) => writer.WriteLong(value)),
        [ValueKind.Double] = Scalar(static (ref OahuReader reader) => reader.ReadDouble(), static (writer, value) => writer.WriteDouble(value)),
        [ValueKind.String] = Scalar(static (ref OahuReader reader) => reader.ReadString(), static (writer, value) => writer.WriteString(value)),
        [ValueKind.Instant] = Scalar(static (ref OahuReader reader) => reader.ReadInstant(), static (writer, value) => writer.WriteInstant(value)),
        [ValueKind.Duration] = Scalar(static (ref OahuReader reader) => reader.ReadDuration(), static (writer, value) => writer.WriteDuration(value)),
        [ValueKind.Day] = Scalar(static (ref OahuReader reader) => reader.ReadDay(), static (writer, value) => writer.WriteDay(value)),
        [ValueKind.Time] = Scalar(static (ref OahuReader reader) => reader.ReadTime(), static (writer, value) => writer.WriteTime(value)),
        [ValueKind.Color] = Scalar(static (ref OahuReader reader) => reader.ReadColor(), static (writer, value) => writer.WriteColor(value)),
        [ValueKind.Bytes] = Scalar(static (ref OahuReader reader) => reader.ReadBytes(), static (writer, value) => writer.WriteBytes(value)),
        [ValueKind.Unit] = Scalar(static (ref OahuReader _) => OahuUnit.Value, static (_, _) => { }),
    };

    private readonly Dictionary<string, NamedTypeModel> _types =
        contract.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);

    private readonly Dictionary<Type, WireCodec> _named = [];

    /// <summary>
    /// The codec of a value of <paramref name="type"/>, as the signature gives it. <paramref name="position"/> says
    /// where the value is, for the refusal of a null where the signature has none.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The signature has a kind of value this package does not support, which the message names, or the contract's C#
    /// type is not what the signature says.
    /// </exception>
    public WireCodec For(ValueTypeModel value, Type type, string position)
    {
        if (value.IsNullable)
        {
            var present = Nullable.GetUnderlyingType(type) ?? type;
            return new NullableCodec(For(value with { IsNullable = false }, present, position));
        }

        var codec = value.Kind switch
        {
            ValueKind.List => List(value, type, position),
            ValueKind.Named => Named(value.Name!, type),
            _ => Scalar(value.Kind, type),
        };
        return type.IsValueType ? codec : new NotNullCodec(codec, position);
    }

    /// <summary>The codec of a keyed list's batches of rows of <paramref name="row"/>.</summary>
    public WireCodec Batch(ValueTypeModel value, Type row) =>
        (WireCodec)Activator.CreateInstance(typeof(BatchCodec<>).MakeGenericType(row), Named(value.Name!, row))!;

    private static WireCodec Scalar(ValueKind kind, Type type)
    {
        if (!Scalars.TryGetValue(kind, out var scalar))
        {
            throw new InvalidOperationException(
                $"The contract has a value of kind '{ContractSignature.Word(kind) ?? kind.ToString()}', which this " +
                "version of the testing package does not support. Use the testing package of the version of Oahu that " +
                "built the contract.");
        }

        Expect(type == scalar.Type, type, ContractSignature.Word(kind)!);
        return scalar.Create();
    }

    private WireCodec List(ValueTypeModel value, Type type, string position)
    {
        Expect(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(OahuList<>), type, "list");
        var item = type.GetGenericArguments()[0];
        var itemCodec = For(value.Item!, item, "An item of " + position);
        return (WireCodec)Activator.CreateInstance(typeof(ListCodec<>).MakeGenericType(item), itemCodec)!;
    }

    private WireCodec Named(string name, Type type)
    {
        if (_named.TryGetValue(type, out var known))
            return known;

        var named = _types[name];
        Expect(type.Name == named.Name, type, named.Name);
        switch (named.Kind)
        {
            case NamedKind.Enum:
                {
                    Expect(type.IsEnum, type, "enum " + name);
                    var codec = (WireCodec)Activator.CreateInstance(typeof(EnumCodec<>).MakeGenericType(type), name,
                        named.Members.Select(member => Enum.Parse(type, member)).ToArray())!;
                    _named.Add(type, codec);
                    return codec;
                }

            case NamedKind.Record:
                {
                    var codec = new RecordCodec();
                    _named.Add(type, codec);
                    codec.Fields = Fields(type, named.Name, named.Fields);
                    return codec;
                }

            default:
                {
                    Expect(type.IsAbstract, type, "union " + name);
                    var codec = new UnionCodec(name);
                    _named.Add(type, codec);
                    var cases = new Fields[named.Cases.Length];
                    for (var i = 0; i < cases.Length; i++)
                    {
                        var @case = named.Cases[i];
                        var caseType = type.GetNestedType(@case.Name, BindingFlags.Public | BindingFlags.NonPublic);
                        Expect(caseType is not null && caseType.IsAssignableTo(type), type, $"union {name} with a case {@case.Name}");
                        cases[i] = Fields(caseType, name + "." + @case.Name, @case.Fields);
                    }

                    codec.Cases = cases;
                    return codec;
                }
        }
    }

    // A record's or a case's fields: the parameters of the constructor that takes them all, in order, each of its
    // property's type, read back through the properties of their names.
    private Fields Fields(Type type, string name, EquatableArray<FieldModel> fields)
    {
        const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var names = fields.Select(field => field.Name).ToArray();
        var constructor = type.GetConstructors(Instance).FirstOrDefault(constructor =>
            constructor.GetParameters().Select(parameter => (parameter.Name, Type: (Type?)parameter.ParameterType))
                .SequenceEqual(names.Select(field => ((string?)field, type.GetProperty(field, Instance)?.PropertyType))));
        Expect(constructor is not null || (names.Length == 0 && type.IsValueType), type,
            $"record {name} whose constructor takes ({string.Join(", ", names)})");

        var parameters = constructor?.GetParameters() ?? [];
        var codecs = new (PropertyInfo Property, WireCodec Codec)[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var property = type.GetProperty(names[i], Instance);
            Expect(property?.GetMethod is not null, type, $"record {name} with a property {names[i]}");
            codecs[i] = (property, For(fields[i].Type, parameters[i].ParameterType, name + "." + names[i]));
        }

        return new Fields(type, constructor, codecs);
    }

    private static void Expect([DoesNotReturnIf(false)] bool holds, Type type, string what)
    {
        if (!holds)
        {
            throw new InvalidOperationException(
                $"The contract's type '{type}' is not the {what} its signature gives. Build the contract's assembly " +
                "with the same version of Oahu as the testing package.");
        }
    }

    private static (Type, Func<WireCodec>) Scalar<T>(OahuReadFunc<T> read, Action<OahuWriter, T> write) =>
        (typeof(T), () => new ScalarCodec<T>(read, write));

    private sealed class ScalarCodec<T>(OahuReadFunc<T> read, Action<OahuWriter, T> write) : WireCodec
    {
        public override object? Read(ref OahuReader reader) => read(ref reader);

        public override void Write(OahuWriter writer, object? value) => write(writer, (T)value!);
    }

    // A use that holds no null refuses one as the generated codecs do, with where it is.
    private sealed class NotNullCodec(WireCodec present, string position) : WireCodec
    {
        public override object? Read(ref OahuReader reader) => present.Read(ref reader);

        public override void Write(OahuWriter writer, object? value) =>
            present.Write(writer, OahuWriter.NotNull(value, position));
    }

    private sealed class NullableCodec(WireCodec present) : WireCodec
    {
        public override object? Read(ref OahuReader reader) => reader.ReadPresence() ? present.Read(ref reader) : null;

        public override void Write(OahuWriter writer, object? value)
        {
            writer.WritePresence(value is not null);
            if (value is not null)
                present.Write(writer, value);
        }
    }

    private sealed class ListCodec<T>(WireCodec item) : WireCodec
    {
        public override object? Read(ref OahuReader reader) => reader.ReadList((ref OahuReader each) => (T)item.Read(ref each)!);

        public override void Write(OahuWriter writer, object? value) =>
            writer.WriteList((OahuList<T>)value!, (each, element) => item.Write(each, element));
    }

    private sealed class EnumCodec<T>(string name, object[] members) : WireCodec
        where T : struct, Enum
    {
        public override object? Read(ref OahuReader reader) => members[reader.ReadIndex(members.Length)];

        public override void Write(OahuWriter writer, object? value)
        {
            var index = Array.IndexOf(members, value);
            if (index < 0)
                OahuWriter.ThrowUndeclaredEnumValue(name, (T)value!);
            writer.WriteIndex(index, members.Length);
        }
    }

    private sealed class RecordCodec : WireCodec
    {
        public Fields Fields { get; set; } = null!;

        public override object? Read(ref OahuReader reader)
        {
            reader.EnterNested();
            var value = Fields.Read(ref reader);
            reader.ExitNested();
            return value;
        }

        public override void Write(OahuWriter writer, object? value)
        {
            writer.EnterNested();
            Fields.Write(writer, value!);
            writer.ExitNested();
        }
    }

    // A union and its case are one level of nesting.
    private sealed class UnionCodec(string name) : WireCodec
    {
        public Fields[] Cases { get; set; } = [];

        public override object? Read(ref OahuReader reader)
        {
            reader.EnterNested();
            var value = Cases[reader.ReadIndex(Cases.Length)].Read(ref reader);
            reader.ExitNested();
            return value;
        }

        public override void Write(OahuWriter writer, object? value)
        {
            writer.EnterNested();
            var index = Array.FindIndex(Cases, @case => @case.Type.IsInstanceOfType(value));
            if (index < 0)
                OahuWriter.ThrowNotACase(name, value!.GetType());
            writer.WriteIndex(index, Cases.Length);
            Cases[index].Write(writer, value!);
            writer.ExitNested();
        }
    }

    private sealed class BatchCodec<T>(WireCodec row) : WireCodec
        where T : IOahuKeyed
    {
        public override object? Read(ref OahuReader reader) => reader.ReadBatch((ref OahuReader each) => (T)row.Read(ref each)!);

        // The native side never writes a batch.
        public override void Write(OahuWriter writer, object? value) => throw new NotSupportedException();
    }
}

/// <summary>A record's or a union case's fields, and the constructor that takes them, if it has one.</summary>
[RequiresUnreferencedCode("Calls a constructor and reads properties found by reflection.")]
internal sealed class Fields(Type type, ConstructorInfo? constructor, (PropertyInfo Property, WireCodec Codec)[] fields)
{
    public Type Type => type;

    public object Read(ref OahuReader reader)
    {
        var values = new object?[fields.Length];
        for (var i = 0; i < fields.Length; i++)
            values[i] = fields[i].Codec.Read(ref reader);

        return constructor is null
            ? Activator.CreateInstance(type)!
            : constructor.Invoke(BindingFlags.DoNotWrapExceptions, null, values, CultureInfo.InvariantCulture);
    }

    public void Write(OahuWriter writer, object value)
    {
        foreach (var (property, codec) in fields)
            codec.Write(writer, property.GetValue(value));
    }
}
