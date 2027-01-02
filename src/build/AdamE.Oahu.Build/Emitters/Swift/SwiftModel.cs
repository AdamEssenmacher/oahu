using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Swift;

/// <summary>
/// The source file of one contract's model: a <c>final class</c> named after the contract's native name, on the main
/// actor, which a screen reads and calls and SwiftUI observes; its codecs for its streams and members; and its preview
/// handle, with which a SwiftUI preview or a test plays the view model on a preview port, with no C# behind it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Observation.</b> The class is <c>Observation.Observable</c>, with the registrar's calls written out: each state,
/// editable and keyed list is a computed property over a stored one, whose getter calls <c>access</c> and whose setter
/// calls <c>withMutation</c>. The macro is not used, as it cannot expand a property named by a keyword.
/// </para>
/// <para>
/// <b>Members</b>, each kind, the Swift it is and the runtime call that carries it:
/// <list type="table">
/// <item><term>state</term><description><c>private(set) var x: T</c>; <c>openState</c>, whose change sets the
/// property.</description></item>
/// <item><term>editable</term><description><c>var x: T</c>; <c>openState</c> for the settled value; the setter runs the
/// edit member with the proposed value and stores nothing, and notifies once more when the settled value is not the
/// proposed one, so that a control reads the settled value again.</description></item>
/// <item><term>events</term><description><c>let x: OahuRuntime.OahuEvents&lt;T&gt;</c>, <c>Swift.Void</c> for no value;
/// <c>openEvents</c>.</description></item>
/// <item><term>keyed list</term><description><c>private(set) var x: OahuRuntime.OahuKeyedList&lt;Row&gt;</c>;
/// <c>openList</c>, whose change sets the property.</description></item>
/// <item><term>method</term><description><c>func x()</c> or <c>func x(_ value: T)</c>, with no argument label; it runs
/// the member and returns nothing: the result comes back as state. A method that returns a <c>Task</c> has a second
/// function of the same name and parameter, <c>async</c>, which runs the member with <c>runAwaited</c> and returns
/// when the call has completed or the screen has closed, with no value.</description></item>
/// </list>
/// The initializer, <c>init(connection:)</c>, opens every stream in stream order, then stores the replayed values, then
/// registers the change handlers, which hold the model weakly. <c>_close()</c> closes the connection.
/// </para>
/// <para>
/// <b>Codecs</b> are <c>nonisolated static</c> functions of the model, named by number, as <c>_readStream1</c> and
/// <c>_writeMember2</c>: a stream's both ways, but a keyed list's, whose rows have their type's codec, and an events
/// stream of no value, which has only a read; a method's value's both ways. The model reads streams and writes members;
/// the preview handle writes streams and reads members.
/// </para>
/// <para>
/// <b>Previews.</b> The static <c>preview(…)</c> makes a model on an <c>OahuPreviewPort</c>. It takes a value for each
/// state, editable and keyed list, labelled by the stream's name, with <c>nil</c> for a nullable value and <c>[]</c> for a
/// list or a keyed list by default, and last a closure that configures the handle. Until that closure says otherwise,
/// an edit is accepted as proposed and a method does nothing. The handle, a struct <c>Preview</c> nested in the model,
/// holds the port weakly and has <c>setX</c>, <c>emitX</c>, <c>updateX</c> and <c>onX</c>.
/// </para>
/// <para>
/// <b>Names.</b> The model's own members start with an underscore, its storage with two, so no contract name meets
/// them, as a contract name starts with a letter. The registrar is <c>_registrar</c>, with one: <c>__registrar</c> is the
/// storage of a stream named <c>Registrar</c>. Each name from outside the module is written with its module, and each generated type bare, but
/// <c>Preview</c>, which the model's handle hides, as <see cref="SwiftNames.HiddenInModels"/> says.
/// </para>
/// </remarks>
/// <param name="model">The contract.</param>
internal sealed class SwiftModel(ContractModel model)
{
    private const string Read = "_read";

    private readonly SwiftCodec _codec = new(new SwiftWriter(), model.NativeName, SwiftNames.HiddenInModels);
    private bool _written;

    private SwiftWriter W => _codec.Writer;

    private string Reader => W.Qualified(SwiftNames.RuntimeModule, "OahuReader");

    private string Writer => W.Qualified(SwiftNames.RuntimeModule, "OahuWriter");

    private string FormatError => W.Qualified(SwiftNames.RuntimeModule, "OahuFormatError");

    private string WriteError => W.Qualified(SwiftNames.RuntimeModule, "OahuWriteError");

    private string Void => W.Qualified(SwiftNames.SwiftModule, "Void");

    private string MainActor => W.Qualified(SwiftNames.SwiftModule, "MainActor");

    /// <summary>The types whose <see cref="SwiftNames.Alias"/> the model's text names, in ordinal order.</summary>
    internal IReadOnlyCollection<string> Aliased
    {
        get
        {
            Written();
            return _codec.Aliased;
        }
    }

    /// <summary>The file's text: its header with the contract's signature, its imports and the model.</summary>
    internal string Source()
    {
        Written();
        var file = new StringBuilder().Append("// Generated by AdamE.Oahu.Build. Do not edit.\n").Append("//\n");
        foreach (var line in model.Signature.Split('\n'))
            file.Append("// ").Append(line).Append('\n');
        file.Append('\n');
        foreach (var module in W.Imports)
            file.Append("import ").Append(module).Append('\n');
        file.Append('\n').Append(W);
        if (NamesItself)
            file.Append('\n').Append("typealias ").Append(SwiftNames.Alias(Name)).Append(" = ").Append(Name).Append('\n');
        return file.ToString();
    }

    private void Written()
    {
        if (_written)
            return;
        _written = true;
        Class();
    }

    private string Name => model.NativeName;

    // The model as code inside its class names it: by its name, or, for a model named Preview, which its handle hides
    // there, through its alias.
    private string Model => _codec.Named(Name);

    /// <summary>
    /// Whether the model's own text names it through its alias, which its file then declares: for a model named like
    /// the handle it holds.
    /// </summary>
    internal bool NamesItself => Aliased.Contains(Name);

    // A stream's or a method's name as Swift declares it and writes it after a dot.
    private static string Member(string name) => SwiftNames.Escaped(SwiftNames.Member(name));

    // The edit member of an editable.
    private MemberModel EditOf(StreamModel stream) =>
        model.Members.Single(member => member.Kind == MemberKind.Edit && member.EditedStream == stream.Number);

    private static string Number(int number) => SwiftCodec.Number(number);

    private void Class()
    {
        W.Line($"@{MainActor}");
        W.Block($"final class {Name}: {W.Qualified(SwiftNames.ObservationModule, "Observable")}", () =>
        {
            foreach (var stream in model.Streams)
            {
                Property(stream);
                W.Line();
            }

            foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method))
            {
                Method(method);
                W.Line();
            }

            W.Line("/// Closes the screen's connection. The screen's handle calls it; a preview or a test that made the model may.");
            W.Block("func _close()", () => W.Line("_connection.close()"));
            W.Line();

            Storage();
            W.Line();
            Initializer();

            foreach (var stream in model.Streams.Where(stream => stream.Kind != StreamKind.KeyedList))
            {
                W.Line();
                ReadFunction($"_readStream{Number(stream.Number)}", stream.Type);
                if (stream.Type.Kind == ValueKind.Unit)
                    continue;
                W.Line();
                WriteFunction($"_writeStream{Number(stream.Number)}", stream.Type);
            }

            foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method && member.Value is not null))
            {
                W.Line();
                ReadFunction($"_readMember{Number(method.Number)}", method.Value!.Type);
                W.Line();
                WriteFunction($"_writeMember{Number(method.Number)}", method.Value.Type);
            }

            W.Line();
            PreviewFactory();
            W.Line();
            PreviewHandle();
        });
    }

    private void Property(StreamModel stream)
    {
        var name = Member(stream.Name);
        var storage = "__" + SwiftNames.Member(stream.Name);
        var type = PropertyType(stream);
        switch (stream.Kind)
        {
            case StreamKind.State:
            case StreamKind.KeyedList:
                W.Line(stream.Kind == StreamKind.State ? $"/// The state `{stream.Name}`." : $"/// The keyed list `{stream.Name}`.");
                W.Block($"private(set) var {name}: {type}", () =>
                {
                    Getter(name, storage);
                    W.Block("set(_value)", () => W.Line($"_registrar.withMutation(of: self, keyPath: \\.{name}) {{ {storage} = _value }}"));
                });
                break;
            case StreamKind.Editable:
                W.Line($"/// The editable value `{stream.Name}`. Reading it gives the value the view model settled on. Setting it proposes a");
                W.Line("/// value: the view model has settled before the setter returns. An edit made while another message is being applied,");
                W.Line("/// such as from code that runs when a value changes, settles before the setter returns too, but the settled value is");
                W.Line("/// applied after the current apply, like any message that arrives then: until that apply finishes, reading gives the");
                W.Line("/// old settled value.");
                W.Block($"var {name}: {type}", () =>
                {
                    Getter(name, storage);
                    W.Block("set(_value)", () =>
                    {
                        W.Braced($"_connection.run({Number(EditOf(stream).Number)}) {{ (_writer: inout {Writer}) throws({WriteError}) in", () =>
                            W.Line($"try Self._writeStream{Number(stream.Number)}(&_writer, _value)"));
                        W.Block($"if {EditDiffers(stream.Type, storage)}", () => W.Line($"_registrar.withMutation(of: self, keyPath: \\.{name}) {{}}"));
                    });
                });
                break;
            case StreamKind.Events:
                W.Line($"/// The events `{stream.Name}`.");
                W.Line($"let {name}: {type}");
                break;
            default:
                throw new InvalidOperationException($"The stream {stream.Name} of {Name} is of no kind the Swift emitter knows.");
        }
    }

    // Swift String equality folds canonically equivalent spellings. A refused change of spelling still needs the
    // corrective notification. Compare text by its exact UTF-8, preserving nil and list boundaries.
    private string EditDiffers(ValueTypeModel type, string storage)
    {
        var item = type;
        while (item.Kind == ValueKind.List)
            item = item.Item!;
        if (item.Kind != ValueKind.String)
            return $"{storage} != _value";

        if (!type.IsNullable && type.Kind == ValueKind.String)
            return $"!{storage}.utf8.elementsEqual(_value.utf8)";
        if (!type.IsNullable && type.Item is { Kind: ValueKind.String, IsNullable: false })
            return $"!{storage}.elementsEqual(_value, by: {{ $0.utf8.elementsEqual($1.utf8) }})";

        var key = W.Qualified(SwiftNames.RuntimeModule, "OahuKey");
        string Project(ValueTypeModel value, string name) => value switch
        {
            { IsNullable: true } => $"{name}.map({{ {Project(value with { IsNullable = false }, "$0")} }})",
            { Kind: ValueKind.List } => $"{name}.map({{ {Project(value.Item!, "$0")} }})",
            _ => $"{key}({name})",
        };
        return $"{Project(type, storage)} != {Project(type, "_value")}";
    }

    private void Getter(string name, string storage) =>
        W.Block("get", () =>
        {
            W.Line($"_registrar.access(self, keyPath: \\.{name})");
            W.Line($"return {storage}");
        });

    // The type of a stream's property: the value's, the runtime's events of it, or the runtime's keyed list of its rows.
    private string PropertyType(StreamModel stream) => stream.Kind switch
    {
        StreamKind.Events => $"{W.Qualified(SwiftNames.RuntimeModule, "OahuEvents")}<{_codec.Spell(stream.Type)}>",
        StreamKind.KeyedList => $"{W.Qualified(SwiftNames.RuntimeModule, "OahuKeyedList")}<{_codec.Spell(stream.Type)}>",
        _ => _codec.Spell(stream.Type),
    };

    // A method's function, and for a method that returns a Task a second, async one of the same name and parameter,
    // which awaits the call's completion. A call with `await` picks the async one, and a call without it the other.
    private void Method(MemberModel method)
    {
        var value = method.Value;
        var parameter = value is null ? "" : $"_ {Member(value.Name)}: {_codec.Spell(value.Type)}";
        if (!method.ReturnsTask)
        {
            W.Line($"/// The method `{method.Name}`.");
            W.Block($"func {Member(method.Name)}({parameter})", () => Call(method, "_connection.run"));
            return;
        }

        W.Line($"/// The method `{method.Name}`. This form starts the call and returns without waiting for the method's work.");
        W.Line("/// The `async` form waits.");
        W.Block($"func {Member(method.Name)}({parameter})", () => Call(method, "_connection.run"));
        W.Line();
        W.Line($"/// The method `{method.Name}`, awaited. It returns when this call's work has ended, whatever its outcome, or when");
        W.Line("/// the screen closes. It returns no value and says nothing of the outcome, which the model's streams carry.");
        W.Line("/// Cancelling the Swift task does not end the wait, and cancels the token of a C# method that takes one.");
        W.Block($"func {Member(method.Name)}({parameter}) async", () => Call(method, "await _connection.runAwaited"));
    }

    // The call of a method's member through the connection's function, with the writer of its value.
    private void Call(MemberModel method, string run)
    {
        var value = method.Value;
        if (value is null)
        {
            W.Line($"{run}({Number(method.Number)}) {{ (_: inout {Writer}) throws({WriteError}) in }}");
            return;
        }

        W.Braced($"{run}({Number(method.Number)}) {{ (_writer: inout {Writer}) throws({WriteError}) in", () =>
            W.Line($"try Self._writeMember{Number(method.Number)}(&_writer, {Member(value.Name)})"));
    }

    private void Storage()
    {
        W.Line($"let _connection: {W.Qualified(SwiftNames.RuntimeModule, "OahuConnection")}");
        W.Line($"private let _registrar = {W.Qualified(SwiftNames.ObservationModule, "ObservationRegistrar")}()");
        foreach (var stream in model.Streams.Where(stream => stream.Kind != StreamKind.Events))
            W.Line($"private var __{SwiftNames.Member(stream.Name)}: {PropertyType(stream)}");
    }

    private void Initializer()
    {
        W.Block($"init(connection: {W.Qualified(SwiftNames.RuntimeModule, "OahuConnection")})", () =>
        {
            W.Line("_connection = connection");
            foreach (var stream in model.Streams)
            {
                var number = Number(stream.Number);
                W.Line(stream.Kind switch
                {
                    StreamKind.Events => $"self.{Member(stream.Name)} = connection.openEvents({number}, read: Self._readStream{number})",
                    StreamKind.KeyedList => $"let _s{number} = connection.openList({number}, readRow: {_codec.Named(stream.Type.Name!)}.{Read})",
                    _ => $"let _s{number} = connection.openState({number}, read: Self._readStream{number})",
                });
            }

            var current = model.Streams.Where(stream => stream.Kind != StreamKind.Events).ToList();
            foreach (var stream in current)
                W.Line($"__{SwiftNames.Member(stream.Name)} = _s{Number(stream.Number)}.initial");
            foreach (var stream in current)
            {
                var name = Member(stream.Name);
                var opened = $"_s{Number(stream.Number)}";
                if (stream.Kind != StreamKind.Editable)
                {
                    W.Line($"{opened}.onChange {{ [weak self] _value in self?.{name} = _value }}");
                    continue;
                }

                // The setter of an editable proposes an edit; the settled value is stored here, past it.
                W.Braced($"{opened}.onChange {{ [weak self] _value in", () =>
                {
                    W.Line("guard let self else { return }");
                    W.Line($"self._registrar.withMutation(of: self, keyPath: \\.{name}) {{ self.__{SwiftNames.Member(stream.Name)} = _value }}");
                });
            }
        });
    }

    private void ReadFunction(string name, ValueTypeModel type) =>
        W.Block($"nonisolated static func {name}(_ reader: inout {Reader}) throws({FormatError}) -> {_codec.Spell(type)}", () =>
        {
            if (type.Kind == ValueKind.Unit)
                return;
            if (type.Kind != ValueKind.List)
            {
                W.Line(_codec.ItemExpression(type));
                return;
            }

            _codec.ReadInto(type, SwiftCodec.Local(0, 0), 0, 0);
            W.Line($"return {SwiftCodec.Local(0, 0)}");
        });

    private void WriteFunction(string name, ValueTypeModel type) =>
        W.Block($"nonisolated static func {name}(_ writer: inout {Writer}, _ value: {_codec.Spell(type)}) throws({WriteError})", () =>
            _codec.Write(type, "value", 0, 0));

    // The streams a preview gives a value: each state, editable and keyed list, in stream order.
    private IEnumerable<StreamModel> Current => model.Streams.Where(stream => stream.Kind != StreamKind.Events);

    private void PreviewFactory()
    {
        W.Line("/// A model on a preview port, with no C# behind it, for a SwiftUI preview or a test. It starts with the values");
        W.Line("/// given. Until the closure says otherwise, an edit is accepted as proposed and a method does nothing.");
        W.Line("static func preview(");
        W.In(() =>
        {
            foreach (var stream in Current)
            {
                var type = stream.Kind == StreamKind.KeyedList ? $"[{_codec.Spell(stream.Type)}]" : _codec.Spell(stream.Type);
                var fallback = stream.Kind == StreamKind.KeyedList || (stream.Type.Kind == ValueKind.List && !stream.Type.IsNullable)
                    ? " = []"
                    : stream.Type.IsNullable ? " = nil" : "";
                W.Line($"{Member(stream.Name)} _p{Number(stream.Number)}: {type}{fallback},");
            }

            W.Line($"_ _configure: (Preview) -> {Void} = {{ _ in }}");
        });
        W.Block($") -> {Model}", () =>
        {
            W.Line($"let _port = {W.Qualified(SwiftNames.RuntimeModule, "OahuPreviewPort")}()");
            W.Line("let _preview = Preview(_port)");
            foreach (var stream in Current)
                W.Line($"_preview.{SwiftNames.Handle("set", stream.Name)}(_p{Number(stream.Number)})");
            foreach (var stream in model.Streams.Where(stream => stream.Kind == StreamKind.Editable))
                W.Line($"_preview.{SwiftNames.Handle("on", stream.Name)} {{ _preview, _value in _preview.{SwiftNames.Handle("set", stream.Name)}(_value) }}");
            W.Line("_configure(_preview)");
            W.Line($"return {Model}(connection: {W.Qualified(SwiftNames.RuntimeModule, "OahuConnection")}(previewPort: _port))");
        });
    }

    private void PreviewHandle()
    {
        var port = W.Qualified(SwiftNames.RuntimeModule, "OahuPreviewPort");
        W.Line("/// Plays the view model for a model that `preview` made: gives the streams values and answers the members.");
        W.Line("/// It holds the port weakly; once the model is gone, its calls do nothing.");
        W.Line($"@{MainActor}");
        W.Block("struct Preview", () =>
        {
            W.Line($"private weak var _port: {port}?");
            W.Line();
            W.Block($"fileprivate init(_ port: {port})", () => W.Line("_port = port"));

            foreach (var stream in model.Streams)
            {
                W.Line();
                var number = Number(stream.Number);
                switch (stream.Kind)
                {
                    case StreamKind.State:
                    case StreamKind.Editable:
                        W.Block($"func {SwiftNames.Handle("set", stream.Name)}(_ value: {_codec.Spell(stream.Type)})", () =>
                            W.Braced($"_port?.setState({number}) {{ (_writer: inout {Writer}) throws({WriteError}) in", () =>
                                W.Line($"try {Model}._writeStream{number}(&_writer, value)")));
                        break;
                    case StreamKind.Events when stream.Type.Kind == ValueKind.Unit:
                        W.Block($"func {SwiftNames.Handle("emit", stream.Name)}()", () =>
                            W.Line($"_port?.emit({number}) {{ (_: inout {Writer}) throws({WriteError}) in }}"));
                        break;
                    case StreamKind.Events:
                        W.Block($"func {SwiftNames.Handle("emit", stream.Name)}(_ value: {_codec.Spell(stream.Type)})", () =>
                            W.Braced($"_port?.emit({number}) {{ (_writer: inout {Writer}) throws({WriteError}) in", () =>
                                W.Line($"try {Model}._writeStream{number}(&_writer, value)")));
                        break;
                    case StreamKind.KeyedList:
                        var row = _codec.Spell(stream.Type);
                        W.Block($"func {SwiftNames.Handle("set", stream.Name)}(_ rows: [{row}])", () =>
                            W.Line($"_port?.setRows({number}, rows, writeRow: {_codec.Named(stream.Type.Name!)}._write)"));
                        W.Line();
                        W.Block($"func {SwiftNames.Handle("update", stream.Name)}(_ operations: [{W.Qualified(SwiftNames.RuntimeModule, "ListOp")}<{row}>])", () =>
                            W.Line($"_port?.updateRows({number}, operations)"));
                        break;
                }
            }

            foreach (var member in model.Members)
            {
                W.Line();
                var number = Number(member.Number);
                if (member.Kind == MemberKind.Edit)
                {
                    var edited = model.Streams.Single(stream => stream.Number == member.EditedStream);
                    W.Line($"/// Answers an edit of `{edited.Name}`. Without it, the edit is accepted as proposed.");
                    On(member.Name, number, edited.Type, $"_readStream{Number(edited.Number)}");
                }
                else
                {
                    On(member.Name, number, member.Value?.Type, $"_readMember{number}");
                }
            }
        });
    }

    // `onX`, which answers a member: with its value, read by the model's codec, or with none.
    private void On(string name, string number, ValueTypeModel? value, string read)
    {
        var handler = SwiftNames.Handle("on", name);
        if (value is null)
        {
            W.Block($"func {handler}(_ perform: @escaping @{MainActor} (Preview) -> {Void})", () =>
                W.Line($"_port?.on({number}) {{ _port in perform(Preview(_port)) }}"));
            return;
        }

        W.Block($"func {handler}(_ perform: @escaping @{MainActor} (Preview, {_codec.Spell(value)}) -> {Void})", () =>
            W.Line($"_port?.on({number}, read: {Model}.{read}) {{ _port, _value in perform(Preview(_port), _value) }}"));
    }
}
