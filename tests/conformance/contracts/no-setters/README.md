# Contract record setter cases

These compilable C# inputs specify the expected analyzer results for **No setters** in the [contract value rules](../../../../docs/contracts.md#rules-for-values). Each row has its own `[OahuContract]` interface in [Contracts.cs](Contracts.cs), so an error in one contract cannot mask another. Open each marked interface as a root and follow its stream values, method parameters, record fields, list items and union cases.

| Contract root | Value or member to check | Expected in source | Expected with referenced values |
| --- | --- | --- | --- |
| `IValid` | `Snapshot`, `Reading`, `Stroke.Line` | Accept | Accept |
| `IPositionalSetter` | `History` → list item `Envelope` → `Knob.Name` | Refuse the positional property's `set` | Refuse |
| `IBaseSetter` | `Signal.Level`, inherited by `Signal.Pulse` | Refuse the union base's `set` | Refuse |
| `ICaseIndexer` | `Command.Set` indexer | Refuse the case indexer's `set` | Refuse |
| `IComputedInit` | `Caption.Upper` | Refuse the computed property's `init` | Refuse |
| `IExplicitPositionalInit` | `Label.Text` | Refuse the explicit redeclaration under **Records** | Accept the indistinguishable positional shape |
| `IMutableStruct` | `MutableReading` | Refuse the mutable record struct | Refuse |
| `IPrivateSetter` | `PrivateSetter.Computed` | Refuse the private `set` | Refuse (this value stays in source) |
| `IReferencedPrivateSetter` | `ReferencedPrivateSetter.Computed` | Refuse the private `set` | Accept the visible get-only property |

The accepted contract exercises the compiler-generated positional `init` on a class and a readonly record struct, a computed getter, a get-only indexer, a static setter and an abstract getter with a computed override. The mutable record `Unused` is in the same input files and is outside every contract. It should produce no contract diagnostic. In the referenced-values build, a public positional auto-property redeclared with `init` has the same observable accessor shape as a compiler-generated positional property. The source build retains the declaration that distinguishes them.

Both private setters violate the contract rule. The analyzer can see both declarations in the source build. In the referenced-values build it still sees `PrivateSetter` in [Contracts.cs](Contracts.cs). The .NET 11 reference assembly for [Values.cs](Values.cs) exposes only the getter of `ReferencedPrivateSetter.Computed`, so the analyzer has no setter to diagnose there.

## Compile the inputs

From the repository root, build both forms with the .NET SDK selected by `global.json`.

```sh
dotnet build tests/conformance/contracts/no-setters/NoSetters.csproj -c Release --artifacts-path artifacts/no-setters/source
dotnet build tests/conformance/contracts/no-setters/NoSetters.csproj -c Release -p:ReferenceValues=true --artifacts-path artifacts/no-setters/metadata
```

Both builds should compile as C#. The second supplies [Values.cs](Values.cs) through a project reference so the contract compilation reads its symbols from assembly metadata. When the [milestone 6 analyzer](../../../../docs/roadmap.md#the-core) consumes the contract model, run it on both compilations and assert the per-root results above. A successful C# build by itself establishes only that the fixtures are valid inputs.
