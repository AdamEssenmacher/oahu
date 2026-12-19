using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Testing;

/// <summary>
/// What a test screen needs of a contract, read once and kept: its registration and signature, a codec for each stream
/// and each member's argument, and which of the interface's methods is which stream or member. Everything is found
/// from the signature's streams and members, by their names, and not from the interface's own declarations.
/// </summary>
[RequiresDynamicCode("Builds codecs and client types of generic types made at run time.")]
[RequiresUnreferencedCode("Reads a contract's registration, members and types by reflection.")]
internal sealed class ScreenContract
{
    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static readonly ConcurrentDictionary<Type, ScreenContract> s_contracts = new();

    private ScreenContract(RegisteredContract registered, StreamBinding[] streams, MemberBinding[] members,
        Dictionary<MethodInfo, Binding> calls)
    {
        Registered = registered;
        Streams = streams;
        Members = members;
        Calls = calls;
    }

    public RegisteredContract Registered { get; }

    public ContractModel Model => Registered.Model;

    /// <summary>The streams, by number.</summary>
    public StreamBinding[] Streams { get; }

    /// <summary>The members, by number.</summary>
    public MemberBinding[] Members { get; }

    /// <summary>What each of the interface's methods is: a stream's getter or a method.</summary>
    public Dictionary<MethodInfo, Binding> Calls { get; }

    /// <summary>The contract of <paramref name="contract"/>, read the first time it is asked for.</summary>
    /// <exception cref="InvalidOperationException">
    /// The contract has no registration or several, its signature cannot be read, it has a kind of value this package
    /// does not support, or its C# declarations are not what its signature says. The message names it and says why.
    /// </exception>
    public static ScreenContract For(Type contract) =>
        s_contracts.TryGetValue(contract, out var known) ? known : s_contracts.GetOrAdd(contract, Read(contract));

    private static ScreenContract Read(Type contract)
    {
        var registered = RegisteredContract.Read(contract);
        try
        {
            return Read(contract, registered);
        }
        catch (InvalidOperationException problem)
        {
            throw new InvalidOperationException(
                $"Contract '{contract}' cannot be opened as a test screen: {problem.Message}", problem);
        }
    }

    /// <summary>The interface's property of a stream its signature has: a get-only property of the stream's kind.</summary>
    /// <exception cref="InvalidOperationException">
    /// The interface has no such property. The message starts in lower case, to follow the contract's name.
    /// </exception>
    internal static PropertyInfo StreamProperty(Type contract, StreamModel stream)
    {
        var definition = stream.Kind switch
        {
            StreamKind.State => typeof(IOahuState<>),
            StreamKind.Editable => typeof(IOahuEditable<>),
            StreamKind.Events => typeof(IOahuEvents<>),
            _ => typeof(IOahuKeyedList<>),
        };
        var property = contract.GetProperty(stream.Name, Declared);
        if (property?.GetMethod is null || !property.PropertyType.IsGenericType ||
            property.PropertyType.GetGenericTypeDefinition() != definition)
        {
            throw new InvalidOperationException(
                $"its signature has the stream {stream.Name}, a {definition.Name[..^2]}, and the interface has no " +
                "such property.");
        }

        return property;
    }

    private static ScreenContract Read(Type contract, RegisteredContract registered)
    {
        var model = registered.Model;
        var codecs = new WireCodecs(model);
        var calls = new Dictionary<MethodInfo, Binding>();

        var streams = new StreamBinding[model.Streams.Length];
        foreach (var stream in model.Streams)
        {
            var property = StreamProperty(contract, stream);
            var client = stream.Kind switch
            {
                StreamKind.State => typeof(ClientState<>),
                StreamKind.Editable => typeof(ClientEditable<>),
                StreamKind.Events => typeof(ClientEvents<>),
                _ => typeof(ClientKeyedList<>),
            };
            var value = property.PropertyType.GetGenericArguments()[0];
            var codec = stream.Kind == StreamKind.KeyedList
                ? codecs.Batch(stream.Type, value)
                : codecs.For(stream.Type, value, $"Stream {stream.Name}'s value");
            var edit = model.Members.FirstOrDefault(member => member.EditedStream == stream.Number);
            streams[stream.Number] = new StreamBinding(stream, client.MakeGenericType(value), codec, edit?.Number);
            calls.Add(property.GetMethod!, new Binding(stream.Number, null));
        }

        var members = new MemberBinding[model.Members.Length];
        foreach (var member in model.Members)
        {
            if (member.Kind == MemberKind.Edit)
            {
                var edited = streams[member.EditedStream!.Value];
                members[member.Number] = new MemberBinding(member,
                    codecs.For(edited.Model.Type, edited.Client.GetGenericArguments()[0], $"Stream {member.Name}'s edit"),
                    false);
                continue;
            }

            var method = contract.GetMethod(member.Name, Declared);
            var parameters = method?.GetParameters() ?? [];
            var takesToken = parameters is [.., { ParameterType: var last }] && last == typeof(CancellationToken);
            var values = parameters.Length - (takesToken ? 1 : 0);
            if (method is null || values != (member.Value is null ? 0 : 1) ||
                method.ReturnType != (member.ReturnsTask ? typeof(Task) : typeof(void)))
            {
                throw new InvalidOperationException(
                    $"its signature has the method {member.Name}, and the interface has no such method.");
            }

            var argument = member.Value is { } parameter
                ? codecs.For(parameter.Type, parameters[0].ParameterType, $"Method {member.Name}'s argument")
                : null;
            members[member.Number] = new MemberBinding(member, argument, takesToken);
            calls.Add(method, new Binding(null, member.Number));
        }

        var unknown = contract.GetMethods(Declared).Where(method => !calls.ContainsKey(method)).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidOperationException(
                "its interface declares " + string.Join(", ", unknown.Select(method => method.Name)) +
                ", which its signature does not have.");
        }

        return new ScreenContract(registered, streams, members, calls);
    }
}

/// <summary>A stream: its model, the client type that holds what crossed, the codec of its messages, and its edit.</summary>
internal sealed record StreamBinding(StreamModel Model, Type Client, WireCodec Codec, int? EditMember);

/// <summary>A member: its model, the codec of its argument if it has one, and whether the method takes a token.</summary>
internal sealed record MemberBinding(MemberModel Model, WireCodec? Codec, bool TakesToken);

/// <summary>An interface method: the getter of a stream, or a method member.</summary>
internal sealed record Binding(int? Stream, int? Member);
