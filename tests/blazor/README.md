# Blazor host browser check

[AdamE.Oahu.Blazor.Tests](AdamE.Oahu.Blazor.Tests) tests the Blazor host on desktop .NET, with its queued work run by hand. This check runs the host in a browser. From the repository root:

```sh
bash tests/blazor/run-conformance.sh
```

The script publishes the [conformance app](AdamE.Oahu.Blazor.Conformance), a standalone Blazor WebAssembly app, in Release to `artifacts/blazor-conformance`. Its [driver](AdamE.Oahu.Blazor.Conformance.Tests), an xUnit project, then serves the published files on a loopback port and loads them in headless Google Chrome through Playwright for .NET. You need the .NET 11 SDK and Google Chrome. Nothing else is installed: no .NET workload, no Node.js and no browser download. To use another Chromium, set `OAHU_CHROME` to its executable.

CI runs the script in the `Run the Blazor conformance app in headless Chrome` job. The two projects are not in `Oahu.slnx`, so `dotnet test Oahu.slnx` needs no browser.

## What it checks

The app uses only the public API of the core and the host. Its page runs the [probes](AdamE.Oahu.Blazor.Conformance/Probes.cs) and writes a line for each, which the driver prints:

- `OahuScreens.Initialize` succeeds, does nothing the second time, throws when a later call passes options, and installs no `SynchronizationContext`.
- An observer does not hear a change inside the call that made it, or, when JavaScript calls the C# that makes the change, in the microtasks after that call. It then hears it in a later browser task.
- Several changes before the turn are one delivery, and two sources deliver in the order they first changed.
- A change made in a delivery turn is delivered after its observer returns. Posted work runs in the order it was posted, and work posted during a drain waits for the next drain.
- A change made after `Task.Yield`, `Task.Delay`, an `HttpClient` fetch, or work on the thread pool awaited without a context is delivered and raises no fault.
- The default `OnFailure` writes a failing method to the console as a plain log, not as an error, and the app goes on. `#blazor-error-ui`, Blazor's error banner, stays hidden, so that it means a fault only.

The page also writes each probe's name to the console before it runs it, so a probe that ends the app, or never gives the browser's one thread back, is named. The driver fails if a probe fails, if the app ends or stops answering within two minutes, or if the probe page has any page error or console error.

With `?fault` or `?fault=defaults` the app raises a fault when the driver clicks one of two buttons: in a delivery turn, or inside the click itself. `?fault` sets `OnFault` and `?fault=defaults` does not. In each of the four cases the driver checks that:

- the host's line for the fault reached the console as an error, and `OnFault`, where it is set, ran after it;
- Blazor shows `#blazor-error-ui`, which it does when something is written to standard error. The page stays after the .NET runtime ends, so the host relies on this to show the user that the app has ended;
- the message that ends the process reached the console, and says that the host ended it. If the host throws while it handles the fault, the loop ends the process instead, and the check fails;
- no C# of the app runs afterwards, from a timer, a click or a JavaScript call.

The driver also prints what is left of the page, such as its DOM, which it does not check.

## What it does not check

- **Other browsers.** It runs in Chromium only, not in Firefox or Safari.
- **Full trimming.** The publish uses the Blazor SDK's default, `TrimMode=partial`, which trims the assemblies that opt in, as Oahu's do, and leaves the app's own whole. The trimmer reports six warnings in ASP.NET Core's assemblies in both modes, and the SDK hides them. Oahu's own assemblies are checked by the trim analyzers when they are built.
- **Ahead-of-time compilation**, which needs the `wasm-tools` workload.
- **A tab in the background**, where a browser delays timers.
