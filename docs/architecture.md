# Architecture

> **Status:** this page describes the design Oahu is being built to. The code arrives in small pull requests in the order set out in the [roadmap](roadmap.md), and until a part has landed, the types named here do not exist yet. Type names are the planned ones and may change before they ship. Sections will link to code as it lands.

## The central idea

Oahu keeps an app's view models in C# and writes each screen in the platform's own UI toolkit: SwiftUI on iOS, Jetpack Compose on Android. The two sides meet at a **contract**, and everything between them is generated.

A **contract** is a C# interface marked `[OahuContract]`. It declares what a screen can observe and what it can ask for, and nothing else:

```csharp
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }
    void Increment();
}
```

A contract has **streams**, which carry values from the view model to the screen, and **members**, which the screen calls.

| Stream | Carries |
| --- | --- |
| `IOahuState<T>` | The current value and subsequent changes. |
| `IOahuEditable<T>` | A current value that the screen can also change, such as the text of a field. |
| `IOahuEvents<T>` | Occurrences with no current value. Nothing is replayed, except that `EventSource<T>` can hold what is published before its first observer, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. |
| `IOahuKeyedList<T>` | A list of rows with stable keys, sent as inserts, removes, moves, replacements and clears. |

A member is a **method**, returning `void` or `Task` and taking at most one value, or an **edit** to an editable. A `Task` method may also take a trailing `CancellationToken`. [Methods](contracts.md#methods) gives the rules for methods. Members return nothing to the screen. A screen learns the result of a call the way it learns everything else: from the streams.

The values in a contract are immutable: booleans, the numbers `int`, `long` and `double`, strings, instants (`DateTimeOffset`), durations (`TimeSpan`), colors (`OahuColor`), enums, records, unions of records, nullable values and lists of these, which are Oahu's own list type, `OahuList<T>`. Two values are equal when C# says they are: a record compares field by field and a list item by item, as [Equality](contracts.md#equality) says. [Contracts](contracts.md) lists them and the rules they follow.

The **view model** is an ordinary C# class that implements the contract. It knows nothing about its screen (it cannot tell whether one is attached, visible or covered) and it runs in a plain unit test with no device.

From the contract, Oahu generates both halves of the **seam**:

- In C#, an **exporter**: it subscribes to the view model's streams, encodes each value to bytes, and decodes and runs incoming member calls. A source generator writes it during compilation.
- In Swift or Kotlin, a **model**: an observable object with the contract's shape, which decodes the bytes and encodes member calls. A build step writes it into the app's native library.

The **screen** is hand-written native code that renders the model, in a file the app owns. On iOS it is a SwiftUI view. It has the whole toolkit available, runs in Xcode previews without .NET, and never touches bytes or the bridge.

The **host** is the Oahu package for one platform, such as `AdamE.Oahu.iOS`. It connects a view model to its native screen inside a .NET app for that platform.

Neither side is bound to the other by hand. Oahu binds one small, fixed interface per platform, once, and the same interface serves every contract.

## The path of one change

```mermaid
flowchart LR
    VM[View model] -->|sets a source| L[Loop]
    L -->|delivery turn| E[Exporter]
    E -->|bytes| P[Port]
    P -->|fixed interface| C["Connection (the sink)"]
    C -->|decode, then apply| M[Model]
    M --> S[Screen]
    S -. calls a member .-> M
    M -. bytes .-> P
    P -. bytes .-> E
    E -. decode and run .-> VM
```

1. **Set.** A view model holds a **source** for each stream (`StateSource<T>`, `EditableSource<T>`, `EventSource<T>`, `KeyedListSource<T>`) and changes it. The source's current value changes at once. Setting a state or an editable to its current value publishes nothing. A state can also be **derived** from other sources, and then follows them.
2. **Deliver.** The **[loop](loop.md)** (`OahuLoop`) notifies observers in a later **delivery turn**, never while the code that changed the value is still running. A delivery turn is one drain of the loop's queue. The loop normally posts the turn to the UI thread for a later pass. An outermost exporter call, including `CreateScreen`, drains queued changes before control returns to its caller. This also happens when the provider's hash check throws. A turn runs until the queue is empty, so a change an observer makes during a turn is delivered in that same turn, except what an event source publishes while it waits for its release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. The [loop](loop.md#delivery-turns) checks for feedback after 100 rounds. Each turn allows up to 1,000,000 observer deliveries and up to 1,000,000 new operations queued for observers by `KeyedListSource<T>` instances throughout the drain and while a built-in source's synchronous replay callback is running before the drain. Within a turn, sources deliver in the order they first changed since the last turn. A change to a state made while it has no observers does not count towards this order. An event source that waits to release the occurrences it held for its first observer keeps its order within itself only, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. What an observer receives depends on the stream:
   - A **state** or an **editable** delivers the value that is current when its delivery starts, and only if it differs from the last value that observer received. Several changes are one message. A change and its reversal are none.
   - A **keyed list** normally delivers every operation applied since the observer's last delivery, in order, as one batch. If the turn exceeds the keyed-list operation limit, the loop drops outstanding deliveries even though the valid batch that exceeded the limit has already changed the source's rows.
   - **Events** are never merged. Each is delivered once.
3. **Encode.** The exporter writes the value in the **wire format** and hands the bytes to the **port**, the C# object the native side holds.
4. **Cross.** The port passes the stream's number, a pointer and a length to the screen's native **sink**. Each screen has one sink for all its streams: its **connection**, the native object that sits between the port and the model. The bytes are valid only during the call. Nothing is retained and nothing is marshalled per field.
5. **Apply.** The connection decodes the whole message first and applies it to the model only if it decoded completely, so the model is never left half-updated. A message that does not decode is a fault. The toolkit's own observation then redraws the screen.

A member call takes the same path in reverse: the model encodes the argument, the port hands the bytes to the exporter, and the exporter decodes them and calls the view model. Everything that call changes before it returns to its caller (for an `async` method, up to its first `await` of something not already complete) reaches the screen before the outermost native call returns. After its own action has returned, a screen does not show the state from before it. A call the screen makes from a message callback is nested. If a delivery turn is running, its changes are delivered later in that turn. Otherwise the outermost native call that encloses the message, such as an outermost subscription or screen creation replaying current values, drains them before it returns. A message that a custom source sends outside both a turn and a native call has no drain after it: the loop posts a delivery turn, and another native call can drain the changes before that turn runs. An event source that is waiting to release occurrences held for its first observer delivers new occurrences only after that release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says.

When a screen subscribes, it normally receives the current state, editable values and keyed-list contents before the call returns, so it can draw with its data. Oahu's built-in sources, including derived states, skip the replay callback if the loop has faulted during the running turn or a delivery limit prevents the callback. See [State and events](contracts.md#state-and-events).

## Other operations

- **Edits.** A native model does not take an edited value for itself. It sends the edit and shows only what the view model publishes. The view model may accept the value, change it or refuse it, and must settle on one of these before its handler returns. If the value the view model settles on differs from the one it held, it is published, and reaches the screen before the outermost native call returns, as [the path of one change](#the-path-of-one-change) describes for any member call. If it is the same, nothing is published and the screen goes on showing the value it already had. That is what a refusal looks like, and also a change that lands back on the current value, such as text cut down to a length it already had. With edit verification enabled, the exporter checks the settlement as far as it can see it and accepts both cases: once what is being delivered has reached the screen, the value it last sent for the editable must equal the editable's `Current`. A mismatch is a fault, as [Editable values](contracts.md#editable-values) says. An exception from the view model's edit handler is a failure, as from a method.
- **Showing a screen.** A host shows a screen in one of two ways. As a **container**, it gets a platform view controller that holds the screen. As a **mount**, the view model is connected and registered under an ID, and the app's own native view hierarchy places it. A mounted screen is an ordinary view in that hierarchy, so native navigation, transitions and environment values work between Oahu screens as they do between any two views. Oahu has no navigation layer of its own.

  For a container, the host calls `exporter.CreateOwnedScreen(provider, closeScreen, owned)` first. It then calls `screen.CreateContainer(createController, releaseUnreturnedController)` on the returned owner. The platform adapter receives the checked native handle. When `CreateContainer` returns, the host owns the controller and can present it. Keep the screen owner until dismissal and dispose it to close the screen. Each screen can create one container.

  If the factory throws, the adapter must first release anything it built, and the owner requests screen close. If it returns null, the owner requests screen close and the host receives `InvalidOperationException`. If the factory succeeds but the screen closes or the loop ends before handoff, teardown calls `releaseUnreturnedController` once on the UI thread before closing the native handle. Supply a no-op when the controller needs no separate cleanup. A creation error from the factory reaches the host. A close during creation reaches it as `ObjectDisposedException`, even if the loop has also ended. The end of the loop alone reaches it as `InvalidOperationException`. Any cleanup errors reach the failure sink in teardown order. The usual deferred-close and shutdown rules apply.

  For a mount, call `screen.RegisterMount(register, unregister)` on the owned screen. The native registry stores the handle and returns its ID, a positive `long`, and `RegisterMount` returns an `OahuMount` whose `Id` is that ID. Pass the ID to the native view and keep the mount, or the owner, until unmount. Disposing the mount closes the screen as disposing the owner does, and either calls `unregister(id)` once before closing the handle. Oahu calls `unregister(id)` once, when the screen's close is requested, even if the rest of the close waits for a later pass, or, if the close was requested before `register` returned, when the close runs. The ID stops resolving once `unregister` has removed the registry entry. Oahu does not call it again after it throws, so `unregister` must remove the entry even if it then throws, or the ID keeps resolving. The same cleanup runs if close or shutdown occurs during registration after the registry produces an ID. If the registry throws before returning an ID, it must undo any partial insertion. If it returns an ID that is not positive, the owner requests screen close without removing that ID, and the host receives `InvalidOperationException`. Each screen can be presented once, as a mount or a container.

  The mount belongs to whoever the host hands it to, and that holder closes it. A mount lives as long as its registration, not as long as a mount view: a native mount view appearing or disappearing does not close the screen. A mount raises no event when another holder or the exporter closes the screen; a holder that needs to know reads `State`.

  `OahuMount` is in the `AdamE.Oahu` namespace, so a view model can hold the mounts of the child screens it composes without naming the platform's handle type. The view model publishes each child's ID in its own contract values, and its native screen draws a mount view for that ID.

- **Teardown.** Closing a screen ends the native side first, then the exporter, then whatever the host owns for the view model. Streams the screen is still subscribed to when its exporter ends are unsubscribed then, quietly. A `Task` method that takes a cancellation token and is still running sees it cancelled. Failures during teardown are collected and reported together; one failure does not stop the rest. A screen closed from inside a native call is torn down in a later pass of the UI thread's run loop, except that, once registration has returned, its mount's `unregister(id)` runs at once.

  A platform host can call `exporter.CreateOwnedScreen(provider, closeScreen, owned)` and use the returned owner's `Handle` to show the screen. Ownership transfers when the call succeeds. If it throws, the caller still owns the exporter and the optional disposable supplied for the view model. If the exporter is disposed during creation and the provider returns a handle, Oahu closes that handle and throws `ObjectDisposedException`. A close deferred by an enclosing native call can be retried through the exporter at shutdown. After ownership transfers, dispose the owner on the UI thread to close the screen. Disposing the exporter, or the mount, requests the same ordered close as disposing the owner, including removal of the mount. The host supplies its native cleanup as `closeScreen`, and the owner invokes it once. The exporter stops sending to that screen before native close begins, even if the callback pumps the dispatcher. It unsubscribes and cancels the token after native close. Repeated requests, through any of them, close each resource once. Exceptions from removing the mount, closing the native handle, cancelling the screen's token, and disposing the host's resource reach the failure sink in one `AggregateException`, in teardown order. An exception the loop has already reported as a fault, such as one a callback raised as a fault and then threw, reaches the fault sink only and is left out of that report. An invalid stream implementation still reports a fault through the exporter.

  A close requested during a native call waits for that call to return and for a later dispatcher pass. Until that pass starts closing the screen, it can still subscribe, receive messages and run members as usual, but, once registration has returned, `unregister(id)` runs on the UI thread inside the call that requested the close, so once it has removed the registry entry no native view newly finds a screen that is closing. A close requested during registration calls it when the close runs. For a view that already resolved the ID, the screen stays live until the close runs; what that view goes on drawing after the close is the native runtime's matter. Code that `unregister` runs reads the mount's `State` as `Closing`, and a request to close the same screen starts nothing new. If `unregister` throws, the request does not; the exception is reported first in the teardown's `AggregateException` when the close runs, unless the loop has already reported it as a fault, which reaches the fault sink only, and `unregister` is not called again, so an entry it left in place still resolves. If the close never runs, because shutdown left no pass and the host did not call `Dispose()` again, the exception is never reported: Oahu holds it for that close. An accepted close can still run on the UI thread after the loop has stopped delivering work. If shutdown leaves no dispatcher pass to run it, the host keeps the owner, or the mount, and calls `Dispose()` again on the UI thread after the loop ends and native calls return.

  A mount's `State` follows its screen, however the close was requested: through the mount, the owner or the exporter, or by a pass after the loop ends. It is `Open` until a close is requested, and never again after that. It is `Closing` while a requested close waits for a later dispatcher pass, with its mount's `unregister(id)` already called. `Closed`: the close has begun on the UI thread and will not run again. It is final. Teardown may still be running when code it calls reads this state; work that must follow teardown goes in `owned`. So after `Dispose()` returns, a mount reads `Closed` if the close began then, or `Closing` if it waits, and `Closing` once the loop has ended with no pass left is the case for calling `Dispose()` again. The state says whether the close has begun, not whether it succeeded: teardown failures still reach the failure sink. Read it, and dispose the mount, on the UI thread. As for a source's `Current`, a read of `State` on another thread is not checked, while `Dispose()` on another thread reports a fault. Its `Id` can be read on any thread. Once a mount has read `Closed` it lets go of its screen, so a view model that keeps a closed mount keeps nothing of that screen.

  Work that must follow teardown goes in the `owned` disposable given to `CreateOwnedScreen`. It runs last and once, also after a deferred close, outside any native call, and while the loop still takes work it can present a new screen. There is no other way to attach work to a close. Because a view model is screen-blind, the child mounts it holds are closed by what the host passes as `owned` for the parent's screen, typically the view model's own disposal.

- **Failures and faults.** A method that throws, or whose `Task` fails or is cancelled, is a **failure**: it is reported to the host, and the app continues. The one exception is an `OperationCanceledException` from a method that takes the screen's cancellation token, once the screen's close has cancelled it, which is expected and is not reported. A broken rule of the seam is a **fault**, such as a change made off the UI thread, bytes that do not decode, or an exception from an observer. Two rules hold in every runtime: a fault never unwinds across the bridge, and it is never swallowed, so the app ends. Every runtime ends the process where the fault is raised. In C# and Kotlin a fault often starts as an exception, which must not cross native frames: the core catches it where it called the code that threw, reports it once, and has the host end the process by a call on the same thread, as [The loop](loop.md#faults) describes. Nothing is thrown further and nothing is posted. In Swift the connection reports each fault it detects to the port, synchronously on the thread where it detected it. The port reports it to the host once, and the host normally ends the process inside that call. If the call returns, as a test or preview port's does, Swift stops where the fault was detected, without unwinding. For example, if a message does not decode, the report and the stop both come inside the call from C#. For a decoded [keyed-list batch](contracts.md#batches) whose operations are invalid, the connection calls the port while the sink is still receiving the batch, with a diagnostic identifying the failing operation and the list size at that step. On Kotlin the core ends the process through the host as usual.

## The wire format and the fixed interface

A message is the bytes of one value and nothing else. There is no header, tag or schema in it, because both sides are generated from the same contract.

- A `bool` is one byte. An `int` or a `long` is zigzag-encoded and then written as a variable-length integer; counts, lengths and indexes are variable-length integers without the zigzag step. A `double` is eight bytes, little-endian. No other numeric type can cross the seam. A string is a byte count followed by strict UTF-8.
- An instant is milliseconds since the Unix epoch in UTC, rounded down, encoded as a `long`. Its offset is not carried. A duration is a count of 100-nanosecond ticks, encoded as a `long`. A color is four bytes: red, green, blue, alpha.
- A record is its fields in order. An enum is its index. A union is its case index followed by that case's fields. A nullable value is a presence byte followed by the value. A list is a count followed by its items. A method with no argument sends no bytes. Records and unions nest at most 64 deep, so every platform rejects the same too-deep values with an error instead of running out of stack.
- A keyed-list message is a batch of operations (insert, remove, move, replace, clear), applied all together or not at all: a count, then each operation's tag and its indexes and row, as [Keyed-list batches](wire-format.md#keyed-list-batches) says. A list's current content is replayed as a clear followed by one insert for each row.

The **contract hash** is a 64-bit hash of the contract's canonical signature: every stream, member and type, by name and in order, prefixed with the format version. [The contract model](contract-model.md) gives the signature and the hash. Both halves of the seam carry it: the screen provider reports the hash it was generated for, and an exporter is given its contract's native name and hash when it is built, and exposes them. The core compares the two hashes when a host connects a screen and refuses a mismatch with an error that names the contract and both hashes, so the two halves cannot drift apart silently. The core makes the check once when the host uses `CreateScreen`. The lower-level `Connect` method takes a sink directly and has no provider hash to compare. Compatibility is lockstep: the app's C# and native code are built together from one contract.

In C#, a host calls `exporter.CreateScreen(provider)` on the UI thread. The host adapts one native screen provider to [`IOahuScreenProvider<TScreen>`](../src/core/AdamE.Oahu/Hosting/IOahuScreenProvider.cs). The core reads its hash once. On a match, the adapter receives the exporter, wraps it in the platform port, and creates the native screen. The host receives the provider's screen handle. On a mismatch, the call throws `InvalidOperationException` to the managed host with the contract name and both hashes in the 16-digit hexadecimal form used by the contract vectors. The host can try the same exporter with the correct provider. During the hash read, a call to attach a sink, subscribe, unsubscribe or run a member on this exporter has no effect. If one of those calls occurs, the core refuses creation even if the hashes match. A rejected exporter stays guarded through the enclosing delivery and its pending edit checks. If a nested observer faults and the fault sink returns, the loop drops pending edit checks and keeps the exporter guarded while the active callback finishes. When a provider creates another screen, or creation runs inside a delivery turn, the host can retry after that enclosing delivery ends if the loop still takes work. Once the exporter has been handed to the adapter for creation, another screen needs its own exporter.

A screen can subscribe or call a member as the provider creates it. States, editables and keyed lists normally replay their current values during subscription. An event stream has no current value to replay. An event source holding occurrences for its first observer releases them in a later pass of the run loop, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) describes. Outermost creation drains delivery and checks editable identity before returning the screen handle. With `AdamE.Oahu.VerifyEditSettlement` enabled, it also verifies the settled values. Nested creation leaves delivery and these checks to its enclosing call or turn.

The **fixed interface** is the only thing Oahu binds between .NET and native code. On iOS it is four Objective-C protocols and one class:

| Protocol | Implemented by | Does |
| --- | --- | --- |
| Port | C# | Takes the screen's sink, subscribes and unsubscribes a stream, runs a member, receives the report of each fault the native side detects |
| Sink | Native, the connection | Receives each message, with the number of the stream it belongs to |
| Screen provider | Native, generated | Reports the contract hash it was generated for, and creates the screen for a port |
| Screen handle | Native | Holds the created screen and closes it |

The class is the native **mount registry**, which issues positive `long` mount IDs that it never issues again within the process, and resolves them for the app's views.

The host finds an app's screen provider by a class name derived from the contract, so an app's native library is never bound. Android has the same shapes over JNI, with a `ByteBuffer` in place of the pointer.

### The Swift fixed interface

The [Swift package](../src/swift/OahuRuntime/Sources/OahuRuntime/OahuPort.swift) declares the port and the sink as Objective-C protocols. Their Objective-C names are fixed, because the .NET host binds them by those names. Both refine the `NSObject` protocol (`NSObjectProtocol` in Swift). Stream and member numbers are `Int32`; a message's bytes are a pointer and an `Int` length, valid only during the call. The length is never negative, and the pointer may be null only when the length is zero; a null pointer with a nonzero length is a fault.

| Protocol | Selector | Swift signature |
| --- | --- | --- |
| `OAHUPort` | `connectSink:` | `func connect(_ sink: OahuSink)` |
| `OAHUPort` | `subscribeStream:` | `func subscribe(_ stream: Int32)` |
| `OAHUPort` | `unsubscribeStream:` | `func unsubscribe(_ stream: Int32)` |
| `OAHUPort` | `runMember:bytes:length:` | `func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int)` |
| `OAHUPort` | `reportFault:` | `func reportFault(_ message: String)` |
| `OAHUSink` | `receiveStream:bytes:length:` | `func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int)` |

### The Swift connection

The [connection](../src/swift/OahuRuntime/Sources/OahuRuntime/OahuConnection.swift) is a main-actor class and the screen's one sink. Creating it with `OahuConnection(port:)` gives the port the connection as its sink. The host must own the port until the screen closes. The connection holds the port weakly, as in Kotlin, so the managed exporter can own the sink without keeping itself alive through the screen. Once the screen has closed, running a member, unsubscribing, closing again and receiving a message do nothing. Once the port is gone, running a member and receiving a message do nothing, and unsubscribing and closing end the remaining handlers without calling the port. Opening a stream in either case is a fault.

The connection installs each stream's handler before subscribing, so replay can arrive within the subscribe call. A stream whose kind has a current value, a state or a keyed list, must receive its replay during that call, and the stream must still be open and the screen not closed when the call returns. The connection copies each message, decodes the whole of it and checks for trailing bytes before applying it. A handler can refuse a message while decoding it, as a keyed list refuses an invalid batch; the refusal is reported inside the delivery that carried the message. Messages are applied in the order they arrived: each message takes its place in that order when its delivery begins, before it is decoded. A message that arrives while another is being applied, as when a handler runs a member and the port delivers within that call, is decoded at once and applied after the current apply returns. A message that arrives while another is being decoded, as when a decoder runs a member, is decoded at once too and applied after the message being decoded, at any depth and for any stream. A message waiting to be applied is dropped if its stream is unsubscribed first, and closing the screen drops every message waiting to be applied, of every stream. A message whose decoder ends its own stream or closes the screen is not applied, and the messages that arrived after it apply without waiting for it. A stream opened during an apply is subscribed at once, and its replay is applied after the current apply.

`run(_:_:)` encodes each call into its own buffer, so a nested call cannot overwrite the outer call's argument. A write the wire format refuses is a fault in the codec: the member does not run. After close, `run` does nothing.

`unsubscribe(_:)` ends the stream's handler at once and then detaches the stream from the port; a message for the stream during that call is ignored. A message for a stream that is not open, never opened or already detached, is a fault, as in Kotlin. `close()` ends every handler, then runs each stream's finishing step, then unsubscribes the streams in the order they were subscribed. `isClosed` then returns true. A second close, and a close from the port during an unsubscribe, do nothing more. After close the connection calls the port only to report a fault.

These are faults: a message for a stream that is not open; a message that does not decode, has bytes left over or that its handler refuses; null bytes with a nonzero length; a negative length; a message received off the main thread; opening a stream after the screen closed, while it is already open or still ending, or after the port was released; a missing replay; a stream that ended, or a screen that closed, during its replay; and a refused argument. The sink's entry point is not isolated to the main actor, so it checks the thread itself and can report from the wrong thread before anything traps. The report gives stream or member numbers, the reason and the byte offset or position, never a value's content. The connection latches the fault, calls the port's `reportFault` on the thread where it detected the fault, and then stops the process there with `fatalError`. If the port object no longer exists, the report cannot be made, and the connection stops with the same message. Once the fault is reported, the connection applies nothing more, including messages waiting to be applied, and makes no further call to the port. A fault detected off the main thread can race a call to the port that the main thread has already begun.

### The Kotlin connection

The [connection](../src/android/oahu-runtime/src/main/kotlin/com/adamessenmacher/oahu/runtime/OahuConnection.kt) runs on the thread that creates it. The host must create it on the UI thread and own the [port](../src/android/oahu-runtime/src/main/kotlin/com/adamessenmacher/oahu/abi/OahuPort.kt) until the screen closes. The connection holds the port weakly so the managed exporter can own the sink without keeping itself alive through the screen.

One sink receives all streams for the screen. The connection installs each handler before subscribing, so replay can arrive immediately. It decodes the whole buffer and checks for trailing bytes before applying a value. The handler can unsubscribe, call a member or close the screen during replay. Each member call gets its own direct buffer, so a nested call cannot overwrite the outer call's argument.

Unsubscribing immediately disables the handler and its bound edits. If the port throws, the connection reserves the stream number and ignores its deliveries until a retry succeeds. Either another unsubscribe or closing the screen retries the detach. The port must accept a retry for an already detached stream because it may have thrown after detaching.

Closing the connection disables all handlers before unsubscribing the streams. If cleanup throws, the screen stays closed and another close retries the outstanding streams. When the port calls `close()` from inside an explicit `unsubscribe()`, close can return while that stream is still detaching. If the outer unsubscribe then throws, its caller must call `close()` again to finish cleanup.

A sink failure or an off-thread call to a live connection stops delivery and further member calls. The connection reports the fault to the port on the thread where it happened. The host must end the process there. A test port can return to inspect the fault. If the fatal reporter itself throws, the runtime halts the process to keep the exception inside the native boundary.

The [state adapter](../src/android/oahu-runtime/src/main/kotlin/com/adamessenmacher/oahu/runtime/OahuState.kt) creates a read-only `StateFlow` from the synchronous replay. A replayed null is a current value. The adapter returns the flow only if its original subscription is still active when the port returns. If the port throws or returns without a current value, the connection closes its earlier streams and propagates the startup error. If a handler ends the opening subscription without replacing it, startup also fails and closes the other streams, whether or not the first value has arrived. A handler can replace the opening subscription during replay. In that case the superseded open fails and the replacement keeps receiving messages. An editable sends each proposal as a member call and exposes only what the exporter publishes. Once its subscription ends, proposals from that editable are ignored, even if the screen subscribes to the same stream again. An event handler receives each occurrence separately, including consecutive equal values.

The [keyed-list adapter](../src/android/oahu-runtime/src/main/kotlin/com/adamessenmacher/oahu/runtime/OahuKeyedList.kt) expects a replay to clear the list and append its rows in order. It checks each later batch against a working copy and publishes the resulting list only after every operation succeeds. A native model can register a callback to receive the ordered operations and the resulting rows together, including during replay. If a flow collector or batch callback triggers another batch on the same subscription, the adapter validates it immediately and publishes its snapshot and operations after the current callback returns. Removing a row and reinserting it at the same index leaves the snapshot equal, but the callback still receives both operations. Previously published snapshots never change. A batch starting with a clear can skip copying the old rows. Other batches copy the rows for the new snapshot. The first insert builds a key set from the current rows to check for duplicates. A replacement compares only the old and new row keys. A run of inserts into the middle or front of the list shifts the retained suffix once when each insert index is one greater than the last.

If an operation fails, the port receives the stream number, the zero-based position of the operation, the list size after the preceding operations and the reason. For example, if a one-row list receives an insert at index 1 followed by a remove at index 2, the report names position 1 and size 2. The screen still holds its original row. The connection reports the fault inside the sink call and accepts no more messages.

#### Collecting events in Kotlin

The screen can subscribe to an event stream while constructing its model and expose the result of [`subscribeEvents`](../src/android/oahu-runtime/src/main/kotlin/com/adamessenmacher/oahu/runtime/OahuEvents.kt) as a `Flow<T>`. A UI effect often starts collecting a little later. The first collector receives the newest 64 occurrences that arrived after the screen subscribed, in order. Each later collector starts with the next occurrence. If all collectors leave, events during that gap are dropped so returning to the screen does not repeat an old announcement.

Every active collector has its own buffer for the newest 64 unread occurrences. Equal payloads are separate occurrences. When a buffer is full, the next occurrence replaces the oldest unread one. A waiting collector can resume inline on the publishing UI thread. Synchronous work it does there can delay delivery to the next collector and keep the publish call from returning. If a collector closes the screen while handling an occurrence, the other active collectors still receive that occurrence. Unsubscribing or closing the screen lets active collectors finish reading their buffers, discards events still waiting for a first collector, and completes future collections immediately. This native buffer is independent of the exporter's optional [hold before its first subscription](contracts.md#holding-events-for-the-first-observer).

#### Previewing a Kotlin screen without .NET

The [preview port](../src/android/oahu-runtime/src/main/kotlin/com/adamessenmacher/oahu/runtime/OahuPreviewPort.kt) plays the exporter for one screen on its UI thread. A preview seeds state and rows, configures member handlers, and constructs the same connection its model will use on a device. The connection keeps this Kotlin port alive until close. No Android SDK, emulator or managed exporter is needed for a JVM test.

For example, the following test setup trims edits before publishing the accepted name back to the model.

```kotlin
val port = OahuPreviewPort()
port.setState(0) { it.writeString("Draft") }
port.onEdit(2, 0, OahuReader::readString, OahuWriter::writeString) { it.trim() }
OahuConnection(port).use { screen ->
    val name = screen.subscribeEditable(0, 2, OahuReader::readString, OahuWriter::writeString)
    name.set("  Revised  ")
    check(name.value == "Revised")
}
```

State and lists replay immediately. Preview states and edits use [contract equality](contracts.md#equality). For example, an edit from `+0.0` to `-0.0` keeps the original value. A list replay reflects all valid updates, including deltas published while nobody was subscribed. Each successful list seed replaces the rows and their codecs. A subscribed observer receives any earlier queued operations in the same batch, before the seed’s clear and inserts. Each operation uses the row codec in effect when it was queued. A failed seed leaves both unchanged, so the preview can retry with corrected row codecs. The port drops events published without a subscriber before running their writer. A method handler decodes its arguments and returns an action. The reader must finish decoding, including the check for trailing bytes, before the action can run. A malformed argument records a terminal preview fault. The preview also faults if value code calls a member, unsubscribes or closes the screen while decoding arguments, writing a publication, validating a list batch or encoding rows for replay or delivery. This includes a row-key accessor that attempts to publish another batch during validation. If a row writer throws during delivery, the preview records the stream fault and stops the turn. Observer callbacks may call members once encoding finishes. Once decoding succeeds, the action may call another member. If a method action throws an ordinary exception, the preview makes it available in `reportedFailures` and continues delivering queued changes. If the action catches a nested preview fault and throws a separate exception, the driver receives the original fault and `reportedFailures` includes the action’s exception. Each call is recorded with a copy of its argument bytes.

The outermost call settles changes before returning. Streams deliver in order of first change, a state delivers its latest value, a list combines operations into a batch, and events keep every occurrence. Replacing a subscription preserves the stream’s position in the queue. The replacement receives only events published after it subscribed. Changes made by an observer wait until its delivery returns. The observer delivery limit counts callbacks during the drain, including synchronous replays triggered by those callbacks. The preview checks the allowance before running the row writer for a batch or replay. A replay before the drain leaves the full delivery allowance available. List operations queued during synchronous replay or delivery share the [delivery turn’s allowance](loop.md#delivery-turns). A method can queue its initial batch before the drain begins. A preview fault is recorded inside the sink call and raised to the preview driver after the sink returns. If the driver's call has already thrown when its changes fault during settlement, the driver receives the call's exception with the fault attached as suppressed.

#### Presenting a screen in Compose

The [Compose library](../src/android/oahu-compose) supplies an `OahuComposeScreen` handle. A provider supplies the Android context, the model's close action and the screen's composable. The host chooses one presentation per handle on the UI thread.

- For a container, read `handle.view` and place it under a host with a view-tree lifecycle and saved-state owner. The first read creates the Compose view. It follows its host lifecycle while attached and moves to the created state while detached. To retain ordinary `remember` values and effects during a temporary detach, keep the activity content root that owns the window recomposer attached. For example, install a `FrameLayout` with `activity.setContentView(frame)` and remove and re-add only `handle.view` inside it. Reattach in the same window under the same view-tree saved-state owner. If you use `activity.setContentView(handle.view)`, detaching that root can end its composition. Keep edits that must survive a root replacement in the model. Closing disposes that composition before closing the model.
- For a mount, `OahuMounts.register(handle)` issues a positive ID. IDs start at a random point in each process, so an ID kept from an earlier process resolves to no screen. Do not persist an ID. Register the screen again for a restored entry and use the new ID. The app renders `OahuMount(id)` in its own composition so the screen inherits its navigation and theme values. Unregistering prevents a new placement from resolving that ID. A destination already on screen can finish its exit with the content it resolved. By default each registration starts with fresh state, including when a new process reuses a numeric ID. To restore a mounted screen's `rememberSaveable` state after activity recreation, call `OahuMount(id, destinationKey)` with a Bundle-saveable key for that navigation entry, such as its persisted string ID. Restoration compares the full key by equality. Other keys can distinguish entries during composition, but their state starts fresh after recreation and whenever the mount leaves composition, such as when a destination leaves the screen and returns. The mount saves under strings it generates for the default and for such keys. The mount keeps this state in a saveable state holder. The parent composition's saved-state registry must accept what a holder saves, as an Android activity's registry does. A parent that refuses it fails the mount as it fails a holder, and a screen value the parent cannot save fails the save as it does outside a mount. Reuse the key with the new registration for the same entry. When a mounted handle is replaced in place, the old composition leaves before the new one restores its saveable state. The new handle starts its own effects and ordinary `remember` values. Give a different entry its own key, including when both entries show the same kind of screen.

For container saved state, set `handle.view.id` to a distinct resource ID for each logical placement under the same saved-state owner, before attaching it. Reuse that ID when recreating the placement. While the composition is retained, it stays registered with the original saved-state owner. Moving the view under a different owner in the same window can leave edits visible on screen, but the new owner cannot restore them after activity recreation. To move between owners, persist any state you need to carry over and create a new screen for the destination owner. When replacing it with another container that uses the same ID, close the old container before attaching the replacement.

The host unregisters a mount and then closes the handle. Closing also drops a still-registered mount. Close is terminal as soon as it starts. It attempts each cleanup step and invokes the provider's close action once, including when that action reenters or throws. The first failure reaches the caller with any later failures attached as suppressed exceptions. [Build and test](../CONTRIBUTING.md#build-and-test) gives the Android library and UI test command.

## Layers

The layers, in the order they are built. Each builds only on layers above it, though not on all of them: the contract model, analyzer and C# generator do not use the loop or the exporter, and the property-change adapter uses none of the Swift or iOS layers. The [roadmap](roadmap.md) follows this order.

| Layer | Language | Owns |
| --- | --- | --- |
| Wire format | C# | The reader and writer for every value kind; the format's test vectors, which every other implementation must pass |
| Contract vocabulary | C# | `[OahuContract]`, the four stream interfaces, keyed rows and list operations, structural equality |
| Loop and sources | C# | `OahuLoop`, the four sources, derived state, delivery order and coalescing, the test loop |
| Exporter | C# | Subscription and replay, forwarding, member dispatch, the drain before a native call returns, edit settlement, failures and faults, cancellation when a screen closes |
| Contract model | C# | The model of a contract read from C# symbols, the canonical signature and the contract hash |
| Analyzer and C# generator | C# | Diagnostics for contracts that cannot cross the seam; the generated exporter and its registration |
| Hosting | C# | The public surface a platform host builds on, in the `AdamE.Oahu.Hosting` namespace of the core package, except the app-facing `OahuMount` and `OahuMountState`, which are in `AdamE.Oahu`: connecting a view model to a native screen, the contract check, containers and mounts, the teardown order, failure and fault reporting |
| Swift runtime | Swift | The Swift reader and writer, the fixed interface, the connection, events, keyed lists, text editing, the SwiftUI container, the mount registry and mount view, the preview port |
| Swift emitter | C# | The generated Swift model, codecs and screen provider for each contract |
| Build integration | C#, MSBuild | The native code generator, with one command line that writes its output or checks that it is current, and the build targets that run it and package the app's native library with each build |
| iOS host | C# | The binding of the fixed interface, the port, screen lookup, and showing a container or a mount in a .NET iOS app |
| Property-change adapter | C# | Sources over an existing `INotifyPropertyChanged` view model, its commands and its collections, and the public seam that adapters build on |

The first release targets iOS 17 and later. The iOS host and the SwiftUI part of the Swift runtime carry no code for other Apple platforms. Support for iOS 16, which an app opts in to, follows as a step of its own. Android has the same three native layers with a Kotlin runtime, a Kotlin emitter and an Android host. The [Kotlin wire codecs](../src/android/oahu-runtime) depend only on the wire format and can be built in parallel with the other layers.

Three properties hold across the layers:

- **The C# layers need no device, apart from the iOS host.** The layers that run inside an app (the wire format, vocabulary, loop and sources, exporter, hosting and the property-change adapter) target `net11.0`, are trim- and AOT-compatible, and are tested in plain unit tests, with a test loop standing in for the UI thread. The contract model, the analyzer and the C# generator run inside the compiler and target `netstandard2.0`, as the compiler requires. The Swift emitter and the build integration run on the build machine.
- **Most of the Swift runtime needs no simulator.** The reader, writer, port and sink protocols, and connection depend only on Foundation, build for macOS as well as iOS, and are tested on the build machine. Only the SwiftUI parts need a simulator.
- **A screen's previews need no .NET.** A **preview port** in the Swift runtime plays the C# side, so a screen can be developed and previewed in Xcode from recorded or hand-written state.

## Packages

| Package | Holds |
| --- | --- |
| `AdamE.Oahu` | The core: the wire format, vocabulary, loop, sources, exporter, hosting surface and property-change adapter. It also carries the analyzer and the C# generator, with the contract model they read, which run in the compiler of any project that references the package. No UI framework dependency. |
| `AdamE.Oahu.Build` | The native code generator, which holds the contract model and the Swift emitter, and the build targets that run it. |
| `AdamE.Oahu.iOS` | The iOS host, and the Swift runtime that the app's native library builds against. |
| `AdamE.Oahu.Testing` | The test loop, which stands in for the UI thread in a unit test of a view model. |

An iOS app references the first three. Its view models and contracts live in a library that references only `AdamE.Oahu`, so they stay testable without a device and reusable across platforms.

The `AdamE.Oahu.Hosting` namespace is for platform hosts. `OahuMount`, which `RegisterMount` returns, and `OahuMountState` are app-facing and are in the `AdamE.Oahu` namespace, so such a library can hold the mounts of the child screens its view models compose.

A platform host uses only the core's public hosting surface. The core grants no other package access to its internals.

A host **must**:

- connect a screen only through the core's hosting surface, which makes the contract check;
- call the exporter only on the UI thread, and deliver each message to the native side within the call that carries it;
- tear down in order: the native screen, then the exporter, then what it owns for the view model;
- run on the UI thread what the core posts to it, pass on every failure and fault the core reports, and end the process when the core asks it to after a fault.

A host **must not**:

- keep the bytes of a message after the call that delivered them;
- let an exception cross into native frames;
- add a navigation layer, or tell a view model about its screen's presence.

## Invariants

- **One thread.** Sources, exporters, ports, connections and models are used only on the UI thread. A change from another thread is a fault and changes nothing; for a source, that holds once it is bound to a loop. A source binds to the loop of the thread it is first subscribed to or changed on, if that thread has one, as [Sources and their loop](loop.md#sources-and-their-loop) says. Before that, a state source or a keyed-list source accepts a change on a thread with no loop. An editable source binds at an edit too, as at a subscribe.
- **Current is now; notification is later.** A source's value changes when it is set. Observers hear about it in a later delivery turn, in the order sources first changed since the last turn, except that an event source that waits to release the occurrences it held for its first observer keeps its order within itself only, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. A change to a state made while it has no observers does not count towards this order. A turn is posted to the UI thread, except that the exporter runs one before an outermost native call returns.
- **A native call returns to a settled screen.** What a member call changes before it returns to its caller, for an `async` method up to its first `await` of something not already complete, is delivered before the outermost native call returns. The one exception is what an event source publishes while it waits to release the occurrences it held for its first observer, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says.
- **Subscription replays synchronously.** State, editables and keyed lists replay during the subscribe call. Oahu's built-in sources follow the [subscription replay rule](loop.md#sources-and-their-loop) when the loop faults during the turn or a delivery limit prevents the callback. Events are never replayed during the subscribe call: occurrences an event source held for its first observer arrive only after its release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says.
- **Decode, then apply.** A model is never left half-updated. A message that does not decode completely changes nothing and is a fault.
- **Lockstep contracts.** A screen connects only to an exporter with the same contract hash, and the core makes that check.
- **Bytes live for one call.** Neither side holds a message's bytes after the call that carried them.
- **View models are screen-blind.** Nothing in a contract or the runtime tells a view model whether its screen is attached, visible or covered. A view model that holds or closes a child's mount is composing screens, which tells it nothing about the presence of its own.
- **A mount ID names one screen.** A mount ID is a positive `long` that the native registry issues and never issues again within the process, so a stale ID never names another screen. The core refuses an ID that is not positive; not repeating one is the registry's duty. Oahu calls `unregister(id)` once, when the screen's close is requested, or, if the close was requested before `register` returned, when the close runs; the ID stops resolving once that call has removed the registry entry. The ID is a plain value that anyone may copy, including into a contract value, and it carries no authority: only the mount, the screen's owner or its exporter closes the screen.
- **Faults do not unwind and are not swallowed.** A fault ends the app. A diagnostic can cross the bridge as data. An exception stays on the side that raised it.

## Not part of this design yet

Some things are expected to follow the first iOS preview and are not designed here, among them adapters for Rx and DynamicData, services, navigation paths over mounts, and hosts for other platforms. The [roadmap](roadmap.md#not-scheduled) keeps the list.
