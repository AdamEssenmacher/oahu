# The loop

The loop is what makes a view model's changes reach its observers later, in order, on the UI thread. This page describes what the loop does and the rules it keeps. It is written for app authors first; the last section is for hosts.

> **Status:** the loop exists: `OahuLoop`, the host interfaces `IOahuDispatcher`, `IOahuFaultSink` and `IOahuFailureSink`, and the exception for a fault, `OahuFaultException`. The loop can also post work other than a delivery turn to its thread, from any thread. Four sources exist too, the state source, `StateSource<T>`, the editable source, `EditableSource<T>`, the event source, `EventSource<T>`, and the keyed-list source, `KeyedListSource<T>`, which queue their deliveries on the loop; the event source can hold occurrences for its first observer. The test loop exists as well, in the `AdamE.Oahu.Testing` package: it runs a loop in a plain unit test, as [Testing a view model](#testing-a-view-model) says, and gives a view model that composes child screens stand-in mounts and native calls, as [Child screens in a test](#child-screens-in-a-test) says. Derived state exists as well: `OahuState.Derive` makes a state computed from other states. That is all of milestone 3 of the [roadmap](roadmap.md). Milestone 4, the exporter, is done: `OahuExporter` and the sink it sends to, `IOahuSink`, exist, and an exporter subscribes a screen to streams, forwards their values, runs the methods and edits the screen calls, can verify edit settlement when enabled, reports failures, cancels the screen's token when it is disposed, and runs a delivery turn itself before an outermost native call returns. An exporter is also given its contract's native name and hash when it is built, and exposes them as `ContractName` and `ContractHash`, which never change and may be read on any thread. Milestone 7, hosting, is done: exporter lookup with `OahuExporter.Create`, containers, mounts and the teardown order, as [Showing a screen](architecture.md#other-operations) says, and the contract check in `CreateScreen` and `CreateOwnedScreen`, as [The wire format and the fixed interface](architecture.md#the-wire-format-and-the-fixed-interface) says. The exporter does not check the batches of a keyed list that is not Oahu's own. The [roadmap](roadmap.md) gives that to milestone 8, where the native side refuses a batch that breaks a rule and the port records the C# stack. A test can already check such a list with the testing package's `OahuKeyedListCheck<T>`, as [Checking a keyed list](#checking-a-keyed-list) says. Milestone 12 has begun too: `OahuState.FromNotification` makes a state over a value another system holds, for [an adapter](#writing-an-adapter) to build on.

## What the loop is

When a view model changes a source, the source's value changes at once, and its observers hear of the change later. The loop is what runs "later". A source that has observers hands the loop an entry, and the loop runs that entry in a **delivery turn**, after the code that made the change has returned. No observer runs while the change is still on the stack.

The [architecture](architecture.md#the-path-of-one-change) shows where the loop sits on the path from a view model to its screen.

## Delivery turns

A delivery turn is one drain of the loop's queue. It runs the entries in the queue until the queue is empty:

- **First in, first out.** Entries run in the order they were queued.
- **Until empty.** An entry queued during a turn, such as one queued by an observer that changes something, runs in that same turn, after the entries already queued. When the queue empties, every change the turn caused has been delivered, except what an event source keeps back until its release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. The entries queued when a round starts make up that round. Work they queue runs in the next round of the same turn. A turn still taking work after 100 rounds faults if another entry is pending. Its diagnostic names an entry that queued more work and the next pending entry. For example, an observer that republishes one event for each event it receives keeps one delivery pending into round 101.
- **At most 1,000,000 observer deliveries per turn.** Each value handed to one observer counts once across all sources and rounds, including an immediate replay to an observer that subscribes during the turn. When another delivery would exceed the limit, the loop skips that observer, stops the source mid-delivery and drops the remaining entries. It reports a delivery-limit fault if the loop still takes work. An earlier fault stops the remaining observer deliveries, so they cannot trigger a second fault at the limit. This catches two observers that each republish every occurrence, doubling the work each round. A single burst published before the turn starts is subject to the same limit. Delivering a keyed-list batch to one observer counts once, whatever its size.
- **At most 1,000,000 new keyed-list operations queued during delivery.** All `KeyedListSource<T>` instances on the loop share this allowance each turn. It applies throughout the drain and while a built-in source's synchronous replay callback is running before the drain. An outermost native call has one allowance in the same way: what such a replay callback queues inside the call counts towards it, and every turn that runs before the call returns spends it, the drain at its end and any that a run loop pumped inside the call reaches. When `Apply` or `Reconcile` queues a batch for observers in either case, each operation counts once, however many observers receive it. Batches queued before the turn or directly by posted work before the drain use none of the allowance. This includes edits from a custom adapter's own replay when posted work calls its `Subscribe` directly. Changes to lists with no observers and the operations in subscription replays also use none of it. If a valid batch would take the total over the limit, the whole batch still changes `Items`. The source skips queuing it for observers. The loop drops remaining deliveries and queued work. It reports the limit fault only if it still takes work when it checks after the batch commits.
- **One at a time.** Only one turn runs on a thread. Asking for a turn while one is running does nothing more than let the running one finish the queue. This holds when an observer pumps a nested run loop, such as a modal dialog: a turn that run loop would start finds a turn already running, and does nothing.

What each entry delivers is the business of the source that queued it: a state delivers its current value, a keyed list its operations, events each occurrence. The loop runs the entries in order.

## When a turn runs

A turn runs in one of two ways.

- **Posted.** When the queue goes from empty to holding work, the loop posts a turn to its thread. The turn runs in a later pass of that thread's run loop. If the thread refuses the turn, the loop stops, as [For hosts](#for-hosts) describes. At most one posted turn is pending at a time, so many changes before the next pass are one turn.
- **Drained.** Code inside Oahu on the loop's thread can run a turn at once, without waiting for the posted one. The exporter does this before an outermost native call returns, as the [architecture](architecture.md#the-path-of-one-change) says, so that a screen's own action reaches it before the call ends. The one exception is what an event source publishes while it waits to release the occurrences it held for its first observer: no drain and no turn delivers it until that release has run, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. How a source arranges its release is specified with the sources. A posted turn that then finds the queue empty does nothing.

**No turn runs while an exporter runs value code.** A method's argument reader and a stream's codec [only read](contracts.md#value-code-only-reads). When `AdamE.Oahu.VerifyEditSettlement` is enabled, the exporter's read of the editable's `Current` and the value comparison also run as value code. A posted turn that the run loop reaches then, as in a nested run loop that code pumps, delivers nothing. Value code always runs inside a turn or a native call: a codec is part of the message it writes, and a message an exporter hands to the native side is one native call from before its codec runs until the screen returns. So nothing of the app runs between the codec and the screen. What is queued is delivered once the value code has ended: by the turn or the native call's drain it is inside, or, for a message sent where neither is in progress, by a turn the loop posts once the screen has the message.

## Posting work

Some work must run on the loop's thread but is not a delivery turn, such as an event source's release. Code inside Oahu posts that work to the loop, and the loop posts it to its thread through the dispatcher. It is not public API.

- **From any thread, later.** Work can be posted from any thread. The dispatcher queues it for a pass of the loop's thread. A call on that thread returns before the work runs. If a worker posts it, the loop's thread may already be running the work when the worker returns.
- **Refused.** If the dispatcher does not take the work, the loop stops, as it does for a delivery turn the thread refuses. The work never runs, and the code that posted it receives no exception.
- **On a loop that has ended.** Work posted to a loop that is disposed, stopped or faulted is dropped, and so is work that has not started when the loop ends.
- **A run of its own.** Posted work runs as a run of its own, like a turn, and entries it queues are delivered in that run. It never runs inside another run, and never while a native call is in progress on the thread: a host creating a screen through the exporter, a call the native side makes into an exporter, or a message an exporter is handing to the native side. Nor does it run while an exporter runs value code, which is always inside one of those. If the dispatcher reaches it while a run is in progress, as in a nested run loop such as a modal dialog, the loop posts it again when that run ends, or, inside a native call, when the outermost native call has returned, so it runs in a later pass, after work posted in the meantime: order is not kept for work that is posted again. With `AdamE.Oahu.VerifyEditSettlement` enabled, the exporter checks an edit's settled value at the end of the run or outermost native call, so work the dispatcher reaches during the check waits in the same way, and so does a turn: entries queued during the check are delivered in a turn the loop posts once the check has ended.
- **No more turns.** A turn or a drain asked for during a run, by an entry or by posted work, does nothing more: the run delivers the queue.
- **Throwing.** Posted work that throws is a [fault](#faults).

## One loop per thread

A loop belongs to one thread, and a thread has at most one loop. In an app, the loop's thread is the UI thread, and the host for the platform creates the loop; the hosts arrive in later milestones. There is no loop shared by the whole process, and an app never passes a loop to a source: a source binds to a loop on its own, as [Sources and their loop](#sources-and-their-loop) says.

Creating a second loop on a thread whose loop is not disposed throws. Disposing a loop frees its thread for another one, so a test can create a fresh loop and discard it.

A loop is disposed on the thread that created it. Disposing drops the work still queued, and a turn that is running stops after the entry it is running. A dispose on another thread throws an `InvalidOperationException` and changes nothing: the loop is still its thread's loop, which can go on using it and dispose it. Disposing a loop that is already disposed does nothing, on any thread.

The loop's thread owns its queue, posted work waiting for a run to end, pending edit checks, and what Oahu's own sources hold for the loop. Disposing the loop drops that work and clears the thread's reference to the loop. The loop itself keeps its dispatcher, its two sinks and its first fault, so whatever still holds a disposed loop, such as an exporter, holds those too. Once the thread finds the loop ended, it drops new deliveries and edit checks immediately. A [contract check](architecture.md#the-wire-format-and-the-fixed-interface) that refuses an exporter leaves nothing of it with the loop: the refusal is the exporter's own, and lasts.

The loop's thread drops what an ended loop holds no later than this:

- **Disposed:** in that dispose.
- **Stopped or faulted:** at the next loop operation on that thread that checks for the end.

The thread often drops sooner, wherever it finds the loop ended. A posted turn that a nested run loop reaches inside a turn drops there and then. So does a post on the loop's thread, a lookup of the thread's loop, or a source's operation that checks its thread. These are examples, not a list to rely on. A loop operation that calls the dispatcher's `TryPost` checks after `TryPost` returns, so a worker that stops or faults the loop inside that call is seen when it returns. A source's operation checks its thread before it calls the app's code, such as a value's equality. So an end during that code is seen at a later check. Ending value code or a nested native call releases nothing. A turn or posted work that the dispatcher runs inside `TryPost` on the loop's thread is a [fault](#faults) instead, and the fault's report drops it all.

A disposed loop drops any work it is given, without throwing. When the loop drops a queued delivery, an event source releases its pending occurrences and a keyed-list source releases its pending operations, even while observers remain subscribed. If another thread stops or faults the loop, the owner releases undeliverable entries the next time it changes a bound source, publishes, subscribes or disposes a subscription on that loop. A view model that outlives its window, or a continuation that runs while the app shuts down, can still set a source; no observer hears of it, because none can be reached. A loop that has [faulted](#after-a-fault), or [stopped](#for-hosts) because its thread refused work, drops work in the same way. An event source that holds occurrences for its first observer drops them too, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says.

## Sources and their loop

A source binds to a loop at its first subscribe, or its first change, on a thread that has a loop. It never binds to another loop after that, not even a new loop on the same thread once its own is disposed. For a state, a change is a set that changes the value: setting it to a value equal to its current one changes nothing, and binds nothing. For a keyed list, a change is any valid batch containing an operation, including a clear on an empty list. An editable source binds at its first edit too, whether or not the edit changes the value, as [the editable source](#the-editable-source) says.

Before it is bound, a state source does this. An editable source and a keyed-list source do the same, with a batch in place of a set for a keyed list, and with the one difference for an edit given below; [the event source](#the-event-source) gives its own rule:

- **A subscribe on a thread with no loop throws** an `InvalidOperationException`, and subscribes and binds nothing. This is not a fault: no loop is involved, so there is no host to report it to.
- **A change on a thread with no loop changes the value**, and the source stays unbound. No one can have subscribed yet, so there is no one to deliver to. This lets a view model be set up on a thread with no loop, such as a worker thread, before anything subscribes. An editable source is set up there with `Set`: its `Edit` binds as a subscribe does, so on a thread with no loop it throws an `InvalidOperationException`, and changes and binds nothing. Such a change and the binding never overlap: a change that races the first subscribe on the loop's thread either completes before the source binds, and the new value is available for replay, or finds the source bound, and is a fault that changes nothing.

Once a source is bound, it is used only on its loop's thread:

- **A change on another thread is a fault, and changes nothing.** The fault is reported, and the code that tried is thrown an `OahuFaultException`, as for [running a turn off the loop's thread](#faults). For a state, setting it on another thread is a fault whether or not the value would change.
- **Subscribing, or disposing a subscription, on another thread is a fault too**, in the same way, and subscribes or disposes nothing. Disposing a subscription that is disposed already is a fault on another thread as well; only on the loop's thread does disposing it again do nothing.
- **Reading a state source's `Current` is not checked.** Derived states check the owner as described below. A read on another thread can see a stale value, or, for a struct too large to be read in one step, a torn one, mixing parts of two values. Do not rely on it.

**Subscription replay.** A state or editable source replays its current value during `Subscribe`. A keyed-list source replays its current rows as one batch. Either replay counts as one observer delivery if the source's loop is in a turn. If the loop has faulted during the turn, the turn has used all 1,000,000 observer deliveries, or a batch has exceeded the keyed-list operation limit, the source skips the replay callback. A [derived state](#derived-state) still evaluates `Current` before returning a subscription, so a projection failure reaches the subscriber. The source never retries a skipped replay. A fresh subscription after the turn replays normally, even if the loop has faulted.

**A source follows its loop.** Once its loop has stopped, faulted or been disposed, a change still changes the source's value. A subscription on the loop's thread still follows the replay rule above. The loop runs no further delivery turn and drops undeliverable work, as [One loop per thread](#one-loop-per-thread) says. A change, a subscribe or disposing a subscription on another thread is still a fault.

**Code a source calls must not use that source.** A source runs code of the values it holds: a value's `Equals`, a row's `Key`, an editable's accept function and a derived state's function. That is value code, and [value code only reads](contracts.md#value-code-only-reads): that rule says what happens when it does not. A source checks where it and its observers could end up holding different things, and throws an `InvalidOperationException` there: a keyed list does, as [the keyed-list source](#the-keyed-list-source) says. So does a derived state while it starts or stops watching its inputs, which runs the `Subscribe` and `Dispose` of an input that is not Oahu's own, as [Derived state](#derived-state) says.

**An observer that throws** is a fault of the source's loop, reported once for each observer that throws, unless the loop has reported that same exception instance already: one instance that two observers throw is reported once, and an `OahuFaultException` that this loop threw to the observer, because it broke this loop's rules, was reported when it was thrown and is not reported again. It is not thrown to the code that changed the source or subscribed. The source catches what its observers throw by the rule the loop's turn keeps for its entries, so an `OahuFaultException` that another loop threw to the observer, because it broke that loop's rules, is a fault of this loop too. In an app the fault ends the process inside the observer's call. Where it does not, as in a test whose fault sink returns from `HandleFatalFault`, the turn skips the remaining observers and queued deliveries. A state's observer that throws during its subscribe, as it receives the current value, is a fault in the same way.

That holds for every exception, an `OahuFaultException` included. A fault does not travel as an exception: the loop ends the app by a call made where the fault is raised, as [Faults](#faults) says. So nothing an observer throws leaves the turn or reaches the code that subscribed, and an observer that threw as it received the current value stays subscribed.

### The state source

`StateSource<T>` delivers as [State and events](contracts.md#state-and-events) says. Its delivery is one entry of the loop's queue, which it queues at its first change since its last delivery, so sources deliver in the order they first changed since the last turn. While the source has no observers, a change queues nothing and does not count towards that order. This also holds when the last observer disposes its subscription during delivery. A later subscription follows the replay rule above. A queued delivery gives each observer the value current when the delivery starts, if it differs from the last value that observer received.

A set of a value equal to the current one changes nothing, queues nothing and binds nothing, but once the source is bound, such a set on another thread is still a fault. Once the loop has stopped, faulted or been disposed, a set on its thread still changes `Current` and a subscription follows the [replay rule](#sources-and-their-loop). The loop runs no further delivery turns.

An observer can use the source during its callback:

- **A set** changes the value at once. The observers after it in the delivery running still receive the value that delivery started with. Every observer receives the new value later in the same turn, after the entries already queued, if it differs from the last one that observer received. So each observer sees the values in the same order. A set and its reversal during the callback deliver nothing more.
- **A subscribe** follows the [subscription replay rule](#sources-and-their-loop). It replays the current value during the call unless a fault or delivery limit in the running turn prevents the callback. The new observer receives nothing else from the delivery already in progress.
- **Disposing** a subscription, its own or another observer's, stops delivery to it at once, also later in the delivery running. If disposal occurs while the state compares the value for that observer, the callback is skipped. Disposing it again does nothing.

A value whose own `Equals` throws is handled by where it throws. As a set compares the value with `Current`, the exception goes to the code that set it, as any exception would, and nothing changes, is queued or is bound. As a delivery compares the value with the last one an observer received, it is a fault, as an exception that observer threw would be: that observer receives no value and the turn stops.

### The editable source

`EditableSource<T>` is a state source with one more way in, for an [editable value](contracts.md#editable-values). Its value, its `Set` and its subscriptions follow every rule of [the state source](#the-state-source).

An edit is a set of what the source's **accept function** returns. The view model gives the function when it creates the source. `Edit` calls it with the current value and the proposed one, and sets the value it returns: the proposal, another value, such as trimmed text, or the current value to refuse the edit. Without an accept function, every edit is accepted as proposed. `Set` is the view model's own way in and does not call it. The accept function only decides the value. It must not change or subscribe to its source, or run a nested run loop, as a modal dialog does: an edit settles before any observer runs.

```csharp
public EditableSource<string> Title { get; } = new("", (current, proposed) => proposed.TrimEnd());
```

An edit binds the source to its thread's loop first, as a subscribe does, so the accept function always runs on the loop's thread. An edit on another thread is a fault, and an edit on a thread with no loop, before the source is bound, throws an `InvalidOperationException`; the accept function is not called for either. An edit that is refused still binds the source. An exception the accept function throws goes to the code that called `Edit`, and its result is not set.

### Derived state

`OahuState.Derive` makes a state whose value is computed from one to four other states:

```csharp
public IOahuState<bool> CanSave { get; }

CanSave = OahuState.Derive(_draft, _isSaving, (draft, saving) => draft.IsValid && !saving);
```

A derived state computes from its inputs' current values, so it changes as soon as an input does. The function must be pure: it only reads the values it is given, gives equal results for equal values, and neither changes a source nor subscribes to one. Oahu does not check this.

A forwarding wrapper can implement `IOahuStateAdapter<T>` and expose its input as `BackingState`. When building a derived state, Oahu follows these references and uses the final state directly for reads and watches. At each step Oahu uses the interface the adapter forwards to, even when the derived function accepts a wider type. If several observable interfaces on an object are compatible with the input type at that step, Oahu stops there and treats that view as an ordinary custom input. Its own `Current` and `Subscribe` then determine which values the graph sees. The depth, caching and delivery rules below apply to the resolved state. The backing state must be the same instance for the lifetime of the adapter and must supply its value and changes. A wrapper that transforms a value can expose an `OahuState.Derive` that implements the transformation. Oahu follows up to 256 forwarding adapters per input. Construction throws `InvalidOperationException` if a backing state it follows is missing, the chain forms a cycle, or it would need to follow a 257th adapter. When several views are compatible, Oahu stops before reading that adapter’s `BackingState`.

Over a state source, an editable source and derived states over those, a derived state keeps its last value. Its function runs again at the next read of `Current`, replay or delivery after an input's value has changed, with the inputs' values at that time, and not before. So several changes between two reads run it once, with the latest values; reading it again runs nothing, whether or not the state has observers; and a change of a source it is not computed from runs nothing. A result equal to the one before counts as no change for the states computed from it: with `OahuState.Derive(account, value => value is null)`, a new account that is still not null runs nothing further up. This is why purity matters: a function that reads anything but its inputs gives a stale value until an input changes. A derived state holds its last value, and what that value refers to, until it computes another.

Over a [state made from notifications](#writing-an-adapter), a derived state keeps its value in the same way while it watches its inputs, which is while it has an observer or a derived state over it has one: only then does that state listen and hear of each change. While nothing watches the derived state, the other system can change with no signal, so each outermost read of `Current`, and each replay and delivery, calls that state's `read` again and runs the functions directly over it; a result equal to the one before runs nothing further up, as over a source. Within one outermost read, including the reads its functions make, each derived state is computed at most once, and `read` runs once for each version of the state: once, unless the state starts listening or is signalled during that read. So a change the other system makes without a signal during an outermost read is not seen until the next outermost read. When the derived state starts to watch and that makes the state start listening, a value it kept is computed again before it is given to anyone. If something else keeps the state listening already, its version says whether it changed, and the kept value can stand.

Over any other implementation of `IOahuState<T>`, which cannot say when it changes, nothing is kept, for that derived state or any computed from it. Each read of `Current`, subscription replay, and delivery starts a fresh evaluation, and if several paths lead to the same derived input, Oahu computes it once within that evaluation. Keep such a function cheap. An adapter whose system can say when the value changes can make it a state of Oahu's own with `OahuState.FromNotification`, as [Writing an adapter](#writing-an-adapter) says, and then a derived state over it keeps its value while it is watched.

When constructing a derived state, Oahu may walk its transitive derived inputs to check for sharing. A fold over distinct derived leaves in the order they were created avoids these walks. Folding leaves in an interleaved order can still take quadratic time to construct.

It delivers as [the state source](#the-state-source) does. A new observer receives the computed value during its subscribe, by the [replay rule](#sources-and-their-loop). After that the state computes its value once in each of its deliveries and gives it to each observer that last received a different one. So two inputs that changed before a turn reach an observer as one value, as two paths from one input do, and a change that leaves the result equal reaches it as none.

A derived state takes its place in the order the sources changed. Its delivery is queued when a source it is computed from changes, at the first such change since its last delivery. So a view model that sets a state and then publishes an event delivers the derived value before the event. This order also holds when the dispatcher publishes the event inside the `TryPost` that queues the turn.

One change queues the source's own delivery first, and then every derived state the change reaches, each behind the derived states it is computed from, whichever paths lead to it. So with a sum of two derived states over one source, a change of the source delivers both of them and then the sum. A chain of derived states is queued at that one change, so it costs no extra [rounds](#delivery-turns), however long it is. A state that is queued already keeps its place: a derived state that an earlier change of another source queued delivers where that change put it, with the value current then, which can be ahead of an input that changed later.

This holds over a state source, an editable source, a state made from notifications and another derived state. Any other implementation of `IOahuState<T>` cannot tell a derived state that it changed, only deliver to it, so a derived state over one delivers later in the turn its input delivers in, after the entries already queued. An adapter takes its place in the order instead by being a state made from notifications, as [Writing an adapter](#writing-an-adapter) says.

A derived state has no lifetime of its own, and nothing to dispose. It watches its inputs only while it has observers, or a derived state over it does. Once its last observer has disposed its subscription, its inputs no longer refer to it. It still refers to its inputs. A derived state that keeps its last value goes on holding that value, and what the value refers to, whether or not it has observers, until it computes another or is itself collected.

A derived state may be at most 256 deep. One over sources has a depth of 1, and one over other derived states is one deeper than its deepest input; an input that is not Oahu's own counts as a source. `OahuState.Derive` throws an `InvalidOperationException` when the state it would make is deeper. Reading, subscribing to and changing a graph take stack for each level, and a stack overflow ends the process and cannot be caught, so the limit fails where the graph is built. The realistic way to reach the limit is a fold that adds one derived state for each item of a long list: compute that in one derived state over the list.

The limit bounds the number of levels, not the stack each one takes. A level takes more stack the larger the value it carries, when the value is a struct, so a graph inside the limit can still need more stack than its thread has. How much a level takes depends on the platform and on how the runtime compiled the code, so no depth of a graph is promised to fit a stack of a given size, or to run out of it. What is promised is that a read or a subscribe that would run out of stack throws instead: each step that goes a level deeper carrying a value or running an input's code, which is reading a state and starting to watch one, first asks the runtime whether enough stack is left, and throws an `InsufficientExecutionStackException` if not, which can be caught. The steps that carry no value and stop at an input that is not Oahu's own do not ask: the depth limit bounds them to a few kilobytes. The exception goes to the code that read `Current` or subscribed, and a read or a subscribe that fails so keeps nothing and leaves nothing subscribed or watched. In a delivery it is a fault, as any exception there is.

The check has a limit of its own. It tells whether a fixed reserve of stack is left, about 118 KiB where it was measured, and one level of a read takes about five times the size of a struct value, or up to nine times where several inputs are large structs and are not Oahu's own. A struct of tens of kilobytes would take more for one level than the reserve, and overflow the stack after the check had passed. So a derived state's value, and each of its inputs' values, may be a struct of at most 4 KiB: `OahuState.Derive` throws an `InvalidOperationException` for a larger one, where the state is made. At that size the largest level measured takes 36 KiB. Carry a larger value in a reference type, such as a `record class`; a `record struct` is still a struct, and takes the same stack.

Disposing a subscription is different: it releases the graph beneath it without going a level deeper for each state, so it takes the same stack however deep the graph is, and does not fail for want of it. That holds through a state that is not Oahu's own when what its `Subscribe` returns is the subscription a state of Oahu's own gave it. A disposable of its own that runs code takes stack for each one in a row, as any nested call does.

It binds to a loop at its first subscribe, on a thread that has a loop, and never to another. A subscribe on a thread with no loop, before it is bound, throws an `InvalidOperationException` and subscribes nothing. Once it is bound, a subscribe or disposing a subscription on another thread is a fault. Its first subscribe starts watching its inputs, which binds each input as a subscribe to it would, and is refused as that subscribe would be: over a source bound to another thread's loop it is a fault, and nothing is subscribed or stays watched.

Reading a derived state's `Current` leaves it unbound. One worker can build and evaluate an unbound graph, finish accessing it, and hand it off to the UI through normal synchronized publication. While evaluating an unbound derived graph, give that reader exclusive access to its derived caches and inputs. Finish the worker’s evaluation before the UI reads or subscribes. Without an overlapping derived read, a worker’s `Set` on an unbound source can still race its first UI subscription under the source’s binding lock, as described above. Once the derived state or any of its built-in inputs binds, read it on the owning thread. A wrong-thread read throws `InvalidOperationException` before evaluating the projection or accessing the cached result, including on a cache hit. All bound built-in inputs must belong to the same thread for a read to succeed. If two windows bind inputs on different UI threads, a graph combining those inputs throws on either thread. A custom input owns the thread rules of its own getter. A worker needing a value from a live graph can receive a snapshot taken on its owner thread.

Once a derived state's loop stops, faults or is disposed, changes stop propagating through that state, even to a derived state bound to a replacement loop on the same thread. Reads of `Current` still compute from the inputs' current values. A fault during a turn stops its remaining deliveries. A fresh subscription outside that turn follows the [replay rule](#sources-and-their-loop).

A loop that ends releases nothing an observer holds. A derived state stops watching its inputs when the last observer has left it and the derived states over it, as above, and at no other time: not when its loop stops, faults or is disposed, and not when another loop is created on the thread. Whoever made a subscription owns it and disposes it, on the thread of the loop the state is bound to, whether or not that loop has ended. For a screen that is its exporter, which unsubscribes its streams when it is disposed, as [Teardown](architecture.md#other-operations) says. A subscription that is never disposed keeps its derived state watching its inputs for as long as they live. That matters for an input that outlives the screen, such as a state a service keeps for the whole process, and for a test that subscribes and never disposes.

A derived subscription made inside the turn in which its loop faulted still evaluates `Current`. If the projection throws, the exception reaches the subscriber. If evaluation succeeds, `Subscribe` returns the subscription and skips the callback. A fresh subscription after that turn can replay the computed value under the [subscription replay rule](#sources-and-their-loop).

A fresh subscription after the derived state's loop has ended starts no watch on a custom input. If the loop ends while a custom input's `Subscribe` is running, the resulting watch is kept until the observer leaves.

A source follows its loop, and so does what is derived from it. Once a source's loop has stopped, faulted or been disposed, a change of that source still changes what `Current` computes, and delivers nothing to a derived state's observers, also when the derived state is bound to a newer loop on the same thread. A change of another input still delivers, with the value computed from all of them.

Starting and stopping to watch an input that is not Oahu's own runs that input's code: its `Subscribe`, and the `Dispose` of the subscription it returned. That code must not use a derived state computed from the input. A subscribe to the derived state from it throws an `InvalidOperationException` and subscribes nothing, because it could leave an input watched twice, or an observer subscribed to a state that watches nothing. An input whose `Subscribe` throws is not watched, nor is any other input, and the exception goes to the code that subscribed to the derived state. An input whose subscription throws when it is disposed has broken the state contract: that is a fault. The other inputs are still released, and the exception is never thrown to the caller, so what a caller is thrown is always the outcome of its own call.

A function that throws is handled by where it throws, and nothing is kept, so the next read runs it again. The same holds for a result whose own `Equals` throws as it is compared with the one before. On a read of `Current` the exception goes to the code that read it. During a subscribe it goes to the code that subscribed, and nothing is subscribed. In a delivery it is a fault, and no observer receives a value from that delivery.

### The keyed-list source

`KeyedListSource<T>` delivers as [Keyed lists](contracts.md#keyed-lists) says. `Apply` takes a batch and changes `Items` at once, by the whole batch or not at all. It checks each operation against the rows as the operations before it leave them. A batch with an operation that is not valid throws an `ArgumentException` to the code that applied it, and changes, queues and binds nothing. So does a batch with a null operation or a null row, or one that inserts a row whose key is null or holds U+0000 or a lone surrogate, as [Rows and keys](contracts.md#rows-and-keys) forbids. A batch with no operations changes nothing either, and throws nothing.

Its delivery is one entry of the loop's queue, queued at its first batch since its last delivery. It gives each observer the operations applied since that observer's last batch, or since its subscribe, as one batch: all of them up to that observer's own callback. While the source has no observers, a batch queues nothing. A later subscription follows the [replay rule](#sources-and-their-loop).

On a thread with a loop, the first subscription or the first valid batch containing an operation binds the keyed-list source. Clearing an empty list binds it too. An empty batch leaves an unbound source unbound. The other thread and loop rules follow [the state source](#the-state-source). A batch on another thread is a fault whatever it holds, once the source is bound. A batch an observer applies during its callback reaches the observers after it in the batch they are about to receive, and reaches that observer, and those before it, as another batch later in the same turn.

`Reconcile` takes the rows the list should have, in order, and works out the batch itself, then applies it as `Apply` does. A row whose key the list has already is never removed and inserted again: the batch may move it to give the rows their order, and replaces it if its value differs, so a native list keeps that row's identity. The other rows are removed and the new ones inserted; with no key in common the batch clears the list, if it has rows, and inserts the new ones. Rows that are the list's rows already change nothing and deliver nothing. A null row, a row whose key breaks the key rule, or two rows with one key throw an `ArgumentException`, and nothing changes. How many operations the batch has is not promised. For a reorder of `n` retained rows, planning the moves takes O(n log n) time and O(n) temporary space.

While it works out or checks a batch, a keyed-list source runs the rows' own `Key` and `Equals`. An `Apply`, a `Reconcile` or a subscribe on that source from that code throws an `InvalidOperationException` and does nothing: a change made then would be lost when the batch is applied, while observers still received it.

`IndexOf` gives the index of the row with a key, for the operations that take an index. The rows are kept in a list that shares what a batch does not change with the list before it, so a list `Items` returned stays as it was.

### The event source

`EventSource<T>` delivers as [State and events](contracts.md#state-and-events) says. It binds, keeps to its loop's thread, follows its loop and treats an observer that throws by the rules [above](#sources-and-their-loop), with a publish in place of a change. What differs from the state source:

- **Before it is bound, a publish on a thread with no loop is dropped**, and the source stays unbound: no one can have subscribed yet. A source made to hold occurrences holds it, as below.
- **A subscribe delivers nothing**, at once or later, that was published before it, unless the source was made to hold occurrences and this is its first subscribe that succeeds, as below. Once the loop has stopped, faulted or been disposed, a publish does nothing, and a subscribe succeeds and receives nothing.
- **Its delivery is one entry of the loop's queue**, queued at its first publish since its last delivery, unless it has no observers; then a publish queues nothing. The delivery gives each pending occurrence, in the order published, to each observer still subscribed that was subscribed when it was published. A publish made while a delivery turn is running is delivered in that turn; any other publish is delivered in the next turn. The source has one place in the queue, set when its first pending occurrence is published; an occurrence published while the source is already queued is delivered at that place, after the source's earlier occurrences.

A view model can make an event source that holds what is published before its first observer: `new EventSource<string>(hold: 8)` holds up to eight occurrences, the newest, and gives them to the first subscription that succeeds, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. What differs for such a source, until its holding has ended:

- **Before it is bound, a publish on a thread with no loop is held**, where the source that holds nothing drops it. A publish on a thread that has a loop binds the source, as for any source, and is held too.
- **The first subscription that succeeds takes what is held and posts the source's release** to the loop's thread, with [the loop's own posting](#posting-work): so it never runs inside a run of the loop, and is posted again if one is in progress. Nothing held is delivered before it has run, during the subscribe or in a drain. With nothing held, nothing is posted and holding ends at once.
- **While the source waits for its release, a publish queues nothing.** It is kept behind the held occurrences, and the release queues the source's one delivery for all of it.
- **If the loop stops, faults or is disposed first**, the source drops what it held or kept, and a later subscribe receives nothing. It drops them when the loop's thread next finds the loop ended: at its dispose of the loop, or at its next use of the loop, so a source that outlives its loop does not go on holding values that no one can receive.

### Writing an adapter

An adapter makes a state of another system, such as an observable stream or a property with a change notification, into a stream of a contract. Two ways keep its changes in their place in the order, and a derived state over it keeping its value, as for Oahu's own sources.

**A system that tells of a change without the value.** `OahuState.FromNotification(read, listen)` makes a state whose value is what `read` returns. Its `Current` calls `read` each time it is read on its own; reads nested in one outermost read of a derived state over it, on one thread, share one call of `read` for each version of the state, and the value is let go when that read ends. A read on another thread makes its own call. `listen` is given an action and returns what stops it: each call of the action is a **signal** that the value may have changed. A signal is to this state what a set is to [a state source](#the-state-source). It records a change, so a derived state over it computes again at its next read, and queues the state's delivery and those of the derived states over it, at the first signal since the last delivery. It reads nothing: the delivery reads the value once and gives it to each observer that last received a different one, so a signal after which the value is equal delivers nothing, as a set of an equal value does. A signal during a delivery turn is delivered later in that turn, as a set during an observer's callback is; a `read` that signals each time it runs never settles, and faults at the round limit.

```csharp
public IOahuState<int> Count { get; } = OahuState.FromNotification(
    () => subject.Value,
    signal => subject.Subscribe(_ => signal()));
```

- **It listens only while it is observed.** It calls `listen` at its first subscribe, or as the first derived state over it starts watching it, and disposes what `listen` returned when the last of them leaves. A later subscribe calls `listen` again with a new action. From then on the old action changes nothing on the loop's thread. The action may be called during `listen`, as a stream that replays its value does. `listen` and what it returns must not subscribe to the state: that throws an `InvalidOperationException`. While the state does not listen, `Current` and a derived state over it read afresh, as [Derived state](#derived-state) says. It listens whether or not its loop has ended, so a derived state over it never keeps a stale value. So it releases the listener only when the last subscription or watch is disposed, also after its loop has ended: whoever subscribed disposes, as for a [derived state](#derived-state).
- **It binds and keeps to its loop as a state source does.** It binds at its first subscribe, or as a derived state over it starts watching it, on a thread that has a loop; a subscribe on a thread with no loop before that throws an `InvalidOperationException`. It listens only once it is bound, so no signal can come before. Once bound, a subscribe, disposing a subscription or a signal on another thread is a [fault](#faults) that changes nothing, also through an action whose listening has ended, as a set of a bound state source there is. A signal is never posted to the loop's thread: an adapter whose system notifies on another thread moves the notification to the UI thread first. Reading `Current` is not checked, except through a derived state.
- **Failures.** What `read` throws goes to the reader or the subscriber, and nothing is subscribed; in a delivery it is a fault. What `listen` throws, or a `listen` that returns null, which is refused with an `InvalidOperationException`, goes to the code that subscribed, to the state or to a derived state over it, and nothing is subscribed or listened to, as for a [derived state's input](#derived-state) whose `Subscribe` throws. What `listen` returned that throws when it is disposed is a fault, never thrown to the code that disposed the last subscription.

The state counts as a source: a derived state over it has a depth of 1, and a contract property may return it, which the exporter checks as it checks a state source. A contract property may also return a forwarding `IOahuStateAdapter<T>` over it: the exporter checks the loop of the state the adapter forwards to, and still subscribes through the adapter's own `Subscribe`.

**A state adapter listens through `FromNotification`.** For a state, the adapter returns a state made with `OahuState.FromNotification`, or forwards to one through `IOahuStateAdapter<T>`. That state listens for exactly as long as anything observes it or watches it, a derived state over the adapter included. An adapter that holds a `StateSource<T>` and connects to its system by counting the subscriptions it hands out is the wrong shape for a state: a derived state over it, through `IOahuStateAdapter<T>`, reads and watches the source directly and never calls the adapter's `Subscribe`, so it is never connected. An adapter that keeps the value itself and needs no connection, one that only sets a `StateSource<T>` it holds, can forward to that source.

**A keyed-list adapter returns a source made with `FromConnection`.** `KeyedListSource<T>.FromConnection(read, connect)` makes a keyed-list source over rows another system holds. `read` gives the rows now, and `connect` is given the source, applies each change of the other system to it as a batch, and returns what stops that.

```csharp
public IOahuKeyedList<Row> Rows { get; } = KeyedListSource<Row>.FromConnection(
    () => cache.Items,
    source => cache.Changes.Subscribe(changes => source.Apply(ToBatch(changes))));
```

- **It connects only while it is observed.** At its first subscription, and at the first after the last one was disposed, it reconciles its rows to what `read` returns, as `Reconcile` does, then calls `connect`, and then replays the rows to the new observer. With no observer yet, neither queues anything, and a batch `connect` applies is in that replay: a system that sends its rows as it connects can clear the source first and apply them. It disposes what `connect` returned when the last subscription is disposed, and a later subscription reads, connects and replays again. While it is not connected, `Items` and `IndexOf` call `read` at each read and check its rows as `Reconcile` does, so they are never stale.
- **It is a keyed-list source.** Every rule of the source holds: it binds at its first subscription, it checks each batch, a batch applied off its loop's thread once it is bound is a [fault](#faults), and the keyed-list operation limit applies. A screen checks its loop, as for any keyed-list source.
- **It is changed only while it is connected.** While it is not connected its rows are the other system's, so `Apply` and `Reconcile` refuse with an `InvalidOperationException` before they check or bind anything: a change then would be to rows no reader sees. A change from `connect`, from what it starts while the source is connected, or from the disposal of what `connect` returned is applied as on any source.
- **It closes no gap a system leaves.** On the loop's thread nothing runs between `read` and `connect`. A system changed on another thread can change in that gap, and the change is told to no one: its `connect` starts to listen, then reconciles the source to the rows as they are then, with `source.Reconcile(snapshot)`.
- **Failures.** What `read` or `connect` throws, a row of `read` that is not valid, or a `read` or `connect` that returns null, which is refused with an `InvalidOperationException`, goes to the code that subscribed, and nothing is subscribed or stays connected; while it has no subscription, the same failures of `read` go to the code that reads `Items` or `IndexOf`. What `connect` returned that throws when it is disposed is a fault, never thrown to the code that disposed the last subscription. `read`, `connect` and what `connect` returns must not subscribe to the source, and `read` must not read `Items` or `IndexOf` as they call it, whatever thread reads them: each throws an `InvalidOperationException`, and nothing is subscribed or connected.

**A collection that tells of its changes.** `OahuKeyedList.FromCollection(collection, row)` makes a source with `FromConnection` over a collection that also implements `INotifyCollectionChanged`, such as an `ObservableCollection<T>` or a `ReadOnlyObservableCollection<T>`; any other collection throws an `ArgumentException`. Each item is a row, as `row` maps it, in the collection's order.

```csharp
public IOahuKeyedList<TodoRow> Todos { get; } = OahuKeyedList.FromCollection(
    todos, todo => new TodoRow(todo.Id, todo.Title, todo.Done));
```

- **Each `CollectionChanged` is one batch, applied at once.** An Add inserts each new item at its index; a Remove removes each old item; a Replace replaces each row whose key is unchanged, and removes and inserts one whose key changed; a Move moves each item, as a block. A Reset, an event with an index of -1, and an event whose batch does not apply to the rows or leaves another count of rows than the collection has, map the whole collection again and reconcile the rows to it, as `Reconcile` does, which keeps the rows whose keys stay. Several events in a turn reach an observer as one batch, as for any source.
- **It follows its items.** While it has an observer, an item that implements `INotifyPropertyChanged` is followed: a `PropertyChanged` of any property maps the item again, and a row that is not equal to the one it had replaces it, by a remove and an insert if its key changed. The handler is added as the item enters the collection or the list connects, once for an item the collection holds in several places, and removed as its last place leaves the collection, at a Reset for an item the collection no longer holds, and when the list disconnects. An event that disconnects the list, through a handler added before the list's own, still calls the list's handlers it had when it was raised; such a call changes nothing, as the list is then not connected, or is connected again by a subscription that read the collection as that event left it.
- **Threads and broken rows are faults.** A `CollectionChanged` or an item's `PropertyChanged` on another thread than the loop's is a [fault](#faults) thrown to the code that raised it, also when the row stays equal. So is a change after which a row is not valid: null, with a key that is null or holds U+0000 or a lone surrogate, or with the key of another row, as an item the collection holds twice has. The collection has changed already by then: the rows stay as they were before that change, and each later change, of any kind, maps the whole collection again, so the rows follow it once it is valid. What `row` throws goes to the code that raised the event as itself, also as the whole collection is mapped again, and the rows wait for a later change in the same way.
- **After each change, the rows match or wait.** On the loop's thread, either the rows and the followed items both match the collection, or the rows are exactly as they were before the change, the failure went to the code that raised it, and the followed items still match the collection. A batch that would leave another count of rows than the collection has is never applied: the whole collection is mapped instead, and mapping it follows its items as it holds them first. An item whose handler cannot be added, as the list connects or follows the collection again, throws to the code that subscribed or raised the event, and leaves no item followed by that connection.

**A collection property replaced whole.** A view model often replaces its collection rather than changing it, as with `Items = new(loaded)`. `OahuKeyedList.FromCollection(owner, nameof(Owner.Items), () => owner.Items, row)` follows the property: a `PropertyChanged` for it, or with a null or empty name, reads it again, stops listening to the old collection and its items, starts listening to the new ones, and reconciles the rows to the new collection, so the rows whose keys stay keep their identity. Null is an empty list. The same collection read again stays listened to, once. The old collection's later changes change nothing. While it has an observer, every rule of the collection's own list above holds. A collection that does not implement `INotifyCollectionChanged`, such as `loaded.ToList()`, is followed as a snapshot: its items are followed, and a change to the collection itself is seen when the property is set again. An event that reads the property again, raised on another thread, is a fault, as is a new collection with a row that is not valid; an event for another property is not looked at, on any thread. An event that disconnects the list still calls the list's handler, which it had when it was raised; that call changes nothing.

An adapter that holds a `KeyedListSource<T>` and connects by counting the subscriptions it hands out is the wrong shape: a keyed list has no forwarding interface, so a screen sees such an adapter as a keyed list that is not Oahu's own and does not check its loop, as [Contracts](contracts.md#state-and-events) says. A test checks the batches an adapter delivers with `OahuKeyedListCheck<T>`, as [Checking a keyed list](#checking-a-keyed-list) says.

## Faults

A **fault** is a broken rule of the seam, as the [architecture](architecture.md#other-operations) says. A fault is never swallowed: it ends the app, where it is raised. Where it does not, as in a test whose fault sink returns from `HandleFatalFault`, the loop goes on as each of these says. The loop raises these faults:

- **An entry or observer that throws.** The loop reports the fault and drops the remaining deliveries.
- **A turn that faults at a [delivery limit](#delivery-turns).** The loop drops the remaining deliveries.
- **[Posted work](#posting-work) that throws.**
- **Running a turn off the loop's thread.** Running a delivery turn on another thread is a fault, and the code that tried receives an `OahuFaultException` as well. A source applies the same rule to changing it, subscribing to it and disposing a subscription, as [Sources and their loop](#sources-and-their-loop) says.
- **An exception interrupts a derived state while it releases its input watches.** For example, the release can run out of memory after detaching an input. Observers can then miss changes to that input, although `Current` still computes from the inputs' current values. If the fault sink returns, the original exception propagates to the call that started the release, such as a subscription's `Dispose` or a `Subscribe` rolling back its watches. If the exception escapes an input subscription's `Dispose` during an outer release, the outer release reports it as a fault and continues with the remaining inputs.
- **A dispatcher that breaks its rules.** A dispatcher that runs a delivery turn or posted work off its thread, or inside `TryPost` on the loop's thread, raises a fault, as [For hosts](#for-hosts) describes. The turn or the work does not run. So does a call into an exporter from inside `TryPost` on the loop's thread, and the call does nothing.

**A fault ends the app by a call, made where the fault is raised.** The loop hands each fault once to the host's fault sink, by calling its `HandleFatalFault` with the fault itself, on the thread where the fault was raised. In an app that call does not return: the process ends inside it. Nothing is posted to the loop's thread and nothing is thrown. So a fault is never an exception on its way through a turn, a source, the app's code or the native code that called in, and ending the app needs nothing from the dispatcher: a fault on a loop that has stopped, as it does while an app shuts down, ends the process in the same way.

The loop reads nothing of the fault before it hands it over. Its `Message` and `ToString` are the app's code, which can block or raise another fault.

**Before the sink has the fault, the loop runs none of the app's code and asks for none.** On a fault's way to the sink there is no callback, codec or observer of the app's, and nothing that reads the thread's culture or UI culture, which the runtime reads when it is asked for a text. Hooks that the app installs on the runtime itself, for the whole process, are outside this: a first-chance exception handler runs at every throw, and an in-process `EventListener` on one of the runtime's event sources runs wherever the runtime writes the event. Oahu throws on some of a fault's ways, as the wire reader throws `OahuFormatException` for bytes it rejects, and it uses the runtime's shared buffers and formatting, so such a hook can run before the sink has the fault.

When the loop checks a rule, such as the thread, it reports one `OahuFaultException`, with the stack trace of the call that broke the rule, and has the sink end the app with it. The loop takes the trace's frames and does not make its text: that reads the thread's UI culture, which is the app's and can block or throw. The text is made when the fault's `StackTrace` is read, by the sink or by what it hands the fault to, once the sink has it. The frames are in that text only: the fault was never thrown, so `new StackTrace(fault)` and `TargetSite` see none, as for any exception that was not thrown, and a crash reporter that builds its frames that way gets none from it. Where the sink returns, as a test's does, the loop then throws another with the same message to that call. If that code throws it again, or lets it go from an entry, it is not reported a second time.

### How the process ends

Unless the host's sink implements `HandleFatalFault`, it calls `OahuLoop.EndProcess` with the fault. `EndProcess` calls [`Environment.FailFast`](https://learn.microsoft.com/dotnet/api/system.environment.failfast) with a message and nothing else: "An Oahu fault ended the app: ", then the full name of the fault's type, then, for an exception of Oahu's own, its message, which Oahu wrote: the rule an `OahuFaultException` broke, or what an `OahuFormatException` found wrong in the bytes. Any other fault is named by its type alone. The abort stack shows the thread that raised the fault.

It reads nothing of the fault but the name of its type, which runs none of the app's code, and it runs no handlers: `AppDomain.UnhandledException` is not raised. So nothing the app does keeps the process running, and nothing of the fault's own, such as a `Message` or `ToString` that blocks or raises another fault, keeps the process from ending. Marking an exception handled through `ExceptionHandling.SetUnhandledExceptionHandler` or a platform hook changes nothing. A crash reporter that hooks `AppDomain.UnhandledException` does not see an Oahu fault. A host that wants the platform's crash reporting to see it implements `HandleFatalFault`, which has the fault, as [For hosts](#for-hosts) describes.

`EndProcess` never passes the fault to `FailFast`. Given an exception, `FailFast` writes it out, which runs the fault's own text, and on NativeAOT it does so while holding a lock that every later `FailFast` waits for.

Two threads that fault at once each call `FailFast`, and the first ends the process.

A fault can be raised on a background thread, and the runtime does not wait for a background thread: once the app's last foreground thread returns, it ends the process as if the app had ended well. So the loop makes the thread that raised the fault a foreground thread for as long as the sink has the fault. If the app's main thread returns while a host's `HandleFatalFault` is still writing its log, the process stays, and the sink ends it. The other side of that: a sink that waits for something that never comes keeps the process from ending at all.

If the sink throws, the app still ends: the loop calls `FailFast` itself, with a message that names the fault's type and the type of what the sink threw.

What a codec lets go from the writer is named by its type alone. `OahuWriter` throws `InvalidOperationException` and `ArgumentException` to the codec that called it: for a value nested too deep, for a message too large, and for a codec that uses the writer wrongly. When the codec lets one go, it is the fault, like any exception from code that Oahu called. The default end does not print its message and does not say which stream was being written. A host's own `HandleFatalFault` has the whole exception.

Some limits are the runtime's, so the default reads nothing of the fault and runs no handlers, but it cannot promise that no code of the app's runs on the way:

- On NativeAOT, `FailFast` waits for another thread that is already writing crash information.
- A fault raised on a background thread once the app's last foreground thread has returned is too late. The runtime is ending the process by then, and nothing the loop does holds it.

The core's tests start a child process and check its output and exit for each scenario: a fault in a turn and on another thread, the default sink, an app that marks exceptions handled, two threads at once, a fault whose text blocks or raises another, a sink that reads the fault's text once where a second read would block, a culture whose formats and name block, a rule broken on a thread whose culture blocks, and a sink that throws. CI runs them on .NET 11 CoreCLR and NativeAOT on Linux, Windows and macOS. Device behavior remains unverified.

### After a fault

In an app nothing comes after a fault. A test's sink returns from `HandleFatalFault`, as [Testing a view model](#testing-a-view-model) says, and the loop is then **faulted**. The active callback can finish. The loop stops before the next observer callback or queued entry, drops actions waiting for delivery, and starts no new turn. This is scoped to the faulted loop. A later explicit subscription outside a turn still follows the source's normal replay rule.

## Where code after an await resumes

The loop installs no `SynchronizationContext`. Where the code after an `await` in a view model resumes is decided by the context the UI thread has, which the host must make sure of, as [For hosts](#for-hosts) says. On .NET for iOS and Android, the platform's context resumes it on the UI thread. Code that leaves the UI thread, such as code after `ConfigureAwait(false)`, must return to it before it changes a source.

The test loop installs a context of its own while it runs work, so that a view model's `await` resumes on the test's thread, as [Testing a view model](#testing-a-view-model) says.

## Testing a view model

The test loop, `OahuTestLoop` in the `AdamE.Oahu.Testing` package, stands in for the UI thread in a unit test. Creating one makes the test's thread the UI thread: it creates that thread's loop, which sources on the thread bind to. A thread that already has a loop cannot have a test loop, with the one exception rule 6 gives. During a run, the thread's `SynchronizationContext` is one that posts to the test loop, so the code after an `await` inside a run resumes on the test's thread. Outside a run the thread keeps its own context, so a test calls its view model's async code inside `Run(Func<Task>)`, and the test method itself is not `async`. `Finish()` and `Dispose()` end the test loop. It keeps these rules:

1. **Work waits.** Work posted to the thread, by the loop or through the context of a run, from any thread, is queued. It runs only inside a run, on the test's thread, in the order it was posted.
2. **Runs.** `RunPosted()` runs queued work, including the work it queues, until the queue is empty. `Run(Action)` calls the action as the UI thread, then does the same. `RunAsNativeCall(Action)` calls the action as the UI thread inside a native call, then does the same: what the action changed is delivered before the call returns, and a screen close it requested runs with the queued work. Inside a run it only makes the call, and that run runs the queue. An argument that converts to `Func<Task>`, such as an async lambda, does not compile, as [Child screens in a test](#child-screens-in-a-test) says. `Run(Func<Task>)` starts the async code as the UI thread, then runs queued work, waiting for more to arrive, until the task has ended and the queue is empty. Then it throws what the task threw, as itself, or an `OperationCanceledException` if the task was canceled. Async code that returns a `ValueTask` is given as an async lambda that awaits it; a lambda that only calls it is taken by `Run(Action)`, which does not wait for it.
3. **Exceptions during a run.** A test's process goes on after a fault: the test loop's sink does not end it. It queues the fault instead, behind the work already queued, and the run that reaches it throws a fresh `OahuFaultException` for the loop's first fault. So a fault fails the test from the run, and never through the code that raised it. If that loop's diagnostic escapes the run, even from the test's own call or at its deadline, the test loop ends and disposes the underlying loop on its own thread before surfacing the diagnostic. This frees the thread for a new loop. It releases nothing the test subscribed to: a subscription a test makes is the test's to dispose. `Finish()` counts the fault as observed. Any exception escaping queued work also ends the test loop, and disposes the underlying loop on its own thread in the same way. In both cases the remaining queue and later posts are dropped, and subsequent runs throw `ObjectDisposedException`.

   Other exceptions from the test's own action, or from its async code before it returns a task, leave the queue in place. If the returned task fails with one of those exceptions, the run throws it after the queue has drained. In these cases the test loop can run again.
4. **Time limit.** The deadline is `RunTimeout`, ten seconds unless set. The time starts with the test's own call and is checked after it, between pieces of work and while the run waits. At the deadline, the run throws an `OahuFaultException` for the loop's first fault if one was recorded, or a `TimeoutException` otherwise. Either exception ends the test loop, drops the remaining queue and disposes the underlying loop on its own thread, as rule 3 says, which frees the thread for a new loop. A later `Finish()` does not repeat a fault the run threw.

   A delivery turn counts as one piece of work and has its own [limits on rounds, observer deliveries and new keyed-list operations](#delivery-turns).

5. **`Finish()` checks.** It ends the test loop and runs no queued work. Then it throws the `OahuFaultException` of the loop's first fault, if no run threw it, such as one raised on another thread after the last run. Only the first fault reaches the test, as it ends the app; a later one is not thrown by a run or by `Finish()`. Otherwise, if a [failure](#failures-in-a-test) was never taken, it throws an `InvalidOperationException` with the failure inside, or an `AggregateException` of them if there were several. Otherwise, if work was still queued, it throws an `InvalidOperationException` that says work was queued and never run. Otherwise, if a mount from `Mount<TContract>` is still open, it throws an `InvalidOperationException` that gives their number and names their contracts: nothing requested their close. A mount whose close was requested inside a native call and still waits has that close queued, so it is reported as work never run.

   A fault raised after `Finish()` or `Dispose()` completes on the owning thread stays on the old loop. A `Dispose()` already refused on another thread may still be collecting diagnostics at that point. Its exception can carry the late fault if it is the loop's first fault. A later test loop never receives it. Whether the caller sees an exception depends on the operation. Setting a bound state source on the wrong thread throws an `OahuFaultException` to the caller. Calling a retained exporter's `Run` on the wrong thread records a fault on the old loop and returns normally. So keep a test's async work inside a run, where its faults reach the test.
6. **`Dispose()` ends without checking.** On the test's thread it drops queued work and disposes the loop without running any of `Finish()`'s checks. Like `Finish()`, it closes no mount from `Mount<TContract>` and disposes no `owned` given with one: after the end, a mount disposed on the test's thread closes at once. A failing test that disposes the test loop as it unwinds, as a `using` declaration does, keeps its own exception. After a run ends the test loop, the test can still call `Finish()` to check for failures until someone calls `Dispose()` on any thread. After `Finish()` or `Dispose()`, another `Dispose()` returns on any thread. Disposing a live test loop on another thread throws an `InvalidOperationException` and ends nothing.

   So the test loop's lifetime stays on the thread that created it. A test method that is `async` and awaits outside a run can resume on another thread, and its `Dispose()` then throws there if the test loop has not ended: that exception takes the place of the test's own failure, which it hides. The refusal carries the loop's first fault, if recorded, and any untaken failures. A single exception becomes the inner exception. Several form an `AggregateException` with the fault first. A run on the owning thread may already be throwing that same fault.

   The refusal takes nothing. Even if nobody observes it, `Finish()` still applies the checks in rule 5, and `TakeFailures()` can still return the failures. Keep the test method synchronous, and give its async code to `Run(Func<Task>)`, as the example below does: code that awaits inside a run resumes on the test's thread, so the test, and the `Dispose()` at its end, stay on that thread.

   After a refusal on another thread, the next test loop created on the owner thread outside the abandoned test loop's runs disposes it first, provided the thread still records that test loop. Recovery drops what its loop held and whatever work is still queued, and reports nothing, so what the abandoned test loop observed does not fail the later test that recovers it. While the underlying loop is registered, sources used on that thread bind to it, and a run of the abandoned test loop can still deliver their work. While that registration is in place, a direct `new OahuLoop` is refused, and a second test loop is refused if the first is running or its `Dispose()` was never called.

   Calling `test.Loop.Dispose()` directly frees the thread for another loop. If you then create another test loop, it replaces the thread's record of `test`. If you retained `test`, call `test.Dispose()` on its creating thread outside a run to drop its queued work. Once `test.Loop` is disposed, `Mount<TContract>` and `RunAsNativeCall` on `test` throw an `ObjectDisposedException`, as they would reach the thread's other loop, whether another test loop's or one created directly, or none; its runs, `Finish()` and `Dispose()` do what they did.
7. **After the end, posts are dropped.** The test loop accepts them and never runs them. After `Finish()` or `Dispose()`, a run or another `Finish()` throws an `ObjectDisposedException`. It names no object, under every culture: its `ObjectName` is empty, and its message has no object name line. If a run ends before its task completes, the test loop detaches its completion callback. At `Finish()` or `Dispose()`, the synchronization context also releases its reference to the test loop. An incomplete await that captured that context can then outlive the test loop, and its continuation is dropped if it posts later.
8. **Threads.** Posting works on any thread. A run, `RunAsNativeCall`, `Mount<TContract>`, `Finish()` or `Dispose()` on another thread, a run inside a run, and `Finish()` or `Dispose()` inside running work throw an `InvalidOperationException`, except a `Dispose()` of a test loop that has ended, which returns. `RunAsNativeCall` inside a run is not a run inside a run: it only makes the call, and a run started inside its action throws. Rule 6 describes when the owner thread can recover a test loop after a refusal.

A test can set its thread's culture and UI culture, and reading either can throw, as a culture whose name cannot be read does. The runtime reads the UI culture for the text of its own messages, and the culture to write a number. The test loop makes its exceptions without reading either, and gives each a message of its own, so it throws what these rules say whatever the test's cultures are. The text the test loop writes reads neither culture, so the message of its `ObjectDisposedException`, `TimeoutException` or `InvalidOperationException` can be read under them. The message of its `AggregateException` also holds the message of each failure or fault it carries, which are the test's own exceptions: reading it reads theirs, and one of them can read the UI culture. An `ArgumentNullException` keeps its parameter's name, and an `ArgumentOutOfRangeException` keeps its parameter's name and the value it was given. The runtime adds the name, and for the second also an `Actual value was` line, to the message in its own text as the message is read, so reading either message reads the UI culture. A task canceled without an exception has one made for it by the runtime as `Run(Func<Task>)` throws, with a message that reads the UI culture: if that throws, the run throws a `TaskCanceledException` with what the culture threw inside. That exception carries neither the task nor its token: its `Task` is null and its `CancellationToken` is `CancellationToken.None`, where the runtime's own carries the task and the token it was canceled with, which is also `CancellationToken.None` for a task canceled without a token. A task canceled with an exception of its own has it thrown as itself. A culture that itself throws an `OperationCanceledException` cannot be told from the task's own cancellation, and is thrown as it is.

To test a custom editable through its exporter, add `<RuntimeHostConfigurationOption Include="AdamE.Oahu.VerifyEditSettlement" Value="true" />` to an `ItemGroup` in the test executable's project. When delivery finishes, the exporter compares the value delivered to the screen with the editable's `Current`, as described in [Editable values](contracts.md#editable-values).

### Failures in a test

A failure, a method or an edit called through an exporter that threw, or a method whose `Task` failed or was cancelled, does not end the app, so it does not end a run either. The test loop is its loop's failure sink: it records each failure, in order. `TakeFailures()` returns the failures recorded since the last call and forgets them, so a test that expects one takes it and asserts on it. Each is what the failure sink was given, which is not always what awaiting the `Task` throws: a fault the loop already reported, which the method let go, is not reported, and the first other exception of the `Task` is; and once the screen has closed, the same holds for a cancellation from a method that takes the screen's token. What a callback on that token throws as the screen closes is a failure too. `Finish()` throws if a failure was never taken, as rule 5 says, so a test does not pass with a failure nobody looked at. `Dispose()` does not check. `TakeFailures()` may be called on any thread, at any time.

The test loop is not a real host: a fault, or an exception from posted work, fails the test instead of ending the process, a post after the end is accepted and dropped, where a host refuses work it will not run, and its mounts have no screen behind them.

```csharp
public sealed class Editor
{
    public StateSource<string> Title { get; } = new("");

    public async Task SaveAsync()
    {
        await Task.Yield();
        Title.Set("Saved");
    }
}

[Fact]
public void Saving_sets_the_title()
{
    using var test = new OahuTestLoop();
    var editor = new Editor();

    test.Run(editor.SaveAsync);

    Assert.Equal("Saved", editor.Title.Current);
    test.Finish();
}
```

### Child screens in a test

A view model that composes child screens holds their mounts, as [Showing a screen](architecture.md#other-operations) says, and a factory it is given makes them. In a test, `Mount<TContract>(viewModel, owned)` gives that factory a real `OahuMount` with no native screen. It takes a host's path: the exporter registered for the contract, an owned screen with `owned`, and a registration with the test loop's stand-in registry, which issues the mount's ID. The mount, its state, its close and the teardown order, the screen, then the exporter, then `owned`, are the core's. Each ID is positive, and no test loop issues it again in the process. The stand-in screen subscribes to nothing and receives nothing, and its contract check cannot fail, because it reports the exporter's own hash. A `Mount` that throws leaves `owned` untouched and records no mount as open. Outside a native call it closes a stand-in screen it created at once, which disposes its exporter. If the core refuses the call, as from code that reads a value, where `Mount` throws the fault, or the loop faults while `Mount` is inside a native call, the stand-in's exporter may be left undisposed; it holds the view model and nothing of a screen. Pass the contract interface as the type argument, or pass a value typed as that interface. Inferred, the type argument is the argument's compile-time type: a value typed as a concrete view-model class infers that class, and a value typed as the contract interface infers the interface. The testing package brings the core's analyzer and generator, so in a test project that references it OAHU100 warns at build time of an inferred class that has no exporter registration, unless the class names a type parameter of the calling code, and a contract the test project declares gets a generated exporter. When creating the exporter for a class throws an `InvalidOperationException`, as it does for a class with no registration, `Mount` throws one whose message adds that advice, with the original inside.

`RunAsNativeCall` is the frame of a call the native side makes, not a member call through an exporter: nothing is decoded, and what the action throws is thrown to the test as itself, after the call's delivery and before queued work runs, and is not a failure. Inside it a mount's close is requested as inside any native call: the mount is removed at once, reads `Closing`, and closes with the queued work. A call made from code the core is already calling, such as a member run through an exporter outside a run, is nested in that call, and is still a run, so that the context exists. Before the call returns, that run runs what was posted to the test loop: work posted to the context, such as an `await`'s continuation, and the delivery turn the loop posted for what the action changed. What the core holds for the outer call waits for that call to end and for a later run, such as `RunPosted()`: a close the action requested, and work of the core's that the dispatcher reached during the call. A call the core refuses, as from code that reads a value, runs no action and throws the loop's first fault; outside a run that ends the test loop, as a run that throws it does, while the exporter's call that ran that code is still in progress.

A native call is synchronous: of async code, only what runs before its first incomplete `await` would be inside the call. So an argument that converts to `Func<Task>` binds to an overload that is an error at compile time: an async lambda, a lambda or method group that returns a `Task`, such as `() => model.SaveAsync()`, a lambda that never returns, such as one that only throws, a lambda that returns `dynamic`, and `null`. Cast a synchronous lambda among them, or a null argument, to `Action`. For awaited work, give the async code to `Run(Func<Task>)` and call `RunAsNativeCall` inside it. Some async code does compile, and still runs only up to its first incomplete `await` inside the call: an `async void` method, and a lambda that only calls a method returning a `ValueTask`. An action must not be either. What an `async void` method throws after that `await` is posted to the run's context, and ends the test loop as queued work that throws does.

```csharp
[OahuContract]
public interface IBookViewModel
{
    IOahuState<string> Title { get; }
}

public sealed class Book : IBookViewModel
{
    public IOahuState<string> Title { get; } = new StateSource<string>("");
}

public sealed class Shelf(Func<Book, OahuMount> mountBook) : IDisposable
{
    private OahuMount? _book;

    public StateSource<long> OpenBook { get; } = new(0);

    public void Open(Book book)
    {
        _book?.Dispose();
        _book = mountBook(book);
        OpenBook.Set(_book.Id);
    }

    public void Dispose() => _book?.Dispose();
}

[Fact]
public void Opening_a_book_closes_the_one_before()
{
    using var test = new OahuTestLoop();
    var shelf = new Shelf(book => test.Mount<IBookViewModel>(book));

    test.RunAsNativeCall(() => shelf.Open(new Book()));
    var first = shelf.OpenBook.Current;
    test.RunAsNativeCall(() => shelf.Open(new Book()));

    Assert.NotEqual(first, shelf.OpenBook.Current);
    shelf.Dispose();
    test.Finish();
}
```

The second `Open` requests the first book's close inside the native call, and the call's run then closes it. Without `shelf.Dispose()`, the second book's mount would still be open, and `Finish()` would throw.

When faults overlap, the test observes the first fault raised, even if a later one reaches the sink first. The loop records the first before it calls the host's fault sink. A host can inspect it with `OahuLoop.GetFirstFault()`, whose diagnostic names the fault as the end of the app does and carries it as its inner exception. When a diagnostic from the test loop escapes a run, the test loop ends and `Finish()` counts that fault as observed. The host checks the issuing loop with `OahuLoop.IsFirstFaultDiagnostic`, so two loops can report the same exception instance and still observe their faults independently.

### Checking a keyed list

A keyed list that is not Oahu's own, such as one an adapter implements, can deliver a batch that breaks a rule of [Batches](contracts.md#batches). In an app today, the exporter's writer refuses a null row or a row whose key breaks the key rule, and the app ends; it does not check the other rules, which the native side refuses once milestone 8 of the [roadmap](roadmap.md) is built. `OahuKeyedListCheck<T>`, in the `AdamE.Oahu.Testing` package, finds such a batch in a test. `OahuKeyedListCheck<T>.Attach(list)` subscribes to the list on the test's thread and keeps a copy of its rows, `Rows`. It applies each batch to the copy as a native runtime does: it checks every operation against the copy as the operations before it leave it, and changes the copy only when the whole batch is valid. It fails at the first operation that breaks one of these rules:

- **The replay.** The list delivers a batch during `Subscribe`, before it returns, and that first batch is a `Clear`, then an `Insert` at each next index, 0, 1, 2 and on.
- **The batch.** A batch is not null, its count is neither 0 nor negative, it has no null operation, and it arrives on the thread that attached the check, never after the check disposed its subscription, and never while the check is still applying another batch, as from that batch's `Count` or indexer. A batch delivered that way fails by its own number, and neither batch is applied.
- **The operations.** Each index is in range as [Operations](contracts.md#operations) says, an insert adds a key the copy does not have, a replace keeps the key of the row it replaces, keys compare ordinally, and a row an insert or a replace holds is not null, nor is its key, which holds no U+0000 and no lone surrogate, as [Rows and keys](contracts.md#rows-and-keys) and **Absence** in [Rules for values](contracts.md#rules-for-values) say.
- **The stream.** The list never completes and never fails.

At the first broken rule the check records an `OahuKeyedListCheckException`, which `FirstFault` returns, and throws it from the observer callback. Its message names the batch, counting the replay as 1, the operation's position and the operation, the copy's row count before that operation, and the rule; `BatchNumber`, `Position` and `RowCount` give the numbers. After that the check applies nothing more and throws nothing more. Where the exception goes depends on the list:

- A list that calls the observer itself, synchronously from the code that changed it, throws it to that code, and its stack trace shows the changing code.
- A list that delivers through its loop, as one that forwards the batches of a `KeyedListSource<T>` does, has the loop raise it as a fault, so the run that delivered the batch throws an `OahuFaultException` with the check's exception inside. That exception's stack trace shows the forwarding observer and the delivery turn, not the code that made the change.

A list can also lose the exception, if it catches what its observer throws or delivers on another thread. So a test ends by calling `VerifyMatchesItems()`, which throws the first recorded fault again, and otherwise checks that the list's `Items` has the copy's rows, in order and equal, and throws an `OahuKeyedListCheckException` if not. A batch arrives in a delivery turn after the change, so call it once the run has returned:

```csharp
public sealed record TaskRow(string Key, string Text) : IOahuKeyed;

public sealed class Tasks
{
    private readonly KeyedListSource<TaskRow> _rows = new();

    public IOahuKeyedList<TaskRow> Rows => _rows;

    public void Add(string key, string text) =>
        _rows.Apply([new ListOp<TaskRow>.Insert(_rows.Items.Count, new TaskRow(key, text))]);
}

[Fact]
public void Adding_a_task_delivers_a_valid_batch()
{
    using var test = new OahuTestLoop();
    var tasks = new Tasks();
    using var check = OahuKeyedListCheck<TaskRow>.Attach(tasks.Rows);

    test.Run(() => tasks.Add("t0", "Milk"));

    check.VerifyMatchesItems();
    test.Finish();
}
```

The check cannot tell whether a list's loop has faulted. `KeyedListSource<T>` skips the replay when its loop has faulted, or reached a delivery limit, during the running turn, and `Attach` then reports that the list delivered no replay; the test loop still throws the loop's first fault. The check also does not see whether a delivered batch, or a list `Items` returned, changes afterwards.

## For hosts

A host is the Oahu package for one platform. It creates the loop of its UI thread with `new OahuLoop(dispatcher, faultSink, failureSink)`, on that thread, and gives it three things from the [`AdamE.Oahu.Hosting`](../src/core/AdamE.Oahu/Hosting) namespace:

| Interface | Does | Threads |
| --- | --- | --- |
| `IOahuDispatcher` | `IsOnThread` says whether the caller is on the UI thread. `TryPost` queues an action to run on it in a later pass of its run loop, in the order posted, and says whether it took it. | Both members are called on any thread, so both must be thread-safe: `TryPost` on a thread that posts work to the loop, and either on the thread a fault was raised on. |
| `IOahuFaultSink` | `HandleFatalFault` ends the app after a fault: unless the host implements it, it calls `OahuLoop.EndProcess`. It may not throw. | It is called on the thread where the fault was raised, possibly on several at once, so it must be thread-safe. |
| `IOahuFailureSink` | `ReportFailure` passes a [failure](contracts.md#failures) on, for example to the platform's log or an event the app handles. The app goes on. It must not throw: what it throws is a fault. | Called on the UI thread only. |

`IsOnThread` must be true exactly on the thread the loop was created on, and false on every other.

The host must make sure the UI thread has a `SynchronizationContext` that posts back to the UI thread, because the loop installs none. An app needs it: the code after an `await` in a view model's method must resume on the loop's thread, because changing a source bound to the loop on another thread is a fault.

`TryPost` returns true when the dispatcher accepts the action for exactly one execution on the UI thread. A `TryPost` that returns true must run the action. The loop posts no other turn while one is pending, so a posted turn that never runs makes the loop stop delivering, and nothing reports it. It returns false when the dispatcher has stopped taking work, and then the action never runs. Platform APIs that post to the UI thread often say whether they took the work, as Android's `Handler.post` and WinUI's `DispatcherQueue.TryEnqueue` do: pass that answer on. An exception thrown by `TryPost` counts as false.

`TryPost` only queues the action. When called on the UI thread it must return before the action runs, and until it returns it runs nothing of the loop's: no action the loop posted, this one or an older one, no pass of the run loop, and no call into an exporter. Some platform APIs run the action at once when they are called on the UI thread, such as MAUI's `MainThread.BeginInvokeOnMainThread` and Android's `Activity.RunOnUiThread`, so they cannot be used for `TryPost` as they are. The loop detects a delivery turn, or posted work, that runs inside `TryPost` on the UI thread, whether it is the action being posted or an older one: it does not run it there, because that would run it during the call that made the change or posted the work, and it raises a fault whose message names the usual cause. The fault leaves the loop faulted, so the queued work never runs. A call into an exporter from inside `TryPost` on the UI thread is a fault too, and does nothing. Changing a source from inside `TryPost` only queues, and is allowed; so is disposing the loop. A dispatcher that closes its screens as it stops taking work returns false first and disposes their exporters once `TryPost` has returned, or disposes the loop, which it may do inside `TryPost`.

The platform APIs a dispatcher wraps promise only that the action is queued. That nothing of the loop's runs inside the call is Oahu's own rule, stricter than what those APIs write down. It holds on the UI thread only: when `TryPost` is called on another thread, the action may run on the UI thread before that call returns.

The actions the loop posts throw nothing. What the code they run throws is a fault, and a fault ends the app through the sink, where it was raised. So a dispatcher has no exception of the loop's to pass on or to catch.

**Ending the app.** The default `HandleFatalFault` suits a platform that needs no more than a fail-fast that names the fault's type, as [How the process ends](#how-the-process-ends) describes. A host whose platform has a better way to end the process for its crash reporting, such as handing the exception to the platform's own handler for uncaught exceptions, implements `HandleFatalFault` with that. A sink that does something of its own first, such as writing to the platform's log, calls `OahuLoop.EndProcess` last, with the same fault. Nothing bounds what it does before that call, so it must not wait for other threads, and what it reads of the fault, such as its `Message`, is the app's code, which can block or raise another fault.

Whatever `HandleFatalFault` does must be a call that ends the process there. It must not throw the fault, or an exception that carries it, and must not post an action that throws one. An exception would travel through whatever code happened to be running. And where the loop takes an exception for something else, as it takes what `TryPost` throws for a refusal, the exception would be lost and the app would run on. Only a test's sink returns from `HandleFatalFault`: the loop is then faulted. It takes no more work and starts no new turn. A running turn drops its remaining deliveries, as [After a fault](#after-a-fault) describes.

A dispatcher that refuses a delivery turn stops the loop, and so does one that refuses [posted work](#posting-work), such as an event source's release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. A stopped loop drops its queue and takes no more work, as a disposed one does; a turn running when it stops ends after the entry it is running. That is not a fault, and nothing is reported, because a UI thread that stops taking work is usually an app shutting down. A stopped loop stays its thread's loop until it is disposed. Dispose the loop before the dispatcher stops taking work; a dispatcher that refuses work stops the loop. A fault raised after the loop stopped still ends the process, as any fault does, since ending the app needs nothing from the dispatcher. So while an app shuts down, nothing may change a source off the UI thread.

A host keeps its loop for as long as the UI thread runs Oahu code. It disposes the loop on the UI thread, which created it: a dispose on another thread throws and changes nothing. A disposed loop drops the work still queued, does nothing when a turn it posted earlier runs, and drops any more work it is given. It disposes no subscription: those belong to whoever made them, as [Derived state](#derived-state) says. A fault raised after that still ends the app. `IsDisposed` says, on any thread, whether the loop has been disposed: a loop that is only stopped or faulted is not, and stays its thread's loop until it is.
