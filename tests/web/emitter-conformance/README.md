# TypeScript emitter conformance

This package holds the [TypeScript emitter](../../../src/build/AdamE.Oahu.Build/Emitters/TypeScript)'s output to the [runtime](../../../src/web/runtime) it is written for. It is private, and is never published.

## Layout

| Path | Holds |
| --- | --- |
| [`generated/values`](generated/values) | The emitter's output for a contract that uses every record, union and enum of the [wire vectors](../../conformance/wire-format/README.md) |
| [`generated/sessions`](generated/sessions) | Its output for the contract of the [recorded sessions](../../conformance/sessions/README.md) |
| [`generated/names`](generated/names) | Its output for types and a model whose names hide what generated code refers to: globals, the runtime's own names, reserved words, the members every object has, and file stems Windows reserves |
| [`generated/models`](generated/models) | Its output for three models named as what a model's file refers to |
| [`test/values.test.ts`](test/values.test.ts) | Runs each vector whose type is generated through the generated codecs, and each row of the file's batches |
| [`test/sessions.test.ts`](test/sessions.test.ts) | Plays each recorded session through the generated model, as the sessions' README says a player checks one |
| [`test/names.test.ts`](test/names.test.ts) | Runs the types and models of hostile names on a test port |
| [`test/support`](test/support) | The runtime's own test helpers, kept the same here: the conformance files, a test port, and a codec that follows a file's type declarations |

The `generated` folders are written by the build tool, which owns them: do not edit them. The build tool's test `TypeScriptConformanceSourcesTests` fails when one is not what the emitter writes, and [CONTRIBUTING](../../../CONTRIBUTING.md#typescript-runtime) gives the command that writes them again.

## Commands

The package takes `@oahu/runtime` from its folder in the checkout, as built. Build the runtime first, with `npm ci` and `npm run build` in `src/web/runtime`. Then, here:

| Command | Does |
| --- | --- |
| `npm ci` | Installs the pinned development tools and links the runtime |
| `npm run check:generated` | Compiles the `generated` folders alone, under `strict`, `isolatedDeclarations` and `erasableSyntaxOnly`, and writes nothing |
| `npm test` | Compiles the generated folders with the tests into `build`, and runs the tests with Node's test runner |
| `npm run format:check` | Checks the hand-written files against Prettier's style; the generated folders are left out |
| `npm run check` | The three above, in the order the workflow runs them |

## What is not checked here

- A batch's bytes. The runtime's stores read a batch, with calls its published declarations leave out, so the batch vectors are the runtime's own tests'. The rows of those batches go through the generated codecs here.
- A generated preview, which the emitter does not write yet.
- The generated code in a browser, or built by a bundler.
