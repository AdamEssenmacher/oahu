# Web host conformance

A WebAssembly app and its page, which a script publishes and loads in headless Google Chrome to check what the [web host](../../../docs/architecture.md#the-web-host) does in a real browser: the C# half, [`AdamE.Oahu.Web`](../../../src/web/AdamE.Oahu.Web), the page's half, `OahuWebHost` of [`@oahu/runtime`](../../../src/web/runtime), and the .NET runtime's JavaScript interop between them. It is private, and is never published. The projects are not in `Oahu.slnx`.

The host's rules that need no browser are tested on desktop .NET, in [`tests/web/AdamE.Oahu.Web.Tests`](../AdamE.Oahu.Web.Tests), with a stand-in for the page, and under Node, in the runtime's [`test/host.test.ts`](../../../src/web/runtime/test/host.test.ts), with a stand-in for .NET.

## Layout

| Path | Holds |
| --- | --- |
| [`Contracts`](Contracts) | The contracts, in a library of their own: the [recorded sessions'](../../conformance/sessions/README.md) contract, linked from its folder, and the probes' |
| [`App`](App) | The .NET app. [`Probes.cs`](App/Probes.cs) holds the probes written in C#, [`Sessions.cs`](App/Sessions.cs) the view model and the script of each recorded session, and [`Conformance.cs`](App/Conformance.cs) the functions the page calls |
| [`page/src`](page/src) | The page. [`main.ts`](page/src/main.ts) starts .NET and the host as an app's page does, [`trace.ts`](page/src/trace.ts) records every crossing between .NET and the page, [`session.ts`](page/src/session.ts) plays a recorded session, and [`probes.ts`](page/src/probes.ts) holds the probes written against the generated model |
| `page/generated` | The page's models, which the app's build writes. It is not checked in |
| [`test`](test) | The driver: a static server, the browser, and [the tests](test/conformance.test.ts) |
| [`scripts/assemble.mjs`](scripts/assemble.mjs) | Puts the site together in `build/site`: the published app, the built runtime, the compiled page and the session files |

The page uses no bundler: it is the TypeScript compiler's output, and an import map names the runtime.

## What it checks

- **The loop, in C#.** `Initialize` and its rules, that a change made in C# is heard in a later browser task and not in the task or the microtasks of the change, the order of deliveries, changes after an `await`, a mount's lifetime and teardown order, and the refusal of a contract the page has no model of and of a model generated from another version of the contract.
- **Screens, from the page.** The root, a call that delivers its change before it returns, an awaited call and its cancellation through an `AbortSignal`, a child mount resolved by the ID a `long` state carries, and a close made in C#.
- **The recorded sessions.** Each session is played through the generated model of its contract. The page records every crossing of the interop, in both directions, and compares each with the file: direction, action, stream or member, bytes, and the crossing it happened inside.
- **Faults.** A batch the runtime refuses, and an exception in a delivery turn, with `OnFault` and with the defaults: the host writes the fault, ends .NET, and the page stays and says so. Then the end as the page sees it, for a fault raised in a delivery turn, in C# inside a call from the page, and by the page: the host's `ended` turns true and its root empties inside the call that ends .NET, a call that waited returns, and later calls of the model return without a call that .NET refuses.

## Run it

```sh
bash tests/web/host-conformance/run-conformance.sh
```

The script needs .NET 11, Node 20 or later and Google Chrome. `OAHU_CHROME` names another Chromium executable to use in place of the installed Chrome. The driver is [playwright-core](https://www.npmjs.com/package/playwright-core), which downloads no browser. The `wasm-tools` workload is not needed.
