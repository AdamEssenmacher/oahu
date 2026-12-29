using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Qt;

/// <summary>Qt Quick models and the value declarations their wire codecs use.</summary>
internal sealed class QtEmitter : INativeEmitter
{
    public string Language => NativeLanguage.Qt.Name;

    public ImmutableArray<EmitterOption> Options { get; } =
    [
        new("module", Required: true, Validate: value => value.Split('.').All(part =>
            part.Length > 0 && char.IsAsciiLetterUpper(part[0]) && part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            ? null : ("OAHU500", "use a QML module URI such as App.Screens, with each part starting with an upper-case letter")),
    ];

    // Reserve the generated model's own names and names with special meaning in Qt, QML or C++.
    private static readonly string[] Reserved = (
        "contractName contractHash moduleUri schema observe deliver run runAwaited cancelCall oahuCallCompleted fault receive subscribe complete connectPort openWindow closeWindow eventFilter detaching " +
        "objectName objectNameChanged destroyed deleteLater parent children metaObject isWidgetType isWindowType isQuickItemType thread signalsBlocked dynamicPropertyNames signals slots emit property signal id " +
        "on default readonly required import alias function var let const return class new this super delete typeof extends in " +
        "if else while for switch case break catch continue do false finally true throw try void with yield debugger export " +
        "abstract as await bool byte char double enum final float int interface long native package private protected public " +
        "short static synchronized throws transient volatile virtual auto inline unsigned signed operator friend template typename " +
        "alignas alignof and and_eq asm bitand bitor char8_t char16_t char32_t compl concept consteval constexpr constinit " +
        "const_cast co_await co_return co_yield decltype dynamic_cast explicit extern goto mutable namespace noexcept not " +
        "not_eq nullptr or or_eq register reinterpret_cast requires sizeof static_assert static_cast struct thread_local typedef " +
        "typeid union using wchar_t xor xor_eq").Split(' ');

    public void Emit(EmitContext context)
    {
        var module = context.Option("module")!;
        context.Names.Open(module, ["QObject", "Oahu", "OahuMount", "OahuTextBinding", "Qt", "Component", "Item", "State", "ListModel", "Window", "QString",
            "QByteArray", "QByteArrayView", "QColor", "QVariant", "QVariantMap", "QVariantList", "QAbstractItemModel"], ignoreCase: false);
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var model = contract.Stamp.Model;
            var origin = new ModelRef(contract);
            var name = model.NativeName;
            if (!context.Names.Declare(module, name, origin))
                continue;

            var scope = module + "." + name;
            context.Names.Open(scope, Reserved.Concat(model.Streams.Select(stream =>
                "value_" + Number(stream.Number))), ignoreCase: false);
            var valid = true;
            if (model.Members.Any(m => m.ReturnsTask))
                valid &= context.Names.Declare(scope, CompletionSignal(model), origin, "the call completion signal");

            foreach (var stream in model.Streams)
            {
                var member = new ModelRef(contract, Members: ImmutableArray.Create(stream.Name));
                var property = NameTable.LowerCamel(stream.Name);
                valid &= context.Names.Declare(scope, property, member);
                if (stream.Kind is StreamKind.State or StreamKind.Editable)
                    valid &= context.Names.Declare(scope, property + "Changed", member, $"the notification for {stream.Name}");
                if (stream.Kind == StreamKind.Events)
                    valid &= context.Names.Declare(scope, "collect" + stream.Name, member, $"the collector for {stream.Name}");
            }
            foreach (var method in model.Members)
            {
                var member = new ModelRef(contract, Members: ImmutableArray.Create(method.Name));
                valid &= context.Names.Declare(scope, MethodName(method), member);
                if (method.ReturnsTask)
                    valid &= context.Names.Declare(scope, "await" + method.Name, member, $"the awaited call to {method.Name}");
            }
            if (!valid)
                continue;
            context.AddFile(new OutputPath([], name, NativeLanguage.Qt.Extension), origin, Header(model, module));

            var previews = context.Previews.Where(preview => ReferenceEquals(preview.Contract, contract)).ToList();
            var catalog = name + "Previews";
            if (previews.Count == 0 || !context.Names.Declare(module, catalog, origin, $"the preview catalog of {name}"))
                continue;
            var cases = context.CatalogCases(origin, module + "." + catalog, previews, NameTable.LowerCamel,
                [.. Reserved, "entries", "title", "model"]);
            if (cases is not null)
                context.AddFile(new OutputPath([], catalog, NativeLanguage.Qt.Extension), origin, QtCatalog.Source(model, cases));
        }
    }

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static string MethodName(MemberModel method) =>
        method.Kind == MemberKind.Edit ? "edit" + method.Name : NameTable.LowerCamel(method.Name);

    // Keep the existing signal unless the contract itself owns "completed".
    // A second collision is still an ordinary name diagnostic.
    private static string CompletionSignal(ContractModel model) =>
        model.Streams.Any(s => NameTable.LowerCamel(s.Name) == "completed") ||
        model.Members.Any(m => MethodName(m) == "completed") ? "callCompleted" : "completed";

    private static string NativeType(ContractModel model, ValueTypeModel type) => type.IsNullable ? "QVariant" : type.Kind switch
    {
        ValueKind.Bool => "bool",
        ValueKind.Int or ValueKind.Day => "int",
        ValueKind.Double => "double",
        ValueKind.Long or ValueKind.String or ValueKind.Instant or ValueKind.Duration or ValueKind.Time => "QString",
        ValueKind.Color => "QColor",
        ValueKind.Bytes => "QByteArray",
        ValueKind.List => "QVariantList",
        ValueKind.Named => model.Types.Single(t => t.Name == type.Name).Kind == NamedKind.Enum ? "QString" : "QVariantMap",
        ValueKind.Unit => "void",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static string Fields(IEnumerable<FieldModel> fields) =>
        "{" + string.Join(", ", fields.Select(f => $"{{\"{NameTable.LowerCamel(f.Name)}\", \"{ContractSignature.Type(f.Type)}\"}}")) + "}";

    private static string Declaration(NamedTypeModel type)
    {
        var members = string.Join(", ", type.Members.Select(m => $"\"{m}\""));
        var cases = string.Join(", ", type.Cases.Select(c => $"{{\"{c.Name}\", {Fields(c.Fields)}}}"));
        return $"{{\"{type.Name}\", {{::Oahu::Wire::Type::{type.Kind}, {Fields(type.Fields)}, {{{members}}}, {{{cases}}}}}}},";
    }

    private static string Header(ContractModel model, string module)
    {
        var text = new StringBuilder();
        void Line(string line) => text.Append(line).Append('\n');
        string Native(ValueTypeModel type) => NativeType(model, type);
        string Unbox(ValueTypeModel type, string expression) =>
            type.IsNullable ? expression : $"{expression}.value<{Native(type)}>()";

        Line("// Generated by AdamE.Oahu.Build. Do not edit.");
        Line("#pragma once");
        Line("#include <model.h>");
        Line("#include <QtQml/qqmlregistration.h>");
        Line("namespace OahuGenerated {");
        Line($"class {model.NativeName} : public Oahu::Model {{");
        Line("    Q_OBJECT");
        Line("    QML_ELEMENT");
        Line("    QML_UNCREATABLE(\"Opened by Oahu\")");
        foreach (var stream in model.Streams)
        {
            var name = NameTable.LowerCamel(stream.Name);
            if (stream.Kind == StreamKind.KeyedList)
                Line($"    Q_PROPERTY(QAbstractItemModel* {name} READ {name} CONSTANT FINAL)");
            else if (stream.Kind != StreamKind.Events)
                Line($"    Q_PROPERTY({Native(stream.Type)} {name} READ {name} NOTIFY {name}Changed FINAL)");
        }
        Line("public:");
        Line($"    static constexpr auto contractName = \"{model.NativeName}\";");
        Line($"    static constexpr auto moduleUri = \"{module}\";");
        Line($"    static constexpr uint64_t contractHash = 0x{model.Hash.ToString("x16", CultureInfo.InvariantCulture)}ULL;");
        Line($"    {model.NativeName}() : ::Oahu::Model(schema()) {{}}");
        Line("    static const ::Oahu::Wire::Schema &schema() {");
        Line("        static const ::Oahu::Wire::Schema types{");
        foreach (var type in model.Types)
            Line("            " + Declaration(type));
        Line("        };");
        Line("        return types;");
        Line("    }");
        foreach (var stream in model.Streams)
        {
            var name = NameTable.LowerCamel(stream.Name);
            var field = "value_" + Number(stream.Number);
            if (stream.Kind == StreamKind.KeyedList)
                Line($"    QAbstractItemModel *{name}() {{ return &{field}; }}");
            else if (stream.Kind == StreamKind.Events)
            {
                var unit = stream.Type.Kind == ValueKind.Unit;
                Line($"    Q_SIGNAL void {name}({(unit ? "" : Native(stream.Type) + " value")});");
                Line($"    Q_INVOKABLE void collect{stream.Name}() {{");
                Line($"        {field}.collect([this](const QVariant &{(unit ? "" : "value")}) {{");
                Line($"            Q_EMIT this->{name}({(unit ? "" : Unbox(stream.Type, "value"))});");
                Line("        });");
                Line("    }");
            }
            else
            {
                Line($"    {Native(stream.Type)} {name}() const {{ return {field}; }}");
                Line($"    Q_SIGNAL void {name}Changed();");
            }
        }
        foreach (var method in model.Members)
        {
            var type = method.EditedStream is int edited ? model.Streams.Single(s => s.Number == edited).Type : method.Value?.Type;
            var parameter = type is null ? "" : Native(type) + " value";
            var args = Number(method.Number) + (type is null ? "" : $", u\"{ContractSignature.Type(type)}\", value");
            Line($"    Q_INVOKABLE void {MethodName(method)}({parameter}) {{ run({args}); }}");
            if (method.ReturnsTask)
                Line($"    Q_INVOKABLE QString await{method.Name}({parameter}) {{ return runAwaited({args}); }}");
        }
        if (model.Members.Any(m => m.ReturnsTask))
        {
            Line("    Q_INVOKABLE void cancelCall(QString id) { ::Oahu::Model::cancelCall(id); }");
            var completion = CompletionSignal(model);
            Line($"    Q_SIGNAL void {completion}(QString id);");
            Line($"    void oahuCallCompleted(const QString &id) override {{ Q_EMIT {completion}(id); }}");
        }

        Line("private:");
        Line("    void receive(int stream, QByteArrayView bytes) override {");
        if (model.Streams.IsEmpty)
            Line("        (void)bytes;");
        Line("        switch (stream) {");
        foreach (var stream in model.Streams)
        {
            var number = Number(stream.Number);
            var args = $"schema(), u\"{ContractSignature.Type(stream.Type)}\", bytes";
            var read = $"::Oahu::Wire::decode({args})";
            Line($"        case {number}:");
            if (stream.Kind == StreamKind.KeyedList)
                Line($"            value_{number}.apply(::Oahu::Wire::decodeBatch({args}));");
            else if (stream.Kind == StreamKind.Events)
                Line($"            value_{number}.push({read});");
            else
            {
                Line($"            value_{number} = {Unbox(stream.Type, read)};");
                Line($"            Q_EMIT {NameTable.LowerCamel(stream.Name)}Changed();");
            }
            Line("            return;");
        }
        Line("        default: throw ::Oahu::Wire::Error(\"Unknown Qt stream.\");");
        Line("        }");
        Line("    }");
        Line("    void subscribe() override {");
        foreach (var stream in model.Streams)
            Line($"        observe({Number(stream.Number)}{(stream.Kind == StreamKind.Events ? ", false" : "")});");
        Line("    }");
        foreach (var stream in model.Streams)
        {
            var field = stream.Kind switch
            {
                StreamKind.Events => "::Oahu::Events",
                StreamKind.KeyedList => "::Oahu::KeyedList",
                _ => Native(stream.Type),
            };
            Line($"    {field} value_{Number(stream.Number)}{{}};");
        }
        Line("};");
        Line("}");
        return text.ToString();
    }
}
