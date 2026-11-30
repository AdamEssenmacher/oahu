# The loop

The loop is what makes a view model's changes reach its observers later, in order, on the UI thread. This page describes what the loop does and the rules it keeps. It is written for app authors first; the last section is for hosts.

> **Status:** the loop exists: `OahuLoop`, the host interfaces `IOahuDispatcher` and `IOahuFaultSink`, the exception for a fault, `OahuFaultException`, and the [test loop](#testing), `OahuTestLoop`, which runs a loop in a plain unit test. Nothing uses the loop yet. The sources (`StateSource<T>`, `EventSource<T>`, `EditableSource<T>` and `KeyedListSource<T>`), which queue their deliveries on it, arrive next in milestone 3 of the [roadmap](roadmap.md). The exporter, which runs a delivery turn itself before a native call returns, is milestone 4.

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

## One loop per thread

A loop belongs to one thread, and a thread has at most one loop. In an app, the loop's thread is the UI thread, and the host for the platform creates the loop; the hosts arrive in later milestones. There is no loop shared by the whole process, and an app never passes a loop to a source: when the sources arrive, a source uses the loop of the thread it is first subscribed on.

Creating a second loop on a thread whose loop is not disposed throws. Disposing a loop frees its thread for another one, so a test can create a fresh loop and discard it.

A loop can be disposed on any thread, such as the thread an `async` test finishes on. Disposing drops the work still queued, and a turn that is running stops after the entry it is running. A loop disposed on another thread is no longer its own thread's loop: a source on that thread does not find it, and a new loop can be created there.

A disposed loop drops any work it is given, without throwing. So a view model that outlives its window, or a continuation that runs while the app shuts down, can still set a source; no observer hears of it, because none can be reached. A loop that has [faulted](#after-a-fault), or [stopped](#for-hosts) because its thread refused work, drops work in the same way. An event source that holds occurrences for its first observer drops them too, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says.

## Faults

A **fault** is a broken rule of the seam, as the [architecture](architecture.md#other-operations) says. A fault is never swallowed: it ends the app. The loop raises these faults:

- **An entry that throws.** This is how an exception thrown by an observer becomes a fault. The turn goes on with the next entry, so one broken observer does not stop the others from hearing about their changes.
- **Running a turn off the loop's thread.** Running a delivery turn on another thread is a fault, and the code that tried receives an `OahuFaultException` as well. The sources, when they arrive, apply the same rule to changing a source, subscribing and disposing a subscription.
- **A dispatcher that breaks its rules.** A dispatcher that runs a delivery turn off its thread, or before `TryPost` returns, raises a fault, as [For hosts](#for-hosts) describes.

Each fault is reported once, to the host, on the thread where it was raised. The loop then posts the end of the app to its thread, for the next pass of the run loop. The end of the app throws an `OahuFaultException`. Its message names the fault, and its `InnerException` is the fault itself, with the stack trace from where the fault was raised. So a crash report shows an `OahuFaultException` first, and the cause inside it.

A running turn does not catch the end of the app. If an observer pumps a nested run loop, such as a modal dialog, and the end of the app runs there, it goes on out of the turn and is not reported as a second fault.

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

A view model runs in a plain unit test, with no device and no UI thread. The **test loop**, `OahuTestLoop`, stands in for the UI thread. It is part of the core package, in the `AdamE.Oahu.Testing` namespace, so a test project needs no other package, and an app that does not use it has it trimmed away.

The test loop makes the test's own thread the loop's thread. Work posted to that thread, such as a delivery turn or the code after an `await`, waits until the test runs it. Nothing runs on a timer, so the test decides when each turn happens.

Keep the test loop in a field of the test class, and dispose it in the class's own `Dispose`:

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

Why a field and not a `using` declaration is under [Faults in tests](#faults-in-tests). xUnit constructs the test class and runs the test on the same thread, which the test loop needs; check this for another test framework.

| Member | Does |
| --- | --- |
| `new OahuTestLoop()` | Creates the loop of the calling thread. |
| `Run()` | Runs the work posted to the thread, in the order it was posted, until none is left. Work posted while it runs, such as a turn queued by an observer, runs too. It never waits for a task. |
| `Run(Action)` | Runs code as the UI thread would, then does what `Run()` does. It never waits for a task. |
| `RunUntil(Func<Task>, TimeSpan?)` | Starts asynchronous code as the UI thread would, then runs posted work until its task has completed and none is left. It throws what awaiting the task would. |
| `RunUntil(Task, TimeSpan?)` | Runs posted work until a task has completed and none is left. It throws what awaiting the task would. |
| `ThrowIfFaulted()` | Throws a fault that no run has thrown and the test has not taken, once. |
| `TakeFault()` | Takes a fault the test expects, so that it does not fail the test. It throws when none is waiting. |
| `TryTakeFault(out Exception?)` | Takes a fault the test expects, or returns false when none is waiting. |
| `IsFaulted` | Whether a fault has been raised on the loop. A faulted loop delivers nothing more. |
| `Dispose()` | Disposes the loop and frees the thread. The work still posted is dropped. |

### Running and waiting

`Run` runs until no posted work is left; `RunUntil` runs until a task completes. The names differ so that a test says which it means.

A lambda that returns a task, such as `() => viewModel.SearchAsync("a")`, can still be passed to `Run`: it compiles, because a lambda whose value is discarded is an `Action`. `Run` then starts the task and does not wait for it, which is what `Run` means. The compiler warns (CS4014) only when the method called is declared `async` in the same project, so a view model's method usually binds without a warning. To wait for the task, use `RunUntil`.

An `async` lambda passed to `Run`, such as `async () => { await viewModel.SearchAsync("a"); }`, is an `async void` method, as an event handler is. `Run` does not wait for it. An exception it throws after its first `await` is posted to the test loop's thread, as it would be to a UI thread, where it ends the app; the run that reaches it throws it, and if no run does, `ThrowIfFaulted` or `Dispose` does, as [Faults in tests](#faults-in-tests) says.

### Its context

While the test loop runs work, it installs a `SynchronizationContext` of its own, and it restores the thread's previous context when the work returns or throws. So the code after an `await` in that work is posted back to the test loop, even when what it awaited completes on another thread, and runs on the test's thread the next time the test runs posted work.

Start a view model's asynchronous work inside a `Run` or `RunUntil`, not in the test method itself. An `await` in the test method resumes under the test framework's context, often on another thread, and the test loop is used only on the thread that created it, as a UI thread is: from another thread, each member but `Dispose` and `IsFaulted` throws an `InvalidOperationException`. `RunUntil` waits for its task without breaking that rule: between runs it waits for work to be posted or for the task to complete.

### Fail rather than hang

Each way of running work fails with a `TimeoutException` rather than hang:

- **`RunUntil`** fails when its task has not completed within the timeout, 10 seconds unless the test gives another, counted from the call. It fails both when no posted work is left and the task waits for something that never happens, and when posted work keeps posting more, such as a loop of `await Task.Yield()`, so the test loop never runs out of work.
- **`Run`** fails when posted work is still left 10 seconds after it started: something posts work forever, such as an observer that changes what it observes on every delivery. The bound is fixed; `Run` takes no timeout, because work that runs out never comes near it.

The time is checked between pieces of posted work. A single piece that never returns, such as a synchronous wait, still hangs the test.

### Running work inside work is refused

Nothing of the loop runs inside a delivery turn: what is posted during a turn runs after it. So work the test loop is running, such as an observer in a delivery turn or the code after an `await`, cannot run posted work itself: `Run` and `RunUntil` called from inside it throw an `InvalidOperationException`, and the work posted runs after the work running now. Call them from the test itself.

### One test loop per thread

The test loop creates the thread's `OahuLoop`, so the rule of [one loop per thread](#one-loop-per-thread) applies. Disposing a test loop disposes its loop and frees the thread for the next test.

A test framework runs many tests on the same few threads. A test that forgets to dispose its test loop leaves it on its thread. The next test loop created on that thread finds it, disposes it, and throws an `InvalidOperationException` that names where the forgotten one was created: the file and line, and the member when it is not a constructor. A test loop created in a field initializer names the field. When the forgotten test loop had faults it had not thrown, they are the exception's `InnerException`. So one test fails, with the cause in its message, and the test loop after it is created as usual.

```text
This thread had an Oahu test loop that was not disposed. It was created at /src/Tests/SearchTests.cs:line 12, in Leaky_test. It is disposed now, so the next test loop created on this thread works. Dispose each test loop when its test ends, as the documentation of OahuTestLoop shows.
```

When the thread's loop was not made by a test loop, the loop's own message is thrown, as it is for any second loop, and that loop is left alone.

### Faults in tests

A [fault](#faults) ends the app, and in a test it fails the test. When a fault is raised, the loop posts the end of the app to its thread, and the test loop runs it like any posted work. So the run that reaches it throws the end of the app: an `OahuFaultException` whose `InnerException` is the fault, such as the exception an observer threw. The work posted after it does not run in that run.

A test that expects a fault has two ways to say so:

- **Catch it.** A fault raised during a run, as one from an observer is, is thrown by that run: `Assert.Throws<OahuFaultException>(() => loop.Run())`, then check its `InnerException`.
- **Take it.** A fault raised outside a run, such as a source changed from another thread, can be taken with `TakeFault()` or `TryTakeFault(out var fault)` before the next run. It returns the fault, and that fault's end of the app then throws nothing. `TakeFault()` throws an `InvalidOperationException` when no fault is waiting; `TryTakeFault` returns false.

A fault that is neither thrown by a run nor taken fails the test in one of two places:

- **`ThrowIfFaulted()`** throws the oldest such fault, as the run that reaches its end of the app would. It throws each fault once: afterwards no run throws it, and `Dispose` does not either. With no fault waiting, it does nothing.
- **`Dispose()`** throws an `OahuFaultException` for each fault still left, with the fault as its `InnerException`, or an `AggregateException` of the faults when there are several. It disposes the loop all the same.

An exception from `async void` work, which on a UI thread ends the app, is treated alike. Normally the run that reaches it throws it. If no run does, because the test never runs posted work again, `ThrowIfFaulted` throws it, as it was thrown, once there is no fault before it, and `Dispose` throws it inside an `OahuFaultException`.

An exception thrown by `Dispose` inside a `using` block replaces an exception already leaving the block. So with `using var loop = new OahuTestLoop();`, a test whose assertion fails and whose loop has a fault left reports only the fault, and the failed assertion is lost. Keep the test loop in a field and dispose it in the test class's `Dispose`, as the example above does: xUnit then reports both. Or call `ThrowIfFaulted()` before the test's assertions.

A loop that faulted stays faulted, as in an app: it delivers nothing more.

### When the test loop is disposed

`Dispose` drops the work still posted, without running it, and work posted afterwards is dropped too, as for any disposed loop. Dropped work fails nothing: a test may well end with a turn it did not need still queued. The one exception is an exception from `async void` work, which `Dispose` throws, as above.

A fault raised on a test loop's loop after the test loop is disposed, such as one from a source changed on another thread, does not end the test process, as it would end an app. The test loop records it, and the next test loop created in the process, on any thread, throws an `OahuFaultException` that names where the disposed test loop was created, with the fault as its `InnerException`, or an `AggregateException` when there are several. It throws each such fault once, and the test loop after it is created as usual. An exception from `async void` work posted to a test loop after it was disposed is recorded in the same way. When no test loop is created afterwards, such a fault is not reported.

## For hosts

A host is the Oahu package for one platform. It creates the loop of its UI thread with `new OahuLoop(dispatcher, faultSink)`, on that thread, and gives it two things from the [`AdamE.Oahu.Hosting`](../src/core/AdamE.Oahu/Hosting) namespace:

| Interface | Does | Threads |
| --- | --- | --- |
| `IOahuDispatcher` | `IsOnThread` says whether the caller is on the UI thread. `TryPost` queues an action to run on it in a later pass of its run loop, in the order posted, and says whether it took it. | Both members are called on any thread, so both must be thread-safe. |
| `IOahuFaultSink` | `ReportFault` passes a fault on, for example to the app's crash reporter. It must not end the app itself and must not throw. | Called on the thread where the fault was raised, possibly several at once, so it must be thread-safe. |

`IsOnThread` must be true exactly on the thread the loop was created on, and false on every other.

The host must make sure the UI thread has a `SynchronizationContext` that posts back to the UI thread, because the loop installs none. An app needs it: the code after an `await` in a view model's method must resume on the loop's thread, because changing a source on another thread is a fault.

`TryPost` returns true when the action will run later on the UI thread, exactly once. A `TryPost` that returns true must run the action. The loop posts no other turn while one is pending, so a posted turn that never runs makes the loop stop delivering, and nothing reports it. It returns false when the dispatcher has stopped taking work, and then the action never runs. Platform APIs that post to the UI thread often say whether they took the work, as Android's `Handler.post` and WinUI's `DispatcherQueue.TryEnqueue` do: pass that answer on. An exception thrown by `TryPost` counts as false.

`TryPost` must never run the action before it returns, even when it is called on the UI thread. It always queues. Some platform APIs run the action at once when they are called on the UI thread, such as MAUI's `MainThread.BeginInvokeOnMainThread` and Android's `Activity.RunOnUiThread`, so they cannot be used for `TryPost` as they are. The loop detects a delivery turn that runs inside `TryPost`: it does not run the turn there, because that would deliver during the call that made the change, and it raises a fault whose message names the usual cause. The fault leaves the loop faulted, so the queued work never runs.

An action the dispatcher runs may throw: the end of the app does. The dispatcher must not catch that exception and carry on. It must let the exception end the process as an unhandled exception. Where posted actions run under native frames that a managed exception must not cross, the host catches the exception at that boundary and ends the process there itself. Either way, the loop has already reported the fault to the sink.

A dispatcher that refuses a delivery turn stops the loop, and so does one that refuses an event source's release, as [Holding events for the first observer](contracts.md#holding-events-for-the-first-observer) says. A stopped loop drops its queue and takes no more work, as a disposed one does. That is not a fault, and nothing is reported, because a UI thread that stops taking work is usually an app shutting down. A stopped loop stays its thread's loop until it is disposed. Dispose the loop before the dispatcher stops taking work; a dispatcher that refuses work stops the loop. A fault raised after the loop stopped is still reported, and the loop then ends the process from a new thread, as [above](#when-the-end-of-the-app-cannot-be-posted). So a fault during shutdown still ends the process: while an app shuts down, nothing may change a source off the UI thread.

A host keeps its loop for as long as the UI thread runs Oahu code. It may dispose the loop on any thread. A disposed loop drops the work still queued, does nothing when a turn it posted earlier runs, and drops any more work it is given. A fault raised after that still ends the app.
