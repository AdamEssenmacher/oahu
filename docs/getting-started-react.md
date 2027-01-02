# Show a C# counter in React

A web app whose view models are C# and whose screens are React. The .NET code runs as WebAssembly in the browser. Oahu generates a TypeScript model for each contract, and the page's components read it with hooks. There is no Blazor component and no server.

This is on the `react` branch and is experimental. The packages `AdamE.Oahu.Web`, `@oahu/runtime` and `@oahu/react` are not published yet, so this walkthrough uses the sample that builds against a checkout: [samples/FirstReact](../samples/FirstReact). Where an app of your own will differ once the packages are published, the text says so.

Use .NET 11, Node 20.19 or later and Google Chrome. The `wasm-tools` workload is not needed: without it the .NET SDK publishes the app without optimizing its WebAssembly, and says so.

## Run the sample

From the repository root:

```sh
(cd src/web/runtime && npm ci && npm run build)
(cd src/web/react && npm ci && npm run build)
cd samples/FirstReact/web
npm ci
npm run dotnet
npm run dev
```

`npm run dotnet` publishes the .NET app, which also generates the TypeScript models, and copies the published `_framework` folder into `public/`. `npm run dev` starts Vite. Open the address it prints. The page shows 41, which is written nowhere in the page: it is the C# view model's first value. Increment shows 42. Reset shows 41.

After a change to C#, run `npm run dotnet` again and reload the page. After a change to a component, Vite reloads it.

`npm run build` type-checks the page and writes the site to `dist/`, with `_framework` in it. Any static host serves it, as long as it serves `.wasm` files as `application/wasm`. `npm run test:e2e` loads `dist/` in headless Chrome and works the page, as [the sample's README](../samples/FirstReact/README.md) describes.

## The projects

The sample has two C# projects and one npm package.

- [Contracts](../samples/FirstReact/Contracts) holds the contract, in a library of its own. The project that generates native code declares no contract, which is [`OAHU055`](diagnostics.md#other-diagnostics-of-the-c-build).
- [App](../samples/FirstReact/App) is the .NET app, a `Microsoft.NET.Sdk.WebAssembly` project. It holds the view model and `Program.cs`.
- [web](../samples/FirstReact/web) is the page: Vite, React and TypeScript.

### The contract and the view model

[Contracts/Counter.cs](../samples/FirstReact/Contracts/Counter.cs) declares what the screen shows and can ask for:

```csharp
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    IOahuEditable<string> Label { get; }

    IOahuKeyedList<Mark> Marks { get; }

    void Increment();

    void Reset();

    void AddMark();

    void RemoveMark(string key);
}

public sealed record Mark(string Key, string Label, int Count) : IOahuKeyed;
```

[App/Counter.cs](../samples/FirstReact/App/Counter.cs) implements it with a `StateSource<int>`, an `EditableSource<string>` and a `KeyedListSource<Mark>`. It is plain C# with no reference to a browser, and [a test drives it](getting-started-testing.md) with `OahuTestLoop`.

### The .NET app

[App/FirstReact.csproj](../samples/FirstReact/App/FirstReact.csproj) references the contracts and the web host, and asks the build for TypeScript:

```xml
<ItemGroup>
    <OahuNativeLanguage Include="typescript" Folder="../web/src/generated" />
</ItemGroup>
```

Each build writes a module for each contract and each of its types into that folder, and `oahu/screens.ts`, which lists the models. The folder belongs to the build: do not edit it, and leave it out of source control.

`WasmFingerprintAssets` is `false`, so the published runtime is `_framework/dotnet.js` under that name.

The sample imports Oahu's build files from the checkout and builds the generator itself. In an app of your own those lines are not written: reference the packages `AdamE.Oahu.Web` and `AdamE.Oahu.Build` in the app and `AdamE.Oahu` in the contracts library.

[App/Program.cs](../samples/FirstReact/App/Program.cs) is the whole start of the .NET side:

```csharp
var counter = OahuScreens.Mount<ICounterViewModel>(new Counter());
OahuScreens.ShowRoot(counter);
```

`Mount` connects the view model to the page's generated model of its contract and returns an `OahuMount`. `ShowRoot` names that mount as the screen the page draws first. `Main` then returns, and the runtime stays for the page's calls. Disposing the mount closes the screen.

A build with `WasmEnableThreads` set to `true` is refused with [`OAHU268`](diagnostics.md#the-web-hosts-build-oahu268): the host runs on the browser's one thread.

### The page

[web/src/main.tsx](../samples/FirstReact/web/src/main.tsx) starts .NET, then the host, then `Main`, and then React:

```tsx
const { dotnet } = await import(/* @vite-ignore */ new URL("_framework/dotnet.js", document.baseURI).href);

const runtime = await dotnet.create();
const host = await OahuWebHost.start(runtime, screens);
await runtime.runMain();

createRoot(root).render(
  <StrictMode>
    <OahuHostProvider host={host}>
      <App />
    </OahuHostProvider>
  </StrictMode>,
);
```

The order matters. `OahuWebHost.start` registers the functions .NET calls, so it runs before `runMain`, whose `Main` mounts the first screen. `screens` is the constant of the generated `oahu/screens.ts`.

[web/src/App.tsx](../samples/FirstReact/web/src/App.tsx) draws the screen:

```tsx
export function App(): ReactElement {
  return (
    <OahuMount provider={CounterViewModel} fallback={<p>No screen is mounted.</p>}>
      {(model) => <Counter model={model} />}
    </OahuMount>
  );
}

function Counter({ model }: { readonly model: CounterViewModel }): ReactElement {
  const count = useOahuState(model.count);
  const marks = useOahuList(model.marks);
  return (
    <main>
      <p>{count}</p>
      <button onClick={model.increment}>Increment</button>
      <button onClick={model.reset}>Reset</button>
      <input type="text" {...useOahuText(model.label)} />
      <button onClick={model.addMark}>Add mark</button>
      <ul>
        {marks.map((mark) => (
          <MarkRow key={mark.key} mark={mark} remove={model.removeMark} />
        ))}
      </ul>
    </main>
  );
}
```

`OahuMount` with no `id` draws the root. `CounterViewModel` is the generated model's class, which is also what finds the model: the host opens a mount's model only when the hash it was generated from is the C# exporter's, so a page built from an older contract is refused with a message that says so.

A method of the model is a function of its own, so `onClick={model.increment}` passes it on without the model.

## The hooks

| Hook or component | For | Gives |
| --- | --- | --- |
| `useOahuState(model.count)` | A state | Its value. The component draws again when the view model publishes another. |
| `useOahuList(model.marks)` | A keyed list | Its rows, in order. A row a batch left alone is the same object, so a row's component wrapped in `memo` and keyed by the row's key draws again only when its own row changed. |
| `useOahuEditable(model.done)` | An editable with no caret: a checkbox, a select, a slider | `[value, set]`. The value is what the view model settled on, never what was proposed. |
| `useOahuText(model.label)` | A text editable | The properties of an `input` or a `textarea`. Spread them on it. |
| `useOahuEvents(model.notices, handler)` | Events | Nothing. It calls `handler` with each occurrence, once. |
| `useOahuCall((signal) => model.awaitSave(signal))` | A method that returns a `Task` | `run`, `pending` and `cancel`. |
| `<OahuMount provider id>` | A screen C# mounted | Its model, to the function that is its child. |
| `useOahuMount(provider, id)`, `useOahuRoot()` | The same, as hooks | The model or null, and the root's ID or null. |

They are built on React's `useSyncExternalStore`, and work under `StrictMode`, which the sample's page uses.

### Text

A view model accepts an edit, changes it or refuses it, and the screen shows what it settles on. A browser puts the caret at the end of a text control whose text is set, so a controlled `input` bound to the value loses the caret whenever the view model settles on another text than was typed. `useOahuText` keeps it:

- An edit the view model settles as typed leaves the control as it is.
- An edit it changes or refuses shows the settled text at once. A refused character leaves the caret where it was typed. Text added exactly at the caret goes in front of it.
- A change that comes from the view model while the control has the focus keeps the caret by the same rule, and a selection by the same rule for each of its ends.
- During a composition, with an input method, nothing is proposed and the control keeps its own text. The text is proposed when the composition ends.

The sample's view model takes the spaces from the start of a label and refuses one longer than twenty characters. Type two spaces and a word, then keep typing past twenty characters in the middle of the label.

The control must be one that has a caret: an `input` of type `text`, `search`, `url`, `tel` or `password`, or a `textarea`.

### Events and calls

An events stream keeps what arrives before its first listener. `useOahuEvents` starts to listen when the component is on the page, and hears the newest of those first. Under `StrictMode`, which starts every effect twice in development, they are still heard once.

A handler that throws while an occurrence is applied is a fault, which ends the app: the occurrence came from the view model, with none of the component's code on the stack. A handler that throws on an occurrence that was kept is the component's own failure, because its effect hears those as it starts: React gives it to the nearest error boundary, and the app goes on.

`useOahuCall` is for a contract method that returns a `Task`, by its generated `await…` function. `pending` is true while a call waits. `cancel`, and the component leaving the page, cancel the method's `CancellationToken`. The promise says nothing of the outcome: a state of the contract carries it.

### Child screens

A view model that shows a child screen mounts the child's view model and publishes the mount's `Id` in a `long` state, as [a stack of child screens](child-screens.md) shows for the other hosts. The page draws it with the ID:

```tsx
<OahuMount provider={DetailViewModel} id={useOahuState(model.detail)}>
  {(detail) => <Detail model={detail} />}
</OahuMount>
```

An ID of zero names no mount, and `fallback` is drawn. The model is resolved once for an ID and kept, so a screen whose mount C# has closed stays as it was until its parent stops drawing it.

### When the app ends

A fault, a broken rule of the seam, ends the .NET runtime and leaves the page. The host that `OahuWebHost.start` gave says so: its `ended` is a value that turns true, which `useOahuState(host.ended)` reads in a component. The models close as the app ends, so a screen shows what it last received, its calls do nothing, and a call that waited returns. The root is null from then on, so an `OahuMount` with no `id` draws its `fallback`. Use `ended` to say that the app has stopped and to offer a reload.

## Test a component without .NET

A component takes its model as a property, so a test gives it one over the runtime's `OahuPreviewPort`, which plays the C# side in memory. The [hooks' own tests](../src/web/react/test) do this under Node with jsdom, and show the pattern: seed the port, make the model, draw the component, and check what it shows after `port.setState` or a click. The emitter does not generate a preview for each contract yet, so a test names streams and members by their numbers, which the comment at the top of each generated model lists.

## What is not there yet

- The packages are not published. The sample links `@oahu/runtime` and `@oahu/react` from the checkout by folder, which is why its `vite.config.ts` sets `resolve.dedupe` for React: a linked `@oahu/react` has the React of its own tests beside it. Published packages need no such line.
- The host shows mounts only. There is no container that owns a DOM element, as the iOS and Android hosts have for a view.
- Generated previews and a preview catalog are [milestone 56](roadmap.md#web-with-react)'s remaining part.
- The reference planner has no React screens yet.
- The page is checked in Google Chrome. Firefox and Safari are not checked.
