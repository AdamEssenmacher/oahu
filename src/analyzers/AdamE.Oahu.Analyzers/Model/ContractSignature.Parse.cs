using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// Reading a signature back. Only the text <see cref="Of"/> writes is read: whatever is read writes back to the same
/// text, character for character, so the hash of a signature that was read is the hash of the contract. The reader
/// holds the signature's grammar and its one way of writing a model, and none of the contract model's other rules: Oahu
/// writes a signature from a model the builder accepted, and what generates from a signature checks the rules its own
/// output needs.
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

    /// <summary>
    /// Reads one named type's line of a signature, as <see cref="Line"/> writes it, or null when the text is not one.
    /// The types its fields name are not looked for, as there are no other lines.
    /// </summary>
    internal static NamedTypeModel? ParseLine(string line)
    {
        try
        {
            return new Reader(line).TypeLine();
        }
        catch (Refused)
        {
            return null;
        }
    }

    private sealed class Refused(SignatureProblem problem) : Exception(problem.Message)
    {
        internal SignatureProblem Problem { get; } = problem;
    }

    private sealed class Reader(string signature)
    {
        private readonly string[] _lines = signature.Split('\n');

        // Each use of a named type, with the line it is on, counted from 0.
        private readonly List<(int Line, string Name)> _used = [];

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
                    if (listed.ContainsKey(type.Name))
                        Refuse(line, $"Type {type.Name} is listed twice.");

                    listed.Add(type.Name, type);
                    types.Add(type);
                }
                else
                {
                    Fail("a line is a stream, a member or a type, and starts with `stream `, `member ` or `type `.");
                }

                End();
            }

            Edits(streams, members);
            foreach (var (line, used) in _used)
            {
                if (!listed.ContainsKey(used))
                    Refuse(line, $"Type {used} is used, and no line lists it.");
            }

            Order(streams, members, types, listed);
            return new ContractModel(name, streams.ToImmutable(), members.ToImmutable(), types.ToImmutable(), "", "", false);
        }

        // The signature's one line, which is a named type's.
        internal NamedTypeModel TypeLine()
        {
            Start(0);
            if (!Takes("type "))
                Fail("a type's line starts with `type `.");
            var type = NamedType();
            End();
            return type;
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

            // A version is written as a number is, without a 0 before it: one that has one is no version, and is not
            // another version than this.
            if (version.Length > 1 && version[0] == '0')
            {
                _at -= version.Length;
                Fail(starts);
            }

            if (version != Version.ToString(CultureInfo.InvariantCulture))
            {
                Refuse(0, $"{OtherVersion}{version}, and this reads version " +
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
                return new StreamModel(number, kind, name, Type());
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
                    value = new ParameterModel(parameter, Type());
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
                if (Next() != '}')
                {
                    do
                    {
                        var @case = TypeName();
                        Expect(" {");
                        var fields = Fields();
                        Expect("}");
                        cases.Add(new CaseModel(@case, fields, ""));
                    }
                    while (Takes(", "));
                }

                Expect("}");
                return new NamedTypeModel(
                    NamedKind.Union, name, ImmutableArray<FieldModel>.Empty, cases.ToImmutable(), ImmutableArray<string>.Empty, keyed, "", false);
            }

            if (keyed)
                Fail($"`{KeyedWord} ` is before `record {{` or `union {{`. A row is a record or a union.");

            if (Takes("enum {"))
            {
                var members = ImmutableArray.CreateBuilder<string>();
                if (Next() != '}')
                {
                    do
                        members.Add(Name());
                    while (Takes(", "));
                }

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

            do
            {
                var name = Name();
                Expect(": ");
                fields.Add(new FieldModel(name, Type()));
            }
            while (Takes(", "));
            return fields.ToImmutable();
        }

        // A value's type: a word, a named type's name, or "list<", a type and ">", each with "?" after it if it is
        // nullable. Lists are counted as they open, so one list too many is refused where it starts, however many
        // more there are after it: the model cannot hold a deeper type.
        private ValueTypeModel Type()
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

            type = type! with { IsNullable = Takes("?") };
            for (; lists > 0; lists--)
            {
                Expect(">");
                type = new ValueTypeModel(ValueKind.List, Takes("?"), type);
            }

            return type;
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
