# Blazor host browser check

[AdamE.Oahu.Blazor.Tests](AdamE.Oahu.Blazor.Tests) tests the Blazor host on desktop .NET, with its queued work run by hand and its components in a minimal renderer. This check runs the host in a browser. From the repository root:

```sh
bash tests/blazor/run-conformance.sh
```

The script publishes the [conformance app](AdamE.Oahu.Blazor.Conformance), a standalone Blazor WebAssembly app, in Release to `artifacts/blazor-conformance`. Its [driver](AdamE.Oahu.Blazor.Conformance.Tests), an xUnit project, then serves the published files on a loopback port and loads them in headless Google Chrome through Playwright for .NET. You need the .NET 11 SDK and Google Chrome. Nothing else is installed: no .NET workload, no Node.js and no browser download. To use another Chromium, set `OAHU_CHROME` to its executable.

CI runs the script in the `Run the Blazor conformance app in headless Chrome` job. The two projects are not in `Oahu.slnx`, so `dotnet test Oahu.slnx` needs no browser.

## What it checks

The app uses only the public API of the core and the host. Its first page runs the [probes](AdamE.Oahu.Blazor.Conformance/Probes.cs) and writes a line for each, which the driver prints:

- `OahuScreens.Initialize` succeeds, does nothing the second time, throws when a later call passes options, and installs no `SynchronizationContext`.
- An observer does not hear a change inside the call that made it, or in the browser's microtasks after that call. It hears the change in a later browser task.
- Several changes before the turn are one delivery, and two sources deliver in the order they first changed.
- A change made in a delivery turn is delivered after its observer returns. Posted work runs in the order it was posted, and work posted during a drain waits for the next drain.
- A change made after `Task.Yield`, `Task.Delay`, an `HttpClient` fetch, or work on the thread pool awaited without a context is delivered and raises no fault.
- A failing method is written to the console by the default `OnFailure`, and the app goes on.

The driver fails if a probe fails, if the app ends or stops answering, or if the page has an error that no probe expects.

With `?components` the app shows [Razor components](AdamE.Oahu.Blazor.Conformance/Components) that derive from `OahuComponent`, and the driver clicks and types in them:

- Two states changed together give one render, which shows both.
- A change made by a timer renders, with no event handler involved.
- An input bound with `@bind:get` and `@bind:set` to an editable shows the value the edit settled on: a trimmed one, or the old one when the view model refuses the edit or trims it back to the old value.
- A keyed list drawn with `@key` adds, moves and removes rows, and a row that moves keeps its element and what was typed in it.
- A component its parent removes has unsubscribed when its `OnClosed` runs, and renders no more.
- A render that throws shows Blazor's error UI. The other components go on, and so does the one that threw once it can render.

With `?fault` or `?fault=defaults` the app raises a fault when the driver clicks one of two buttons: in a delivery turn, or inside the click itself. The driver checks that `OnFault` ran, or that its default wrote to the console; that the message that ends the process reached the console; and that no C# of the app runs afterwards, from a timer, a click or a JavaScript call. It also prints what is left of the page, which it does not check.

## What it does not check

- **Other browsers.** It runs in Chromium only, not in Firefox or Safari.
- **Full trimming.** The publish uses the Blazor SDK's default, `TrimMode=partial`, which trims the assemblies that opt in, as Oahu's do, and leaves the app's own whole. The trimmer reports six warnings in ASP.NET Core's assemblies in both modes, and the SDK hides them. Oahu's own assemblies are checked by the trim analyzers when they are built.
- **Ahead-of-time compilation**, which needs the `wasm-tools` workload.
- **A tab in the background**, where a browser delays timers.
