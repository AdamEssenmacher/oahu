# Contracts

A contract is what an app author writes to connect a view model to its native screen. This page describes the vocabulary a contract is written in and the rules a contract follows. The [wire format](wire-format.md) gives the bytes of the values a contract carries, and the [architecture](architecture.md) describes how the rest of Oahu uses a contract.

> **Status:** the vocabulary is complete. What exists, in the `AdamE.Oahu` namespace: `[OahuContract]`, the four stream interfaces `IOahuState<T>`, `IOahuEditable<T>`, `IOahuEvents<T>` and `IOahuKeyedList<T>`, the row interface `IOahuKeyed`, the list operations `ListOp<T>`, the no-value type `OahuUnit`, the color type `OahuColor`, and the list type `OahuList<T>`, through which contract values compare by content, as [Equality](#equality) says. The wire format gives the bytes of a keyed list's batch, in [Keyed-list batches](wire-format.md#keyed-list-batches). A contract's methods need no type of their own: they are ordinary methods of the interface, and [Methods](#methods) gives their rules. Of the sources that implement the stream interfaces, the state source, `StateSource<T>`, the editable source, `EditableSource<T>`, the event source, `EventSource<T>`, and the keyed-list source, `KeyedListSource<T>`, exist, as [the loop](loop.md#sources-and-their-loop) says; the event source cannot yet hold occurrences for its first observer, which arrives in a later change. The analyzer included in `AdamE.Oahu` checks the contract interface, its methods and the values it uses, as [What is not allowed](#what-is-not-allowed) says. The generator included in `AdamE.Oahu` writes each contract's exporter, as [The generated exporter](#the-generated-exporter) says. The checks the native emitters make and the generation of native code come in later milestones of the [roadmap](roadmap.md).

## What a contract is

A contract is a C# interface marked `[OahuContract]`. It is the C# side of one native screen: it declares what the screen can observe and what it can ask for, and nothing else. A view model, an ordinary C# class, implements it. Oahu generates the code on both sides of the seam from the contract, so the screen and the view model never meet directly.

A contract has **streams**, which carry values from the view model to the screen, and **members**, which the screen calls. A stream is a get-only property whose type is one of the stream interfaces:

```csharp
IOahuState<string> FileName { get; }
```

A stream's property returns the same object each time it is read. That holds for every kind of stream: the object the screen subscribed to is the one that the view model changes and the one an edit is made on. A property that builds a new stream at each read breaks the rule. Today only the edit of an [editable value](#editable-values) checks it, as that section says; for the other kinds nothing checks it yet, and the rule holds all the same.

A member is a [method](#methods) of the contract, or the edit of an [editable value](#editable-values). A contract declares nothing else, as [What is not allowed](#what-is-not-allowed) says.

### The contract interface

- **Not generic.** A contract has no type parameters, and is not declared in a generic type. Declare one contract for each concrete type.
- **Accessible.** The interface is `public` or `internal`, and so is every type it is nested in, so that the code Oahu generates in the contract's assembly can use it. None of them is `file`-local: generated code is in a file of its own.
- **No nested types.** A contract declares no type inside it, not even a record it uses. Declare its records, unions and enums beside it.
- **One declaration.** A contract is not `partial` and extends no interface, as [What is not allowed](#what-is-not-allowed) says.
- **Names.** The interface's name, and the names of its streams, its methods and their parameters, follow the rules of [Names](#names). So the interface's name, like every type's name, starts with an upper-case letter, `A` to `Z`.

A contract's native name is its interface's name without a leading `I` that an upper-case letter follows: `IDownloadViewModel` is `DownloadViewModel`. Two contracts with one native name, compared ignoring letter case and underscores, are an error, and so is a type that one contract uses with another's native name, as [Native names](contract-model.md#native-names) says.

The vocabulary is in the `AdamE.Oahu` namespace, the one an app author imports. The `AdamE.Oahu.Wire` namespace is for generated code.

### The generated exporter

When a C# project references the `AdamE.Oahu` package, the package's generator writes one class for each contract the project declares: the contract's exporter, which sends the view model's streams to the screen and calls the view model's members for it. The class has the contract's native name with `Exporter` after it, so `IDownloadViewModel` gets `DownloadViewModelExporter`. It is in the contract's namespace. It is `public` when the contract and every type the contract is nested in are `public`, and `internal` otherwise. Its constructor takes the view model:

```csharp
var exporter = new DownloadViewModelExporter(viewModel);
```

The exporter holds that view model for as long as the exporter itself is held, and holds nothing else of its own: what writes and reads the contract's values is static, and keeps no value. So an exporter that is kept after it is disposed keeps the view model, and nothing else of the screen.

A contract with a problem has no exporter. The analyzer reports each problem as an error, where the problem is. The generator reports one error of its own on the contract's name, `OAHU900`. That number is the generator's: it is not one of the rules of a contract. The error names the exporter that does not exist and quotes the contract's problems, each with its rule, what it is on, its file and line, and what is wrong. For this contract in `Contract.cs`, whose method returns a value:

```csharp
using AdamE.Oahu;

namespace App;

[OahuContract]
public interface IScreen
{
    int Count();
}
```

a build prints:

```text
Contract.cs(6,18): error OAHU900: No exporter is generated for contract App.IScreen, so the type ScreenExporter does not exist, and that is the cause of each compiler error that names it, such as CS0246. The contract has 1 problem, and gets its exporter when it is fixed. Problem: OAHU012 on method App.IScreen.Count() at Contract.cs(8,9): Method Count returns int. A method returns void or Task: publish a result through a stream.
```

A build prints each path in full. The error quotes three problems at most and says how many more there are. Those are quoted in their turn when the first are fixed, so a build's log leads to every one. A problem of a record, union or enum that the project takes from another assembly is quoted as the analyzer reports it: at the place in this project that reaches it, with a message that names what the problem is of. A contract with a name that clashes with another contract's, as [Native names](contract-model.md#native-names) says, has no exporter either, and has the error, which quotes the clash where the analyzer reports it: a clash of a type's name is on the stream or parameter that reaches the type. If the generator itself fails on one contract, that contract has this error too: it says that the failure is a defect in the generator and gives the failure's text, and the project's other contracts get their exporters.

The generator's error is there for the build's log. The app names the exporter, so the compiler also reports that it cannot find the type, `CS0246`, wherever the app names it. When the app names the exporter in a declaration, such as the type of a field, a command-line build stops at the compiler's error and does not print what the analyzer found. It still prints the generator's error, which gives the reason. When the app names the exporter only inside a method, the build prints the analyzer's errors as well, so a problem is in the log twice: once where it is, and once on the contract. A build whose source has a syntax error prints the compiler's errors and neither of the others.

Turning a rule off does not bring the exporter back: the contract still has the problem, and so it does in a build that runs no analyzers. The generator's error is reported in both, and still quotes the rule. `OAHU900` is an ordinary error, so a `#pragma` around the contract or the project's options turn it off as they turn off any other, and that does not bring the exporter back either. The error is on the contract's name in the declaration that has its `[OahuContract]` attribute, so that is the declaration the `#pragma` goes around: around another part of a partial interface, which breaks a rule of its own, it does not reach the error. When the generator itself fails while it writes the contract's exporter or places the error, the error has no place in a file, as the compiler's own warning for a generator that fails, `CS8785`, has none: a `#pragma` does not reach it, and the project's options do. With it off, and the rule off or the analyzers not run, nothing gives the reason: the build fails at `CS0246`, or succeeds if nothing names the exporter.

The generated file compiles with nothing reported in it, whatever the app names its types, namespaces and aliases. A value of an assembly the project references only by an extern alias, as `<ProjectReference Aliases="Models" />` does, is named in the file from that alias, which the file declares in the exporter's namespace, where a global using alias of the same name does not hide it. The file names each type from the first, of `global` and then the references' aliases in ordinal order, under which the compiler binds its name to that type, as **Named in generated C#** in [Rules for values](#rules-for-values) says. A type of the project with the full name of a referenced assembly's type is the project's, as the compiler takes it in the project's own code with the warning `CS0436`: the file names it from `global::`, and that warning is off in the file as every warning is. The file gives no warning. A warning there would be about something of the app's that the file names, such as a stream marked `[Obsolete]` or a record marked `[Experimental]`, and the app cannot change the file to answer it. Four things do make the compiler report an error in the file:

- **A language version below C# 9.** The file is written in C# 9. In a project whose `LangVersion` is lower, the compiler reports `CS8400` or `CS8370` in the file, and the message names the version to use.
- **The exporter's name is taken.** A type or a namespace in the contract's namespace with the exporter's name is the compiler's `CS0101` in the file. Rename that type or namespace: the app constructs the exporter by its name, so the generator does not choose another.
- **Something marked so that nothing may use it.** `[Obsolete("…", error: true)]` on a contract, on one of its streams or methods, or on a record, union, case, enum or enum member the contract uses, is the compiler's `CS0619` in the file. So is `[property: Obsolete("…", true)]` on a positional property of a record from another assembly, when the exporter reads that property to send the record. The exporter uses each of those, and no code may use what is marked that way. Remove what is marked, or mark it without `error: true`.
- **AdamE.Oahu referenced only by an alias.** The file names AdamE.Oahu's own types from `global::`. A project that references AdamE.Oahu only by an extern alias gets the compiler's `CS0400` in the file. Reference AdamE.Oahu without an alias, or with `global` among its aliases. Only the assemblies of the app's values may be referenced only by an alias.

## State and events

The vocabulary has four kinds of stream: state and events, described here, [editable values](#editable-values), which are states the screen can also change, and [keyed lists](#keyed-lists), which send a list's changes row by row. The exporter and other observers rely on every implementation, including custom adapters and hand-written states, to follow the stream rules below. Behavior specific to one of Oahu's sources is identified separately. For example, `EventSource<T>` can [hold events for its first observer](#holding-events-for-the-first-observer).

**State** (`IOahuState<T>`) is a value that always has a current one: a title, a count, the status of a download. Use it for anything the screen draws from.

- `Current` is the value now. When the view model changes it, `Current` changes at once.
- A new observer receives the current value during `Subscribe`. Oahu's `StateSource<T>` and `EditableSource<T>` return the subscription and skip the replay if the running turn has used all 1,000,000 observer deliveries or exceeded its keyed-list operation limit. A fresh subscription after the turn receives the current value as usual. See [Delivery turns](loop.md#delivery-turns) for both limits.
- In later delivery turns, an observer receives the value current at that time when it differs from the last value that observer received. Values compare as C# compares them, with `EqualityComparer<T>.Default`, as [Equality](#equality) says: a record or a list rebuilt with the same content is the same value, and is not delivered again.
- Observers hear of a change in a later delivery turn, never during the call that changed it: no observer runs while that call is on the stack. A turn can run before the method that made the change has finished, when that method is waiting at an `await`. So several changes before a turn can arrive as one value, and a change and its reversal as none.
- A state never completes and never fails.

**Events** (`IOahuEvents<T>`) are occurrences with no current value: a message to show once, a sound to play. Use them for what happens, not for what is.

- Nothing is replayed: a new observer receives only occurrences published after it subscribed. `EventSource<T>` can instead hold occurrences for its first observer, as [Holding events for the first observer](#holding-events-for-the-first-observer) says.
- Each occurrence is delivered once to each observer it is for, if that observer is still subscribed when it is delivered. An occurrence is for each observer that was subscribed when it was published. A held occurrence is for the first observer only.
- Events are never merged: two occurrences are two deliveries, even when their values are equal.
- Like a state, events reach observers in a later delivery turn, and they never complete or fail.

Some events have nothing to say but that they happened: the document was saved, so play a sound. Their type is the no-value type, `OahuUnit`, whose one value is `OahuUnit.Value`:

```csharp
IOahuEvents<OahuUnit> Saved { get; }
```

Each occurrence is still delivered once, and two are still two deliveries, though every value of `OahuUnit` is equal. It may be used nowhere else, as [No value](#no-value) says.

State and events both follow these rules too:

- **Disposal.** Disposing a subscription stops all delivery to it at once, even later in a delivery turn that is already running, and even when the observer disposes it during its own callback. Disposing it again on the UI thread does nothing.
- **One thread.** A stream is used only on the UI thread: `Current` is read there, observers subscribe and dispose their subscriptions there, and values are delivered there. Changing a state's value or publishing an occurrence on another thread is a fault once its source is bound to a loop, as the [architecture](architecture.md#invariants) says. A source binds to the loop of the thread it is first subscribed to or changed on, if that thread has one, as [Sources and their loop](loop.md#sources-and-their-loop) says; before that, `StateSource<T>` accepts a change on a thread with no loop, and `EventSource<T>` drops an occurrence published there, unless it was made to hold occurrences, and then it holds it, as [Holding events for the first observer](#holding-events-for-the-first-observer) says. Reading `Current`, subscribing or disposing a subscription on another thread is a mistake too; whether Oahu reports it as a fault is specified with the sources, so an implementation must not rely on it being allowed. `StateSource<T>` and `EventSource<T>` report subscribing and disposing on another thread as faults, disposing even a subscription already disposed, and `StateSource<T>` does not check a read of `Current`, which can then be stale, as [Sources and their loop](loop.md#sources-and-their-loop) says.
- **Observer exceptions.** An exception thrown by an observer is a fault, as the [architecture](architecture.md#other-operations) says. In an app the process ends inside that observer's call. Where it does not, as in a test whose fault sink returns from `HandleFatalFault`, the other observers still receive the value. That holds for every exception: a fault ends the app by a call made where it is raised, and never as an exception that leaves the turn. [Sources and their loop](loop.md#sources-and-their-loop) gives the details for the sources that exist.

The [architecture](architecture.md#the-path-of-one-change) describes delivery turns and [the loop](loop.md) that runs them.

### Holding events for the first observer

`EventSource<T>`, the event source Oahu provides for a view model to publish to, can hold the occurrences published before its first observer, and deliver them to that observer. Holding is a feature of that source, chosen by the view model when it makes it: by default the source holds nothing, and the contract, the stream's type and the wire do not change. For any other implementation of `IOahuEvents<T>`, such as an adapter, the rule is the default: nothing is replayed. The view model gives the source's capacity, the most occurrences it holds, when it makes it: `new EventSource<string>(hold: 8)` holds up to eight. There is no default capacity, because a source that drops its oldest occurrence without saying so should have a bound its author chose.

The **first observer** is the first subscription to the source that succeeds, whoever makes it. A subscribe that fails takes nothing and ends nothing: the occurrences stay held for the next subscribe. A source binds to a loop at its first subscribe, or its first publish, on a thread that has a loop, as [the loop](loop.md#sources-and-their-loop) says. If a screen is closed and opened again, or something else subscribes first, the held occurrences go to whichever came first, and to no one after.

A holding source passes through these phases, in this order, each at most once; one that holds nothing when the first observer subscribes has no waiting phase:

1. **Holding**, until the first observer subscribes. The source keeps the newest occurrences published, up to its capacity: when it holds as many as its capacity, publishing another drops the oldest. They reach no one yet.
2. **Waiting**, from the first observer's subscription until the source's **release** has run, or until its loop stops, faults or is disposed. At that subscription the source arranges for its release to run on the loop's thread, in a later pass of that thread's run loop, on its own: a drain does not run it early. The release is posted to the loop's thread as a delivery turn is. If the thread does not take it, the loop stops, as [the loop](loop.md#for-hosts) says for a delivery turn the thread refuses: that is not a fault, and the subscribe does not fail, because a thread that stops taking work is usually an app shutting down. If nothing is held when the first observer subscribes, there is no waiting: holding ends at once, and the next occurrence is delivered as any other source's is.
3. **Ended**, from the moment the release has run, or the loop has stopped, faulted or been disposed. The source then behaves like any other event source, for good.

What is delivered, and when:

- **Held occurrences go to the first observer only**, once each, in the order they were published. A second observer, even one that subscribes while the source waits, never receives them. If the first observer disposes its subscription before the release runs, they reach no one; the release still runs, and holding still ends.
- **Nothing held is delivered before the release runs.** So none arrives during `Subscribe`, in the drain the exporter runs before the subscribing native call returns, or in the drain of any other native call made before the release runs. Once the release has run, the held occurrences are ordinary pending deliveries, and the next delivery turn, posted or drained, may deliver them.
- **The release does not run inside a run of the loop:** a delivery turn, a drain or other posted work. **Nor does it run while a native call is in progress,** such as the call that subscribes the screen. If the run loop reaches it then, as in a nested run loop that an observer or the native side pumps, the loop posts it again afterwards, as [the loop](loop.md#posting-work) says. So held occurrences never arrive inside the subscribing native call, however the run loop is pumped.
- **What is published while the source waits waits too, for every observer.** It is delivered after the held occurrences, in the order it was published, and not before the release has run. Each occurrence goes to each observer that was subscribed when it was published, the first or any other. The capacity does not apply to it: none of it is dropped, unless the loop ends, as the next rule says. It needs no limit of its own, because the waiting always ends, by the release or by the loop ending.
- **A source follows its loop.** If the loop stops, faults or is disposed before the release runs, the source drops what it holds and whatever is published to it afterwards, without throwing, like every source on such a loop, as [the loop](loop.md#one-loop-per-thread) says. The held occurrences could only ever be delivered through that loop, and a stopped loop stays its thread's loop until it is disposed, so a later subscribe could not deliver them either.
- **This is an exception to three rules of delivery.** An occurrence published while the source waits by a member call from native does not reach the screen before the outermost native call returns, as the [architecture](architecture.md#the-path-of-one-change) says other changes do. One published by a call the screen makes while it is receiving a message is not delivered later in the delivery turn already running, as [Threading and re-entrancy](#threading-and-re-entrancy) says other changes are. One published by an observer during a delivery turn is not delivered in that same turn, as [the loop](loop.md#delivery-turns) says other changes are. All three wait for the release.
- **Order is kept within the source only**, not against states or other sources: a state set after an occurrence was published can reach the screen before it.
- **Hold only what can wait.** An occurrence meant for now, such as a sound to play, should not be held, because it would be delivered late. A message to show once, published while the view model is being set up, can be.

Two points about threads with no loop:

- **A publish made before the source is bound, on a thread with no loop, is held.** A view model can publish while it is set up on such a thread, as a worker's. A source that holds nothing drops such a publish. The publish and the binding never overlap: it either completes before the first subscribe binds the source, and is held for it, or finds the source bound and is a fault, as [the loop](loop.md#sources-and-their-loop) says for a state set before it is bound.
- **A subscribe on a thread with no loop throws**, as for any source, and is not a fault. It is a subscribe that fails, so the source goes on holding.

This point is not decided yet, and an implementation must not rely on any answer:

- Whether an implementation of `IOahuEvents<T>` that forwards a holding source may pass its held occurrences on.

## Editable values

An **editable value** (`IOahuEditable<T>`) is a state that the screen can also change: the text of a field, the position of a slider, a selected option. The view model owns the value. The screen proposes a new one, and the view model decides what the value becomes.

These rules, like those above, are requirements on every implementation:

- **It is a state.** Everything above that applies to a state applies to an editable: `Current` is the value now, new observers follow the same replay rule, later changes arrive in later delivery turns and only when they differ, disposal stops delivery at once, it never completes or fails, and it is used only on the UI thread. Anything that takes a state can take an editable.
- **An edit is a proposal.** The screen calls `Edit(value)`. The implementation may accept the value, change it (trim text, clamp a number to a range) or refuse it, and it must settle on one of these before `Edit` returns. When `Edit` returns, `Current` is the result.
- **What an edit changes.** If the settled value differs from the value held before the call, the edit is a change to the state and is delivered under the state's rules, merged with any other changes before the next delivery turn. If it is the same, the edit changes nothing, whatever value was proposed. That is what a refusal looks like, and also a change that lands back on the value held before, such as text cut down to a length it already had. "Differs" and "the same" follow the state's rule, which [Equality](#equality) gives. So 0.0 and -0.0 are the same, and so are two NaNs: an edit from one to the other changes nothing.
- **Settling is not delivering.** No observer runs while `Edit` is on the stack. Delivering the result is the exporter's work, as below, not the implementation's.
- **Settle now.** The result is what `Current` holds when `Edit` returns, so an edit cannot settle later, after an `await`, a timer or a posted callback. Work that must be asynchronous, such as checking a name with a server, is done another way: settle now on what is known, and report the outcome through another stream, such as a state that holds an error message. A later change the view model makes in its own way is a new change, not the edit's result.
- **One thread.** `Edit` is called on the UI thread. Calling it on another thread is a fault once its source is bound to a loop, even if the edit would be refused. `EditableSource<T>` binds at an edit as at a subscribe, whether or not the edit changes the value, so an edit on a thread with no loop, before the source is bound, throws, as [the editable source](loop.md#the-editable-source) says.
- **`Current` and the value's `Equals` only read.** The exporter reads `Current`, and compares the value with the `Equals` of its type, to check the settlement, as below. Both are value code, and [value code only reads](#value-code-only-reads).
- **Exceptions.** An exception thrown by `Edit` is a [failure](#failures), as one thrown by a method is: it is reported to the host, and the app continues. After `Edit` throws, `Current` must still be a value the implementation could have settled on, and the exporter checks the settlement all the same, as below.
- **Two ways in.** `Edit` is how the screen changes the value. The view model has its own way to set the value, and both go through the same rules: a value equal to the current one changes nothing.

What the native model and the exporter do, which is not the implementation's work: the screen does not take an edited value for itself, and shows only what the view model publishes. The exporter delivers the result of an edit before the outermost native call returns. An edit the screen makes while it is receiving a message is delivered later in the delivery turn already running, as the [architecture](architecture.md#the-path-of-one-change) says. An edit that changes nothing leaves the screen showing the value it already had.

**The edit is of the object the screen shows.** While the screen is subscribed to the editable, the exporter keeps the object it forwarded, and an edit must be given that same object. An edit given another one is a [fault](architecture.md#other-operations), raised before `Edit` is called, so nothing is proposed. The usual cause is a view model's property that makes a new editable each time it is read, which the rule for a stream's property in [What a contract is](#what-a-contract-is) excludes: the screen would show one object and edit another. The exporter keeps the object only while the screen is subscribed. For an editable the screen has not subscribed to it has kept nothing, so nothing is compared. If the screen subscribes during the edit and the stream then forwards another object, the fault is raised when the settlement is checked, with the same message.

**The exporter checks the settlement** as far as it can see it, once what is being delivered has reached the screen: at the end of the outermost native call, after its drain, or for an edit the screen makes while it is receiving a message, at the end of the delivery turn running. A message that reaches the screen outside any turn, which only an implementation that breaks the rule of delivery turns can cause, has no drain after it, so for an edit made while the screen receives it, the check runs at the end of the turn that then delivers the edit. The check is the last part of that delivery: it runs before the call or the turn has ended, so work the run loop reaches during the check waits until the check has ended, as it does inside any [run of the loop](loop.md#posting-work). The value the exporter last sent to the screen for that editable must then be equal to `Current`, compared as [Equality](#equality) says. If it is not, the implementation settled late or delivered out of order, as one does that delivers after an `await`, a timer or a posted callback, or an older value after a newer one: that is a [fault](architecture.md#other-operations). `EditableSource<T>` always passes.

The check is skipped where nothing could be delivered: for an editable the screen has not subscribed to, or to which nothing has been sent yet, after the exporter is disposed, and once the loop has ended. In those cases it runs none of the implementation's code: it does not read `Current`.

The loop can also end while the check runs: `Current` and `Equals` are the implementation's code, and another thread may dispose the loop at any time. Once the loop is disposed or has stopped, the exporter reads and compares nothing more: not the rest of that check, and not the checks of other editables edited in the same delivery. After a fault it goes on with them, as a delivery turn goes on with its entries, and reports no late settlement.

The check sees only what has reached the screen when it compares. A value that changes later, after an `await`, is not caught: it is a new change, sent as any other. And it finds only whether the two agree at that moment. An implementation that delivers its result during `Edit` breaks the rule that no observer runs while `Edit` is on the stack, yet it passes, because the result has reached the screen by the time the check compares.

An editable's value type is any type a contract value may have, except `OahuUnit`, as [No value](#no-value) says.

`IOahuEditable<T>` derives from `IOahuState<T>`, but its `T` is not covariant, because the value is proposed as well as read. So an `IOahuEditable<string>` can be used as an `IOahuState<string>` or an `IOahuState<object>`, but not as an `IOahuEditable<object>`.

An editable also gives the contract one member: its edit, which the screen calls. [Order](#order) says how streams and members are numbered.

A screen that renames a document:

```csharp
[OahuContract]
public interface IRenameViewModel
{
    IOahuEditable<string> Title { get; }
}
```

The screen binds a text field to the title. The model has the title from the moment the screen subscribes, like any state. When the user types, the model does not take the new text for itself: it sends the edit, and shows only what the view model publishes. Suppose the view model trims spaces from the end of a title. The user types "Plan" and the view model accepts it, so the field shows "Plan". The user types a space: the view model settles on "Plan", the value it already had, so the edit changes nothing and the field goes on showing "Plan". What the view model publishes reaches the screen before the outermost native call returns; an edit the screen makes while it is receiving a message is delivered later in the delivery turn already running. The [architecture](architecture.md#other-operations) says this, and also describes how the exporter checks the settlement.

## Keyed lists

A **keyed list** (`IOahuKeyedList<T>`) is a list of rows with stable keys, such as the rows of a table or the messages of a chat. It is sent to the screen as operations on the list, not as the list, so that a native list can animate each change and keep each row's identity: its place on screen, its selection, its scroll position.

Use it instead of a state of a list, `IOahuState<OahuList<T>>`, when the screen shows the items as rows that the user sees come, go and move. A state of a list replaces the whole list: each change delivers the new list, and the screen has only the new list to tell what changed. A keyed list delivers the changes themselves, and each costs what it changes, not the whole list. A state of a list is still right for a small list that the screen draws as one thing, such as the names in a line of text.

The keyed-list rules apply to custom adapters as well. The exceptions below describe behavior specific to Oahu's own source, `KeyedListSource<T>`.

### Rows and keys

A row is a record or a readonly record struct that implements `IOahuKeyed`, whose one member is the row's key, `string Key`. The key is a parameter of the record's primary constructor, so it is one of the row's fields and is written on the wire like any other:

```csharp
public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;
```

A row can also be a union, if every case has the positional `Key` and passes it, unchanged, to the union's base record:

```csharp
public abstract record BoardRow(string Key) : IOahuKeyed
{
    public sealed record Header(string Key, string Title) : BoardRow(Key);
    public sealed record Card(string Key, string Text) : BoardRow(Key);
}
```

Each case passes its own `Key` parameter to the union's, so that the interface's `Key` is the case's `Key` field. `Card(string Key, string Text) : BoardRow(Text)` is a mistake that the compiler reports only as warning CS8907, an unread parameter. In a project where warnings are not errors it builds, and then `Key` returns the text.

- **A key is the row's identity.** An operation that names a row with a key names the same row as every earlier one with that key. A row that changes its value and keeps its key is the same row, replaced. A row whose key changes is another row: remove the old one and insert the new one.
- **Keys are unique within a list at every moment**: before and after every operation, including between the operations of one batch. A key can be used again once the row that had it is removed, even later in the same batch. A batch that would give two rows one key is not valid, as [Batches](#batches) says.
- **A key is never null, is well-formed UTF-16, with no lone surrogate, and contains no U+0000.** The wire format writes a lone surrogate as U+FFFD, and a runtime whose strings cannot hold U+0000 reads each U+0000 as U+FFFD, as [Strings](wire-format.md#strings) says, so two different keys could otherwise arrive as one. A surrogate pair, U+FFFD itself and an empty key are allowed. A writer refuses a row whose key breaks this rule when it writes the row's batch, as [Keyed-list batches](wire-format.md#keyed-list-batches) says, and Oahu's own source refuses it when the batch that inserts the row is applied, as [the loop](loop.md#the-keyed-list-source) says.
- **Keys compare ordinally**, by their UTF-16 code units, with no culture and no Unicode normalization: two strings that differ only in normalization are two keys. The native runtimes compare keys the same way, so a native list has exactly the rows and the identities that the C# list has.
- **A row has no field named `Id`**, compared ignoring letter case and underscores, as [Names](#names) says, so no field named, for example, `ID`, `id`, `iD`, `I_d` or `Id_` either. A native row can be identified by its key under the name `id`, as a Swift `Identifiable` is, and native code writes field names in its own casing and splits and joins their words, so a field with any of these names could take that name too.

A note for native runtimes: compare keys by their code units, not with a string equality that does more. Swift's `String` equality treats canonically equivalent strings as equal, so a Swift runtime cannot compare keys as `String` values.

### Operations

An operation, `ListOp<T>`, is one of five cases. An index refers to the list as it is when that operation applies.

| Operation | Does | Valid when |
| --- | --- | --- |
| `Insert(Index, Item)` | Inserts a row so that it ends up at `Index`; the rows from there on move one place later | `Index` is from 0 to the count, inclusive, and the list has no row with the item's key |
| `Remove(Index)` | Removes the row at `Index`; the rows after it move one place earlier | `Index` is from 0 to the count, exclusive |
| `Move(From, To)` | Removes the row at `From`, then inserts it at `To`, so `To` is the row's index afterwards; it is the same row | both are from 0 to the count, exclusive: `From` in the list before the move, `To` in the list after it |
| `Replace(Index, Item)` | Gives the row at `Index` a new value; it is the same row | `Index` is from 0 to the count, exclusive, and the item has the key of the row it replaces |
| `Clear()` | Removes every row | always |

On [a, b, c, d], `Move(0, 2)` gives [b, c, a, d], and `Move(2, 0)` gives [c, a, b, d].

A note for native runtimes: SwiftUI's `move(fromOffsets:toOffset:)` takes the destination as an offset in the list before the removal, which is `To + 1` when `To` is greater than `From`, and `To` otherwise. For `Move(0, 2)` it is offset 3.

An item is never null. A move to its own index and a replace with an equal value change nothing, and are still operations.

Operations compare with C# record equality: two are equal when they are the same case with equal arguments, and a row compares with its type's `Equals`. A row's list field is an `OahuList<T>`, which compares by its items, so two operations whose rows have equal content are equal, whichever list instances they hold, as [Equality](#equality) says.

An operation checks nothing when it is created, not even that an index is not negative: whether an index is in range depends on the list it applies to, so whoever applies the operation checks it there.

The five cases are the only ones. `ListOp<T>` is a `closed` record: no type in another assembly can derive from it, and a `switch` that handles the five is complete, with no discard arm. Its type argument is a row, an `IOahuKeyed`. `ListOp<T>` is shaped like a union, but it is not a contract value: a contract never uses it as the type of a stream, a field or an argument. A keyed list carries it.

### Batches

Each notification of a keyed list is a **batch**: a list of operations, `IReadOnlyList<ListOp<T>>`.

- **In order.** The operations of a batch apply one after another. Each index refers to the list as it is after every operation before it in the batch.
- **All together or not at all.** When the view model applies a batch, `Items`, the rows now, changes at once by the whole batch. A batch with an operation that is not valid where it applies changes nothing: `Items` stays as it was and nothing is delivered. Oahu's own source throws such a batch to its caller, as [the loop](loop.md#the-keyed-list-source) says. A batch with no operations changes nothing and delivers nothing.
- **Replay.** A new observer receives the current rows during `Subscribe`, before it returns, as one batch: a `Clear`, then an `Insert` of each row of `Items`, in order, at indexes 0, 1, 2 and on. For an empty list it is one `Clear`. Oahu's `KeyedListSource<T>` counts the whole replay as one observer delivery during a turn. It skips the replay if the turn has already made 1,000,000 observer deliveries or exceeded its keyed-list operation limit. A new subscription after the turn replays the current rows.
- **Delivery.** In later turns, subject to the loop's delivery limits, an observer receives every operation applied since its last delivery or replay, in order, as one batch. Each operation stays distinct and reaches the observer at most once. An operation applied before it subscribed is part of its replay. Several batches applied before a turn arrive as one batch, the operations of the first followed by those of the next. A delivered batch is never empty.
- **The shared operation limit.** The loop counts operations that `KeyedListSource<T>` instances queue for observers throughout the drain and while a built-in source's synchronous replay callback is running before the drain. Edits made directly by posted work before the drain use none of this allowance. A custom adapter can share this [per-turn allowance](loop.md#delivery-turns) by delegating its changes and subscriptions to a `KeyedListSource<T>`. If a valid batch would exceed the allowance, the source applies the whole batch to `Items` and does not queue it for observers. The loop reports a fault and drops the outstanding deliveries.
- **More than one in a turn.** If the list changes after an observer's batch during a turn, the observer can receive those operations as another batch later in the same turn, subject to the loop's delivery limits.
- **A delivered batch never changes.** It never changes afterwards, contains no null operation, and may be one list instance shared by several observers.
- **What the observer holds.** Applying every batch an observer has received, in order, to an empty list gives the rows `Items` had after the last operation that observer received.
- **`Items` never changes.** A list that `Items` returned does not change afterwards; a later change gives a new list.
- **Like the other streams.** Observers hear of a change in a later delivery turn, never during the call that changed the list. Disposing a subscription stops all delivery to it at once. A keyed list never completes and never fails. It is used only on the UI thread: `Items` is read there, observers subscribe and dispose there, and batches are delivered there; changing a keyed list on another thread is a fault once its source is bound to a loop. An exception thrown by an observer is a fault. [State and events](#state-and-events) gives these rules in full.

The exporter writes each batch, the replay included, as one message. The wire format's [Keyed-list batches](wire-format.md#keyed-list-batches) gives a batch's bytes.

A runtime that applies a received batch, such as the native model that applies it to the list a screen shows, applies all of it or none of it. It checks every operation against the list as the operations before it leave it, and changes a row only when the whole batch is valid. A valid batch changes the list in one update: observers of that list hear of the whole batch together and never see the list between two of its operations, so a batch that clears a list and fills it again never shows an empty list. A batch that is not valid changes nothing and notifies nothing: the screen's list is never left half-changed, and no observer of that list hears of any operation in the batch. A runtime must read the whole batch before it applies any of it, so that a batch whose bytes are malformed is rejected as a whole, as [Malformed input](wire-format.md#malformed-input) says, and none of it is applied. This rule is for a batch whose bytes are well formed but whose operations are not valid against the list, such as an index past the end, a key the list already has, or a replace that changes a key.

The connection reports the rejection as a fault by calling the port synchronously. Its message identifies the operation that failed and gives the list size at that operation, after the preceding operations in the batch were checked. The host receives the report before the process ends inside that call: Swift stops in the sink call, and in Kotlin the core has the host end the process by a call on the same thread, as the [architecture](architecture.md#other-operations) describes. The runtime never requests a fresh replay or tries to apply later batches to the divergent list.

`Items` is an `IReadOnlyList<T>`, and a batch an `IReadOnlyList<ListOp<T>>`, not an `OahuList<T>`, because neither is a contract value. A keyed list changes by operations, so `Items` is a read-only view of its content now, and the implementation chooses the storage behind it: a source of many rows can keep a persistent list and not copy every row on every change. So the two rules above, that a list `Items` returned and a delivered batch never change, are the implementation's duty; the type does not enforce them. The rows, and any list inside a row, are contract values, and such a list is an `OahuList<T>`.

`IOahuKeyedList<T>` is invariant: a batch is a list of `ListOp<T>`, which is a record, and a class cannot vary in its type argument. So a keyed list of one row type is never a keyed list of another.

### A keyed list on a screen

A screen that lists tasks:

```csharp
[OahuContract]
public interface ITasksViewModel
{
    IOahuKeyedList<TaskRow> Tasks { get; }
}

public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;
```

The model has the rows from the moment the screen subscribes: say `t0` "Milk", `t1` "Bread" and `t2` "Eggs", which arrive as a `Clear` and three inserts. Now the view model marks Milk done, moves Eggs to the top and adds "Butter" at the end, in three batches before the next delivery turn:

```csharp
IReadOnlyList<ListOp<TaskRow>> markDone = [new ListOp<TaskRow>.Replace(0, new TaskRow("t0", "Milk", true))];
IReadOnlyList<ListOp<TaskRow>> eggsFirst = [new ListOp<TaskRow>.Move(2, 0)];
IReadOnlyList<ListOp<TaskRow>> addButter = [new ListOp<TaskRow>.Insert(3, new TaskRow("t3", "Butter", false))];
```

`Items` changes at each one. In the next delivery turn the screen receives the three operations as one batch, in that order. The `Move` refers to the list after the `Replace`, and the `Insert` to the list after the `Move`, so the screen ends with Eggs, Milk (done), Bread and Butter. The native list redraws Milk in place, animates Eggs to the top and Butter in at the end, and keeps every other row as it was.

## An example

A screen that shows a download:

```csharp
[OahuContract]
public interface IDownloadViewModel
{
    IOahuState<string> FileName { get; }
    IOahuState<DownloadStatus> Status { get; }
    IOahuEvents<string> Messages { get; }
}

public abstract record DownloadStatus
{
    public sealed record Waiting() : DownloadStatus;
    public sealed record Running(double Fraction) : DownloadStatus;
    public sealed record Failed(string Reason) : DownloadStatus;
    public sealed record Done(TimeSpan Took) : DownloadStatus;
}
```

`DownloadStatus` is a union: its value is one of four cases, each a record.

The screen sees the contract through a generated native model. The model has the file name and the status from the moment the screen subscribes, before it is first drawn, because a state's current value arrives during the subscribe call. The screen draws from them: a progress bar while the status is `Running`, the reason when it is `Failed`. When the view model changes the status, the model changes in a later delivery turn, and the screen redraws. If the view model sets the same status again, nothing reaches the screen.

The messages are different. The screen receives each one as it is published and shows it, for example as a banner that goes away. A message published before the screen subscribed never reaches it, unless the view model made its source hold messages for its first observer, as [Holding events for the first observer](#holding-events-for-the-first-observer) says. The same message published twice is shown twice.

The screen can also ask the view model to do something, such as retry the download. It does that through a method, as [Methods](#methods) says, and its [example](#methods-on-a-screen) extends this one.

## Methods

A **method** is how a screen asks its view model for something: to save, to retry, to open an item. It is an ordinary method of the contract interface, which the view model implements like any other. Methods need no type of their own.

```csharp
void Retry();
```

Streams carry values from the view model to the screen. Methods and edits go the other way: the screen calls them. An [edit](#editable-values) proposes a new value for one editable, and the view model settles it before `Edit` returns. A method asks for anything else, and its work may take time. [Events](#state-and-events), like every stream, go from the view model to the screen: the view model publishes an occurrence and the screen receives it. A method is not an event the screen sends, and an event is not a method's reply.

A method returns nothing to the screen. The screen calls it and goes on, and no native code waits on C#. The screen learns the outcome the way it learns everything else: from the streams. So whatever the screen must show about a call, such as a result, progress, an error, or whether a button can be pressed again, is a state, an editable, a keyed list or events that the method changes.

### What a method returns

A method returns `void` or `Task`.

- **`void`**: the method's work is over when it returns. So a view model does not implement a `void` method as `async void`. Such a method's work goes on after the call has returned, and an exception it throws after its first `await` is not a failure Oahu sees: it reaches the UI thread unhandled, where it usually ends the app. A method that awaits is declared `Task`. The analyzer will report an `async void` implementation of a contract's method; nothing does yet.
- **`Task`**: the method may `await`. Its work goes on after the native call has returned, and ends when the `Task` completes.

The screen calls both the same way, and gets nothing back from either. For the view model, the difference is what reaches the screen before the call returns. Everything a method changes before it returns to its caller reaches the screen before the outermost native call returns, as the [architecture](architecture.md#the-path-of-one-change) says. The one exception is what an event source publishes while it waits to release the occurrences it held for its first observer, as [Holding events for the first observer](#holding-events-for-the-first-observer) says. For an `async` method, what it changes before it returns is everything up to its first `await` of something not already complete, where it returns its `Task`. What it changes after that reaches the screen in later delivery turns, like any change. While the method waits at an `await`, delivery turns run as usual, so the screen can show a state that says the work is under way.

### What a method takes

A method takes no parameter, or one. Its one parameter is a **value parameter**, and its type is any type a contract value may have, as [Value types](#value-types) lists, with the exceptions the rest of this page gives: never `OahuUnit`, as [No value](#no-value) says, and never a union's case on its own, as [Rules for values](#rules-for-values) says. A nullable value (`T?`) is allowed. To pass several values, declare a record and take that:

```csharp
public sealed record Destination(string Folder, bool Overwrite);

void SaveTo(Destination destination);
```

A method with no parameter sends no bytes: its call is an empty message. A method with a parameter sends that value's bytes, as the [wire format](wire-format.md) gives them for its type.

A `Task` method may also take a `CancellationToken` as its last parameter:

```csharp
Task Refresh(CancellationToken cancellation);
Task Search(string text, CancellationToken cancellation);
```

- **It is not the value parameter.** A method with a token still takes at most one value, and `Search` above takes one.
- **It is not on the wire.** The screen does not pass it, and the native method has no parameter for it. Oahu passes the token.
- **It is cancelled when the screen that made the call closes**, as [Teardown](architecture.md#other-operations) says. Use it to stop work whose result no screen will show.
- **It is the last parameter, there is at most one, and it has no default value.** A `void` method takes no token: its work is over when it returns, so there is nothing left to cancel. A `CancellationToken?` is not the token, and it is not a contract value either.

### What is not allowed

A contract declares streams and methods and nothing else. These rules say what a contract may not declare, and what to do instead.

- **No split or inherited contract.** A contract is one declaration: it is not `partial`, and it extends no interface, not even another contract. Every member is declared on the contract itself, so that its streams and members have one order, as [Order](#order) says. To share something between contracts, share their records, unions and enums.
- **No result.** A method returns `void` or `Task` and nothing else: not `Task<T>`, `ValueTask`, a nullable `Task?`, a value or a return by reference. Publish the result through a stream.
- **At most one value parameter.** A method that needs several values takes one record of them. The token does not count.
- **No parameter modifiers.** A parameter is not `ref`, `out`, `in`, `ref readonly` or `params`, and a method takes no `__arglist`. Nothing comes back through a parameter, and the value is sent once. For several values of one type, take an `OahuList<T>` instead of `params`.
- **No optional parameters.** A parameter has no default value and no `[Optional]` attribute, and neither does the token. Native code always sends the value. Take a nullable value and treat null as "not given", or declare a second method, with a name of its own, that takes no parameter.
- **No generic methods.** Every type a method takes must be known when the contract is generated. Declare one method for each type, or take a union.
- **No overloads.** Two methods do not share a name, even when they differ only in their parameters, and `Refresh()` beside `Refresh(CancellationToken)` is an overload too. Native code calls a method by its name alone, so give each method its own name.
- **No `OahuUnit` parameter.** A method with no value declares no parameter, as [No value](#no-value) says.
- **No properties that are not streams.** A property of a contract is a get-only property whose type is one of the four stream interfaces, and is not nullable: `IOahuState<T?>`, not `IOahuState<T>?`. It has no setter and no `init` accessor, and does not return by reference. For something the screen asks for, declare a method.
- **No indexers.** Use a keyed list or a method.
- **No C# events.** Use an `IOahuEvents<T>` stream.
- **No static members.** A contract has no static method, property, field, operator or constructor, including static abstract members.
- **No default implementations.** A member has no body: the view model implements every member.
- **Accessible members.** A member is `public`, `internal` or `protected internal`, so that the code Oahu generates in the contract's assembly can call it.

The analyzer covers these rules: those for [the contract interface](#the-contract-interface); every rule of [Methods](#methods), for what a method returns and takes, the rules above, and the [method names](#method-names) apart from the names taken on the native side, which the native emitters report; the [rules for values](#rules-for-values), with those for rows; the rules of [Names](#names) on what a name is made of and how it starts, for each kind of name that section lists, which includes the contract interface's name and the names of its streams, its methods and their parameters; and the rule on [no value](#no-value). It reports all of them, as [Rules](contract-model.md#rules) lists, with the record rules listed under [Rules for values](#rules-for-values). Across the contracts of one assembly it also reports two contracts with one native name, a type that one contract uses with another contract's native name, and two types of one name that two contracts use, which are not one type, as [Native names](contract-model.md#native-names) says.

### Failures

A method that throws, or whose `Task` fails or is cancelled, is a **failure**, as the [architecture](architecture.md#other-operations) says. It is reported to the host, and the app continues. The report is what the method threw, or what awaiting its `Task` throws, so for a `Task` that failed with several exceptions it is the first of them. Two kinds of exception are passed over in that search, and the report is the first exception of the `Task` that is neither, if there is one. One is a fault this loop has already reported, which the method let go, as the rule below on a fault the method lets go says; this holds before the close and after it. The other is a cancellation, after the close, for a method that takes the screen's token, as the first rule below says. A `Task` whose exceptions are all passed over reports nothing. Looking past the first exception builds the `Task`'s `AggregateException`, whose message reads the UI culture: if that throws, as an app's culture whose name cannot be read does, the search stops there, and nothing more is reported. The report is made on the UI thread: inside the call, when the method threw or its `Task` had already ended when it returned, and otherwise in a later pass of the run loop, once the `Task` has ended. An outcome observed inside the call is reported even when the method has ended the loop. One left for a later pass goes through the loop, and a loop that has ended drops it: a `Task` that ends after its loop has ended, or that ended in time but whose outcome was still waiting for that pass when the loop ended, is not observed, and its exception is left to the runtime's `TaskScheduler.UnobservedTaskException`.

- **A cancellation after the close is not reported.** Once the screen's token is cancelled, because the screen that made the call closed, an `OperationCanceledException` from a method that takes the token is expected and is not reported, whether the method throws it or its `Task` ends cancelled, and whichever token the exception carries. A method that takes no token reports every cancellation, before the close or after it. This is decided when Oahu observes that the method has ended, on the UI thread, by looking at the screen's token then: Oahu does not ask what cancelled the method or when. So a `Task` cancelled by a timeout of its own shortly before the close, and observed after it, is not reported either.
- **Any other failure after the close is reported.** A method that throws something else, or whose `Task` fails, is a failure whether or not its screen has closed.
- **What a callback on the token throws is a failure.** A callback that a method, or code it gave the token to, registered on the screen's token runs when the screen closes, inside the exporter's `Dispose`, which cancels the token on the UI thread. It runs on the UI thread too, unless it was registered with `useSynchronizationContext: true` on a thread that had a `SynchronizationContext`: then .NET runs it through that context's `Send`, while `Dispose` waits, wherever that `Send` runs it. The base `SynchronizationContext` runs it on the calling thread, the UI thread, and another context may run it on a thread of its own. WinUI's `DispatcherQueueSynchronizationContext` does not support `Send` and throws `NotSupportedException`, so there a callback registered before the close does not run when the screen closes, and `Dispose` reports that exception as a failure. That holds for a registration made on the UI thread too, as .NET calls the context's `Send` even when it is the current one. Changing a source bound to the loop from the callback is a fault only when it runs on a thread other than the UI thread. A callback that needs the UI thread never needs `useSynchronizationContext`: Oahu cancels the token on the UI thread, so the default registration runs it there, and registering with a context can only move it off that thread or, on WinUI, stop it from running. A callback that must run on another thread, such as one releasing what that thread owns, can register with that thread's context, if the context supports `Send`. All of this is how the close runs a callback registered before it. One registered after the close, on a token already cancelled, runs at once inside `Register`, on the thread that registers it, and not through any context. What it throws comes out of `Register`, to the code that registered it, and is not a failure of the close's. If a callback throws, every other callback still runs, and then what each threw is reported as a failure of its own, on the UI thread, as it was thrown, in the order they threw, before `Dispose` returns, as it is when a method throws. An `OperationCanceledException` a callback throws is expected and is not reported. An `AggregateException` a callback throws is one failure, reported whole, whatever it holds. That includes the one a token source linked to the screen's token, as `CancellationTokenSource.CreateLinkedTokenSource` makes, throws from its own cancel when its callbacks throw. When a callback throws, .NET builds an `AggregateException` of what they threw, and its message reads the thread's UI culture, which is the app's. If the UI culture throws then, what it threw is reported as the one failure, in place of what the callbacks threw, and `Dispose` still throws nothing. If the culture throws an `AggregateException` itself, it cannot be told from .NET's: what it holds is reported as what the callbacks threw would be, each failure on its own and no cancellation. An empty one, which .NET's never is, is reported whole, as the one failure. If the culture throws an `OperationCanceledException`, nothing is reported, as for a cancellation a callback throws.
- **A null `Task` is a fault.** A `Task` method that returns null instead of a `Task` breaks a rule of the seam, so it is a [fault](architecture.md#other-operations), not a failure, and the app ends.
- **A fault the method lets go is not a failure too.** When a method breaks a rule of the seam that its own loop checks, such as having a worker change one of its sources and awaiting that work, the loop reports the fault and throws an `OahuFaultException` to the code that broke the rule. If the method lets that exception go, it is the fault, already reported, and is not reported as a failure as well. Among a `Task`'s exceptions it is passed over: a real failure after it is still reported, as when the method returns `Task.WhenAll` of a task that let the fault go and one that failed. A method that awaits `Task.WhenAll` instead is thrown only the first of its exceptions, so if that is the fault, the method lets go the fault alone, and the failure behind it is lost in the method, where Oahu never sees it.
- **Code after an `await` may run after the close.** The rest of the method, its `catch` and its `finally` run when what it awaits completes: possibly after the screen has closed, and after the host has disposed what it owns for the view model. So that code must not rely on them still being there: check the token, or a flag of the view model's own, first.

Nothing about a failure is returned to the screen. A failure is for what the view model did not expect. When the user should see that something went wrong, such as a save refused or a network that is offline, catch it in the method and publish it through a stream, such as a state that holds an error message.

### Threading and re-entrancy

A method is called on the UI thread, like everything on the seam, as the [architecture](architecture.md#invariants) says. A change it makes to a source must be made on the UI thread too, after an `await` as before one. Where the code after an `await` resumes is specified with [the loop](loop.md#where-code-after-an-await-resumes). A method's code that continues off the UI thread, as it may after `ConfigureAwait(false)`, must not change a source there: once the source is bound to a loop, that is a fault.

A call the screen makes while it is receiving a message is not outermost. What it changes is delivered later in the delivery turn already running, not before the call returns, as the [architecture](architecture.md#the-path-of-one-change) says. The one exception is what an event source publishes while it waits to release the occurrences it held for its first observer, as [Holding events for the first observer](#holding-events-for-the-first-observer) says.

Oahu does not wait for a `Task` method to finish before it runs the next call. The screen can call a method again, or call another, while an earlier call waits at an `await`. A disabled button does not stop a second call: a tap already on its way arrives before the screen redraws. So a method that must not overlap itself checks a state's `Current` in its body, such as one that says a save is running, and returns early.

### Method names

- **One name, one method.** Native code calls a method by its name alone, which is why a contract has no overloads.
- **Names follow the name rules.** A stream's name, a method's name and the name of a method's value parameter follow the rules of [Names](#names). Native parameter names within one method must differ when compared ignoring ASCII letter case and underscores. A method takes at most one value parameter, so this holds automatically. A trailing `CancellationToken` is supplied by Oahu and has no native parameter name.
- **Names differ in more than letter case and underscores.** No two of a contract's stream and method names are equal, compared ignoring letter case and underscores, as [Names](#names) says: not a method `Save` and a state `save`, not a method `SaveAll` and a method `Save_All`, and not two methods `Save`. Native code writes names in its own casing, such as `save` for a method `Save` in Swift, and a snake-case name such as `save_all` is made from `SaveAll` and from `Save_All` alike, so each pair would be one name there. An editable and its own edit share one name, and that is not a clash.
- **Some names are taken on the native side.** A generated native model has members of its own, and each native language has keywords, so a few names cannot be a stream's or a method's. Some pairs of names clash on a native platform too, such as a state `Title` beside a method `GetTitle()`: in Kotlin, both are `getTitle()` on the JVM. The native emitters list these names and report these clashes when native code is generated, in later milestones of the [roadmap](roadmap.md).

[Order](#order) says how methods are numbered.

### Methods on a screen

The download screen from the [example](#an-example), with three methods:

```csharp
[OahuContract]
public interface IDownloadViewModel
{
    IOahuState<string> FileName { get; }
    IOahuState<DownloadStatus> Status { get; }
    IOahuEvents<string> Messages { get; }

    void Cancel();
    void SaveTo(Destination destination);
    Task Retry(CancellationToken cancellation);
}

public sealed record Destination(string Folder, bool Overwrite);
```

While the status is `Running`, the screen shows a Cancel button that calls `Cancel()`. The call sends no bytes. The view model stops the download by cancelling a token source of its own, which the download also watches, and sets the status to `Failed`, so the screen shows the reason as soon as the call returns. When the status is `Done`, the screen lets the user pick a folder and calls `SaveTo` with a `Destination`; the view model saves the file and publishes "Saved" on `Messages`, which the screen shows as a banner. When the status is `Failed`, a Retry button calls `Retry`. The view model sets the status to `Waiting` before its first `await`, so the screen shows that at once, and then awaits the download, setting the status to `Running` and finally `Done` or `Failed`. `Retry` catches the `OperationCanceledException` that `Cancel()` causes. That cancellation is expected, and uncaught it would be reported as a failure, because the screen is still open. After the `await`, `Retry` also checks that it was not cancelled before it sets the status, so that it does not overwrite the `Failed` that `Cancel()` set. The screen waits on none of these calls: it learns each outcome from `Status` and `Messages`. If the user closes the screen during a retry, the token is cancelled and the download stops, and the cancellation is not reported as a failure.

## Value types

A stream carries values of these types. Each links to the section of the wire format that gives its bytes.

| Type | In C# |
| --- | --- |
| [Boolean](wire-format.md#booleans) | `bool` |
| [Signed integers](wire-format.md#signed-integers) | `int` and `long` |
| [Double](wire-format.md#doubles) | `double` |
| [String](wire-format.md#strings) | `string` |
| [Instant](wire-format.md#instants-and-durations) | `DateTimeOffset`, to the millisecond, without its offset |
| [Duration](wire-format.md#instants-and-durations) | `TimeSpan` |
| [Color](wire-format.md#colors) | `OahuColor`, as [Colors](#colors) says |
| [Enum](wire-format.md#enums) | An enum |
| [Record](wire-format.md#records) | A positional `sealed record` or `readonly record struct`, or one with no state and no parameter list, as **One primary constructor** in [Rules for values](#rules-for-values) says |
| [Union](wire-format.md#unions) | An abstract record with its cases nested directly in it |
| [Nullable value](wire-format.md#nullable-values) | `T?` of any of these except a nullable value: a nullable value's type is never itself nullable |
| [List](wire-format.md#lists) | `OahuList<T>` of any of these, as [Lists](#lists) says |
| [No value](wire-format.md#the-no-value-type) | `OahuUnit`, only as the whole type of an events stream, as [No value](#no-value) says |

A keyed list's rows are records or unions, as [Rows and keys](#rows-and-keys) says, and its batches are written as [Keyed-list batches](wire-format.md#keyed-list-batches) says. No other numeric type can cross. Values are immutable: a contract value never changes once it is built, as **No setters** in [Rules for values](#rules-for-values) says. Records and unions nest at most 64 deep, as [Nesting depth](wire-format.md#nesting-depth) says.

## Rules for values

The wire format relies on these rules and gives no bytes to a type that breaks one. When a C# project references the `AdamE.Oahu` package, the analyzer checks the records, unions and enums its `[OahuContract]` interfaces use, as it reads each contract. It reports an error for an instance setter (`OAHU001`), an `init` accessor other than the compiler-generated positional one (`OAHU002`), or a record struct declared without `readonly` (`OAHU003`), which are **No setters**. It also reports, as [Rules](contract-model.md#rules) lists, a value whose type is not one a contract value may have (`OAHU019`); of the rules below, **Cases** (`OAHU020`), **No value** (`OAHU021`) and **Type names** (`OAHU022`), and the other rules for their declarations, `OAHU023` to `OAHU033`, which are **Records**, **Copy constructors**, **Derived records**, **One primary constructor**, **No required members**, **Unions**, **Case order**, **Enums**, **Not generic**, **Accessible** and **Field names**; the rule of [Lists](#lists) that a type has at most eight lists (`OAHU044`); and **Named in generated C#** (`OAHU046`). It reports the rules across types as well, `OAHU034` to `OAHU038`, which are **A value can be built**, **Cycles**, **List items**, **Rows** and **Nullable reference types**.

The analyzer reports a problem of a record in the record's source file when the record is in the contract's compilation. When the record comes from a referenced assembly or project, it reports the problem on the stream, parameter or field that uses the record, as [Rules](contract-model.md#rules) says. It reports it once for each contract, on the first use through which the contract reaches the record, however many uses the contract has. A `#pragma warning disable` around that use hides the analyzer's report, and not the problem: the contract still breaks the rule, so it has no model and no exporter, and the generator's own error on the contract's name, `OAHU900`, still quotes the rule. The analyzer does not move the report to another use that the `#pragma` does not cover. A referenced assembly does not show everything source does: [Rules that only source shows](contract-model.md#rules-that-only-source-shows) lists what it leaves out, and the [conformance cases](../tests/conformance/contracts/no-setters/README.md) show it for **No setters**. Those rules are checked on a type the contract's compilation declares. A record of a referenced project is read as the project's reference assembly shows it, in an editor as in a build, though the editor has the project's source: the build decides whether a contract has an exporter, so the two must agree on which rules a contract breaks. To have such a record checked in full, give its own project a contract that uses it.

On a record struct that is not `readonly`, `OAHU003` covers the positional setters the compiler writes. A setter or `init` accessor the record declares still has its own diagnostic.

In a referenced assembly the analyzer reads a record's fields from the `Deconstruct` the compiler wrote for it, which the compiler marks `[CompilerGenerated]`, and tells a record struct by the equality operator the compiler wrote and marked for it. Roslyn 4.2, the compiler of the .NET 6.0.300 SDK, is the first to mark them. A record class from an assembly compiled before it is refused, with a message to recompile that assembly, and a record struct from one is not told from an ordinary struct, so it is not a value. The mark is an attribute, which an author can put on a method too, so a marked `Deconstruct` is taken as the compiler's only when it has the compiler's shape: public, returning nothing, each field an `out` parameter, and each field a member of the record of its name and type that generated code can read. Any other is refused, as `OAHU028` on the stream that uses the record. Source analysis has the record declaration, and needs no mark.

- **Records.** All of a record's state is in the parameters of its primary constructor, for a record class and a `readonly record struct` alike, and each positional property is the one the compiler generates from its parameter, or, for a union's case, the one its union's parameter of the same name generates. A record's body does not redeclare a positional property, and does not declare a C# field with a parameter's name, such as `public string Name = Name;`. Hiding a positional property a case inherits from its union, with `new`, is redeclaring it. An instance property declared in its body is computed each time it is read, by an expression body or a `get` accessor with a body, and has no storage of its own, as **No setters** says. A union's abstract record may also declare an abstract property with a getter only, such as `public abstract double Area { get; }`, which each case overrides with a computed one: it has no storage either. A redeclaration allows a record whose state is not all in its fields, or whose `with` expression and constructor disagree: one with no initializer never stores the parameter; one whose initializer is not exactly the parameter, such as `= Name.Trim()`, or whose `init` changes or drops the value, keeps a value other than the one it was given; one with an expression body, such as `=> "x"`, is a field on the wire whose value is never stored, beside a computed property; one can differ from its parameter in nullability or be private; and a C# field takes the place of the property, so the value is not stored in the property the compiler generates. An attribute for the property goes on the parameter, with `[property: ...]`. The analyzer checks this rule in full in source, as `OAHU025`, where a property that keeps a value with the `field` keyword has storage too. A referenced assembly does not show a consumer the private field behind such a property, so there it looks computed. A referenced assembly preserves modifiers such as `virtual` and `required`, as well as `[Obsolete]` on an individual accessor. The analyzer uses these to diagnose redeclarations in a consumer. A generated property can carry `[property: Obsolete]` on its positional parameter. The `EqualityContract` property the compiler writes for a record class is not state. A property of that name that a record declares, or any on a record struct, which the compiler gives none, is checked like any other. A plain public auto-property redeclaration with `get` and `init` and the parameter's own type, such as `public string Name { get; init; } = Name;`, compiles to the same metadata as the property the compiler generates, whatever its initializer is. The compiler also emits `[property: AllowNull]` on a positional parameter as the same setter value-parameter attribute as `[param: AllowNull]` on a declared `init` accessor. Likewise, `[property: MaybeNull]` can produce the same getter return attribute as `[return: MaybeNull]` on a declared getter. To diagnose these redeclarations, run the analyzer with both the contract and record in source.
- **Copy constructors.** A contract record class, including a union and each of its cases, must use the copy constructor the compiler supplies. Every field must carry over exactly unless the `with` initializer changes it. For example, `private Item(Item other) { Name = other.Name.Trim(); }` on `sealed record Item(string Name)` would change `Name` even in `item with { }`. The analyzer reports an author-declared copy constructor in source, as `OAHU026`. A .NET 11 project reference omits a sealed record class's private copy constructor from the reference assembly. In that assembly, the generated clone method has the same signature whether the compiler or the author supplied that constructor. A consuming analyzer cannot distinguish the two there. A constructor that takes the record by `ref` or `in` is another overload, not a copy constructor: the compiler still writes its own beside it, and `with` uses that one. A `readonly record struct` may declare a constructor taking its own type. A `with` expression copies the struct's fields directly, so only an explicit constructor call uses that overload.
- **Derived records.** A contract record derives from no record, with one exception: a union's case derives from its union's abstract record, and from nothing between. That abstract record derives from no record. And no record derives from a contract record other than a union: a record class is `sealed`, as each case is. A record derived from it could hold state that none of its fields carries, and nothing on the wire would say which record it is. A base record outside a union would add nothing: it is not a value, it is not on the wire, and the rule below makes a derived record repeat every parameter it has. A case has, for each parameter of its union's primary constructor, a parameter of its own with the same name and the same type, nullability included, and passes exactly that parameter, by position or by name in any order, as the case `Card(string Key, string Text) : Row(Key)` does in the union `abstract record Row(string Key)`. Each argument goes to one of the union's parameters, each to a different one: a name that only another constructor of the union has takes the call to that one, as `: Row(Count: Count)` would in a case with a parameter `int Count`, if the union declared `protected Row(int Count)`. It does not pass a changed value, a converted one, one with `!`, a constant or another parameter, and it does not leave one of the union's parameters to its default value. For the same reason no constructor of the union has an `[OverloadResolutionPriority]` above the one that takes its fields: that one would take each case's call wherever the case's arguments convert to its parameters, as `protected Row(object key)` would take a string. With `: Row(Key + "!")` the record holds `"k!"` when it was built from `"k"`, so a copy rebuilt from its fields holds `"k!!"` and does not equal it. With `: Row(Text)` the `Key` argument is dropped and two records built with different keys are equal, because a parameter named like an inherited property gets no property of its own. A constant or a default value is state that is in none of the record's fields. For the same reason, no other parameter of a case has the name of a property the case inherits, such as a computed `Area` on its union: that parameter too would get no property, and its argument would be dropped. The analyzer checks this in source, as `OAHU027`. An analyzer reading a referenced assembly sees a constructor's parameters but not what it passes on, nor a union's constructor that is private, so there it checks only that the names and types match, that no other parameter is named like an inherited property, and the priorities of the union's constructors it sees.
- **No setters.** A contract value never changes once it is built. So no instance property of a contract value has a `set` accessor: not a computed property or an indexer, and not one on a union's abstract record or a case. Only the positional property the compiler generates has an `init` accessor; **Records** does not allow a redeclared one. A computed property and an indexer have a getter only. An `init` accessor on one either does nothing or sets a property other than the one it is on: with `public string Upper { get => Name.ToUpper(); init { } }` on `record Item(string Name)`, `item with { Upper = "X" }` builds and returns an unchanged value, and with `init => Name = value;` it changes `Name` instead. Any instance member with storage of its own is state outside the primary constructor, which **Records** does not allow, whether or not it can change: a stored property, such as `public string Upper { get; } = Name.ToUpper();` or `public string Upper { get; init; } = Name.ToUpper();`, an instance field with any other name, such as `public int Count;`, and a field-like event, such as `public event Action? Changed;`, whose hidden delegate field record equality compares. A `with` expression copies such storage as it is, so `item with { Name = "b" }` keeps the old `Upper` and does not equal `new Item("b")`. A static member, such as `public static readonly Item Empty = new("");`, is not part of any value, and this rule does not apply to it. A value that changed after it was sent would still equal itself, so nothing would be delivered and the screen would go on showing the old value. A record struct that is a contract value is a `readonly record struct`, as [Value types](#value-types) says, and this rule applies to it as to a record class. A referenced assembly does not show a private setter, or an internal one to a consumer without friend access, as [Rules that only source shows](contract-model.md#rules-that-only-source-shows) says. To catch these setters, run the analyzer where the record is in source.
- **One primary constructor.** Generated code builds a record or a union case through its primary constructor, whose parameters are its fields, as **Records** says, and reads each field through its property. It passes the fields by position, in the order of the parameters, each as an expression of exactly the field's type, and never by name. So a record may declare other constructors beside its primary one, such as one that takes the same fields in another order, one with an optional or a `params` parameter, or one that takes a field as a type it converts to, and the call still binds to the primary one. Not when another constructor has a higher `[OverloadResolutionPriority]`: the compiler then looks at no constructor of a lower priority, so that one takes the call wherever the fields convert to its parameters, as `[OverloadResolutionPriority(1)] public Item(string name, long n)` does in `record Item(string Name, int N)`, and the record would be built with `N` of `0`. So no constructor that generated code can call has an `[OverloadResolutionPriority]` above the one that takes the fields. A positional parameter has no modifier, as a method's parameter has none: not `in` or `ref readonly`, the two the compiler allows there, because the argument is copied into the field either way and generated code passes it as it is. Compiled code does not mark which constructor that is, so generated code finds the fields through the record's `Deconstruct`, which the compiler writes with the same parameters and marks `[CompilerGenerated]`. A record with fields does not declare a `Deconstruct` with the types of its primary constructor's parameters, in order: the compiler would then write none, and nothing in compiled code would say what its fields are. That holds whatever the declared one's parameters are named, and whatever their nullability, such as `Deconstruct(out string? Id, out int count)` in `record R(string Id, int Count)`. Any other `Deconstruct` is allowed, such as one with other types or another number of parameters, but none of the author's is marked `[CompilerGenerated]`, so that compiled code tells the compiler's by its mark. A record with an empty parameter list or none, such as `public sealed record Marker { }`, is allowed, and has no state, since **Records** puts all of a record's state in its parameters. The compiler gives it no `Deconstruct`, so its primary constructor is the accessible one with no parameters. A record with no parameter list has that constructor: `sealed record R { public R(int x) { } }`, which has none, is not allowed. A record of a referenced assembly has an accessible constructor that takes the fields its `Deconstruct` shows, by name and type; its primary constructor does. In a referenced assembly the analyzer reads a record's fields from the compiler's `Deconstruct`, as described above: a record compiled before Roslyn 4.2 is refused, and so is one with more than one `Deconstruct` marked `[CompilerGenerated]`, which would leave its fields unknown. The analyzer reports this rule as `OAHU028`. It sees a declared `Deconstruct` in source only.
- **No required members.** No member of a record or of a union's abstract record is `required`. Only a field or a property with a `set` or `init` accessor can be `required`, and of those **Records** and **No setters** allow only the positional property the compiler generates, which is never `required`. Marking a constructor `[SetsRequiredMembers]` does not make a `required` member allowed: the mark only turns off the compiler's check that the member is set, and generated code, which calls the primary constructor with no object initializer, never sets it.
- **Unions.** A union is an abstract record with at least one case. Every case is a sealed record declared directly inside the union and derives directly from it. Only these cases may derive from the union: a record declared beside the union, or inside a case or another nested type, cannot. A value of such a type would reach generated code that knows no case of it, which refuses it: the app ends in a fault that names the union and the value's type. The analyzer looks for such a type in the union's own assembly and in the contract's, and reports it as `OAHU030`; it cannot see an assembly that references the union's and derives from a public union there.
- **Cases.** A case record is never used on its own, as the type of a field, a list's items, a nullable value, a stream or a method's argument; use the union there, or a separate record with the same fields.
- **Case order.** A union's cases are all in one declaration of the union, and each case is declared once: a `partial` case has no other part. A case's index on the wire is its position in declaration order. Across the parts of a `partial` union, that order would depend on how the compiler orders the files, and a case declared more than once would have more than one position. The union's other members may be in other parts. The analyzer checks this in source only: a compiled assembly does not record in which part a case was declared, or that it was partial. The cases may be in any one part. When they are in more than one, every case outside the part with the union's parameter list is reported, and a union with no parameter list has no such part, so every case is reported. A case declared in more than one part is reported for that, and counts toward no part.
- **Lists.** A list in a contract value is an `OahuList<T>` and nothing else: not `IReadOnlyList<T>`, an array, `List<T>` or `ImmutableArray<T>`. Those compare by reference, so a record holding one would compare unequal to a rebuilt copy of itself, and they can change after they are delivered. With `OahuList<T>`, the compiler's record equality is Oahu's equality, as [Equality](#equality) says.
- **Absence.** `?` is the only way a value can be absent. A value whose type has no `?` is never null: a string, a record or a list has no presence byte. C# does not keep a string, a record class or a union from being null when the program runs. The generated exporter refuses such a null where it reads it, and the app ends in a fault that names the value, such as `PartRow.Name is null. A value whose type has no ? is never null.` A keyed list's row and its key are the exception: the writer checks them itself, before the row's generated code runs, as [Keyed-list batches](wire-format.md#keyed-list-batches) says. `KeyedListSource<T>` refuses a null row or a null key when it is given one. A keyed list that is not Oahu's own can deliver one, and then the app ends in a fault that is the writer's `ArgumentException`, which names no value.
- **A value can be built.** Every record and union has a value that can be built, because no message can carry a type that has none. A value that is neither a record nor a union always exists, a nullable value can be absent, and a list can be empty. A record can be built when each of its fields can, and a union when at least one of its cases can. So `public abstract record U { public sealed record C(U Next) : U; }` is not allowed; adding `public sealed record End() : U;` makes it allowed. **Cycles** gives the rule for records alone. The analyzer reports, as `OAHU034`, a union that has no case that can be built and holds itself through records and unions that cannot be built either, and, as `OAHU035`, a record that breaks **Cycles**. A record or union that cannot be built only because it holds one of those is not reported as well: fixing that one fixes it. So a union is not reported when the only case that would end it holds a record that breaks **Cycles**: once the record is fixed, that case ends the union. A union is reported only when no case would end it, however its records are fixed. And a union that holds itself only through a union that can be built is not reported: that union's case that can be built ends the way back, and what blocks the first union is another, which is reported.
- **Cycles.** No record contains its own type through record fields alone, directly or through other records, with no list, nullable value or union on the way.
- **Enums.** An enum has at least one member, no two members with the same number, no two members whose names are equal, compared ignoring letter case and underscores, as [Names](#names) says, such as `On` and `on`, and no `[Flags]` attribute. Native code writes member names in its own casing, such as `on` for both in Swift. A value that is none of the enum's members, such as `(Priority)8`, has no bytes, as [Enums](wire-format.md#enums) says: the generated exporter refuses it, and the app ends in a fault that names the enum and gives the number.
- **List items.** A list's item type is never a record that is no bytes, which is a record whose fields are all records that are no bytes, such as a record with no fields; a nullable value of such a record is allowed.
- **Rows.** A row is a record or a union that implements `IOahuKeyed`, and these rules are the row's own, wherever a contract uses it: in a keyed list, which takes nothing else for its row, or as any other value. A row implements `IOahuKeyed` through a positional `string Key` parameter: on the record, or on every case of the union, which passes it unchanged to the union's base record. A union's case that implements `IOahuKeyed` when its union does not is a row of its own; when the union has a positional `Key` too, the case passes its own on, and the union's property is the case's key, as in `sealed record One(string Key) : Choice(Key), IOahuKeyed` inside `abstract record Choice(string Key)`. A keyed list's row is never nullable: the analyzer reports a nullable row with the stream's shape, as `OAHU009` on the keyed list. The `Key` that `IOahuKeyed` returns is the property of that parameter, not another implementation, so the key the screen sees is the one C# compares. A row has no field whose name equals `Id`, compared ignoring letter case and underscores, as [Names](#names) says; [Rows and keys](#rows-and-keys) gives the reason. The analyzer reports these as `OAHU037`: a keyed list whose row is not a row on the keyed list, and the rest on the row's type. It reports an implementation of the key once, where it is declared, however many cases inherit it, and none of a row with no positional `Key`, which is refused for that alone.
- **No value.** `OahuUnit` is only ever the whole type of an events stream, as [No value](#no-value) says.
- **Type names.** No two enums, unions or records other than union cases that a contract uses, directly or inside other values such as fields, union case fields and list items, have equal simple names, the name without its namespace or containing types, compared ignoring letter case and underscores, as [Names](#names) says, because native code names types by it. A contract cannot use both an enum `Mode` and a record `MODE`, because on a file system that ignores case, such as the default on macOS and Windows, their generated files are one file. Union cases are exempt: in generated native code, each case name is scoped to its own union, so a contract can use both `DownloadStatus.Failed` and `SaveStatus.Failed`. Nor does a type that a contract uses have the contract's [native name](contract-model.md#native-names), compared the same way, because the contract's native model is declared beside its types: a contract `IDownload` cannot use a record `Download`. The contracts of an assembly share that module, so the same holds across them, as [Native names](contract-model.md#native-names) says: a contract `IUpload` cannot use a record `Download` beside a contract `IDownload`, and two contracts cannot use two different records `Item`, such as `Downloads.Item` and `Uploads.Item`, though they can both use one. The analyzer reports this across an assembly's contracts as `OAHU043`, and the native code generator across the assemblies of an app.
- **Case names.** A union case may share a simple name with a type outside its union, such as a case `Result.Error` beside a record `Error`. Inside the union, the case's name hides the other type, in C# as in native code. So in C#, a field of another case that holds the record names it in full, such as `Failed(global::App.Error Cause)`: a plain `Error` there is the case `Result.Error`, which **Cases** forbids as a field's type. Generated native code must resolve the field to the same outer type. In Swift, the emitter can declare a top-level alias in the generated module, for example `public typealias _OahuOuter0 = Error`, and use `_OahuOuter0` inside `Result`. The alias binds to the module's own record before entering the union's scope, even when a type has the module's name and the standard library also declares `Swift.Error`. The emitter chooses a name unused in both scopes and gives the alias sufficient visibility for every signature that uses it. A case's name is never its own union's name, compared ignoring letter case and underscores, as [Names](#names) says: C# already forbids a case `Status.Status`, and this rule also forbids `Status.STATUS`. A case's name is never the name of a field of its union's base record either, compared the same way: C# already forbids a case `Key` in a union whose base record has a `Key` field, and this rule also forbids a case `KEY` there, because native code writes both names in its own casing, such as `key` in Swift. No two cases of one union have equal names, compared the same way, such as `Done` and `DONE`, because native code could not tell them apart. The analyzer reports these three as `OAHU042`.
- **Not generic.** A record, a union, a union's case or an enum is not generic, and is not declared in a generic type.
- **Accessible.** An enum, record or union that a contract uses, and each case of a union, is `public` or `internal` and not `file`-local, and so is every type it is nested in, as for the contract; an `internal` type of another assembly gives the contract's assembly access with `InternalsVisibleTo`. Generated code is in the contract's assembly, so the analyzer checks access from there, as the compiler does, and reports it as `OAHU024`.
- **Named in generated C#.** Generated code names each record, union and enum a contract uses, and each case, from `global::` or from an extern alias of the project's references, as [The generated exporter](#the-generated-exporter) says. Under one of them, the type's name binds to it. Two assemblies that the project references with no alias, or with one alias in common, and that declare one full name, or one name of a namespace or type the type is in, name neither type with that qualifier: give the reference to the one a contract uses an alias of its own, as the C# code that names it has to. A contract in the global namespace has its exporter there, where the file declares the aliases at file scope, and a global using alias of the same name hides one: declare the contract in a namespace. Where no qualifier names the type, the analyzer reports `OAHU046`.
- **Nullable reference types.** No reference type of a contract, or of the records and unions it uses, is oblivious, with no nullable annotation, so that a type without `?` means a value that is never null, as **Absence** says. Code with nullable reference types enabled gives every reference type an annotation. The analyzer reports, as `OAHU038`, a contract, record, union or case that has an oblivious reference type among its streams, its methods' parameters or its fields, in source and in a referenced assembly alike. It reads the types, not the setting: a record of value types only, such as `readonly record struct Point(int X, int Y)`, has no reference type to read differently, and is accepted wherever it is declared. A field whose type has no annotation is reported as this alone: until it says whether it is nullable, it is not taken to hold its record or union, so no record holds itself through it, `OAHU035`, it leaves no union without a case that can be built, `OAHU034`, and it is no list item that is no bytes, `OAHU036`.
- **Field names.** No two fields of a record or a union case have equal names, compared ignoring letter case and underscores, as [Names](#names) says, such as `Name` and `name`, because native code could not tell them apart.

### Names

These rules cover more than the names of [value types](#value-types). They cover every name in a contract that reaches generated native code, and the rule **Names are ASCII** lists each kind.

- **A generated type name must be available on its target.** This applies to the native model of a contract and to each record, union, union case and enum the contract uses, including types reached through another value. Check the spelling the emitter will write in the scope where it will declare or refer to the type. For a union case whose name is a keyword, the emitter first uses the target's escaped identifier wherever required in the declaration and its references. For example, Swift accepts a nested case type named `Self` when written with backticks. The emitter reports the name if escaping still leaves a required reference unusable, as when Swift reads a qualified nested `Type` as a metatype. For other types, a spelling reserved for types in that scope, such as Swift's `Self` or `Any`, is unavailable. Two types the emitter declares in the same scope must have distinct names, including generated models and helpers.

  Every type reference in generated code must resolve to its intended declaration in that scope, including references to Oahu runtime types, platform types and other generated types. This applies to each module or package name used to qualify a reference, too. For example, a generated record named `Swift` can hide the module in `Swift.String`. A shared spelling is allowed when the emitter can still name the intended type, whether directly, through qualification or through an alias. A union case scoped to its union may share a name with an unrelated type when the emitter can still refer to both, as **Case names** says. Each native emitter lists the names its output reserves and reports the contract type, its generated spelling and the conflicting name when it generates code. The [roadmap](roadmap.md) places these checks with the native emitters.
- **A name is the identifier as the C# compiler knows it**, without a leading `@` and with Unicode escapes resolved: `@event` is the name `event`, and `\u0041` is `A`. The compiler also drops a formatting character inside an identifier, such as U+200D, so `Na\u200Dme` is the name `Name`.
- **Names are ASCII.** Every name in a contract that reaches generated native code uses only the letters `A` to `Z` and `a` to `z`, the digits `0` to `9` and the underscore. That is the name of a contract interface, a record, a union, a union case, an enum, an enum member, a field, a stream of any kind, a method and a method's parameters. Two kinds of name are not covered, because generated native code does not use them: the name of a method's `CancellationToken` parameter, for which the native method has no parameter, and the names of the namespaces a contract's types are declared in and of the containing types that are not themselves a contract interface, a record, a union or an enum, such as a static class that a contract's records are nested in. A union is the containing type of its cases, and its name is covered. The analyzer reports a name with any other character as `OAHU039`. A case's field that repeats its union's is reported once, on the union.
- **Native keywords.** For a record field, enum member, union case or method parameter, the native emitter checks the spelling after applying the target's casing rules. If that spelling is a keyword in the position where it is used, the emitter uses the language's escaped identifier wherever required, in the declaration and in generated references. For example, a Kotlin field named `fun` is declared as ``val `fun`: String``, and a Swift enum case generated from `Class` is declared as `` case `class` ``. Escaping preserves the identifier for name comparisons and leaves wire field order and case indexes unchanged. If the target cannot express that identifier in a required position, the emitter reports the contract member, generated spelling and target at generation time. Streams and methods also follow [Method names](#method-names).
- **A name starts with a letter.** A leading underscore is not allowed, and neither is a digit, which C# does not allow either. Swift makes members of its own whose names start with an underscore, such as the storage of a property wrapper and of an observable class's property, so a name that starts with one could clash with them. And in Swift `_` alone is not an identifier, and Kotlin reserves every name made only of underscores. So no platform refuses a name for how it starts. The analyzer reports a name that does not start with a letter as `OAHU040`.
- **A type's name starts with an upper-case letter**, `A` to `Z`. That is the name of a contract interface, a record, a union, a union case and an enum. Generated native code names members, parameters and local values in lower camel case, and in several languages a member hides a type of the same name: a Swift record field `mode` hides a type `mode` where the record's code builds one, and a codec parameter `value` hides a type `value`. A name in lower camel case starts with a lower-case letter, so it is never a type's name. That covers generated members, parameters and local values only. A constant that generated code writes in upper case, such as `ON` for an enum member `On`, is outside it, so this rule does not keep such a constant apart from a type named `ON`. No rule here compares an enum member with a type, so a native emitter that writes such a constant reports that clash when native code is generated. The rule follows the C# naming convention. The [canonical signature](contract-model.md#values) leans on it too: it writes a built-in value by a word that starts with a lower-case letter, such as `unit` for `OahuUnit`, and a type by its name, so the two are never the same text. The analyzer reports a type's name that starts with a lower-case letter as `OAHU041`.
- **Contract identifiers are compared ignoring letter case and underscores.** Letter case is mapped with the ASCII mapping between `A` to `Z` and `a` to `z` and nothing else. Two names are equal when they are the same after that mapping and with every underscore removed, such as `Save` and `save`, `SaveAll` and `Save_All`, or `Id` and `I_d`. This comparison applies to types, union cases, enum members, fields, streams, methods, and native parameters within one method. Each rule says which names it compares with which.
- **Generated code changes a name's own words only in letter case, with the ASCII mapping, and by adding or dropping underscores.** A generator may also add words of its own, such as the `get` in `getTitle()`. So, between two names that a rule compares, the comparison catches every clash that comes from letter case or underscores alone. It does not catch a clash between names that no rule compares, such as an enum member `On`, written as a constant `ON`, beside a type `ON`. Nor does it catch a clash that comes from a word generated code adds, such as a state `Title` beside a method `GetTitle()`; [Method names](#method-names) covers those. It is simple on purpose, so it may refuse a pair that a given generator would keep apart, such as `AB_c` and `ABc`. Such a pair only needs a rename.
- **Why ASCII.** Several native languages and tools accept only ASCII identifiers, or refuse some Unicode identifiers, so a contract with other names could not generate code for every platform. And comparing Unicode names correctly depends on normalization, case tables, the Unicode version of the build machine and the file system's own folding: a default macOS volume treats `ß` and `ss` as one file name. No two implementations get all of that identically right.
- **Why identifiers ignore case and underscores.** Native code writes names in its own casing, such as `save` for a method `Save` in Swift. Generated native code also splits and joins a name's words: a constant such as `SAVE_ALL` or a snake-case name such as `save_all` is made from `SaveAll` and from `Save_All` alike, so two names that differ only in underscores can become one name in generated code.
- **Portable generated file names.** Both native emitters name each file after its type. They append one underscore before the file extension when the type name is exactly `Aux`, `Con`, `Nul`, `Prn`, `Com1` through `Com9`, or `Lpt0` through `Lpt9`, ignoring ASCII letter case. The rule applies on every operating system. A type named `Aux` is declared as `Aux` in `Aux_.swift` or `Aux_.kt`. A type named `CoM1` gives `CoM1_.swift`, while `Com0` and `Com10` give `Com0.swift` and `Com10.swift`. **Type names** already rules out `Aux` and `Aux_` among the enums, unions and non-case records one contract uses. Each emitter’s conformance suite checks both the generated file name and its type declaration on every supported build platform.

  Git for Windows rejects `Lpt0` followed by an extension under its default checkout settings. [Git for Windows path validation](https://github.com/git-for-windows/git/blob/v2.56.1.windows.1/compat/mingw.c#L4128-L4195)

  The [source file writer](../src/build/AdamE.Oahu.Build/NativeSourceWriter.cs) applies this rule to both Swift and Kotlin source. All types written to one staging directory share a writer, including types from separate contracts and the generated models for contract interfaces. On every host, the writer ignores case and keeps every underscore when comparing final filenames, including their extensions. For example, separate contracts can produce both `OrderId.swift` and `Order_Id.swift`. If they request `Aux_.swift` and `AUX_.swift`, the writer reports a collision and preserves the first file. The [compiler fixture](../tests/conformance/native-device-names/README.md) uses the writer for all 23 names and checks that a compiled consumer can construct every type.

  The Kotlin source filename protects the checkout. The declaration stays `Aux`, so the JVM class is still `Aux.class`. A [compiler probe for `Aux`](../tests/conformance/kotlin/windows-device-name/README.md) loaded the class from a direct JAR on Windows Server 2022, where writing it to a directory failed. On Windows Server 2025 both outputs compiled and loaded. A direct JAR avoids the loose file only if the build also avoids writing it in an intermediate directory. [Milestone 16](roadmap.md#android) checks all names covered by the rule through the supported build paths. Changing a declaration to make a build work would require revising this naming rule.
- **Generated source filename length.** Swift and Kotlin source filename stems may contain at most 200 ASCII characters, including any underscore added by the source filename suffix rule. The `.swift` or `.kt` extension is outside this budget. This leaves room for compiler-generated suffixes, including those Swift adds to its output and index filenames. Before writing sources, the emitter reports the originating contract type, the generated filename and the limit if a filename exceeds it. The source writer also rejects an overlong stem before writing that file. A union case shares its union's source file. Kotlin builds that write loose class files must also check the filenames of the classes they generate, including the combined names of unions and their nested cases, as [Milestone 16](roadmap.md#android) describes.

  On Windows, Git's checkout limit applies to the full path, including the checkout directory, generated source folders and extension. If an absolute path reaches 260 characters, enable `core.longpaths` before checking out the files. For a fresh clone, use `git clone -c core.longpaths=true <repository>`. [Git for Windows long-path support](https://gitforwindows.org/git-cannot-create-a-file-or-directory-with-a-long-path.html)
- **Text is not a name.** Text shown to people, such as strings and labels, is not a name, and these rules do not apply to it. Strings and keyed-list row keys compare ordinally, with letter case, as [Equality](#equality) and [Rows and keys](#rows-and-keys) say.

## Lists

A list in a contract value is an `OahuList<T>`: a list field of a record or a union case, a state of a list, and a list in a list or a nullable value. It is in the `AdamE.Oahu` namespace, is immutable, and compares by its items.

```csharp
public sealed record Item(string Name, OahuList<string> Tags);

OahuList<string> tags = ["dairy", "fridge"];
var milk = new Item("Milk", tags);
var bread = new Item("Bread", []);

List<string> labels = ["box", ""];
var eggs = new Item("Eggs", labels.Where(label => label.Length > 0).ToOahuList());
```

- **Building one.** A collection expression builds a list, and `[]` is the empty list. `OahuList.Create` takes items, an array or a span, and `ToOahuList()` and `OahuList.CreateRange` take any `IEnumerable<T>`. Each copies the items, so changing the array or list it was built from afterwards does not change it. The source never sees the array the list keeps, so not even a collection of your own can change the list afterwards.
- **What building costs.** A collection expression of items, such as `["dairy", "fridge"]`, copies them once. One with a spread, such as `[.. big, 5]`, copies them twice: the compiler gathers the items into a span, and the list copies the span. For a large array or `List<T>`, use `big.ToOahuList()`, which copies once.
- **Immutable.** Nothing changes a list once it is built: it has no member that changes it, and none of its interfaces has one. A list that is delivered is never changed afterwards, and to change a value, build a new list.
- **Eight deep at most.** A value's type has at most 8 lists, one inside another: `OahuList<OahuList<int>>` is two. A nullable list is a list, and `?` adds none. A record or a union between two lists is a type of its own, and its lists are counted on their own: a list of rows whose field is a list is one list and one list, not two. So give a level a record when a type would have a ninth. The limit is on the type, not on how many items a list has. It gives whatever reads a type, the [contract model](contract-model.md#values) and the code generated from it, a known number of lists to go through.
- **Never null.** `OahuList<T>` is a struct, so a list field is never null. `default` is the empty list, the same value as `[]` and `OahuList<T>.Empty`. A list that may be absent is `OahuList<T>?`, which has a presence byte on the wire, as [Nullable values](wire-format.md#nullable-values) says; an absent list and an empty one are different values.
- **Reading one.** It is an `IReadOnlyList<T>`, with an indexer and `Count`, and `AsSpan()` gives its items as a span. `foreach` over it allocates nothing. Using it as an interface, as LINQ does, boxes it, which allocates, so a codec uses the list itself: `OahuWriter.WriteList` takes an `OahuList<T>`.
- **LINQ enumerates it.** It implements no collection interface that could change it, such as `ICollection<T>`, so LINQ's `Count()` and `ToList()` go through its items one by one. Use `Count` and `AsSpan()` instead.
- **`ToString` writes every item**, as a collection expression would, such as `[dairy, fridge]`, so the text of a large list is large.

## Colors

A color in a contract value is an `OahuColor`, in the `AdamE.Oahu` namespace: red, green and blue sRGB components and an alpha, each a byte from 0 to 255.

```csharp
public sealed record Category(string Name, OahuColor Color);

var work = new Category("Work", new OahuColor(0x1e, 0x88, 0xe5));
var faded = new Category("Archive", new OahuColor(0x1e, 0x88, 0xe5, 128));
```

Use it when the view model decides a color: a color the user picks, a theme the user chooses, or a color that comes with data, such as a category's or a label's. Without it, a contract would carry a color as a string or an `int`, and each screen would read it its own way, although platforms disagree on whether the alpha comes first or last. Styles stay native: fonts, spacing, control styles and the colors a screen always uses belong in the screen, not in the contract.

- **Components.** The red, green and blue are sRGB. The alpha is the opacity, from 0, fully transparent, to 255, fully opaque, and it is straight, not premultiplied: the red, green and blue are the color's own, whatever its alpha.
- **Building one.** A color has two constructors, and each names every component it sets: `new OahuColor(red, green, blue)` is opaque, with an alpha of 255, and `new OahuColor(red, green, blue, alpha)` has the alpha given. Each component is a `byte`, so it cannot be out of range: a constant outside 0 to 255 does not compile, and an `int` needs a cast.
- **`default` is transparent black**, all four components 0, and so is `new OahuColor()`. A struct always has a default with every field zero, so this is the one way to get a color without naming its components: a color field that was never set is transparent black. A color that may be absent is `OahuColor?`, which has a presence byte on the wire; an absent color and a transparent one are different values.
- **Immutable.** It is a `readonly struct` whose components are read-only, so a color field is never null and a color never changes; a different color is a new one. It is not a record of the contract: the wire format writes it as a color, not field by field, and it adds no nesting depth.
- **`ToString`** writes `#rrggbbaa`, two lowercase hex digits for each component with the alpha last, as CSS reads it: `#1e88e5ff` for the color above. It is the same in every culture.
- **On the wire**, a color is four bytes, its red, green, blue and alpha in that order, as [Colors](wire-format.md#colors) says.

Native code sees each platform's own color type. How a color converts to it and back is specified with each native runtime, in a later milestone of the [roadmap](roadmap.md).

## Equality

A state or an editable delivers a value only when it differs from the last value that observer received, and an edit that settles on a value equal to the one held changes nothing. Equal means equal as C# compares it:

- **Values compare with `EqualityComparer<T>.Default`.** That is the comparison a record's compiler-generated `Equals` makes for each field, and the one an `OahuList<T>` makes for each item. So `==` on a record of a contract is exactly the comparison Oahu makes: two records are equal when they are the same type and their fields are equal, and two lists are equal when they have the same count and their items are equal in order. It holds all the way down, through records in lists, lists in records and union cases, and nullable values, because every list is an `OahuList<T>`. A record rebuilt with the same fields and items equals the one before, and setting a state to it delivers nothing.
- **Doubles.** A NaN equals any other NaN, whatever its bits, and 0.0 equals -0.0. This is `double.Equals`, not the `==` operator on two doubles, under which a NaN differs from itself. Each pair has different bytes on the wire, so a change from 0.0 to -0.0, or from one NaN to another, delivers nothing, and the screen goes on showing the value it had: 0, not -0.
- **Instants.** A `DateTimeOffset` compares by instant, whatever its offset: 15:00 at +00:00 equals 05:00 the next day at +14:00. The wire format does not carry the offset, so the screen loses nothing.
- **Colors** compare by their four components: two colors are equal when their red, green, blue and alpha are. Transparent white and transparent black are different colors, though neither can be seen, so a change from one to the other is delivered.
- **Strings** compare ordinally, by their UTF-16 code units, with no culture and no Unicode normalization. A composed é (U+00E9) and a decomposed one (`e` followed by U+0301) are different values, and a change from one to the other is delivered.

Equal is not the same as having the same bytes. The doubles above are equal but have different bytes, and these values are not equal but have the same bytes, so a change from one to the other delivers a message the screen already has. Each costs at most a redundant delivery:

- two instants in the same millisecond that differ in their ticks, since the wire format writes whole milliseconds;
- a string with a lone surrogate and the same string with U+FFFD in its place, since the writer writes a lone surrogate as U+FFFD.

One more pair is not equal and has different bytes, but arrives the same on a runtime whose strings cannot hold U+0000: a string with U+0000 and the same string with U+FFFD in its place, since that runtime reads each U+0000 as U+FFFD, as [Strings](wire-format.md#strings) says. A change from one to the other is delivered, and that runtime's screen shows what it already showed.

A copy made by `with { }` must equal the original. The copy-constructor rule in [Rules for values](#rules-for-values) preserves its fields before any `with` initializer runs.

What an author must still not do: give a record of a contract its own `Equals` that does not compare all its fields. Oahu uses the record's `Equals`, as `==` does, so a wrong one is wrong for Oahu too. An `Equals` that calls two different values equal leaves the screen stale: the view model changes the value, and the screen goes on showing the old one. One that calls two equal values different only costs redundant deliveries. A record's `GetHashCode` must agree with its `Equals`, as .NET requires.

Comparing costs time linear in the size of the value: on each change, the new value is compared with the last one delivered, field by field and item by item. Two copies of one list, such as an unchanged list field of a record copied with `with`, compare at once, without looking at their items. A list's hash code is linear too, and is not cached. A large list that changes often belongs in a [keyed list](#keyed-lists), whose changes cost what they change.

## Value code only reads

**Code that Oahu calls to read or build a value must not use Oahu, and must not run a nested run loop.** That code is a value's `Equals` and `GetHashCode`, a row's `Key`, a state's `Current`, a record's constructor and its getters as a codec reads or writes it, the enumeration of a batch, an editable source's accept function and a derived state's function. It reads what it is given and returns. It does not change a source, subscribe to one, call an exporter, close a screen or show a dialog.

Where Oahu sees the rule broken, it refuses what that code attempted, the way that operation refuses any misuse:

- **A source throws an `InvalidOperationException`** to the code that called it, where the [loop](loop.md#sources-and-their-loop) says a source checks.
- **An exporter raises a [fault](architecture.md#other-operations) and does nothing.** While an exporter reads a method's argument, writes a stream's value, or reads an editable's `Current` and compares it to check an edit's settlement, every way into an exporter of the same loop is refused: connecting it, subscribing, unsubscribing, running a member, disposing it, and a value a stream delivers to it. It makes no difference which screen's exporter is called, or whether the code called it or ran a nested run loop that let the call in.

Where Oahu does not see it, what happens is not specified, except that Oahu's own state stays consistent.

**What a nested run loop reaches waits.** While an exporter runs value code, a delivery turn or other work that the run loop reaches is not run: nothing is delivered inside value code, and what waited is delivered after it, once the turn, the call or the message that code is part of has ended, as the [loop](loop.md#when-a-turn-runs) says. A call into an exporter that the nested run loop lets in is refused, as above.

The screen is not value code, and neither is a method. The screen may call in while it receives a message, and a method may let the screen call again, once its argument has been read.

## No value

`OahuUnit` is the type of a stream that carries no value: `IOahuEvents<OahuUnit>`. That is the only place a contract may use it. It is never:

- the type of any stream but events: a state (`IOahuState<OahuUnit>`), an editable value or a keyed list;
- nullable (`OahuUnit?`), even as an events stream's type: `IOahuEvents<OahuUnit?>` is not allowed;
- a list's item type (`OahuList<OahuUnit>`), a record's field or a union case's field;
- a method's argument.

Use something else in those places. A method with no argument declares no parameter, not an `OahuUnit` one. A state always has a value, and that value is worth a real type: a `bool`, an enum or a record. `IOahuEvents<OahuUnit?>` would say no more than `IOahuEvents<OahuUnit>`, so write that instead. Where a value with nothing in it is wanted elsewhere, declare a record with no fields, such as `public sealed record Empty();`. It is no bytes too, but it is an ordinary record, allowed wherever a record is except as a list's item type, and its name says what it means. The rule on `OahuUnit` catches accidents; a record with no fields is a deliberate choice.

A list of things that have no content can use neither `OahuUnit` nor a record with no fields as its item type. Carry how many there are as an `int`, use a list of a nullable empty record (`OahuList<Empty?>`), whose items are each one byte, or give the items a real field.

The analyzer reports each of these uses, as `OAHU021`.

`OahuUnit` is not a record value: it is Oahu's own type, not a record a contract declares, and it adds no nesting depth. On the wire its value is no bytes, so each occurrence of an `IOahuEvents<OahuUnit>` is an empty message, as [The no-value type](wire-format.md#the-no-value-type) says.

## Order

A contract's streams are numbered in the order they are declared. Its members are numbered separately. A member is a method or an editable's edit, so an editable is a stream and also contributes one member. Methods keep the order they are declared in, whatever they return and whether or not they take a token. An edit is numbered at its editable's place: members are numbered in the order they are declared, and an editable counts there as well as among the streams, as [Numbering](contract-model.md#numbering) says. A contract is one declaration, as [What is not allowed](#what-is-not-allowed) says, so its declaration order is the order. The wire format writes record fields, enum values and union cases by their position too. So order matters: reordering changes what the bytes mean. Both sides of an app must be built from the same contract.
