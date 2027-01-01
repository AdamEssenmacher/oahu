using System.Collections.Immutable;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Vala;

/// <summary>GObject models for GTK screens. Reject unsupported contracts before writing files.</summary>
internal sealed class ValaEmitter : INativeEmitter
{
    public string Language => NativeLanguage.Vala.Name;

    public ImmutableArray<EmitterOption> Options { get; } =
    [
        new("namespace", Required: true, Validate: value => value.Split('.').All(part =>
            part.Length > 0 && char.IsAsciiLetterUpper(part[0]) && part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            && part is not ("OahuGtk" or "GLib" or "Gtk" or "Adw"))
            ? null : ("OAHU550", "use a Vala namespace such as App.Screens with each part starting with an upper-case letter")),
    ];

    // Vala keywords, GObject symbols and the native bridge. Property accessors also
    // occupy the same C symbol namespace as generated methods.
    private static readonly string[] Reserved = (
        "abstract as async base bool break case catch class const construct continue default delegate delete do " +
        "dynamic else ensures enum errordomain extern false finally for foreach get if in inline int interface " +
        "internal is lock namespace new null out override owned private protected public ref requires return set " +
        "signal sizeof static string struct switch this throw throws true try typeof unowned var virtual void weak " +
        "while yield attach detach detached deliver observe receive send subscribe request_close contract_name " +
        "contract_hash get_type class_init init finalize dispose notify ref_sink unref bind_property get_property " +
        "set_property freeze_notify thaw_notify get_data set_data cancel_call complete call_completed fault send_awaited disconnect_events").Split(' ');

    public void Emit(EmitContext context)
    {
        var ns = context.Option("namespace")!;
        context.Names.Open(ns, [], ignoreCase: true);
        var types = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        // A value type can appear in more than one contract. Emit its codec only once.
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            foreach (var type in contract.Stamp.Model.Types)
            {
                if (types.TryGetValue(type.Name, out var previous) && previous == type)
                    continue;
                var origin = new ModelRef(contract, type.Name);
                if (!context.Names.Declare(ns, type.Name, origin))
                    continue;
                types.Add(type.Name, type);
                var scope = ns + "." + type.Name;
                context.Names.Open(scope, [.. Reserved, "read_value", "write_value"], ignoreCase: false);
                foreach (var field in type.Fields)
                    context.Names.Declare(scope, Snake(field.Name), new ModelRef(contract, type.Name, ImmutableArray.Create(field.Name)));
                foreach (var member in type.Members)
                    context.Names.Declare(scope, Snake(member), new ModelRef(contract, type.Name, ImmutableArray.Create(member)));
                foreach (var item in type.Cases)
                {
                    var caseName = type.Name + item.Name;
                    var caseScope = ns + "." + caseName;
                    if (!context.Names.Declare(ns, caseName, new ModelRef(contract, type.Name, ImmutableArray.Create(item.Name))))
                        continue;
                    context.Names.Open(caseScope, [.. Reserved, "read_value", "write_value"], ignoreCase: false);
                    foreach (var field in item.Fields)
                        context.Names.Declare(caseScope, Snake(field.Name), new ModelRef(contract, type.Name, ImmutableArray.Create(item.Name, field.Name)));
                }
                context.AddFile(new OutputPath([], type.Name, NativeLanguage.Vala.Extension), origin,
                    new ValaSource(ns, contract.Stamp.Model).Value(type));
            }
        }

        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var model = contract.Stamp.Model;
            var origin = new ModelRef(contract);
            if (!context.Names.Declare(ns, model.NativeName, origin))
                continue;
            var scope = ns + "." + model.NativeName;
            context.Names.Open(scope, Reserved, ignoreCase: false);
            bool valid = true;
            foreach (var stream in model.Streams)
            {
                var member = new ModelRef(contract, Members: ImmutableArray.Create(stream.Name));
                var property = Snake(stream.Name);
                valid &= context.Names.Declare(scope, property, member);
                // Vala generates accessors in the same C namespace as methods.
                valid &= context.Names.Declare(scope, "get_" + property, member, $"the getter for {stream.Name}");
                valid &= context.Names.Declare(scope, "set_" + property, member, $"the setter for {stream.Name}");
            }
            foreach (var method in model.Members)
            {
                var member = new ModelRef(contract, Members: ImmutableArray.Create(method.Name));
                var name = MethodName(model, method);
                valid &= context.Names.Declare(scope, name, member);
                if (method.Value is not null || method.EditedStream is not null)
                    valid &= context.Names.Declare(scope, "encode_" + name, member);
                if (method.ReturnsTask)
                    valid &= context.Names.Declare(scope, name + "_awaited", member);
            }
            if (!valid)
                continue;
            context.AddFile(new OutputPath([], model.NativeName, NativeLanguage.Vala.Extension), origin,
                new ValaSource(ns, model).Screen());

            var previews = context.Previews.Where(p => ReferenceEquals(p.Contract, contract)).ToList();
            var catalog = model.NativeName + "Previews";
            if (previews.Count == 0 || !context.Names.Declare(ns, catalog, origin, $"the preview catalog of {model.NativeName}"))
                continue;
            if (previews.Any(p => p.Id.Contains('\0', StringComparison.Ordinal) || p.Title.Contains('\0', StringComparison.Ordinal)))
            {
                context.Report("OAHU551", origin, "Vala preview IDs and titles cannot contain U+0000");
                continue;
            }
            var cases = context.CatalogCases(origin, ns + "." + catalog, previews, Snake,
                [.. Reserved, "entries", "id", "title", "model", "replay", "edit", "connect_model"]);
            if (cases is not null)
                context.AddFile(new OutputPath(ImmutableArray.Create("previews"), catalog, NativeLanguage.Vala.Extension),
                    origin, new ValaSource(ns, model).Catalog(cases));
        }
    }

    internal static string MethodName(ContractModel model, MemberModel method)
    {
        var name = Snake(method.Name);
        if (method.Kind == MemberKind.Edit)
            return "edit_" + name;

        // A command such as SetEnd must not shadow the private setter Vala
        // generates for End. Keep the same escape as for the set keyword.
        if (name is "set" or "get" ||
            name.StartsWith("set_", StringComparison.Ordinal) && model.Streams.Any(s => Snake(s.Name) == name[4..]))
            return "call_" + name;
        return name;
    }

    internal static string Snake(string name)
    {
        var result = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsAsciiLetterUpper(name[i]) && name[i - 1] != '_' &&
                (!char.IsAsciiLetterUpper(name[i - 1]) || (i + 1 < name.Length && char.IsAsciiLetterLower(name[i + 1]))))
                result.Append('_');
            result.Append(char.ToLowerInvariant(name[i]));
        }
        return result.ToString();
    }
}
