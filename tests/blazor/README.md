# Blazor host browser check

[AdamE.Oahu.Blazor.Tests](AdamE.Oahu.Blazor.Tests) tests the Blazor host on desktop .NET, with its queued work run by hand and its components and mounts in a minimal renderer. This check runs the host in a browser. From the repository root:

```sh
bash tests/blazor/run-conformance.sh
```

The script publishes the [conformance app](AdamE.Oahu.Blazor.Conformance), a standalone Blazor WebAssembly app, in Release to `artifacts/blazor-conformance`. Its [driver](AdamE.Oahu.Blazor.Conformance.Tests), an xUnit project, then serves the published files on a loopback port and loads them in headless Google Chrome through Playwright for .NET. You need the .NET 11 SDK and Google Chrome. Nothing else is installed: no .NET workload, no Node.js and no browser download. To use another Chromium, set `OAHU_CHROME` to its executable.

CI runs the script in the `Run the Blazor conformance app in headless Chrome` job. The two projects are not in `Oahu.slnx`, so `dotnet test Oahu.slnx` needs no browser.

## What it checks

The app uses only the public API of the core and the host. Its first page runs the [probes](AdamE.Oahu.Blazor.Conformance/Probes.cs) and writes a line for each, which the driver prints:

- `OahuScreens.Initialize` succeeds, does nothing the second time, throws when a later call passes options, and installs no `SynchronizationContext`.
- An observer does not hear a change inside the call that made it, or, when JavaScript calls the C# that makes the change, in the microtasks after that call. It then hears it in a later browser task.
- Several changes before the turn are one delivery, and two sources deliver in the order they first changed.
- A change made in a delivery turn is delivered after its observer returns. Posted work runs in the order it was posted, and work posted during a drain waits for the next drain.
- A change made after `Task.Yield`, `Task.Delay`, an `HttpClient` fetch, or work on the thread pool awaited without a context is delivered and raises no fault.
- `OahuScreens.OpenScreens` is empty before `Initialize`, lists a mount while it is open, and no longer lists it after its close.
- The default `OnFailure` writes a failing method to the console as a plain log, not as an error, and the app goes on. `#blazor-error-ui`, Blazor's error banner, stays hidden: the host leaves it for a fault, and Blazor shows it for an exception that nothing handled.

The page also writes each probe's name to the console before it runs it, so a probe that ends the app, or never gives the browser's one thread back, is named. The driver fails if a probe fails, if the app ends or stops answering within two minutes, or if the probe page has any page error or console error.

With `?components=` and the name of a probe the app shows [Razor components](AdamE.Oahu.Blazor.Conformance/Components) that derive from `OahuComponent`, and the driver [clicks and types in them](AdamE.Oahu.Blazor.Conformance.Tests/ComponentTests.cs). Each probe loads the page anew:

- Two states changed together give one render, which shows both.
- A state that was shown and then changed back undelivered is corrected by one more render, and the renders stop there although a child sets one of two states in turn at each.
- A change made by a timer renders, with no event handler involved.
- An input bound with `@bind:get` and `@bind:set` to an editable shows the value the edit settled on: a trimmed one, or the old one when the view model refuses the edit or trims it back to the old value.
- A keyed list drawn with `@key` adds, moves and removes rows, and a row that moves keeps its element and what was typed in it.
- An event a timer publishes runs the component's callback, and the component shows what it set.
- A callback that awaits shows what it set before the `await` and at its end, with nothing else to render the component.
- A state's callback runs for a later change, and not for the value the state has as the page loads.
- A component its parent removes has unsubscribed when its `OnClosed` runs, and renders no more.
- A method given `Closed` is cancelled when its component is removed. The event handler that awaits it ends with the cancelled call's exception, which Blazor does not report.
- A component that loads its view model in `OnInitializedAsync` observes it after the load. If the component was removed while it loaded, `Observe` then returns without subscribing to the state, and nothing is reported as an error.
- A render that throws shows `#blazor-error-ui` and raises no fault. The .NET runtime stays alive, the other components go on, and so does the one that threw once it can render. The same holds for a callback that throws, at once or after an `await`, and it runs again for the next event. In each case the exception is the one error in the console.
- A [stack](AdamE.Oahu.Blazor.Conformance/Components/Stack.razor) with the view model of [A stack of child screens](../../docs/child-screens.md): a click mounts a book, whose component shows its title and a change to it, and another click closes it. The component leaves, and what the mount owned is disposed after the component has unsubscribed. The mounts' exporters are generated and found in the trimmed app. The page's own Razor blocks are [compiled](AdamE.Oahu.Blazor.Conformance/ChildScreens) with the app, and not shown.

Only the three probes that throw may write a console error or show the banner. The page writes the probe's name to the console as it starts, and the driver writes its pass there once the checks have passed, so a probe that hangs is named here too.

With `?fault` or `?fault=defaults` the app raises a fault when the driver clicks one of two buttons: in a delivery turn, or inside the click itself. `?fault` sets `OnFault` and `?fault=defaults` does not. In each of the four cases the driver checks that:

- the host's line for the fault reached the console as an error, and `OnFault`, where it is set, ran after it;
- Blazor shows `#blazor-error-ui`, which it does when something is written to standard error. The page stays after the .NET runtime ends, so the host relies on this to show the user that the app has ended;
- the message that ends the process reached the console, and says that the host ended it. If the host throws while it handles the fault, the loop ends the process instead, and the check fails;
- no C# of the app runs afterwards, from a timer, a click or a JavaScript call.

The driver also prints what is left of the page, such as its DOM, which it does not check.

## The package

A second script checks the package `AdamE.Oahu.Blazor`, and an app that takes Oahu from the packed packages alone:

```sh
bash tests/blazor/package/check-guide-app.sh
```

It packs `AdamE.Oahu` and `AdamE.Oahu.Blazor`, or takes them from the folder given as its argument, and needs Python 3 and Google Chrome. [check_package.py](package/check_package.py) first checks the package's files and dependencies. CI's `Format and pack` job runs that check on the packages it packs too.

The app is the one of [Show a C# counter in Blazor](../../docs/getting-started-blazor.md). [guide_app.py](package/guide_app.py) makes it as a reader does: it runs the guide's commands that create the project, copies the files the guide links to, and writes each block of code to the file the guide names. So every block of code in the guide is compiled. The script then checks that:

- a build with `WasmEnableThreads` set to `true` stops with `OAHU267` before the compiler, and a Razor class library that references the package builds with it;
- the app builds with warnings as errors, and the packed generator has written the exporters of its contracts;
- the published, trimmed app works in Chrome. The driver's [explicit tests](AdamE.Oahu.Blazor.Conformance.Tests/GuideAppTests.cs) count, edit, add rows, wait for the message to go, and leave a page while it loads.

No release script lists the package, so a release candidate does not hold it.

## What it does not check

- **Other browsers.** It runs in Chromium only, not in Firefox or Safari.
- **Full trimming.** The publish uses the Blazor SDK's default, `TrimMode=partial`, which trims the assemblies that opt in, as Oahu's do, and leaves the app's own whole. The trimmer reports six warnings in ASP.NET Core's assemblies in both modes, and the SDK hides them. Oahu's own assemblies are checked by the trim analyzers when they are built.
- **Ahead-of-time compilation**, which needs the `wasm-tools` workload.
- **A tab in the background**, where a browser delays timers. The .NET thread pool runs on them there, so every delivery and every render the host queues is delayed too.
