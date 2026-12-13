# Recorded sessions

Each `.json` file here is one session of a screen, recorded from the C# side: the native side's calls and the messages the [generated exporter](../../../docs/architecture.md#the-wire-format-and-the-fixed-interface) of the contract in [Contract.cs](Contract.cs) sent back, in the order they happened. A native runtime's generated model plays a file through a test port that stands in for the exporter, and checks that it decodes each message, applies it and sends each call as the file says. The files belong to no emitter. Every native runtime plays the same ones.

The C# test [`SessionTests`](../../analyzers/AdamE.Oahu.Generated.Tests/Sessions/SessionTests.cs) writes them. It drives the exporter the generator wrote for the contract, on Oahu's test loop, with a recording sink as the screen. Every message's bytes are what that exporter sent. A call's bytes are written from the value with the [wire format harness](../wire-format/README.md)'s codec, and the real exporter decoded them: the test checks what each call did. The test fails when a file is not what it records now. Run it with `OAHU_WRITE_SESSIONS=1` to write the files, then review the change. Under CI, that variable is refused. Nothing in a file depends on the time, the machine or the order of a hash, so a file is the same wherever it is recorded.

## The files

`SessionViewModel.lifecycle.json` covers each kind of stream and member:

- the replay of a state, an editable and a keyed list, and later messages;
- edge values of each type, such as the smallest `int`, the largest `long`, a NaN, negative zero, an empty string, text outside the Basic Multilingual Plane, the first and last instants and the shortest and longest durations;
- each keyed-list operation, a clear, and two batches sent as one message;
- a member called while the keyed list's replay is being delivered;
- an edit the view model settles otherwise, and one it settles as proposed;
- events sent before the native side collects them, and after;
- unit events;
- a method's optional argument, absent and present;
- a method that is still running when the screen closes, which the close cancels;
- a method that throws;
- a close as the last step, which unsubscribes each stream.

`SessionViewModel.refused-batch.json` covers a keyed-list batch that a native runtime refuses. Its view model's list is not Oahu's own, so the exporter sends a batch that inserts a key the list already has. A native runtime applies none of it, keeps its rows and reports a fault to the port. A fault ends the app, so this session ends there, with no close.

## The format

A file is JSON in ASCII, laid out as the wire format's `vectors.json` is: every character outside ASCII is a `\u` escape, and each element of a top-level array is on one line. The top-level object has these fields, in this order:

| Field | Holds |
| --- | --- |
| `about` | A sentence that points here. |
| `format` | The format's version, `1`. A player refuses a version it does not know. |
| `session` | The session's name, as in the file's name. |
| `contract` | The contract's native name. |
| `hash` | The contract's hash, as 16 lowercase hex digits. A player checks that its generated code has the same hash. |
| `signature` | The contract's [canonical signature](../../../docs/contract-model.md#the-canonical-signature), one line to an element. |
| `streams` | Each stream: its `number`, its `kind` (`state`, `editable`, `events` or `list`), its `name` and the `type` of its messages. |
| `members` | Each member: its `number`, its `kind` (`edit` or `method`), its `name`, the `type` of its argument, or `null` for a method with no value, and for an edit the stream it `edits`. |
| `types` | The contract's records, enums and unions, in the form of `vectors.json`'s `types`. |
| `steps` | The steps of the session, in order. |

Numbers are the data. A player finds a stream or a member by its number. The names are there for people.

A type is a type expression of the [wire format vectors](../wire-format/README.md#types). A keyed list's messages are batches of its rows, so its type is `batch<Row>`. An events stream of no value has the type `unit`.

### Steps

Each step has a `step`, its index in the array, a `direction` and an `action`. It may have a `note`, a sentence for people, which a player ignores.

| Direction | Action | Fields | What happened |
| --- | --- | --- | --- |
| `to-csharp` | `subscribe` | `stream`, `name`, `inside` | The native side subscribed to the stream. |
| `to-csharp` | `unsubscribe` | `stream`, `name`, `inside` | The native side unsubscribed. A close unsubscribes each stream, inside the close, in the order of their numbers. |
| `to-csharp` | `call` | `member`, `name`, `edits` for an edit, `inside`, `hex`, `value` unless the member takes no value, `outcome` | The native side ran the member with these bytes. |
| `to-csharp` | `close` | `inside`, `cancels` | The native side closed the screen: it unsubscribed each stream, which the steps inside the close are, and then the host disposed the exporter. |
| `to-native` | `message` | `stream`, `name`, `inside`, `hex`, `value`, and `refused` for a batch a runtime refuses | The exporter sent these bytes on the stream. |
| `native` | `collect` | `stream`, `name` | The native side started to collect an events stream. Nothing crosses. |
| `view-model` | `change` | `note` | The view model changed something on the C# side. Nothing crosses; what it sent follows as messages. |

- **`hex`** is the bytes, as lowercase hex with no separators. `""` is no bytes: a member with no value, or a unit event.
- **`value`** is the value the bytes hold, as a vector of `vectors.json` writes a value of the step's type: a long as a decimal string, a double as its bit pattern, a batch as its operations, and so on. A player that cannot read JSON values does not need to. It can decode `hex` with its generated codec, write the value again and compare the bytes. A batch's value is a list of operations, so a player can check that each was applied.
- **`inside`** is the index of the step that was still running when this one happened, or `null`. A message is inside the subscribe or call that sent it before returning, as a replay is. A call is inside the message whose delivery made it, as a call the native side makes while it applies a replay is. A message sent in a later pass of the C# loop is inside nothing. A player that cannot make a call inside a delivery, as when the delivery is a replay inside the model's opening, makes it right after.
- **`outcome`** is what the call did on the C# side when it returned: `returned`, `failed` or `running`. A method that throws is `failed`: the core reports the failure to the app's host, and the screen hears nothing of it, so the session goes on. A method whose task has not ended is `running`. What a call changed and sent before it returned follows it as messages inside it, such as the settled value of an edit.
- **`cancels`** lists the calls still running at a close, by step. The close cancels each. A cancellation the close caused is not reported anywhere, so the screen sees nothing of it either.
- **`refused`** marks a keyed-list batch that a native runtime must refuse whole: `operation`, the index in the batch of the first operation that is not valid where it applies, `reason`, a sentence for people, and `rows`, the rows the list still holds, which are the rows it had before the batch. The runtime applies none of the batch and reports a fault to the port, as [Batches](../../../docs/contracts.md#batches) says.

### Events and collectors

An events message has no replay. A message that arrives before the native side collects the stream waits for the first collector, as the [Kotlin collectors' rules](../../../docs/architecture.md#collecting-events-in-kotlin), which Swift follows too, say. So at a `collect` step the player starts its first collector, and that collector receives each events message of the stream since the subscribe, in order, then each later one. A notice the view model published before the native side subscribed was not sent, as events replay nothing: a `view-model` step says so, and no message follows it.

## What a player checks

For each file, through its generated model on a test port:

1. The hash is the hash of its generated code.
2. At each `subscribe` and `unsubscribe`, its model made that port call, and at each `call` it ran that member with exactly those bytes. A generated model subscribes every stream when it opens, in the order of their numbers, and both sessions start so. At a `close`, the player closes the model, which makes the unsubscribes inside it.
3. At each `message`, the port delivers the bytes. The model decodes them without an error and with no bytes left over. Writing the property again with the generated writer gives the same bytes, and for a keyed list each row of the batch is applied in order.
4. At a `refused` message, the model reports a fault to the port, and the list still holds `rows`.

## What the files do not cover

- Bytes that are not a value of their type. Those are the wire format vectors' reject vectors.
- A fault the C# side finds in a call, such as an argument that does not decode. A native model writes its arguments with its generated codec, so it never sends one.
- The C# side of a failure, a cancellation or a fault: the exception, its message and which handler of the host receives it. These are the core's own tests.
- Timing: how many passes of the loop happen between steps. The files keep only the order, and what happened inside what.
