# @oahu/runtime

The JavaScript side of [Oahu](https://github.com/AdamEssenmacher/oahu) for a web app: the .NET app runs as WebAssembly in the browser, the view models are C#, and the screens are JavaScript. This package is what a generated TypeScript model builds on. It has no dependency and uses no API of a browser or of Node: `OahuWebHost` takes the .NET runtime as an object.

It is experimental and not published. The TypeScript emitter, the [web host](../../../docs/architecture.md#the-web-host), whose page side is this package's `OahuWebHost`, and the [React bindings](../react) build on it, as [the roadmap](../../../docs/roadmap.md#web-with-react) lists. [The architecture](../../../docs/architecture.md#the-typescript-runtime) describes its rules.

## What it holds

| File | Holds |
| --- | --- |
| [`src/reader.ts`](src/reader.ts), [`src/writer.ts`](src/writer.ts) | `OahuReader` and `OahuWriter`, for every value kind of [the wire format](../../../docs/wire-format.md), with the bounds and depth checks |
| [`src/utf8.ts`](src/utf8.ts) | Strict UTF-8, and the check of a row's key |
| [`src/errors.ts`](src/errors.ts) | `OahuFormatError`, `OahuWriteError`, `OahuBatchError` and `OahuCodecError`, with their reason codes |
| [`src/port.ts`](src/port.ts) | `OahuPort` and `OahuSink`, the fixed interface a host implements and calls |
| [`src/connection.ts`](src/connection.ts) | `OahuConnection`, a screen's one sink: delivery order, faults, member calls and awaited calls |
| [`src/state.ts`](src/state.ts) | `OahuState` and `OahuEditable`, with `subscribeState` and `subscribeEditable` |
| [`src/events.ts`](src/events.ts) | `OahuEvents`, with `subscribeEvents` |
| [`src/keyedList.ts`](src/keyedList.ts), [`src/listOp.ts`](src/listOp.ts) | `OahuKeyedList`, with `subscribeKeyedList`; the five list operations and how a batch is applied |
| [`src/codec.ts`](src/codec.ts) | `OahuCodec` and `OahuEnumCodec`, the shape of a generated type's codec |
| [`src/screen.ts`](src/screen.ts) | `OahuScreenProvider` and `OahuScreen`, the shape of a generated model's class and of what opening one gives |
| [`src/previewPort.ts`](src/previewPort.ts) | `OahuPreviewPort`, a port with no .NET behind it, for tests and previews |
| [`src/host.ts`](src/host.ts) | `OahuWebHost`, the page's side of [the web host](../../../docs/architecture.md#the-web-host): it joins the .NET runtime to the page's generated models, issues each mount's ID, resolves a mount's model, and says when .NET has ended |
| [`src/time.ts`](src/time.ts) | A day and an instant to and from a calendar date and a `Date` |
| [`src/index.ts`](src/index.ts) | What the package exports |

A member marked `@internal` is left out of the published declarations: the runtime's own modules and its tests use it, and generated code does not.

## A model by hand

A model is an `OahuConnection` and a store for each stream, as this one written by hand is. The [TypeScript emitter](../../../docs/architecture.md#the-generated-typescript) generates one for each contract, with a codec for each of its types: its class is also the contract's screen provider, and a host opens it with `Model.open(port)`, which gives the model and what closes it. The [emitter's conformance package](../../../tests/web/emitter-conformance) holds generated models to read, such as [the sessions contract's](../../../tests/web/emitter-conformance/generated/sessions/SessionViewModel.ts).

```ts
import {
  OahuConnection,
  subscribeEvents,
  subscribeState,
  type OahuEvents,
  type OahuPort,
  type OahuState,
} from "@oahu/runtime";

export class CounterModel {
  private readonly connection: OahuConnection;
  readonly count: OahuState<number>;
  readonly announcements: OahuEvents<string>;

  constructor(port: OahuPort) {
    this.connection = new OahuConnection(port);
    // Streams are subscribed in the order of their numbers.
    this.count = subscribeState(this.connection, 0, (reader) => reader.readInt());
    this.announcements = subscribeEvents(this.connection, 1, (reader) => reader.readString());
  }

  increment(by: number): void {
    this.connection.call(0, (writer) => {
      writer.writeInt(by);
    });
  }

  close(): void {
    this.connection.close();
  }
}
```

`count.value` is the current value and `count.subscribe(listener)` tells of each change, which is what React's `useSyncExternalStore(count.subscribe, () => count.value)` takes. With `OahuPreviewPort`, the model runs in a test with no .NET:

```ts
const port = new OahuPreviewPort();
port.setState(0, (writer) => writer.writeInt(1));
port.onMethod(0, (reader) => {
  const by = reader.readInt();
  return () => {
    port.setState(0, (writer) => writer.writeInt(1 + by));
    port.publish(1, (writer) => writer.writeString(`Added ${by}.`));
  };
});
const model = new CounterModel(port);
model.increment(2);
// model.count.value is 3, port.calls holds the one call, and the first listener of
// model.announcements receives "Added 2." when it starts to listen.
```

## Build and test

Node 20 or later.

```sh
npm ci
npm run check
```

`npm run check` runs these in order, and each can be run alone:

| Command | Does |
| --- | --- |
| `npm run format:check` | Checks that the TypeScript, JavaScript and JSON files are in Prettier's style. `npm run format` rewrites them |
| `npm run lint` | ESLint with the strict type-checked rules of `typescript-eslint`, over the sources, the tests and the scripts, with no warning allowed |
| `npm run build` | Compiles `src` to `dist` with the strict settings of [`tsconfig.json`](tsconfig.json), using only the ES2022 library, so a use of a browser's or Node's API does not compile |
| `npm run check:package` | Compiles [`package-check/consumer.ts`](package-check/consumer.ts) against the built package by its name, and loads the package in Node: the published declarations stand on their own and do not show what is internal |
| `npm test` | Compiles the sources and the tests to `build/test` and runs every `*.test.js` there with Node's test runner |

`npm run typecheck` type-checks the sources and the tests without writing anything.

## Tests

The tests are in [`test`](test), need no browser, and read the shared conformance files in place from the checkout:

- [`test/vectors`](test/vectors) runs every vector of [`tests/conformance/wire-format/vectors.json`](../../../tests/conformance/wire-format/README.md), one test for each, with a codec that follows the file's type declarations as a generated codec follows a contract's.
- [`test/sessions`](test/sessions) plays every `.json` file of [`tests/conformance/sessions`](../../../tests/conformance/sessions/README.md) through a [hand-written model](test/sessions/sessionViewModel.ts) of that folder's contract, which keeps the runtime's tests free of the emitter, on a port that stands in for the exporter, and checks that the player fails a session that was changed.
- The others test one module each: the reader, the writer, UTF-8 against Node's own, the connection, awaited calls and their cancellation, the stores, the keyed list against a plain reading of each operation, the preview port and the time helpers.

A JavaScript engine may replace a NaN with another NaN. Node's keeps a NaN's sign and payload, which the vectors check. On an engine that does not, the vector harness skips the vectors whose double is a NaN and reports them as skipped.
