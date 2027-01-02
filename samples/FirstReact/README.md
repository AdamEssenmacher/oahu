# FirstReact

A counter, a label and a list of marks. The view model is C#, running as WebAssembly in the browser. The screen is a React component. [Show a C# counter in React](../../docs/getting-started-react.md) walks through it.

It is on the `react` branch and is experimental. It builds against this checkout, because the packages it uses are not published yet.

| Path | Holds |
| --- | --- |
| [`Contracts`](Contracts) | The contract, [`ICounterViewModel`](Contracts/Counter.cs), in a library of its own |
| [`App`](App) | The .NET app: the [view model](App/Counter.cs) and [`Program.cs`](App/Program.cs), which mounts it |
| [`web`](web) | The page: Vite, React and TypeScript. [`src/main.tsx`](web/src/main.tsx) starts .NET and the host, and [`src/App.tsx`](web/src/App.tsx) draws the screen |

## Run it

Use .NET 11 and Node 20.19 or later. From the repository root:

```sh
(cd src/web/runtime && npm ci && npm run build)
(cd src/web/react && npm ci && npm run build)
cd samples/FirstReact/web
npm ci
npm run dotnet
npm run dev
```

| Command, in `web` | Does |
| --- | --- |
| `npm run dotnet` | Publishes the .NET app, which generates `src/generated`, and copies its `_framework` folder into `public/` |
| `npm run dev` | Serves the page with Vite |
| `npm run build` | Type-checks the page and writes the site to `dist/` |
| `npm run test:e2e` | Loads `dist/` in headless Google Chrome and works the page |

## The end-to-end check

[`web/e2e/roundtrip.test.mjs`](web/e2e/roundtrip.test.mjs) serves the built site and drives Chrome with [playwright-core](https://www.npmjs.com/package/playwright-core), which downloads no browser. It checks that:

- the page shows 41, the view model's first value, which the page's own code does not contain, and that Increment and Reset go through C# and back;
- a typed label is what the view model settles on, with the caret where the user typed: the spaces at its start are taken, and a key that would make it longer than twenty characters is refused;
- marks are added and removed by the view model, and a row that stays keeps its element;
- the page wrote no error and no warning to the console.

[`run-check.sh`](run-check.sh) does every step, from the packages' builds to this check, and also checks that a build with WebAssembly threads is refused.
