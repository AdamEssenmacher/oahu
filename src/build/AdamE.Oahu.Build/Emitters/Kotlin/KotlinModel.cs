using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The source file of one contract's model: a <c>public class</c> named after the contract's native name, which a screen
/// constructs with the port of its exporter and reads and calls on the UI thread.
/// </summary>
/// <remarks>
/// Each member kind, the Kotlin it is, the runtime call that carries it, and the thread it is used on:
/// <list type="table">
/// <item><term>state</term><description><c>val x: T by _Value</c>, snapshot state; <c>openSubscription</c>, its replay
/// required; read on any thread, set by the connection on the UI thread.</description></item>
/// <item><term>editable</term><description><c>var x: T by _Editable</c>, snapshot state; <c>openSubscription</c> and
/// <c>bindEdit</c>; set on the UI thread, which proposes and stores nothing.</description></item>
/// <item><term>events</term><description><c>val x: Flow&lt;T&gt;</c>; <c>subscribeEvents</c>; collected on any
/// dispatcher.</description></item>
/// <item><term>keyed list</term><description><c>val x: List&lt;Row&gt; by _Rows</c>, snapshot state of an immutable
/// list; <c>subscribeKeyedList</c> and its batch callback; read on any thread.</description></item>
/// <item><term>method</term><description><c>fun x()</c> or <c>fun x(value: T)</c>, returning nothing; <c>call</c>;
/// on the UI thread, without waiting for asynchronous work to finish: a method's task, its failure and its
/// cancellation stay in C#. A method that returns a <c>Task</c> has a second function of the same parameter,
/// <c>suspend fun awaitX</c>, as <see cref="AwaitedName"/> names it, which runs the member with <c>callAwaited</c> and
/// returns when the call's work has ended or the screen has closed, with no value; on the UI thread.</description></item>
/// <item><term>model</term><description>the constructor, of the port, opens every stream in stream order through one
/// <c>OahuConnection</c>; <c>_close()</c> closes it; both on the UI thread.</description></item>
/// </list>
/// A stream that replays nothing at subscribe is a fault: the open closes the connection and throws, so the model needs
/// no cleanup of its own. The model's own names start with an underscore, as KotlinEmitter's scopes say.
/// </remarks>
internal static class KotlinModel
{
    private const string Indent = "    ";

    // What an editable's KDoc says of an edit made while another message is being applied.
    private const string NestedEdit =
        "An edit made while another message is being applied, such as from code that runs when a value changes, settles " +
        "before the edit call returns, but the settled value is applied after the current apply, like any message that " +
        "arrives then: until that apply finishes, the editable still gives the old settled value.";

    /// <summary>The file's text.</summary>
    /// <param name="package">The package the run generates into.</param>
    /// <param name="generated">Every name the run generates in the package.</param>
    /// <param name="model">The contract.</param>
    internal static string Source(string package, IReadOnlySet<string> generated, ContractModel model)
    {
        // The model's nested classes hide a type of the package of their names in the whole class: the file imports one
        // under an alias, as a union's file does a type named as one of its cases.
        var imports = new KotlinImports(package, generated, NestedTypes);
        var codec = new KotlinValueTypes.Codec(imports, model.NativeName, reader: "_reader", writer: "_writer", item: "_item", helpers: "_");
        var body = new StringBuilder();
        var name = KotlinNames.Escaped(model.NativeName);
        var connection = imports.External(KotlinSymbol.OahuConnection);

        Doc(
            body,
            "",
            $"The model of the contract {model.NativeName}. Construct it on the UI thread with the port of its exporter, call it " +
            "there, and close it with _close(). Its states, editables and keyed lists are Compose snapshot state.");
        body
            .Append("public class ").Append(name).Append("(port: ").Append(imports.External(KotlinSymbol.OahuPort)).Append(") {\n")
            .Append(Indent).Append("private val _connection: ").Append(connection).Append(" = ").Append(connection).Append("(port)\n");

        foreach (var stream in model.Streams)
        {
            body.Append('\n');
            Stream(body, imports, codec, model, stream);
        }

        foreach (var member in model.Members.Where(member => member.Kind == MemberKind.Method))
        {
            body.Append('\n');
            Method(body, codec, member);
        }

        body.Append('\n')
            .Append(Indent).Append("/** Closes the model: every stream ends, and no call reaches the port after it. On the UI thread. */\n")
            .Append(Indent).Append("public fun _close() {\n")
            .Append(Indent + Indent).Append("_connection.close()\n")
            .Append(Indent).Append("}\n");
        // The preview's codec calls are written first, as they decide which helpers the companion object declares.
        var preview = new StringBuilder();
        Preview(preview, imports, codec, model);
        var previewPort = imports.External(KotlinSymbol.OahuPreviewPort);
        body.Append('\n')
            .Append(Indent).Append("public companion object {\n");
        Doc(
            body,
            Indent + Indent,
            "A model over a new OahuPreviewPort, for a Compose @Preview or a JVM test, on the thread that calls it, which is its " +
            "UI thread. configure seeds each state, editable and keyed list, and may answer edits and methods and keep the " +
            "Preview to change values later. A state, an editable or a keyed list it leaves unseeded replays nothing, which " +
            "is a missing replay: the preview port records the fault and the model's construction throws IllegalStateException.");
        // Inside the class a nested class hides a model of its name, Preview or Companion, so the companion writes the
        // model as every reference to a package declaration is written there, through KotlinImports.Generated.
        var self = imports.Generated(model.NativeName);
        body.Append(Indent + Indent).Append("public fun preview(configure: Preview.() -> ").Append(imports.External(KotlinSymbol.Unit)).Append("): ").Append(self).Append(" {\n")
            .Append(Indent + Indent + Indent).Append("val _port = ").Append(previewPort).Append("()\n")
            .Append(Indent + Indent + Indent).Append("Preview(_port).configure()\n")
            .Append(Indent + Indent + Indent).Append("return ").Append(self).Append("(_port)\n")
            .Append(Indent + Indent).Append("}\n");
        codec.Helpers(body, Indent + Indent);
        body.Append(Indent).Append("}\n")
            .Append(preview);
        Holders(body, imports, model);
        body.Append("}\n");

        var text = new StringBuilder()
            .Append("// Generated by Oahu from a contract's signature. Do not edit.\n");
        foreach (var line in model.Signature.Split('\n').Where(line => line.Length > 0 && !line.StartsWith("type ", StringComparison.Ordinal)))
            text.Append("// ").Append(line).Append('\n');
        var optIn = imports.External(KotlinSymbol.OptIn);
        var generatedApi = imports.External(KotlinSymbol.OahuGeneratedApi);
        text.Append("@file:").Append(optIn).Append('(').Append(generatedApi).Append("::class)\n")
            .Append('\n')
            .Append("package ").Append(package).Append('\n')
            .Append('\n');
        foreach (var line in imports.Lines())
            text.Append(line).Append('\n');
        return text.Append('\n').Append(body).ToString();
    }

    // The simple names the file writes, where, and what could hide them there. Kotlin looks a name up in the classes
    // around it, innermost first, then in the file's imports, then in its package. One rule: a declaration of the package
    // is written through KotlinImports.Generated, which imports it under an alias when a nested class of the model has
    // its name; anything else is imported by name or alias through KotlinImports.External.
    // - The model's own name, in the companion's preview: hidden by the nested class of its name when the model is named
    //   Preview or Companion, so written through Generated. The class header declares it and refers to nothing hidden.
    // - The package's types and codecs, in the model's and the preview's bodies: hidden by Preview and Companion, so
    //   through Generated; a codec's name ends in Codec, which no nested class's does.
    // - Runtime, Compose and kotlin names, everywhere: imported through External, aliased past every generated name.
    // - Preview, in the companion, means the nested class, as it must; Companion is never written.
    // - The holders _Value, _Editable and _Rows, and the helpers and locals that start with an underscore: a
    //   contract's names start with a letter, so nothing of the package or the model can hide them, and no model or
    //   type is named as one.
    // - T, the holders' type parameter, hides a package type T only in the holders' bodies, which write no package type.
    /// <summary>The model's nested classes: the companion object, whose class is <c>Companion</c>, and the preview.</summary>
    internal static readonly IReadOnlySet<string> NestedTypes = new HashSet<string>(StringComparer.Ordinal) { "Companion", "Preview" };

    /// <summary>
    /// The name a preview's function for a stream or a member has: <c>set</c> for a state, an editable and a keyed
    /// list, <c>update</c> for a keyed list too, <c>on</c> for an editable's edit and a method, <c>emit</c> for events,
    /// then the contract's name with its first letter in upper case.
    /// </summary>
    internal static IEnumerable<(string Name, string Origin)> PreviewNames(ContractModel model)
    {
        foreach (var stream in model.Streams)
        {
            yield return ((stream.Kind == StreamKind.Events ? "emit" : "set") + KotlinNames.Capitalized(stream.Name), stream.Name);
            if (stream.Kind == StreamKind.Editable)
                yield return ("on" + KotlinNames.Capitalized(stream.Name), stream.Name);
            if (stream.Kind == StreamKind.KeyedList)
                yield return ("update" + KotlinNames.Capitalized(stream.Name), stream.Name);
        }

        foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method))
            yield return ("on" + KotlinNames.Capitalized(method.Name), method.Name);
    }

    // The nested class a preview configures: a function for each stream and method, in stream order, then member order.
    private static void Preview(StringBuilder body, KotlinImports imports, KotlinValueTypes.Codec codec, ContractModel model)
    {
        const string Body = Indent + Indent;
        const string Inner = Indent + Indent + Indent;
        var unit = imports.External(KotlinSymbol.Unit);
        body.Append('\n');
        Doc(
            body,
            Indent,
            $"Plays the exporter of a preview-built {model.NativeName}: seeds and changes its values, raises its events, and " +
            "answers its edits and methods. Use it on the preview's UI thread. An edit or a method it does not answer is " +
            "ignored, so an editable keeps its value. An event raised before the model is built, as in configure, reaches " +
            "no one.");
        body.Append(Indent).Append("public class Preview internal constructor(private val _port: ").Append(imports.External(KotlinSymbol.OahuPreviewPort)).Append(") {\n");
        var first = true;
        foreach (var stream in model.Streams)
        {
            var type = KotlinValueTypes.Spell(imports, stream.Type);
            var number = Number(stream.Number);
            var capitalized = KotlinNames.Capitalized(stream.Name);
            if (!first)
                body.Append('\n');
            first = false;
            switch (stream.Kind)
            {
                case StreamKind.State or StreamKind.Editable:
                    Doc(body, Body, $"Seeds the {(stream.Kind == StreamKind.State ? "state" : "editable")} {stream.Name}, or publishes it once the model is built.");
                    body.Append(Body).Append("public fun set").Append(capitalized).Append("(value: ").Append(type).Append(") {\n")
                        .Append(Inner).Append("_port.setState(").Append(number).Append(") { _writer -> ").Append(codec.Write(stream.Type, "value")).Append(" }\n")
                        .Append(Body).Append("}\n");
                    if (stream.Kind == StreamKind.State)
                        break;
                    var edit = model.Members.Single(each => each.Kind == MemberKind.Edit && each.EditedStream == stream.Number);
                    body.Append('\n');
                    Doc(body, Body, $"Answers each edit of {stream.Name}: what settle returns for the proposed value is published as the settled value; return the current value to refuse it.");
                    body.Append(Body).Append("public fun on").Append(capitalized).Append("(settle: (").Append(type).Append(") -> ").Append(type).Append(") {\n")
                        .Append(Inner).Append("_port.onEdit(").Append(Number(edit.Number)).Append(", ").Append(number)
                        .Append(", { _reader -> ").Append(codec.Read(stream.Type)).Append(" }, { _writer, _value -> ").Append(codec.Write(stream.Type, "_value")).Append(" }, settle)\n")
                        .Append(Body).Append("}\n");
                    break;
                case StreamKind.Events:
                    Doc(body, Body, $"Raises an event of {stream.Name}, for the model's collectors; before the model is built it reaches no one.");
                    if (stream.Type.Kind == ValueKind.Unit)
                    {
                        body.Append(Body).Append("public fun emit").Append(capitalized).Append("() {\n")
                            .Append(Inner).Append("_port.publish(").Append(number).Append(") { }\n");
                    }
                    else
                    {
                        body.Append(Body).Append("public fun emit").Append(capitalized).Append("(value: ").Append(type).Append(") {\n")
                            .Append(Inner).Append("_port.publish(").Append(number).Append(") { _writer -> ").Append(codec.Write(stream.Type, "value")).Append(" }\n");
                    }

                    body.Append(Body).Append("}\n");
                    break;
                case StreamKind.KeyedList:
                    Doc(body, Body, $"Seeds the keyed list {stream.Name} with these rows, or replaces its rows with them, as one batch, once the model is built.");
                    body.Append(Body).Append("public fun set").Append(capitalized).Append("(rows: ").Append(imports.External(KotlinSymbol.List)).Append('<').Append(type).Append(">) {\n")
                        .Append(Inner).Append("_port.setList(").Append(number).Append(", rows, { _row -> _row.key }, { _reader -> ").Append(codec.Read(stream.Type))
                        .Append(" }) { _writer, _row -> ").Append(codec.Write(stream.Type, "_row")).Append(" }\n")
                        .Append(Body).Append("}\n\n");
                    Doc(
                        body,
                        Body,
                        $"Changes the keyed list {stream.Name} by one batch of operations, checked against its rows as a device " +
                        $"checks a batch: one that breaks a rule throws and leaves the rows unchanged. Seed the rows with set{capitalized} " +
                        "first. Once the model is built and collects the list, the batch is delivered to it.");
                    body.Append(Body).Append("public fun update").Append(capitalized).Append("(operations: ").Append(imports.External(KotlinSymbol.List))
                        .Append('<').Append(imports.External(KotlinSymbol.ListOp)).Append('<').Append(type).Append(">>) {\n")
                        .Append(Inner).Append("_port.updateList(").Append(number).Append(", operations)\n")
                        .Append(Body).Append("}\n");
                    break;
                default:
                    throw new InvalidOperationException($"The stream {stream.Name} is of no kind the Kotlin emitter knows.");
            }
        }

        foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method))
        {
            if (!first)
                body.Append('\n');
            first = false;
            var answers = method.Value is null ? $"Answers each call of {method.Name} with handler." : $"Answers each call of {method.Name} with handler, given the call's value.";
            Doc(body, Body, method.ReturnsTask ? $"{answers} {AwaitedName(method.Name)} returns once the handler has run." : answers);
            body.Append(Body).Append("public fun on").Append(KotlinNames.Capitalized(method.Name));
            if (method.Value is not { } value)
            {
                body.Append("(handler: () -> ").Append(unit).Append(") {\n")
                    .Append(Inner).Append("_port.onMethod(").Append(Number(method.Number)).Append(") { { handler() } }\n");
            }
            else
            {
                var type = KotlinValueTypes.Spell(imports, value.Type);
                body.Append("(handler: (").Append(type).Append(") -> ").Append(unit).Append(") {\n")
                    .Append(Inner).Append("_port.onMethod(").Append(Number(method.Number)).Append(") { _reader ->\n")
                    .Append(Inner + Indent).Append("val _value = ").Append(codec.Read(value.Type)).Append('\n')
                    .Append(Inner + Indent).Append("val _action: () -> ").Append(unit).Append(" = { handler(_value) }\n")
                    .Append(Inner + Indent).Append("_action\n")
                    .Append(Inner).Append("}\n");
            }

            body.Append(Body).Append("}\n");
        }

        body.Append(Indent).Append("}\n");
    }

    private static void Stream(StringBuilder body, KotlinImports imports, KotlinValueTypes.Codec codec, ContractModel model, StreamModel stream)
    {
        var property = KotlinNames.Escaped(KotlinNames.Member(stream.Name));
        var type = KotlinValueTypes.Spell(imports, stream.Type);
        var number = Number(stream.Number);
        // Unit is only an events stream's whole type, and has no bytes: its read returns Unit, as an empty lambda does.
        var read = stream.Type.Kind == ValueKind.Unit ? "{ }" : "{ _reader -> " + codec.Read(stream.Type) + " }";
        switch (stream.Kind)
        {
            case StreamKind.State:
                body.Append(Indent).Append("/** The state ").Append(stream.Name).Append(": the value the exporter last published. */\n")
                    .Append(Indent).Append("public val ").Append(property).Append(": ").Append(type)
                    .Append(" by _Value<").Append(type).Append(">(_connection, ").Append(number).Append(") ").Append(read).Append('\n');
                break;
            case StreamKind.Editable:
                var member = model.Members.Single(each => each.Kind == MemberKind.Edit && each.EditedStream == stream.Number);
                Doc(
                    body,
                    Indent,
                    $"The editable {stream.Name}: the value the exporter last settled on. Setting it proposes the value through its " +
                    "edit and stores nothing: the view model settles it, and the editable gives what the exporter publishes.",
                    NestedEdit);
                body.Append(Indent).Append("public var ").Append(property).Append(": ").Append(type)
                    .Append(" by _Editable<").Append(type).Append(">(_connection, ").Append(number).Append(", ").Append(Number(member.Number)).Append(", ")
                    .Append(read).Append(") { _writer, _value -> ").Append(codec.Write(stream.Type, "_value")).Append(" }\n");
                break;
            case StreamKind.Events:
                Doc(
                    body,
                    Indent,
                    $"The events {stream.Name}. The first collector receives the newest 64 occurrences since the model subscribed, " +
                    "in order; each later collector starts with the next occurrence; and occurrences while no collector is " +
                    "collecting, once the first has started, are dropped.");
                body
                    .Append(Indent).Append("public val ").Append(property).Append(": ").Append(imports.External(KotlinSymbol.Flow)).Append('<').Append(type).Append('>')
                    .Append(" = _connection.").Append(imports.External(KotlinSymbol.SubscribeEvents)).Append('(').Append(number).Append(") ").Append(read).Append('\n');
                break;
            case StreamKind.KeyedList:
                body.Append(Indent).Append("/** The keyed list ").Append(stream.Name).Append(": its rows, which a batch replaces as one change. */\n")
                    .Append(Indent).Append("public val ").Append(property).Append(": ").Append(imports.External(KotlinSymbol.List)).Append('<').Append(type).Append('>')
                    .Append(" by _Rows<").Append(type).Append(">(_connection, ").Append(number).Append(", { _row -> _row.key }) ").Append(read).Append('\n');
                break;
            default:
                throw new InvalidOperationException($"The stream {stream.Name} is of no kind the Kotlin emitter knows.");
        }
    }

    /// <summary>
    /// The name of a <c>Task</c> method's suspend form: <c>await</c> and the contract's name with its first letter in
    /// upper case, as a preview's <c>on</c> is built, so <c>Save</c> is <c>awaitSave</c> and <c>URLLoad</c>
    /// <c>awaitURLLoad</c>. A prefix and an upper-case letter never spell a keyword.
    /// </summary>
    internal static string AwaitedName(string method) => "await" + KotlinNames.Capitalized(method);

    // A method's function, and for a method that returns a Task a second, suspend one of the same parameter, awaitX,
    // which awaits the call's completion. Both are one call of the connection, whose writer is a lambda: a lambda is
    // compiled to a method, and the suspend call is the function's last, so the compiler makes no class of either.
    private static void Method(StringBuilder body, KotlinValueTypes.Codec codec, MemberModel member)
    {
        var name = KotlinNames.Escaped(KotlinNames.Member(member.Name));
        body.Append(Indent).Append("/** Calls ").Append(member.Name).Append(" on the view model without waiting for asynchronous work to finish. */\n");
        Function(body, codec, member, $"public fun {name}", "call");
        if (!member.ReturnsTask)
            return;

        body.Append('\n');
        Doc(
            body,
            Indent,
            $"Calls {member.Name} on the view model and waits until this call's work has ended, whatever its outcome, or until " +
            "the screen closes. It returns no value and says nothing of the outcome, which the model's streams carry. On the UI " +
            "thread.",
            "Cancelling the coroutine does not end the wait: the cancel is sent if the call is still waiting then, a C# method " +
            "that takes a token sees it, and the call throws the coroutine's CancellationException once the work has ended or " +
            "the screen has closed.");
        Function(body, codec, member, $"public suspend fun {AwaitedName(member.Name)}", "callAwaited");
    }

    // A function of a method's member: its header, and the connection's call of the member with the writer of its value.
    private static void Function(StringBuilder body, KotlinValueTypes.Codec codec, MemberModel member, string header, string call)
    {
        body.Append(Indent).Append(header).Append('(');
        if (member.Value is not { } value)
        {
            body.Append(") {\n").Append(Indent + Indent).Append("_connection.").Append(call).Append('(').Append(Number(member.Number)).Append(")\n");
        }
        else
        {
            var parameter = KotlinNames.Escaped(KotlinNames.Member(value.Name));
            body.Append(parameter).Append(": ").Append(KotlinValueTypes.Spell(codec.Imports, value.Type)).Append(") {\n")
                .Append(Indent + Indent).Append("_connection.").Append(call).Append('(').Append(Number(member.Number)).Append(") { _writer -> ")
                .Append(codec.Write(value.Type, parameter)).Append(" }\n");
        }

        body.Append(Indent).Append("}\n");
    }

    // The private classes the properties delegate to, for the stream kinds the contract has.
    private static void Holders(StringBuilder body, KotlinImports imports, ContractModel model)
    {
        var kinds = model.Streams.Select(stream => stream.Kind).ToHashSet();
        var connection = imports.External(KotlinSymbol.OahuConnection);
        // Each symbol is imported where it is written, so a model with no holder imports none of theirs.
        string Reader() => imports.External(KotlinSymbol.OahuReader);
        string Any() => imports.External(KotlinSymbol.Any);
        string Property() => imports.External(KotlinSymbol.KProperty);
        string State() => imports.External(KotlinSymbol.MutableState);
        string StateOf() => imports.External(KotlinSymbol.MutableStateOf);
        string GetValue() => $"operator fun getValue(owner: {Any()}?, property: {Property()}<*>)";

        if (kinds.Contains(StreamKind.State) || kinds.Contains(StreamKind.Editable))
        {
            body.Append('\n')
                .Append(Indent).Append("// A state's settled value, in snapshot state from its replay on, which is required. The state is made when the\n")
                .Append(Indent).Append("// replay is accepted, so it holds the value even when the replay is applied after a message being applied now.\n")
                .Append(Indent).Append("private class _Value<T>(connection: ").Append(connection).Append(", stream: ").Append(imports.External(KotlinSymbol.Int))
                .Append(", read: (").Append(Reader()).Append(") -> T) {\n")
                .Append(Indent + Indent).Append("lateinit var state: ").Append(State()).Append("<T>\n\n")
                .Append(Indent + Indent).Append("init {\n")
                .Append(Indent + Indent + Indent).Append("val accept = { _value: T -> if (!::state.isInitialized) state = ").Append(StateOf()).Append("(_value); _value }\n")
                .Append(Indent + Indent + Indent).Append("connection.openSubscription(stream, read, accept, requiresReplay = true) { _value, _ -> state.value = _value }\n")
                .Append(Indent + Indent).Append("}\n\n")
                .Append(Indent + Indent).Append(GetValue()).Append(": T = state.value\n")
                .Append(Indent).Append("}\n");
        }

        if (kinds.Contains(StreamKind.Editable))
        {
            body.Append('\n')
                .Append(Indent).Append("// An editable: its settled value, and its edit, which proposes a value and stores nothing.\n")
                .Append(Indent).Append("private class _Editable<T>(\n")
                .Append(Indent + Indent).Append("connection: ").Append(connection).Append(",\n")
                .Append(Indent + Indent).Append("stream: ").Append(imports.External(KotlinSymbol.Int)).Append(",\n")
                .Append(Indent + Indent).Append("member: ").Append(imports.External(KotlinSymbol.Int)).Append(",\n")
                .Append(Indent + Indent).Append("read: (").Append(Reader()).Append(") -> T,\n")
                .Append(Indent + Indent).Append("write: (").Append(imports.External(KotlinSymbol.OahuWriter)).Append(", T) -> ").Append(imports.External(KotlinSymbol.Unit)).Append(",\n")
                .Append(Indent).Append(") {\n")
                .Append(Indent + Indent).Append("private val settled = _Value(connection, stream, read)\n")
                .Append(Indent + Indent).Append("private val propose = connection.bindEdit(stream, member, write)\n\n")
                .Append(Indent + Indent).Append(GetValue()).Append(": T = settled.state.value\n\n")
                .Append(Indent + Indent).Append("operator fun setValue(owner: ").Append(Any()).Append("?, property: ").Append(Property()).Append("<*>, value: T) {\n")
                .Append(Indent + Indent + Indent).Append("propose(value)\n")
                .Append(Indent + Indent).Append("}\n")
                .Append(Indent).Append("}\n");
        }

        if (kinds.Contains(StreamKind.KeyedList))
        {
            var list = imports.External(KotlinSymbol.List);
            body.Append('\n')
                .Append(Indent).Append("// A keyed list's rows, in snapshot state from its replay on: each accepted batch replaces them once.\n")
                .Append(Indent).Append("private class _Rows<T : ").Append(Any()).Append(">(\n")
                .Append(Indent + Indent).Append("connection: ").Append(connection).Append(",\n")
                .Append(Indent + Indent).Append("stream: ").Append(imports.External(KotlinSymbol.Int)).Append(",\n")
                .Append(Indent + Indent).Append("keyOf: (T) -> ").Append(imports.External(KotlinSymbol.String)).Append(",\n")
                .Append(Indent + Indent).Append("read: (").Append(Reader()).Append(") -> T,\n")
                .Append(Indent).Append(") {\n")
                .Append(Indent + Indent).Append("private lateinit var state: ").Append(State()).Append('<').Append(list).Append("<T>>\n\n")
                .Append(Indent + Indent).Append("init {\n")
                .Append(Indent + Indent + Indent).Append("val rows = connection.").Append(imports.External(KotlinSymbol.SubscribeKeyedList))
                .Append("(stream, keyOf, read) { _, _rows -> if (::state.isInitialized) state.value = _rows }\n")
                .Append(Indent + Indent + Indent).Append("if (!::state.isInitialized) state = ").Append(StateOf()).Append("(rows.value)\n")
                .Append(Indent + Indent).Append("}\n\n")
                .Append(Indent + Indent).Append(GetValue()).Append(": ").Append(list).Append("<T> = state.value\n")
                .Append(Indent).Append("}\n");
        }
    }

    // A KDoc comment of paragraphs, wrapped to the line width of the source.
    private static void Doc(StringBuilder body, string indent, params string[] paragraphs)
    {
        if (paragraphs.Length == 1 && indent.Length + paragraphs[0].Length + 7 <= 120)
        {
            body.Append(indent).Append("/** ").Append(paragraphs[0]).Append(" */\n");
            return;
        }

        body.Append(indent).Append("/**\n");
        for (var index = 0; index < paragraphs.Length; index++)
        {
            if (index > 0)
                body.Append(indent).Append(" *\n");
            foreach (var line in Wrap(paragraphs[index], 117 - indent.Length))
                body.Append(indent).Append(" * ").Append(line).Append('\n');
        }

        body.Append(indent).Append(" */\n");
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new StringBuilder();
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                yield return line.ToString();
                line.Clear();
            }

            if (line.Length > 0)
                line.Append(' ');
            line.Append(word);
        }

        if (line.Length > 0)
            yield return line.ToString();
    }

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);
}
