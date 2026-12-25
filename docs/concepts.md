# How Oahu fits together

This page gives you the model behind Oahu in a few minutes: the pieces, how a change travels between them and the words the reference pages use. Each section ends with a link to the page that holds the rules.

If you have not seen Oahu run yet, start with the [README](../README.md) or build the counter on [iOS](getting-started-ios.md) or [Android](getting-started-android.md), or in a browser with [Blazor](getting-started-blazor.md).

## The six pieces

Every Oahu screen has the same six pieces. You write three of them, and Oahu supplies the rest.

![The C# view model connects to the native screen through a generated exporter, a fixed interface, and a generated Swift or Kotlin model. State, events, and lists flow to the screen. Edits and method calls flow back to C#.](images/seam.png)

| Piece | What it is | Who writes it |
| --- | --- | --- |
| Contract | A C# interface marked `[OahuContract]`. It lists what the screen can observe, edit and call. | You |
| View model | An ordinary C# class that implements the contract. It cannot see its screen. | You |
| Exporter | C# code that encodes the view model's values and runs the screen's calls. | Oahu, when the C# project compiles |
| Model | An observable Swift or Kotlin object with the contract's shape. | Oahu, during the app's build |
| Screen | A SwiftUI view or a Compose function that reads the model. | You |
| Host | The package for one platform: `AdamE.Oahu.iOS`, `AdamE.Oahu.Android`, or `AdamE.Oahu.Blazor` for [a browser](#in-a-browser). It connects a view model to its screen inside a .NET app. | Oahu |

The exporter and the model are the two halves of the **seam**. The view model and the screen never meet directly.

[In a browser](#in-a-browser) there are fewer pieces, because the screen is C# too.

[Architecture](architecture.md#the-central-idea) describes each piece in full.

## What a contract can say

A contract has **streams**, which carry values to the screen, and **members**, which the screen calls.

| In the contract | What it carries | What the screen gets |
| --- | --- | --- |
| `IOahuState<T>` | A current value and its later changes | A read-only property |
| `IOahuEditable<T>` | A current value the screen can also change, such as a field's text | A property it can read and set |
| `IOahuEvents<T>` | Occurrences with no current value, such as "refresh finished" | A sequence to loop over with `for await` in Swift, or to `collect` in Kotlin |
| `IOahuKeyedList<T>` | Rows with stable keys | A collection of rows |

A keyed list is sent as inserts, removes, moves and replacements, not as a whole new list. A native list can then animate each change and keep each row's selection and scroll position.

A member is a method or an edit. A method returns `void` or `Task`, takes at most one value and returns nothing to the screen. The screen learns what a call did the way it learns everything else, from the streams.

The values a contract carries are immutable: booleans, numbers, strings, dates, times and durations, colors, bytes, enums, records, unions of records, nullable values and lists of these.

[Contracts](contracts.md) gives the vocabulary and its rules.

## How a change reaches the screen

A view model holds a **source** for each stream and changes it. These two lines are from the reference app's [alerts view model](../samples/ReferenceApp/Shared/Examples/Controls.cs):

```csharp
private readonly StateSource<double> _limit = new(100);
private readonly EditableSource<int> _repeats = new(1, (_, value) => Math.Clamp(value, 1, 5));
```

When the view model calls `_limit.Set(30)`, three things happen:

1. The source's value changes at once.
2. The **loop** delivers the change later, on the UI thread, after the code that made it has returned.
3. The exporter encodes the value, the native model decodes it and SwiftUI or Compose redraws what reads it.

Two consequences are worth knowing early.

- **Several changes arrive as one.** A state that changes three times before the loop delivers sends only its last value. A change and its reversal send nothing.
- **A screen sees its own action at once.** When a tap handler calls a method, everything the method changes before it returns reaches the screen before the handler's call ends. For an `async` method, that is everything before its first `await` of work that is still running. After a tap, the screen does not show the state from before it. A call the screen makes while it is receiving a message is nested, and returns with its changes still queued, as [Threading and re-entrancy](contracts.md#threading-and-re-entrancy) says.

Once a screen is observing a source, change it only on the UI thread. A change from another thread is a [fault](#when-something-goes-wrong).

A state can also be **derived** from other sources. The alerts summary is one: it is computed from four values and follows them.

[The path of one change](architecture.md#the-path-of-one-change) walks through each step, and [The loop](loop.md) gives the delivery rules.

## How the screen talks back

A screen calls a method or sets an editable property.

**An edit is a proposal.** The native model does not keep the value the user typed. It sends the edit, and the view model accepts it, changes it or refuses it. The screen then shows whatever the view model holds. This is called **settling** the edit. In the lines above, `_repeats` settles every proposed value into the range 1 to 5, so a screen that proposes 9 shows 5.

**A `Task` method can be awaited.** In Swift you write `await model.refresh(.normal)`, and the call returns when the C# work has finished or the screen has closed. It returns no value and throws nothing. If the method takes a `CancellationToken`, cancelling the Swift task or the Kotlin coroutine that awaits it requests cancellation in C#. A SwiftUI `.task` does this when its view disappears.

[Editable values](contracts.md#editable-values) and [Methods](contracts.md#methods) hold the rules. The reference app's guides show [text editing](../samples/ReferenceApp/Guides/editing.md) and [cancellation](../samples/ReferenceApp/Guides/cancellation.md) in running code.

## Showing a screen and ending it

The host shows a screen in one of two ways.

- **A container** is a platform view that holds one screen: a `UIViewController` on iOS, a `View` on Android. You place it as you would any other. Dispose it to close the screen.
- **A mount** registers a view model's screen under an ID. Your native code places it with `OahuMountView(id:)` in SwiftUI or `OahuMount(id)` in Compose. Dispose the mount to close the screen.

Oahu has no navigation layer of its own. A mounted screen is an ordinary view, so `NavigationStack`, tabs, sheets and transitions work between Oahu screens as they do between any two views.

A mount lives as long as its registration, not as long as a view that draws it. Popping that view does not close the screen, and the view model still holds its state when the view returns.

A view model that opens child screens holds their mounts in a **scope**. The scope closes them when the parent's screen closes.

[Other operations](architecture.md#other-operations) covers containers, mounts and teardown. [A stack of child screens](child-screens.md) and the [tabs guide](../samples/ReferenceApp/Guides/tabs.md) show mounts in use.

## In a browser

The package `AdamE.Oahu.Blazor` is a host for a standalone Blazor WebAssembly app. A screen there is a Razor component, which is C#, so it takes the contract as a parameter and uses the view model itself. No model is generated, and no bytes cross a seam. The view model is the same class that a phone shows.

- **Reading.** A component derives from `OahuComponent` and observes the sources that its markup reads. It renders once after a delivery, however many of them changed. After a click, Blazor renders the component that handled it at once, with the values the method left. With it Blazor renders again each child whose parameters may have changed, as one that has a view model for a parameter, and that child shows the new values too. The other components follow with the delivery.
- **Talking back.** The component calls a contract's methods, and proposes an edit with `Edit`. What a method throws goes to the component and to Blazor, not to `OnFailure`.
- **Showing and ending.** There is no container. The app's page gives a component its view model, or mounts one and shows it with `OahuMountView`, by its ID.

The host needs the single-threaded WebAssembly runtime. [Show a C# counter in Blazor](getting-started-blazor.md) builds a first screen, and [Architecture](architecture.md#packages) has the host's rules.

## When something goes wrong

Oahu separates two kinds of problem.

- **A failure** is yours: a contract method or an edit threw, or a method's `Task` failed. Oahu reports it to the host's `OahuHostOptions.OnFailure` and the app continues.
- **A fault** is a broken rule of the seam, such as a source changed off the UI thread or bytes that do not decode. A fault is never swallowed. It ends the app where it happens.

Most contract mistakes never get that far. Oahu's analyzer reports them in the editor and the build, as diagnostics named `OAHU` and a number. [Diagnostics](diagnostics.md) lists every one.

[Faults](loop.md#faults) describes what counts as one and how the process ends.

## Without a device

A view model is plain C#, so you can test it on the desktop. The `AdamE.Oahu.Testing` package supplies a **test loop** that stands in for the UI thread, and lets a test open a contract and read the same values a screen would receive:

```csharp
using var test = new OahuTestLoop();
using var screen = test.Open<ICounterViewModel>(new Counter());
test.Run(() => screen.Model.Increment());
```

The same package drives native previews. A **preview fixture** is a C# method that returns a view model in a chosen state. The build captures what its screen would first receive and generates a catalog for SwiftUI and for Compose. Xcode and Android Studio previews then run without .NET.

Start with the [testing guide](getting-started-testing.md). [Testing a view model](loop.md#testing-a-view-model) and [Previews](previews.md) hold the rules.

## What crosses the seam

You never handle these, but they explain how the two halves stay in step.

- **The wire format** is how values become bytes. Both generated halves read and write it. See [Wire format](wire-format.md).
- **The fixed interface** is the small set of calls between .NET and native code. Oahu binds it once for each platform, and every contract uses it. See [The wire format and the fixed interface](architecture.md#the-wire-format-and-the-fixed-interface).
- **The contract hash** is a hash of a contract's streams, members and types. Both halves carry it, and Oahu refuses to create a screen when they differ, so the two halves cannot drift apart silently. See [The contract model](contract-model.md).

## Words the reference uses

The reference pages use these terms without stopping to define them.

| Term | Meaning |
| --- | --- |
| Source | The object in a view model that holds one stream's value: `StateSource<T>`, `EditableSource<T>`, `EventSource<T>` or `KeyedListSource<T>`. |
| Derived state | A state computed from other sources. |
| Settle | What a view model does with a proposed edit: accept it, change it or refuse it. |
| Loop | The object that delivers changes later, in order, on the UI thread. A thread has at most one. |
| Delivery turn | One drain of the loop's queue. A turn runs until the queue is empty, so a change made during a turn is delivered in that turn. |
| Port | The C# object the native side holds for one screen. |
| Connection, or sink | The native object between the port and the model. It decodes each message and applies it. |
| Native name | A contract's name on the native side: the interface's name without a leading `I` that an upper-case letter follows. `IDownloadViewModel` is `DownloadViewModel`, and `Index` stays `Index`. |

## Where next

| You want to | Read |
| --- | --- |
| Build a first screen | The [iOS](getting-started-ios.md), [Android](getting-started-android.md) or [Blazor](getting-started-blazor.md) guide |
| See a whole app | [How the planner works](../samples/ReferenceApp/Guides/architecture.md) |
| Solve one problem | The reference app's [guides](../samples/ReferenceApp/README.md#planner-guides) and [examples](../samples/ReferenceApp/README.md#explore-one-technique) |
| Reuse an existing view model | [Adapters](adapters.md) |
| Look up a rule | [Contracts](contracts.md), [The loop](loop.md) or [Architecture](architecture.md) |
