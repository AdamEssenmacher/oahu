# The loop

The loop is what makes a view model's changes reach its observers later, in order, on the UI thread. This page describes what the loop does and the rules it keeps. It is written for app authors first; the last section is for hosts.

> **Status:** the loop exists: `OahuLoop`, the host interfaces `IOahuDispatcher` and `IOahuFaultSink`, the exception for a fault, `OahuFaultException`, and the [test loop](#testing), `OahuTestLoop`, which runs a loop in a plain unit test. The loop can also post work other than a delivery turn to its thread, from any thread. The first source exists too: the state source, `StateSource<T>`, which queues its deliveries on the loop. The other sources (`EventSource<T>`, `EditableSource<T>` and `KeyedListSource<T>`) arrive next in milestone 3 of the [roadmap](roadmap.md). The exporter, which runs a delivery turn itself before a native call returns, is milestone 4.

## What the loop is

When a view model changes a source, the source's value changes at once, and its observers hear of the change later. The loop is what runs "later". A source that has observers hands the loop an entry, and the loop runs that entry in a **delivery turn**, after the code that made the change has returned. No observer runs while the change is still on the stack.

The [architecture](architecture.md#the-path-of-one-change) shows where the loop sits on the path from a view model to its screen.

## Delivery turns

A delivery turn is one drain of the loop's queue. It runs the entries in the queue until the queue is empty:

- **First in, first out.** Entries run in the order they were queued.
- **Until empty.** An entry queued during a turn, such as one queued by an observer that changes something, runs in that same turn, after the entries already queued. When a turn ends, every change it caused has been delivered, except what an event source keeps back until its release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. So an entry that always queues another makes a turn that never ends, and keeps the thread busy forever: the run loop never gets another pass. An observer that changes what it observes on every delivery does this.
- **One at a time.** Only one turn runs on a thread. Asking for a turn while one is running does nothing more than let the running one finish the queue. This holds when an observer pumps a nested run loop, such as a modal dialog: a turn that run loop would start finds a turn already running, and does nothing.

What each entry delivers is the business of the source that queued it: a state delivers its current value, a keyed list its operations, events each occurrence. The loop runs the entries in order.

## When a turn runs

A turn runs in one of two ways.

- **Posted.** When the queue goes from empty to holding work, the loop posts a turn to its thread. The turn runs in a later pass of that thread's run loop. If the thread refuses the turn, the loop stops, as [For hosts](#for-hosts) describes. At most one posted turn is pending at a time, so many changes before the next pass are one turn.
- **Drained.** Code inside Oahu on the loop's thread can run a turn at once, without waiting for the posted one. The exporter will do this before a native call returns, so that a screen's own action reaches it before the call ends. The one exception is what an event source publishes while it waits to release the occurrences it held for its first observer: no drain and no turn delivers it until that release has run, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. How a source arranges its release is specified with the sources. A posted turn that then finds the queue empty does nothing.

## Posting work

Some work must run on the loop's thread but is not a delivery turn, such as an event source's release. Code inside Oahu posts that work to the loop, and the loop posts it to its thread through the dispatcher. It is not public API.

- **From any thread, later.** Work can be posted from any thread. It runs on the loop's thread in a later pass of the run loop, never during the call that posted it.
- **Refused.** If the dispatcher does not take the work, the loop stops, as it does for a delivery turn the thread refuses. The work never runs, and the code that posted it receives no exception.
- **On a loop that has ended.** Work posted to a loop that is disposed, stopped or faulted is dropped, and so is work that has not started when the loop ends.
- **A run of its own.** Posted work runs as a run of its own, like a turn, and entries it queues are delivered in that run. It never runs inside another run. If the dispatcher reaches it while a run is in progress, as in a nested run loop such as a modal dialog, the loop posts it again when that run ends, so it runs in a later pass, after work posted in the meantime: order is not kept for work that is posted again.
- **No more turns.** A turn or a drain asked for during a run, by an entry or by posted work, does nothing more: the run delivers the queue.
- **Throwing.** Posted work that throws is a [fault](#faults).

## One loop per thread

A loop belongs to one thread, and a thread has at most one loop. In an app, the loop's thread is the UI thread, and the host for the platform creates the loop; the hosts arrive in later milestones. There is no loop shared by the whole process, and an app never passes a loop to a source: a source binds to a loop on its own, as [Sources and their loop](#sources-and-their-loop) says.

Creating a second loop on a thread whose loop is not disposed throws. Disposing a loop frees its thread for another one, so a test can create a fresh loop and discard it.

A loop can be disposed on any thread, such as the thread an `async` test finishes on. Disposing drops the work still queued, and a turn that is running stops after the entry it is running. A loop disposed on another thread is no longer its own thread's loop: a source on that thread does not find it, and a new loop can be created there.

A disposed loop drops any work it is given, without throwing. So a view model that outlives its window, or a continuation that runs while the app shuts down, can still set a source; no observer hears of it, because none can be reached. A loop that has [faulted](#after-a-fault), or [stopped](#for-hosts) because its thread refused work, drops work in the same way. An event source that holds occurrences for its first observer drops them too, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says.

## Sources and their loop

A source binds to a loop at its first subscribe, or its first change, on a thread that has a loop. It never binds to another loop after that, not even a new loop on the same thread once its own is disposed. For a state, a change is a set that changes the value: setting it to a value equal to its current one changes nothing, and binds nothing.

Before it is bound, a state source does this; the other sources give their own rules when they arrive:

- **A subscribe on a thread with no loop throws** an `InvalidOperationException`, and subscribes and binds nothing. This is not a fault: no loop is involved, so there is no host to report it to.
- **A change on a thread with no loop changes the value**, and the source stays unbound. No one can have subscribed yet, so there is no one to deliver to. This lets a view model be set up on a thread with no loop, such as a worker thread, before anything subscribes. Such a change and the binding never overlap: a change that races the first subscribe on the loop's thread either completes before the source binds, and the new observer receives its value during its subscribe, or finds the source bound, and is a fault that changes nothing.

Once a source is bound, it is used only on its loop's thread:

- **A change on another thread is a fault, and changes nothing.** The fault is reported, and the code that tried is thrown an `OahuFaultException`, as for [running a turn off the loop's thread](#faults). For a state, setting it on another thread is a fault whether or not the value would change.
- **Subscribing, or disposing a subscription, on another thread is a fault too**, in the same way, and subscribes or disposes nothing. Disposing a subscription that is disposed already is a fault on another thread as well; only on the loop's thread does disposing it again do nothing.
- **Reading a state's `Current` is not checked.** A read on another thread can see a stale value, or, for a struct too large to be read in one step, a torn one, mixing parts of two values. Do not rely on it.

**A source follows its loop.** Once its loop has stopped, faulted or been disposed, a change still changes the source's value, and a new observer of a state still receives the current value during its subscribe, but the loop runs no further delivery turn, and nothing is thrown. A delivery already running goes on to its remaining observers. The loop drops the work, as [One loop per thread](#one-loop-per-thread) says. A change, a subscribe or disposing a subscription on another thread is still a fault.

**An observer that throws** is a fault of the source's loop, reported once for each observer that throws, unless the loop has reported that same exception instance already: one instance that two observers throw is reported once, and an `OahuFaultException` that this loop threw to the observer, because it broke this loop's rules, was reported when it was thrown and is not reported again. It is not thrown to the code that changed the source or subscribed. The source catches what its observers throw by the rule the loop's turn keeps for its entries, so an `OahuFaultException` that another loop threw to the observer, because it broke that loop's rules, is a fault of this loop too. The other observers of that source still receive the value in that delivery, as a faulted loop finishes the entries already queued in the turn running. A state's observer that throws during its subscribe, as it receives the current value, is a fault in the same way.

The one exception is the end of the app: if an observer runs the loop's end of the app, in a nested run loop such as a modal dialog, it leaves the turn at once, and the observers after it do not receive that value in that turn. The loop is faulted by then, so it delivers nothing more. During a subscribe, the end of the app is the only exception that reaches the code that subscribed, and then nothing is subscribed.

### The state source

`StateSource<T>` delivers as [State and events](contracts.md#state-and-events) says. Its delivery is one entry of the loop's queue, which it queues at its first change since its last delivery, so sources deliver in the order they first changed since the last turn. While the source has no observers, a change queues nothing and does not count towards that order: there is no one to deliver to, and a later observer receives the current value during its subscribe. Its delivery gives each observer the value current when the delivery starts, if it differs from the last value that observer received.

A set of a value equal to the current one changes nothing, queues nothing and binds nothing, but once the source is bound, such a set on another thread is still a fault. Once the loop has stopped, faulted or been disposed, a set on its thread still changes `Current` and a subscribe still gives the current value at once, as [above](#sources-and-their-loop) says; no further delivery turn runs, and nothing is thrown.

An observer can use the source during its callback:

- **A set** changes the value at once. The observers after it in the delivery running still receive the value that delivery started with. Every observer receives the new value later in the same turn, after the entries already queued, if it differs from the last one that observer received. So each observer sees the values in the same order. A set and its reversal during the callback deliver nothing more.
- **A subscribe** gives the new observer the current value at once, during the subscribe, and nothing from the delivery running.
- **Disposing** a subscription, its own or another observer's, stops delivery to it at once, also later in the delivery running. Disposing it again does nothing.

A value whose own `Equals` throws is handled by where it throws. As a set compares the value with `Current`, the exception goes to the code that set it, as any exception would, and nothing changes, is queued or is bound. As a delivery compares the value with the last one an observer received, it is a fault, as an exception that observer threw would be: that observer does not receive the value, and the others still do.

## Faults

A **fault** is a broken rule of the seam, as the [architecture](architecture.md#other-operations) says. A fault is never swallowed: it ends the app. The loop raises these faults:

- **An entry that throws.** The turn goes on with the next entry, so one broken entry does not stop the others. An exception thrown by an observer is a fault too: the source catches it, raises it, and goes on with its next observer, as [Sources and their loop](#sources-and-their-loop) says, so one broken observer does not stop the others from hearing about their changes. The only exception is the end of the app, below.
- **[Posted work](#posting-work) that throws.**
- **Running a turn off the loop's thread.** Running a delivery turn on another thread is a fault, and the code that tried receives an `OahuFaultException` as well. A source applies the same rule to changing it, subscribing to it and disposing a subscription, as [Sources and their loop](#sources-and-their-loop) says.
- **A dispatcher that breaks its rules.** A dispatcher that runs a delivery turn or posted work off its thread, or before `TryPost` returns on the loop's thread, raises a fault, as [For hosts](#for-hosts) describes. The turn or the work does not run.

Each fault is reported once, to the host, on the thread where it was raised. The loop then posts the end of the app to its thread, for the next pass of the run loop. The end of the app throws an `OahuFaultException`. Its message names the fault, and its `InnerException` is the fault itself, with the stack trace from where the fault was raised. So a crash report shows an `OahuFaultException` first, and the cause inside it.

A running turn does not catch the end of the app, and neither does a source. If an observer pumps a nested run loop, such as a modal dialog, and the end of the app runs there, it goes on out of the turn at once and is not reported as a second fault. The observers after it, and the entries after its source's, do not run in that turn, and as the loop is faulted, they never do. Only the loop's own end of the app is let go this way: any other exception, an `OahuFaultException` thrown by another loop included, is a fault of this loop.

When the loop checks a rule, such as the thread, it reports one `OahuFaultException`, with the stack trace of the call that broke the rule, and throws another with the same message to that call. Code that catches the one thrown to it does not stop the app ending: the fault was reported and the end of the app posted before it was thrown. If that code throws it again, or lets it go from an entry, it is not reported a second time.

### After a fault

Once a fault has been raised, the loop is **faulted**. The turn running then finishes the entries already queued, and after it the loop takes no more work and runs no more turns, as if it were stopped. Some platforms let an app mark an unhandled exception as handled and go on running, so an app may go on running after the end of the app is thrown; a faulted loop delivers nothing more to it.

### When the end of the app cannot be posted

The loop ends the app with an ordinary managed exception, so that the platform's handlers for unhandled exceptions, and the crash reporters that use them, see Oahu's message. It does not use `Environment.FailFast` for that, because a fail-fast skips those handlers. That ordinary way is still subject to how the platform treats an unhandled exception on the loop's thread. When it fails, the loop does this:

- **The host's fault sink throws.** The end of the app is posted all the same. Its `InnerException` is then an `AggregateException` of the fault and what the sink threw.
- **The dispatcher does not take the end of the app**, because `TryPost` returns false, throws, or runs it before it returns. The loop ends the process from a new foreground thread that it starts for the purpose. There it raises `AppDomain.UnhandledException` with the end of the app, through `ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent`, so that crash reporters see Oahu's message, and then calls `Environment.FailFast` with it, even if raising the event threw. If `TryPost` threw, the `InnerException` is an `AggregateException` of the fault and what `TryPost` threw. If `TryPost` ran the end of the app, the message says so.
- **That thread cannot be started.** Then the loop calls [`Environment.FailFast`](https://learn.microsoft.com/dotnet/api/system.environment.failfast) at once, passing the end of the app and what starting the thread threw.

On CoreCLR on .NET 11, the new thread was checked in a console app whose `Main` returned at the same moment: the process ended in each case, `AppDomain.UnhandledException` handlers ran, and an app's `ExceptionHandling.SetUnhandledExceptionHandler` that marks exceptions handled did not keep the process running. It has not been checked on the other runtimes.

## Where code after an await resumes

The loop installs no `SynchronizationContext`. Where the code after an `await` in a view model resumes is decided by the context the UI thread has, which the host must make sure of, as [For hosts](#for-hosts) says. On .NET for iOS and Android, the platform's context resumes it on the UI thread. Code that leaves the UI thread, such as code after `ConfigureAwait(false)`, must return to it before it changes a source.

The [test loop](#testing) installs a context of its own while it runs work, so that a view model's `await` resumes on the test loop's thread.

## Testing

A view model runs in a plain unit test, with no device and no UI thread. The **test loop**, `OahuTestLoop`, stands in for the UI thread on the test's own thread. It is part of the core package, in the `AdamE.Oahu.Testing` namespace, so a test project needs no other package, and an app that does not use it has it trimmed away.

Work posted to the test loop's thread, such as a delivery turn or the code after an `await`, waits until the test runs it. Keep the test loop in a field of the test class, and dispose it in the class's own `Dispose`:

```csharp
public sealed class SearchTests : IDisposable
{
    private readonly OahuTestLoop _loop = new();

    [Fact]
    public void Searching_shows_the_results()
    {
        var viewModel = new SearchViewModel(new FakeSearchService());

        _loop.Run(() => viewModel.Clear());               // runs as the UI thread would, then the turns it queued
        _loop.RunUntil(() => viewModel.SearchAsync("a")); // runs until the task completes and nothing is left

        Assert.Equal(3, viewModel.Results.Items.Count);
    }

    public void Dispose() => _loop.Dispose();
}
```

xUnit constructs the test class and runs the test on the same thread, which the test loop needs; check this for another test framework. A test that has a test loop is not `async`: an `async` test gives up its thread at an `await` while its test loop is still in use, and another test that then runs on that thread is refused a test loop of its own. Run asynchronous work with `RunUntil`.

- `new OahuTestLoop()` creates the loop of the calling thread, with its own dispatcher, fault sink and `SynchronizationContext`.
- `Run()` runs the posted work, in the order posted, until none is left. `Run(Action)` first runs code as the UI thread would. Neither waits for a task.
- `RunUntil(Func<Task>)` starts asynchronous code as the UI thread would and runs posted work until its task has completed and none is left; `RunUntil(Task)` does the same for a task already started. Each throws what awaiting the task would.
- `ThrowIfFaulted()` throws the oldest fault that no run has thrown and the test has not taken, once.
- `TakeFault()` takes the oldest such fault, so that it does not fail the test. It throws when none is waiting.
- `Dispose()` disposes the loop and frees the thread.

While it runs work, the test loop installs its own `SynchronizationContext`, and restores the previous one afterwards, also when the work throws. So the code after an `await` in that work runs on the test's thread the next time the test runs the test loop. `RunUntil(Task)` guarantees nothing about other code that awaits the same task; to be sure code after an `await` has run, await the task inside the work passed to `RunUntil(Func<Task>)`, which waits for what the returned task waits for.

**Threads.** The thread that creates the test loop is the only one that runs its work. `Run`, `RunUntil`, `ThrowIfFaulted` and `TakeFault` are for the test's own code: each throws an `InvalidOperationException` when it is called from another thread, or from inside work the test loop is running, such as an observer. Only three things may happen on any thread: posting work, reporting a fault, and `Dispose`. `Dispose` is refused from inside work the test loop is running. The context's `Send` runs the work at once on the test loop's thread, and throws a `NotSupportedException` on any other, which must post instead. A copy of the context is the context itself. After `Dispose`, work posted is accepted and dropped, and a fault raised is dropped, so the test loop never ends the test process: a fault raised on another thread before `Dispose` is thrown by `Dispose`.

### Faults in tests

A [fault](#faults) fails the test. The run that reaches the fault's end of the app throws it: an `OahuFaultException` whose `InnerException` is the fault. A test that expects a fault catches that exception, or takes the fault with `TakeFault()`, after which its end of the app throws nothing. Taking a fault does not undo it: the loop stays [faulted](#after-a-fault) and delivers nothing more, and nothing is thrown for what it then drops. `ThrowIfFaulted()` throws a fault no run has reached. `Dispose()` throws for a fault that was neither thrown nor taken: that fault's end of the app, or for several, one `OahuFaultException` carrying them all.

An exception thrown by `Dispose` at the end of a `using` block replaces an exception already leaving the block, such as a failed assertion. So prefer the field pattern above, for which xUnit reports both.

### One test loop per thread

The test loop creates the thread's `OahuLoop`, so the rule of [one loop per thread](#one-loop-per-thread) applies. Creating a test loop on a thread that still has one that is not disposed throws an `InvalidOperationException` that names where the earlier one was created, and leaves that one alone:

```text
This thread already has an Oahu test loop, created at /src/Tests/SearchTests.cs:line 12, in Leaky_test. A thread has one test loop at a time: dispose each one when its test ends, and do not make a test that has one async.
```

The member is left out when it is a constructor. When the thread's loop was not made by a test loop, the loop's own message is thrown.

### Timeouts

Each run fails with a `TimeoutException` rather than hang. `RunUntil` fails when its task has not completed, or posted work is still queued, when its timeout runs out: 10 seconds unless the test gives another, counted from the call. Any positive timeout is accepted, up to `TimeSpan.MaxValue`. If the task failed, its own exception is thrown instead. `Run` fails when posted work is still queued 10 seconds after it started. The time is checked between pieces of work, so a single piece that never returns still hangs the test. A whole delivery turn is one piece: observers that keep changing each other's sources make a turn that never ends, and that hangs the test too.

### What the test loop does not do

- Work still queued at `Dispose` is dropped and never runs.
- An exception from `async void` work, such as an `async` lambda passed to `Run`, leaves the run that reaches it. One that no run reached is dropped with the queue at `Dispose`.
- A fault raised after `Dispose` is dropped and fails no test.

## For hosts

A host is the Oahu package for one platform. It creates the loop of its UI thread with `new OahuLoop(dispatcher, faultSink)`, on that thread, and gives it two things from the [`AdamE.Oahu.Hosting`](../src/core/AdamE.Oahu/Hosting) namespace:

| Interface | Does | Threads |
| --- | --- | --- |
| `IOahuDispatcher` | `IsOnThread` says whether the caller is on the UI thread. `TryPost` queues an action to run on it in a later pass of its run loop, in the order posted, and says whether it took it. | Both members are called on any thread, so both must be thread-safe. |
| `IOahuFaultSink` | `ReportFault` passes a fault on, for example to the app's crash reporter. It must not end the app itself and must not throw. | Called on the thread where the fault was raised, possibly several at once, so it must be thread-safe. |

`IsOnThread` must be true exactly on the thread the loop was created on, and false on every other.

The host must make sure the UI thread has a `SynchronizationContext` that posts back to the UI thread, because the loop installs none. An app needs it: the code after an `await` in a view model's method must resume on the loop's thread, because changing a source bound to the loop on another thread is a fault.

`TryPost` returns true when the action will run later on the UI thread, exactly once. A `TryPost` that returns true must run the action while its loop is not disposed. The loop posts no other turn while one is pending, so a posted turn that never runs makes the loop stop delivering, and nothing reports it. It returns false when the dispatcher has stopped taking work, and then the action never runs. Platform APIs that post to the UI thread often say whether they took the work, as Android's `Handler.post` and WinUI's `DispatcherQueue.TryEnqueue` do: pass that answer on. An exception thrown by `TryPost` counts as false.

`TryPost` must never run the action before it returns, even when it is called on the UI thread. It always queues. Some platform APIs run the action at once when they are called on the UI thread, such as MAUI's `MainThread.BeginInvokeOnMainThread` and Android's `Activity.RunOnUiThread`, so they cannot be used for `TryPost` as they are. The loop detects a delivery turn, or posted work, that runs inside `TryPost` on the UI thread: it does not run it there, because that would run it during the call that made the change or posted the work, and it raises a fault whose message names the usual cause. The fault leaves the loop faulted, so the queued work never runs. When `TryPost` is called on another thread, the action may run on the UI thread before that call returns.

An action the dispatcher runs may throw: the end of the app does. The dispatcher must not catch that exception and carry on. It must let the exception end the process as an unhandled exception. Where posted actions run under native frames that a managed exception must not cross, the host catches the exception at that boundary and ends the process there itself. Either way, the loop has already reported the fault to the sink.

A host that has to end the process itself, because the platform will not end it when the exception is raised, first raises `AppDomain.UnhandledException` with the exception, through `ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent`. So the app's own crash reporting sees the fault, as it does when the platform ends the process. The loop does the same on the thread it starts when the end of the app [cannot be posted](#when-the-end-of-the-app-cannot-be-posted).

A dispatcher that refuses a delivery turn stops the loop, and so does one that refuses [posted work](#posting-work), such as an event source's release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. A stopped loop drops its queue and takes no more work, as a disposed one does; a turn running when it stops ends after the entry it is running. That is not a fault, and nothing is reported, because a UI thread that stops taking work is usually an app shutting down. A stopped loop stays its thread's loop until it is disposed. Dispose the loop before the dispatcher stops taking work; a dispatcher that refuses work stops the loop. A fault raised after the loop stopped is still reported, and the loop then ends the process from a new thread, as [above](#when-the-end-of-the-app-cannot-be-posted). So a fault during shutdown still ends the process: while an app shuts down, nothing may change a source off the UI thread.

A host keeps its loop for as long as the UI thread runs Oahu code. It may dispose the loop on any thread. A disposed loop drops the work still queued, does nothing when a turn it posted earlier runs, and drops any more work it is given. A fault raised after that still ends the app.
