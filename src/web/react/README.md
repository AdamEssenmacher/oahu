# @oahu/react

React bindings for [Oahu](https://github.com/AdamEssenmacher/oahu): hooks over the stores of a generated TypeScript model, and a component that draws a screen C# mounted. The view models are C#, running as WebAssembly in the browser, and the screens are React components.

It is experimental and not published. [Show a C# counter in React](../../../docs/getting-started-react.md) walks through an app that uses it, and [the architecture](../../../docs/architecture.md#the-react-bindings) gives its rules. It needs React 18 or later, and [`@oahu/runtime`](../runtime) for its types.

## What it holds

| File | Holds |
| --- | --- |
| [`src/state.ts`](src/state.ts) | `useOahuState`, the value of a state, and `useOahuList`, the rows of a keyed list |
| [`src/editable.ts`](src/editable.ts) | `useOahuEditable`, an editable's settled value and the function that proposes another |
| [`src/text.ts`](src/text.ts) | `useOahuText`, the properties of a text control that keeps its caret or selection when the view model settles on another text than was typed, and `settledCaret`, the rule it places the caret by |
| [`src/events.ts`](src/events.ts) | `useOahuEvents`, which calls a handler with each occurrence |
| [`src/call.ts`](src/call.ts) | `useOahuCall`, for a method whose work the component waits for: `run`, `pending` and `cancel` |
| [`src/mount.tsx`](src/mount.tsx) | `OahuHostProvider`, `OahuMount`, `useOahuMount`, `useOahuRoot` and `useOahuHost` |

## A screen

```tsx
import { OahuMount, useOahuState } from "@oahu/react";
import { CounterViewModel } from "./generated/CounterViewModel.js";

export function App() {
  return <OahuMount provider={CounterViewModel}>{(model) => <Counter model={model} />}</OahuMount>;
}

function Counter({ model }: { readonly model: CounterViewModel }) {
  const count = useOahuState(model.count);
  return <button onClick={model.increment}>{count}</button>;
}
```

`OahuMount` needs an `OahuHostProvider` above it, with the host that `OahuWebHost.start` gave. A component that takes its model as a property needs neither, so a test or a preview gives it a model made over the runtime's `OahuPreviewPort`.

## Commands

The package takes `@oahu/runtime` from its folder in the checkout, as built. Build the runtime first, with `npm ci` and `npm run build` in `src/web/runtime`. Then, here:

| Command | Does |
| --- | --- |
| `npm ci` | Installs the pinned development tools and links the runtime |
| `npm run build` | Compiles the package into `dist` |
| `npm test` | Compiles the package with its tests into `build`, and runs them with Node's test runner in a jsdom document |
| `npm run lint` | ESLint with no warning allowed, with the rules of hooks |
| `npm run format:check` | Checks the files against Prettier's style |
| `npm run check` | All of the above, in the order the workflow runs them |

The tests draw components with React 19 in a [jsdom](https://github.com/jsdom/jsdom) document, under Node. They make a [model by hand](test/support/model.ts) over the preview port, as the emitter generates one. What a real browser does with a caret and with an input method is checked by the [FirstReact sample's](../../../samples/FirstReact) end-to-end test, for the caret, and not at all for an input method: the composition tests here raise the events a browser raises.
