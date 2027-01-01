using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// The source file of one contract's model: a class named as the contract, whose members are the contract's streams,
/// as the runtime's stores, and its methods, over one <c>OahuConnection</c> of the port a host gives it. The class is
/// also the contract's screen provider, an <c>OahuScreenProvider</c> of the runtime, by its static members.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>state</term><description><c>readonly x: OahuState&lt;T&gt;</c>, from <c>subscribeState</c>: <c>x.value</c>
/// and <c>x.subscribe</c>, as React's <c>useSyncExternalStore</c> takes them.</description></item>
/// <item><term>editable</term><description><c>readonly x: OahuEditable&lt;T&gt;</c>, from <c>subscribeEditable</c> with its
/// edit's member number: a state with <c>x.set</c>, which proposes a value.</description></item>
/// <item><term>events</term><description><c>readonly x: OahuEvents&lt;T&gt;</c>, from <c>subscribeEvents</c>:
/// <c>x.listen</c>. An events stream of no value is an <c>OahuEvents&lt;undefined&gt;</c>, and reads no byte.</description></item>
/// <item><term>keyed list</term><description><c>readonly x: OahuKeyedList&lt;Row&gt;</c>, from <c>subscribeKeyedList</c>,
/// whose rows' key is their <c>key</c>.</description></item>
/// <item><term>method</term><description><c>readonly x = (): void</c> or <c>(value: T): void</c>, which runs the member
/// with <c>call</c> and returns without waiting for asynchronous work. A method that returns a <c>Task</c> has a second
/// function, <c>awaitX</c>, as <see cref="TypeScriptNames.Awaited"/> names it, of the same parameter and then an
/// optional abort signal, which runs the member with <c>callAwaited</c> and returns its promise.</description></item>
/// <item><term>model</term><description>the constructor, which only the class calls, opens every stream in the order
/// of their numbers through one connection, a private field, <c>#connection</c>. The static <c>open</c> makes the
/// model and returns it with what closes that connection, so a model has no member but the contract's, and a contract's
/// <c>Close</c> is the model's <c>close</c>.</description></item>
/// </list>
/// Each method is a property that holds an arrow function, and not a method of the class, so that it is passed on
/// without its model, as in <c>onClick={model.save}</c>. A stream that fails to open closes the connection, in the
/// runtime, so the constructor needs no cleanup of its own. The static members, <c>contract</c>, <c>contractHash</c>
/// and <c>open</c>, are in a scope of their own, which no member of the contract is in.
/// </remarks>
internal static class TypeScriptModel
{
    private const string Indent = "  ";

    /// <summary>The named types a contract's streams and methods refer to: those its model's file imports.</summary>
    internal static IEnumerable<string> Referenced(ContractModel model) =>
        model.Streams.Select(stream => stream.Type)
            .Concat(model.Members.Where(member => member.Value is not null).Select(member => member.Value!.Type))
            .SelectMany(TypeScriptValueTypes.Referenced);

    /// <summary>A contract hash as generated code carries it: 16 lower-case hexadecimal digits.</summary>
    internal static string HashText(ulong hash) => hash.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>The file's text.</summary>
    /// <param name="runtime">The runtime's module.</param>
    /// <param name="model">The contract.</param>
    internal static string Source(string runtime, ContractModel model)
    {
        var name = model.NativeName;
        var imports = new TypeScriptImports(runtime, name, Referenced(model).Append(name).ToHashSet(StringComparer.Ordinal));
        var codec = new TypeScriptCodec(imports);
        var connection = imports.Value("OahuConnection");
        var port = imports.Type("OahuPort");
        var body = new StringBuilder();

        TypeScriptText.Doc(body, "",
            $"The model of the contract {name}: its streams, as stores, and its methods, over the port of the view model's exporter. " +
            $"A host opens one with {name}.open, which gives the model and what closes it. The class is the contract's screen provider.");
        body.Append("export class ").Append(name).Append(" {\n");
        TypeScriptText.Doc(body, Indent, "The contract's native name, by which a host finds this class.");
        body.Append(Indent).Append("static readonly contract = \"").Append(name).Append("\";\n\n");
        TypeScriptText.Doc(body, Indent, "The contract hash this model was generated from, which a host compares with the exporter's before it opens a screen.");
        body.Append(Indent).Append("static readonly contractHash = \"").Append(HashText(model.Hash)).Append("\";\n\n");
        TypeScriptText.Doc(body, Indent,
            "Opens the model over a port: subscribes every stream, in the order of their numbers, and gives the model with what closes it.");
        body.Append(Indent).Append("static readonly open = (port: ").Append(port).Append("): ").Append(imports.Type("OahuScreen")).Append('<').Append(name).Append("> => {\n")
            .Append(Indent + Indent).Append("const model = new ").Append(name).Append("(port);\n")
            .Append(Indent + Indent).Append("return {\n")
            .Append(Indent + Indent + Indent).Append("model,\n")
            .Append(Indent + Indent + Indent).Append("close: () => {\n")
            .Append(Indent + Indent + Indent + Indent).Append("model.#connection.close();\n")
            .Append(Indent + Indent + Indent).Append("},\n")
            .Append(Indent + Indent).Append("};\n")
            .Append(Indent).Append("};\n\n")
            .Append(Indent).Append("readonly #connection: ").Append(connection).Append(";\n");

        foreach (var stream in model.Streams)
        {
            body.Append('\n');
            TypeScriptText.Doc(body, Indent, StreamDoc(stream));
            body.Append(Indent).Append("readonly ").Append(TypeScriptNames.Member(stream.Name)).Append(": ").Append(StoreType(imports, codec, stream)).Append(";\n");
        }

        body.Append('\n')
            .Append(Indent).Append("private constructor(port: ").Append(port).Append(") {\n")
            .Append(Indent + Indent).Append("this.#connection = new ").Append(connection).Append("(port);\n");
        foreach (var stream in model.Streams)
        {
            var member = "this." + TypeScriptNames.Member(stream.Name);
            var arguments = Subscribe(imports, codec, model, stream, out var function);
            body.Append(Indent + Indent).Append(member).Append(" = ").Append(function)
                .Append(TypeScriptText.Group($"{Indent}{Indent}{member} = {function}", "(", arguments, ",", ")", Indent + Indent, ";", spaced: false))
                .Append(";\n");
        }

        body.Append(Indent).Append("}\n");
        foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method))
            Method(body, imports, codec, method);
        body.Append("}\n");

        return TypeScriptText.Header(model).Append(imports.Lines("./")).Append('\n').Append(body).ToString();
    }

    private static string StreamDoc(StreamModel stream) => stream.Kind switch
    {
        StreamKind.State => $"The state {stream.Name}: value is what the view model last published, and subscribe tells of each change.",
        StreamKind.Editable =>
            $"The editable {stream.Name}: value is what the view model last settled on, subscribe tells of each change, and set proposes a value, " +
            "which the view model settles as it is or otherwise.",
        StreamKind.Events when stream.Type.Kind == ValueKind.Unit => $"The events {stream.Name}, which carry no value: listen hears each one.",
        StreamKind.Events => $"The events {stream.Name}: listen hears each one, with its value.",
        _ => $"The keyed list {stream.Name}: value is its rows, in order, and subscribe tells of each batch of changes.",
    };

    private static string StoreType(TypeScriptImports imports, TypeScriptCodec codec, StreamModel stream) => stream.Kind switch
    {
        StreamKind.State => $"{imports.Type("OahuState")}<{codec.Type(stream.Type)}>",
        StreamKind.Editable => $"{imports.Type("OahuEditable")}<{codec.Type(stream.Type)}>",
        StreamKind.Events => $"{imports.Type("OahuEvents")}<{codec.Type(stream.Type)}>",
        _ => $"{imports.Type("OahuKeyedList")}<{codec.Type(stream.Type)}>",
    };

    // The runtime's function that subscribes a stream, and its arguments.
    private static List<string> Subscribe(TypeScriptImports imports, TypeScriptCodec codec, ContractModel model, StreamModel stream, out string function)
    {
        var number = Number(stream.Number);
        switch (stream.Kind)
        {
            case StreamKind.State:
                function = imports.Value("subscribeState");
                return ["this.#connection", number, codec.ReadFunction(stream.Type)];
            case StreamKind.Editable:
                // The type is written out: what the read function gives for a list is an array that can change, and an
                // editable of that takes no read-only array in its set, which the property's type does.
                function = $"{imports.Value("subscribeEditable")}<{codec.Type(stream.Type)}>";
                var edit = model.Members.Single(member => member.Kind == MemberKind.Edit && member.EditedStream == stream.Number);
                return ["this.#connection", number, Number(edit.Number), codec.ReadFunction(stream.Type), codec.WriteFunction(stream.Type)];
            case StreamKind.Events:
                function = imports.Value("subscribeEvents");
                return ["this.#connection", number, codec.ReadFunction(stream.Type)];
            default:
                function = imports.Value("subscribeKeyedList");
                return ["this.#connection", number, "(row) => row.key", codec.ReadFunction(stream.Type)];
        }
    }

    // A method's function, and for a method that returns a Task a second one, awaitX, of the same parameter and a signal.
    private static void Method(StringBuilder body, TypeScriptImports imports, TypeScriptCodec codec, MemberModel method)
    {
        var name = TypeScriptNames.Member(method.Name);
        var number = Number(method.Number);
        var parameter = method.Value is { } value ? TypeScriptNames.Parameter(value.Name) : null;
        var declared = method.Value is null ? "" : $"{parameter}: {codec.Type(method.Value.Type)}";
        var write = method.Value is null ? null : codec.Write(method.Value.Type, "writer", parameter!);

        body.Append('\n');
        TypeScriptText.Doc(body, Indent, method.ReturnsTask
            ? $"Calls {method.Name} on the view model without waiting for its work to end."
            : $"Calls {method.Name} on the view model.");
        body.Append(Indent).Append("readonly ").Append(name).Append(" = (").Append(declared).Append("): void => {\n");
        if (write is null)
        {
            body.Append(Indent + Indent).Append("this.#connection.call(").Append(number).Append(");\n");
        }
        else
        {
            body.Append(Indent + Indent).Append("this.#connection.call(").Append(number).Append(", (writer) => {\n")
                .Append(Indent + Indent + Indent).Append(write).Append(";\n")
                .Append(Indent + Indent).Append("});\n");
        }

        body.Append(Indent).Append("};\n");
        if (!method.ReturnsTask)
            return;

        body.Append('\n');
        TypeScriptText.Doc(body, Indent,
            $"Calls {method.Name} on the view model and gives a promise that is fulfilled once this call's work has ended, whatever its " +
            "outcome, or the screen has closed. It says nothing of the outcome, which the model's streams carry. Aborting the signal " +
            "cancels the token of a method that takes one: the promise still waits for the work to end, and is then rejected with the signal's reason.");
        var promise = $"{imports.Global("Promise")}<void>";
        var signal = $"signal?: {imports.Type("OahuAbortSignal")}";
        body.Append(Indent).Append("readonly ").Append(TypeScriptNames.Awaited(method.Name)).Append(" = (")
            .Append(declared.Length == 0 ? signal : $"{declared}, {signal}").Append("): ").Append(promise).Append(" =>\n");
        if (write is null)
        {
            body.Append(Indent + Indent).Append("this.#connection.callAwaited(").Append(number).Append(", undefined, signal);\n");
        }
        else
        {
            body.Append(Indent + Indent).Append("this.#connection.callAwaited(\n")
                .Append(Indent + Indent + Indent).Append(number).Append(",\n")
                .Append(Indent + Indent + Indent).Append("(writer) => {\n")
                .Append(Indent + Indent + Indent + Indent).Append(write).Append(";\n")
                .Append(Indent + Indent + Indent).Append("},\n")
                .Append(Indent + Indent + Indent).Append("signal,\n")
                .Append(Indent + Indent).Append(");\n");
        }
    }

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);
}
