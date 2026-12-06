using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// Reading a signature back. Only the text <see cref="Of"/> writes is read: whatever is read writes back to the same
/// text, character for character, so the hash of a signature that was read is the hash of the contract.
/// </summary>
internal static partial class ContractSignature
{
    /// <summary>
    /// Reads a signature into the model it was written from, or says why the text is not a signature. The model has
    /// everything the signature has. Each fact marked <see cref="CSharpOnlyAttribute"/> is not in a signature, and is
    /// empty or false in the model read from one.
    /// </summary>
    internal static (ContractModel? Model, SignatureProblem? Problem) Parse(string signature)
    {
        try
        {
            return (new Reader(signature).Read(), null);
        }
        catch (Refused refused)
        {
            return (null, refused.Problem);
        }
    }

    private sealed class Refused(SignatureProblem problem) : Exception(problem.Message)
    {
        internal SignatureProblem Problem { get; } = problem;
    }

    private sealed class Reader(string signature)
    {
        // The name of a row's key, a field of the row.
        private const string KeyField = "Key";

        private readonly string[] _lines = signature.Split('\n');

        // Each use of a named type, with the line it is on, counted from 0.
        private readonly List<(int Line, string Name)> _used = [];

        // Each list whose item is a named type that is not nullable, with the line and the column of the item.
        private readonly List<(int Line, int At, string Item)> _lists = [];

        // The line being read, which line it is, counted from 0, and how far into it the reading is.
        private string _text = "";
        private int _line;
        private int _at;

        internal ContractModel Read()
        {
            Start(0);
            var name = Contract();
            End();

            var streams = ImmutableArray.CreateBuilder<StreamModel>();
            var members = ImmutableArray.CreateBuilder<MemberModel>();
            var types = ImmutableArray.CreateBuilder<NamedTypeModel>();
            var listed = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
            var typeKeys = new Dictionary<string, string>(StringComparer.Ordinal);
            var nativeKey = ContractNames.Key(name);
            for (var line = 1; line < _lines.Length; line++)
            {
                Start(line);
                if (Takes("stream "))
                {
                    if (members.Count > 0 || types.Count > 0)
                        Refuse(line, "A stream is listed before every member and every type.");
                    streams.Add(Stream(streams.Count));
                }
                else if (Takes("member "))
                {
                    if (types.Count > 0)
                        Refuse(line, "A member is listed before every type.");
                    members.Add(Member(members.Count));
                }
                else if (Takes("type "))
                {
                    var type = NamedType();
                    var key = ContractNames.Key(type.Name);
                    if (typeKeys.TryGetValue(key, out var other))
                    {
                        Refuse(line, other == type.Name
                            ? $"Type {type.Name} is listed twice."
                            : $"Types {other} and {type.Name} have equal names, compared ignoring letter case and " +
                                "underscores. Native code names a type by its name alone.");
                    }

                    if (key == nativeKey)
                    {
                        Refuse(line, $"Type {type.Name} has the contract's native name {name}, compared ignoring letter " +
                            "case and underscores. The contract's native model and its types are in one generated module.");
                    }

                    if (type.IsKeyed)
                        Row(type);
                    typeKeys.Add(key, type.Name);
                    listed.Add(type.Name, type);
                    types.Add(type);
                }
                else
                {
                    Fail("a line is a stream, a member or a type, and starts with `stream `, `member ` or `type `.");
                }

                End();
            }

            Names(streams, members);
            Edits(streams, members);
            foreach (var (line, used) in _used)
            {
                if (!listed.ContainsKey(used))
                    Refuse(line, $"Type {used} is used, and no line lists it.");
            }

            Rows(streams, listed);
            Order(streams, members, types, listed);
            Values(1 + streams.Count + members.Count, types);
            return new ContractModel(name, streams.ToImmutable(), members.ToImmutable(), types.ToImmutable(), "", "", false);
        }

        // "oahu 1 contract " and the contract's native name.
        private string Contract()
        {
            const string starts = "a signature starts with `oahu 1 contract ` and the contract's native name.";
            if (!Takes("oahu "))
                Fail(starts);
            var version = Digits();
            if (version.Length == 0)
                Fail(starts);
            if (version != Version.ToString(CultureInfo.InvariantCulture))
            {
                Refuse(0, $"The signature is of version {version}, and this reads version " +
                    $"{Version.ToString(CultureInfo.InvariantCulture)}. Both halves of an app are generated by one version of Oahu.");
            }

            if (!Takes(" contract "))
                Fail(starts);
            return TypeName();
        }

        // After "stream ": its number, its kind, its name, ": " and its value's type.
        private StreamModel Stream(int number)
        {
            Number(number, "stream");
            Expect(" ");
            foreach (var (kind, word) in StreamWords)
            {
                if (!Takes(word + " "))
                    continue;

                var name = Name();
                Expect(": ");
                return new StreamModel(number, kind, name, Type(unitAllowed: kind == StreamKind.Events));
            }

            Fail("a stream is `state`, `editable`, `events` or `list`.");
            throw new InvalidOperationException();
        }

        // After "member ": its number, then "method", its name and in parentheses its value parameter or nothing, or
        // "edit", the editable's name, ": stream " and the editable's number.
        private MemberModel Member(int number)
        {
            Number(number, "member");
            Expect(" ");
            if (Takes("method "))
            {
                var name = Name();
                Expect("(");
                ParameterModel? value = null;
                if (!Takes(")"))
                {
                    var parameter = Name();
                    Expect(": ");
                    value = new ParameterModel(parameter, Type(unitAllowed: false));
                    Expect(")");
                }

                return new MemberModel(number, MemberKind.Method, name, value, null, false, false);
            }

            if (Takes("edit "))
            {
                var name = Name();
                Expect(": stream ");
                var start = _at;
                var digits = Digits();
                if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var stream) ||
                    digits != stream.ToString(CultureInfo.InvariantCulture))
                {
                    _at = start;
                    Fail("an edit names its stream by its number.");
                }

                return new MemberModel(number, MemberKind.Edit, name, null, stream, false, false);
            }

            Fail("a member is a `method` or an `edit`.");
            throw new InvalidOperationException();
        }

        // After "type ": its name, " = ", "keyed " if it is a row, and a record's fields, a union's cases or an enum's
        // members in braces. A row is a record or a union, so "keyed " is refused before anything else.
        private NamedTypeModel NamedType()
        {
            var name = TypeName();
            Expect(" = ");
            var keyed = Takes(KeyedWord + " ");
            if (Takes("record {"))
            {
                var fields = Fields();
                Expect("}");
                return new NamedTypeModel(
                    NamedKind.Record, name, fields, ImmutableArray<CaseModel>.Empty, ImmutableArray<string>.Empty, keyed, "", false);
            }

            if (Takes("union {"))
            {
                var cases = ImmutableArray.CreateBuilder<CaseModel>();
                if (Next() == '}')
                    Fail("a union has at least one case.");

                var caseKeys = new Dictionary<string, string>(StringComparer.Ordinal) { [ContractNames.Key(name)] = $"its union {name}" };

                // A row's union has the field Key, which each case passes to it, so no case has that name either.
                if (keyed && !caseKeys.ContainsKey(ContractNames.Key(KeyField)))
                    caseKeys.Add(ContractNames.Key(KeyField), $"the field {KeyField} of its union {name}");
                do
                {
                    var start = _at;
                    var @case = TypeName();
                    if (caseKeys.TryGetValue(ContractNames.Key(@case), out var other))
                    {
                        _at = start;
                        Fail($"case {@case} has the name of {other}, compared ignoring letter case and underscores. Native code " +
                            "writes each in its own casing, and could not tell them apart.");
                    }

                    caseKeys.Add(ContractNames.Key(@case), $"the case {@case}");
                    Expect(" {");
                    var fields = Fields();
                    Expect("}");
                    cases.Add(new CaseModel(@case, fields, ""));
                }
                while (Takes(", "));
                Expect("}");

                return new NamedTypeModel(
                    NamedKind.Union, name, ImmutableArray<FieldModel>.Empty, cases.ToImmutable(), ImmutableArray<string>.Empty, keyed, "", false);
            }

            if (keyed)
                Fail($"`{KeyedWord} ` is before `record {{` or `union {{`. A row is a record or a union.");

            if (Takes("enum {"))
            {
                var members = ImmutableArray.CreateBuilder<string>();
                if (Next() == '}')
                    Fail("an enum has at least one member.");

                var memberKeys = new Dictionary<string, string>(StringComparer.Ordinal);
                do
                {
                    var start = _at;
                    var member = Name();
                    if (memberKeys.TryGetValue(ContractNames.Key(member), out var other))
                    {
                        _at = start;
                        Fail($"member {member} has the name of the member {other}, compared ignoring letter case and " +
                            "underscores. Native code writes each in its own casing.");
                    }

                    memberKeys.Add(ContractNames.Key(member), member);
                    members.Add(member);
                }
                while (Takes(", "));
                Expect("}");

                return new NamedTypeModel(
                    NamedKind.Enum, name, ImmutableArray<FieldModel>.Empty, ImmutableArray<CaseModel>.Empty, members.ToImmutable(),
                    false, "", false);
            }

            Fail($"a type is `record {{`, `union {{` or `enum {{`, and what it holds, with `{KeyedWord} ` first if it is a row.");
            throw new InvalidOperationException();
        }

        // Fields up to the brace that closes them: each a name, ": " and a type, separated by ", ".
        private ImmutableArray<FieldModel> Fields()
        {
            var fields = ImmutableArray.CreateBuilder<FieldModel>();
            if (Next() == '}')
                return fields.ToImmutable();

            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            do
            {
                var start = _at;
                var name = Name();
                if (keys.TryGetValue(ContractNames.Key(name), out var other))
                {
                    _at = start;
                    Fail($"field {name} has the name of the field {other}, compared ignoring letter case and underscores. " +
                        "Native code could not tell them apart.");
                }

                keys.Add(ContractNames.Key(name), name);
                Expect(": ");
                fields.Add(new FieldModel(name, Type(unitAllowed: false)));
            }
            while (Takes(", "));
            return fields.ToImmutable();
        }

        // A value's type: a word, a named type's name, or "list<", a type and ">", each with "?" after it if it is
        // nullable. Lists are counted as they open, so one list too many is refused where it starts, however many
        // more there are after it. `unit` is only ever the whole type of an events stream, which is where it is
        // allowed, and is never nullable.
        private ValueTypeModel Type(bool unitAllowed)
        {
            var lists = 0;
            for (var list = _at; Takes(ListWord + "<"); list = _at)
            {
                if (lists == ValueTypeModel.MaxLists)
                {
                    _at = list;
                    Fail($"a list is inside {lists.ToString(CultureInfo.InvariantCulture)} others. {ValueTypeModel.ListsRule}");
                }

                lists++;
            }

            var start = _at;
            var name = Name();
            ValueTypeModel? type = null;
            if (name[0] is >= 'A' and <= 'Z')
            {
                _used.Add((_line, name));
                type = new ValueTypeModel(ValueKind.Named, false, Name: name);
            }
            else
            {
                foreach (var (kind, word) in ValueWords)
                {
                    if (word == name)
                        type = new ValueTypeModel(kind, false);
                }
            }

            if (type is null)
            {
                _at = start;
                Fail($"`{name}` is not a value a signature has. A named type's name starts with an upper-case letter.");
            }

            if (type!.Kind == ValueKind.Unit && (!unitAllowed || lists > 0 || Next() == '?'))
            {
                if (!unitAllowed || lists > 0)
                    _at = start;
                Fail($"`{Word(ValueKind.Unit)}` is only ever the whole type of an events stream, and is never nullable. A method " +
                    "with no value has nothing in its parentheses, and a value with no fields is a record with none.");
            }

            type = type with { IsNullable = Takes("?") };
            if (lists > 0 && type is { Kind: ValueKind.Named, IsNullable: false })
                _lists.Add((_line, start, type.Name!));
            for (; lists > 0; lists--)
            {
                Expect(">");
                type = new ValueTypeModel(ValueKind.List, Takes("?"), type);
            }

            return type;
        }

        // No two of the streams and methods have equal names, compared ignoring letter case and underscores: native code
        // calls and names each by its name alone. An edit has its editable's name, and is not compared.
        private static void Names(IReadOnlyList<StreamModel> streams, IReadOnlyList<MemberModel> members)
        {
            var named = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var stream in streams)
                Named(1 + stream.Number, "Stream", stream.Name);
            foreach (var member in members.Where(member => member.Kind == MemberKind.Method))
                Named(1 + streams.Count + member.Number, "Method", member.Name);

            void Named(int line, string what, string name)
            {
                if (named.TryGetValue(ContractNames.Key(name), out var first))
                {
                    Refuse(line, $"{what} {name} has the name of {first}, compared ignoring letter case and underscores. " +
                        "Native code calls and names each by its name alone.");
                }

                named.Add(ContractNames.Key(name), $"{what.ToLowerInvariant()} {name}");
            }
        }

        // An editable's edit is a member at the editable's place. So the edits, in the members' order, are of the
        // editables, in the streams' order, one each, and each edit has its editable's name.
        private void Edits(IReadOnlyList<StreamModel> streams, IReadOnlyList<MemberModel> members)
        {
            var editables = streams.Where(stream => stream.Kind == StreamKind.Editable).ToArray();
            var edits = 0;
            foreach (var member in members.Where(member => member.Kind == MemberKind.Edit))
            {
                var line = 1 + streams.Count + member.Number;
                var number = member.EditedStream!.Value;
                if (number >= streams.Count || streams[number].Kind != StreamKind.Editable)
                    Refuse(line, $"Member {member.Number} edits stream {number}, and that is not an editable.");
                if (edits == editables.Length || editables[edits].Number != number)
                {
                    Refuse(line, $"Member {member.Number} edits stream {number}. The edits are of the editables in " +
                        "their order, one each, and this is not the next.");
                }

                if (streams[number].Name != member.Name)
                {
                    Refuse(line, $"Member {member.Number} is the edit of {member.Name}, and stream {number} is " +
                        $"{streams[number].Name}.");
                }

                edits++;
            }

            if (edits < editables.Length)
            {
                var editable = editables[edits];
                Refuse(1 + editable.Number, $"Stream {editable.Number} is an editable, and no member is its edit.");
            }
        }

        // A keyed list's value is a row: a record or a union whose line says it is keyed. A contract cannot be written
        // with any other, since IOahuKeyedList<T> takes a T that implements IOahuKeyed.
        private static void Rows(IReadOnlyList<StreamModel> streams, Dictionary<string, NamedTypeModel> listed)
        {
            foreach (var stream in streams.Where(stream => stream.Kind == StreamKind.KeyedList))
            {
                if (stream.Type.Kind != ValueKind.Named || !listed[stream.Type.Name!].IsKeyed)
                {
                    Refuse(1 + stream.Number, $"Stream {stream.Number} is a list, and its value is not a row. A row is " +
                        $"a record or a union whose line says `{KeyedWord}`.");
                }

                if (stream.Type.IsNullable)
                {
                    Refuse(1 + stream.Number, $"Stream {stream.Number} is a list, and its row is nullable. A row is never " +
                        "null: its type is written without `?`.");
                }
            }
        }

        // A row's key is its field `Key: string`, on the record or on each of the union's cases, and a row has no field
        // named Id, compared ignoring letter case and underscores: native code can identify a row by its key under the
        // name id. Each case of a union has the union's own fields among its fields, so each case is looked at.
        private void Row(NamedTypeModel row)
        {
            var parts = row.Kind == NamedKind.Union
                ? row.Cases.Select(@case => (Name: $"{row.Name}.{@case.Name}", @case.Fields))
                : [(row.Name, row.Fields)];
            foreach (var (name, fields) in parts)
            {
                if (!fields.Any(field => field is { Name: KeyField, Type: { Kind: ValueKind.String, IsNullable: false } }))
                {
                    Refuse(_line, $"{(row.Kind == NamedKind.Union ? "Case" : "Row")} {name} has no field `Key: string`, and " +
                        $"{row.Name} is a row. A row's key is a field of the row, a string that is never null, on each case " +
                        "of a union that is one.");
                }

                if (fields.FirstOrDefault(field => ContractNames.Key(field.Name) == "id") is { } id)
                {
                    Refuse(_line, $"Row {row.Name} has the field {name}.{id.Name}. A row has no field named Id, compared " +
                        "ignoring letter case and underscores: native code can identify a row by its key under the name id.");
                }
            }
        }

        // The rules across the records and unions, which the contract model holds over the model, as here. A record that
        // holds itself is refused first, since a union that cannot be built may only hold one.
        private void Values(int first, IReadOnlyList<NamedTypeModel> types)
        {
            int Line(NamedTypeModel type)
            {
                var at = 0;
                while (types[at].Name != type.Name)
                    at++;
                return first + at;
            }

            if (ContractValueGraph.HoldingThemselves(types).FirstOrDefault() is { } record)
            {
                Refuse(Line(record), $"Record {record.Name} holds itself through record fields alone, with no list, nullable " +
                    "value or union on the way. No value of it could ever be built.");
            }

            if (ContractValueGraph.NeverBuilt(types).FirstOrDefault() is { } union)
            {
                Refuse(Line(union), $"Union {union.Name} has no case that can be built: each holds, through fields that are " +
                    "not nullable and not lists, a value that cannot be built. No value of it could ever be sent.");
            }

            var none = ContractValueGraph.NoBytes(types);
            foreach (var (line, at, item) in _lists.Where(list => none.Contains(list.Item)))
            {
                Refuse(line, $"At column {(at + 1).ToString(CultureInfo.InvariantCulture)}, a list's item is {item}, a record " +
                    "that is no bytes on the wire. Every item of a list is at least one byte, so that a list's count is " +
                    "never more than its message's length.");
            }
        }

        // The types are listed in the order they are first reached: the streams in order, then the members, and each
        // type before the types its fields reach. The walk keeps its own stack, as the walk that wrote the signature
        // does, so that a chain of types is not too long to read.
        private static void Order(
            IReadOnlyList<StreamModel> streams, IReadOnlyList<MemberModel> members, IReadOnlyList<NamedTypeModel> types,
            Dictionary<string, NamedTypeModel> listed)
        {
            var first = 1 + streams.Count + members.Count;
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var reaching = new Stack<IEnumerator<ValueTypeModel>>();
            reaching.Push(streams.Select(stream => stream.Type)
                .Concat(members.Where(member => member.Value is not null).Select(member => member.Value!.Type))
                .GetEnumerator());
            while (reaching.Count > 0)
            {
                if (!reaching.Peek().MoveNext())
                {
                    reaching.Pop();
                    continue;
                }

                var value = reaching.Peek().Current;
                while (value.Kind == ValueKind.List)
                    value = value.Item!;
                if (value.Kind != ValueKind.Named || !reached.Add(value.Name!))
                    continue;

                var next = types[reached.Count - 1];
                if (next.Name != value.Name)
                {
                    Refuse(first + reached.Count - 1, $"Type {next.Name} is listed where {value.Name} is first reached. " +
                        "The types are listed in the order they are first reached.");
                }

                var type = listed[value.Name!];
                reaching.Push(type.Fields.Concat(type.Cases.SelectMany(@case => @case.Fields)).Select(field => field.Type).GetEnumerator());
            }

            if (reached.Count < types.Count)
            {
                Refuse(first + reached.Count, $"Type {types[reached.Count].Name} is listed, and nothing in the contract " +
                    "reaches it.");
            }
        }

        private void Start(int line)
        {
            _line = line;
            _text = _lines[line];
            _at = 0;
        }

        private void End()
        {
            if (_at != _text.Length)
                Fail("the line ends here.");
        }

        private char Next() => _at < _text.Length ? _text[_at] : '\n';

        private bool Takes(string text)
        {
            if (string.CompareOrdinal(_text, _at, text, 0, text.Length) != 0)
                return false;

            _at += text.Length;
            return true;
        }

        private void Expect(string text)
        {
            if (!Takes(text))
                Fail($"`{text}` comes here.");
        }

        private string Digits()
        {
            var start = _at;
            while (Next() is >= '0' and <= '9')
                _at++;
            return _text.Substring(start, _at - start);
        }

        private void Number(int expected, string what)
        {
            var start = _at;
            var digits = Digits();
            if (digits != expected.ToString(CultureInfo.InvariantCulture))
            {
                _at = start;
                Fail($"this {what} is number {expected.ToString(CultureInfo.InvariantCulture)}: they are numbered from 0 in order.");
            }
        }

        // A name is ASCII: a letter, then letters, digits and underscores.
        private string Name()
        {
            var start = _at;
            if (Next() is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            {
                _at++;
                while (Next() is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_')
                    _at++;
            }

            if (_at == start)
                Fail("a name comes here: a letter, then letters, digits and underscores.");
            return _text.Substring(start, _at - start);
        }

        // The name of a contract, a named type or a union's case starts with an upper-case letter. Each word for a
        // built-in value starts with a lower-case one, and that is how a type's name is told from such a word.
        private string TypeName()
        {
            var start = _at;
            var name = Name();
            if (name[0] is not (>= 'A' and <= 'Z'))
            {
                _at = start;
                Fail($"`{name}` starts with a lower-case letter. The name of a contract, a type or a case starts with an upper-case letter.");
            }

            return name;
        }

        private void Fail(string message) => Refuse(_line, $"At column {(_at + 1).ToString(CultureInfo.InvariantCulture)}, {message}");

        private static void Refuse(int line, string message) => throw new Refused(new SignatureProblem(line + 1, message));
    }
}
