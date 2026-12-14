using System.Globalization;
using System.Text.Json.Nodes;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Tests.Conformance;
using Xunit;

namespace AdamE.Oahu.Generated.Tests.Sessions;

/// <summary>What a member call did on the C# side when it returned to the native side.</summary>
internal enum CallOutcome
{
    /// <summary>The method returned, or its task had completed.</summary>
    Returned,

    /// <summary>The method threw, or its task had failed: the core reported the failure to the host, not the screen.</summary>
    Failed,

    /// <summary>The method's task is still running.</summary>
    Running,
}

/// <summary>
/// Records one session of a generated exporter as the native side sees it: it is the screen's sink, and every native
/// call goes through it, so each step is a message the exporter sent, or a call the native side made, in the order they
/// happened. The bytes of a message are the exporter's; the bytes of an argument are written from the value's tree by
/// the wire format harness's codec, and the call checks that the real exporter accepted them. Each value's tree is read
/// back from the bytes by that codec, which also checks that they are a whole value of the type.
/// </summary>
/// <remarks>
/// A step happens inside another when the native side made it while that one was still on the stack: a message sent
/// while a subscribe or a call ran, or a call the native side made while a message was being delivered. A message sent in
/// a later pass of the loop is inside nothing. The recorder also keeps each keyed list as a native runtime would, with
/// the testing package's keyed-list check, which applies the core's own batch rules and takes the first batch after a
/// subscribe as the replay: it applies each batch all or nothing, and marks the batch a runtime must refuse, with the
/// operation it refuses and the rows that stay.
/// <para>
/// Every fact a file states is observed here, never taken from the script: a call's outcome from the failures the core
/// reported and the task the method returned, a close's <c>cancels</c> from the tasks the disposal cancelled, a list's
/// <c>rows</c> and <c>refused</c> from the bytes the exporter sent, and <c>inside</c> from what was on the stack. The
/// script says what it expects, and the recorder checks that what it saw is that.
/// </para>
/// </remarks>
internal sealed class SessionRecorder : IOahuSink, IDisposable
{
    private readonly OahuTestLoop _loop;
    private readonly OahuExporter _exporter;
    private readonly Stack<int> _inside = new();
    private readonly Dictionary<int, (RecordedList List, OahuKeyedListCheck<RecordedRow>? Check)> _lists = [];
    private readonly Dictionary<int, Task> _running = [];
    private readonly SortedSet<int> _subscribed = [];
    private readonly Func<int, IEnumerable<JsonNode?>> _items;
    private readonly Func<IReadOnlyList<Task>> _tasks;
    private Action<int, int>? _onMessage;

    /// <param name="loop">The loop the exporter runs on.</param>
    /// <param name="exporter">The exporter, not yet connected.</param>
    /// <param name="contract">Its contract.</param>
    /// <param name="items">
    /// The rows a keyed list of the view model holds, by its stream, as value trees: after each message of the list, the
    /// rows the recorder keeps for it must be these, so that the rows a file records are the view model's.
    /// </param>
    /// <param name="tasks">
    /// Every task the view model's methods have returned so far, in order: a call's own is the one it adds, the same task
    /// the exporter was given.
    /// </param>
    public SessionRecorder(
        OahuTestLoop loop, OahuExporter exporter, SessionContract contract, Func<int, IEnumerable<JsonNode?>> items, Func<IReadOnlyList<Task>> tasks)
    {
        _loop = loop;
        _exporter = exporter;
        _items = items;
        _tasks = tasks;
        Contract = contract;
        _loop.Run(() => _exporter.Connect(this));
    }

    public SessionContract Contract { get; }

    public JsonArray Steps { get; } = [];

    /// <summary>
    /// What the native side does when a message arrives, given the message's stream and step: a call made here is inside
    /// the message's delivery.
    /// </summary>
    public void OnMessage(Action<int, int>? reaction) => _onMessage = reaction;

    public void Subscribe(int stream, string? note = null)
    {
        _subscribed.Add(stream);
        Forget(stream);
        Native(Step("to-csharp", "subscribe", note, StreamFields(stream)), () => _exporter.Subscribe(stream));
    }

    /// <summary>
    /// The native side calls a member with the value's tree, or with none for a member that takes none. The recorder
    /// records the outcome it observes, which must be the one the script expects.
    /// </summary>
    public int Call(int member, JsonNode? value, CallOutcome expected, string? note = null)
    {
        var declared = Contract.Member(member);
        var bytes = declared.Type is null ? [] : VectorCodec.Encode(declared.Type, value);
        var step = Step("to-csharp", "call", note, MemberFields(declared));
        if (declared.Type is not null)
        {
            step["hex"] = Convert.ToHexStringLower(bytes);
            step["value"] = VectorCodec.Decode(declared.Type, bytes);
        }
        else
        {
            step["hex"] = "";
        }

        var index = Steps.Count - 1;
        var before = _tasks().Count;
        var inCall = _inside.Count > 0;
        Action call = () =>
        {
            _inside.Push(index);
            try
            {
                _exporter.Run(member, bytes);
            }
            finally
            {
                _inside.Pop();
            }
        };
        if (inCall)
            call();
        else
            _loop.Run(call);

        // What the call did, as the real exporter and the view model left it: a failure the core reported to the host, and
        // nothing to the screen; or the task the method returned, still running or done.
        var failures = _loop.TakeFailures();
        var started = _tasks().Skip(before).ToList();
        Assert.True(failures.Count <= 1, $"The call of member {member} reported {failures.Count} failures.");
        Assert.True(started.Count <= 1, $"The call of member {member} started {started.Count} tasks.");
        var outcome = failures.Count == 1 ? CallOutcome.Failed : started is [{ IsCompleted: false }] ? CallOutcome.Running : CallOutcome.Returned;
        Assert.True(outcome == expected, $"The call of member {member} at step {index} was {outcome}, and the script expects {expected}.");
        step["outcome"] = outcome switch
        {
            CallOutcome.Returned => "returned",
            CallOutcome.Failed => "failed",
            _ => "running",
        };
        if (outcome == CallOutcome.Running)
            _running[index] = started[0];
        return index;
    }

    /// <summary>The view model does something on the C# side, as the loop's work, outside any native call.</summary>
    public void ViewModel(string note, Action action)
    {
        Step("view-model", "change", note, []);
        _loop.Run(action);
    }

    /// <summary>A step the native side takes that crosses nothing, such as starting to collect an events stream.</summary>
    public void NativeOnly(string action, int stream, string note) => Step("native", action, note, StreamFields(stream));

    /// <summary>
    /// The native side closes the screen, as a native connection does: it unsubscribes each stream it subscribed, in
    /// the order of their numbers, which is the order a generated model opens them in; then the host disposes the
    /// exporter, which must cancel each call still running. The close records the calls whose tasks it saw cancelled.
    /// </summary>
    public void Close(string? note = null)
    {
        var step = Step("to-csharp", "close", note, []);
        var index = Steps.Count - 1;
        foreach (var (call, task) in _running)
            Assert.False(task.IsCompleted, $"The task of the call at step {call} ended before the close, as {task.Status}.");
        _loop.Run(() =>
        {
            _inside.Push(index);
            try
            {
                foreach (var stream in _subscribed)
                {
                    Step("to-csharp", "unsubscribe", null, StreamFields(stream));
                    _exporter.Unsubscribe(stream);
                    Forget(stream);
                }
            }
            finally
            {
                _inside.Pop();
            }

            _exporter.Dispose();
        });
        var cancels = _running.Where(running => running.Value.IsCanceled).Select(running => running.Key).Order().ToList();
        Assert.True(
            cancels.Count == _running.Count,
            $"The close left the calls at steps {string.Join(", ", _running.Keys.Except(cancels).Order())} running; disposing the exporter cancels each one.");
        step["cancels"] = new JsonArray([.. cancels.Select(call => (JsonNode)call)]);
        Assert.Empty(_loop.TakeFailures());
    }

    public void Receive(int stream, ReadOnlySpan<byte> message)
    {
        var declared = Contract.Stream(stream);
        var bytes = message.ToArray();
        var step = Step("to-native", "message", null, StreamFields(stream));
        var index = Steps.Count - 1;
        step["hex"] = Convert.ToHexStringLower(bytes);
        var value = VectorCodec.Decode(declared.Type, bytes);
        step["value"] = value;
        if (declared.Kind == "list")
            Apply(stream, step, (JsonArray)value!);

        if (_onMessage is null)
            return;
        _inside.Push(index);
        try
        {
            _onMessage(stream, index);
        }
        finally
        {
            _inside.Pop();
        }
    }

    public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");

    public void Dispose()
    {
        foreach (var stream in _lists.Keys.ToList())
            Forget(stream);
        _loop.Dispose();
    }

    // A native call: its step is on the stack while the exporter runs it, so what it sends is inside it.
    private void Native(JsonObject step, Action call)
    {
        var index = Steps.Count - 1;
        _loop.Run(() =>
        {
            _inside.Push(index);
            try
            {
                call();
            }
            finally
            {
                _inside.Pop();
            }
        });
    }

    private JsonObject Step(string direction, string action, string? note, IEnumerable<KeyValuePair<string, JsonNode?>> fields)
    {
        var step = new JsonObject
        {
            ["step"] = Steps.Count,
            ["direction"] = direction,
            ["action"] = action,
        };
        foreach (var (key, value) in fields)
            step[key] = value;
        if (direction == "to-native" || direction == "to-csharp")
            step["inside"] = _inside.Count > 0 ? _inside.Peek() : null;
        if (note is not null)
            step["note"] = note;
        Steps.Add(step);
        return step;
    }

    private Dictionary<string, JsonNode?> StreamFields(int stream) => new()
    {
        ["stream"] = stream,
        ["name"] = Contract.Stream(stream).Name,
    };

    private static Dictionary<string, JsonNode?> MemberFields(SessionMember member)
    {
        var fields = new Dictionary<string, JsonNode?> { ["member"] = member.Number, ["name"] = member.Name };
        if (member.Stream is { } stream)
            fields["edits"] = stream;
        return fields;
    }

    // Applies a batch to the list as a native runtime keeps it, all of it or none, and records the rows the list holds
    // after the message, which must be the view model's own unless a runtime refuses the batch. The first operation that
    // is not valid where it applies, by the check's rules, marks the message as refused, and the rows are then those it
    // had before.
    private void Apply(int stream, JsonObject step, JsonArray batch)
    {
        ApplyBatch(stream, step, batch);
        var rows = new JsonArray([.. Rows(stream)]);
        var items = new JsonArray([.. _items(stream)]);
        Assert.True(
            step["refused"] is not null || JsonNode.DeepEquals(rows, items),
            $"The rows kept for stream {stream} are {rows.ToJsonString()}, and the view model's are {items.ToJsonString()}.");
        step["rows"] = rows;
    }

    // Hands the batch to the stream's keyed-list check: the first batch after a subscribe is the replay, which attaches
    // a new check. A batch the check refuses is marked with the operation it refuses and the check's words, and the
    // rows stay those the check kept. A session ends at a refused batch, as a native runtime stops there.
    private void ApplyBatch(int stream, JsonObject step, JsonArray batch)
    {
        var row = ((BatchType)Contract.Stream(stream).Type).Row;
        IReadOnlyList<ListOp<RecordedRow>> operations = [.. batch.Select(operation => Operation(row, (JsonObject)operation!))];
        OahuKeyedListCheckException? fault = null;
        if (_lists.TryGetValue(stream, out var kept))
        {
            Assert.True(kept.Check is { FirstFault: null }, $"Stream {stream} sent a batch after one a native runtime refuses, which ends a session.");
            try
            {
                kept.List.Send(operations);
            }
            catch (OahuKeyedListCheckException exception)
            {
                fault = exception;
            }
        }
        else
        {
            var list = new RecordedList(operations);
            try
            {
                _lists[stream] = (list, OahuKeyedListCheck<RecordedRow>.Attach(list));
            }
            catch (OahuKeyedListCheckException exception)
            {
                fault = exception;
                _lists[stream] = (list, null);
            }
        }

        if (fault is null)
            return;
        step["refused"] = new JsonObject
        {
            ["operation"] = fault.Position,
            ["reason"] = fault.Message,
        };
    }

    // The batch's operation in the vector form, as a ListOp of the rows the recorder keeps.
    private static ListOp<RecordedRow> Operation(VectorType row, JsonObject operation)
    {
        var (kind, fields) = operation.Single();
        var at = (JsonObject)fields!;
        return kind switch
        {
            "clear" => new ListOp<RecordedRow>.Clear(),
            "insert" => new ListOp<RecordedRow>.Insert(Index(at, "index"), Row(at["item"])),
            "remove" => new ListOp<RecordedRow>.Remove(Index(at, "index")),
            "move" => new ListOp<RecordedRow>.Move(Index(at, "from"), Index(at, "to")),
            "replace" => new ListOp<RecordedRow>.Replace(Index(at, "index"), Row(at["item"])),
            _ => throw new InvalidDataException($"Unknown operation {kind}."),
        };

        RecordedRow Row(JsonNode? item) => new(VectorValues.RowKey(row, item), item?.DeepClone());
    }

    private static int Index(JsonObject operation, string name) => operation[name]!.GetValue<int>();

    // The rows the recorder keeps for a list stream.
    private IEnumerable<JsonNode?> Rows(int stream) =>
        _lists.TryGetValue(stream, out var kept) && kept.Check is { } check ? check.Rows.Select(each => each.Row?.DeepClone()) : [];

    // Ends the list of a stream the native side unsubscribed: a later subscribe has a replay of its own.
    private void Forget(int stream)
    {
        if (_lists.Remove(stream, out var kept))
            kept.Check?.Dispose();
    }

    /// <summary>A row the recorder keeps: its key and its value's tree.</summary>
    private sealed record RecordedRow(string Key, JsonNode? Row) : IOahuKeyed;

    /// <summary>
    /// The list as the exporter sent it, for the check: its replay is the first batch, delivered as the check subscribes,
    /// and each later batch is delivered as it arrives.
    /// </summary>
    private sealed class RecordedList(IReadOnlyList<ListOp<RecordedRow>> replay) : IOahuKeyedList<RecordedRow>
    {
        private IObserver<IReadOnlyList<ListOp<RecordedRow>>>? _observer;

        public IReadOnlyList<RecordedRow> Items => [];

        public void Send(IReadOnlyList<ListOp<RecordedRow>> batch) => _observer!.OnNext(batch);

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<RecordedRow>>> observer)
        {
            _observer = observer;
            observer.OnNext(replay);
            return new Unsubscriber(() => _observer = null);
        }

        private sealed class Unsubscriber(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }

    /// <summary>The session file: its contract, then its steps, one to a line.</summary>
    public string Text(string session, string about)
    {
        var root = new JsonObject
        {
            ["about"] = about,
            ["format"] = 1,
            ["session"] = session,
            ["contract"] = Contract.Name,
            ["hash"] = Contract.Hash.ToString("x16", CultureInfo.InvariantCulture),
            ["signature"] = new JsonArray([.. Contract.Signature.Split('\n').Select(line => (JsonNode)line)]),
            ["streams"] = new JsonArray([.. Contract.Streams.Select(stream => (JsonNode)new JsonObject
            {
                ["number"] = stream.Number,
                ["kind"] = stream.Kind,
                ["name"] = stream.Name,
                ["type"] = stream.Type.Text,
            })]),
            ["members"] = new JsonArray([.. Contract.Members.Select(member =>
            {
                var node = new JsonObject { ["number"] = member.Number, ["kind"] = member.Kind, ["name"] = member.Name, ["type"] = member.Type?.Text };
                if (member.Stream is { } stream)
                    node["edits"] = stream;
                return (JsonNode)node;
            })]),
            ["types"] = Contract.TypesNode(),
            ["steps"] = Steps.DeepClone(),
        };
        return VectorFileLayout.Format(root);
    }
}
