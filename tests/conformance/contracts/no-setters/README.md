# Contract record setter cases

These compilable C# inputs specify the expected analyzer results for **No setters** in the [contract value rules](../../../../docs/contracts.md#rules-for-values). Each row has its own `[OahuContract]` interface in [Contracts.cs](Contracts.cs), so an error in one contract cannot mask another. Open each marked interface as a root and follow its stream values, method parameters, record fields, list items and union cases.

| Contract root | Value or member to check | Expected in source | Expected with referenced values |
| --- | --- | --- | --- |
| `IValid` | `Snapshot`, `Reading`, `KeyedRow`, `ObsoletePropertyLabel`, `Stroke.Line` | Accept | Accept |
| `IPositionalSetter` | `History` → list item `Envelope` → `Knob.Name` | Refuse the positional property's `set` | Refuse |
| `IBaseSetter` | `Signal.Level`, inherited by `Signal.Pulse` | Refuse the union base's `set` | Refuse |
| `ICaseIndexer` | `Command.Set` indexer | Refuse the case indexer's `set` | Refuse |
| `IComputedInit` | `Caption.Upper` | Refuse the computed property's `init` | Refuse |
| `IExplicitPositionalInit` | `Label.Text` | Refuse the explicit redeclaration under **Records** | Accept the indistinguishable positional shape |
| `IVirtualPositionalInit` | `Section.Key` | Refuse the declared `init` | Refuse the virtual property |
| `IRequiredPositionalInit` | `RequiredLabel.Text` | Refuse the declared `init` | Refuse the required property |
| `IObsoletePositionalInit` | `ObsoleteInitLabel.Text` | Refuse the declared `init` | Refuse the individually obsolete accessor |
| `IHiddenPositionalInit` | `Row.Card.Key`, hiding `Row.Key` | Refuse the declared `init` | Refuse the extra property on the case |
| `IReferencedInternalSetter` | `InternalSetter.Name`, writable through `Rename` | Refuse the internal `set` | Refuse the redeclaration under **Records**: a consumer without friend access sees a property with no `init`, which the compiler's always has |
| `IMutableStruct` | `MutableReading` | Refuse the mutable record struct | Refuse |
| `IPrivateSetterInSource` | `PrivateSetter.Computed` | Refuse the private `set` | Refuse (this value stays in source) |
| `IPrivateSetterInValues` | `ReferencedPrivateSetter.Computed` | Refuse the private `set` | Accept the visible get-only property |

The accepted contract exercises the compiler-generated positional `init` on a class, a readonly record struct and an implementation of `IHasKey.Key`, a computed getter, a get-only indexer, a static setter, an inherited positional property, and an abstract getter with a computed override. The mutable record `Unused` is in the same input files and is outside every contract. It should produce no contract diagnostic. In the referenced-values build, the plain public positional auto-property redeclared on `Label` has the same observable accessor shape as a compiler-generated positional property. The source build retains the declaration that distinguishes them.

Both private setters violate the contract rule. The analyzer can see both declarations in the source build. In the referenced-values build it still sees `PrivateSetter` in [Contracts.cs](Contracts.cs). The .NET 11 reference assembly for [Values.cs](Values.cs) exposes only the getter of `ReferencedPrivateSetter.Computed`, so the analyzer has no setter to diagnose there. The analyzer tests also run each consumer against the implementation assembly. A consumer without friend access sees only the public getter of `InternalSetter.Name` in either assembly. That is enough to refuse it, because `Name` is a positional parameter: the property the compiler generates for one always has a public `init` accessor.

## Older compilers

The analyzer tests compile consuming contracts against reference assemblies emitted by Roslyn 3.11.0 ([class inputs](legacy/CSharp9.cs)) and 4.0.1 ([struct inputs](legacy/CSharp10.cs)). The checked-in DLLs contain metadata only. They preserve the original compiler's unmarked members, including `Deconstruct` and the equality operators. A compiled assembly shows a record's fields by the `Deconstruct` the compiler marks as its own, and a record struct by its marked equality operator, and compilers before Roslyn 4.2 mark neither. So every contract that uses one of these inputs is refused: a record class, with a message to recompile its assembly, and a struct as not a value. Each input was once a way to guess the fields without the marks. The struct inputs include `LegacyMarker`, a record struct with no fields, and `Opaque`, an ordinary struct with every member a record struct has and a private field.

To regenerate the DLLs with the repository's .NET SDK, first build the analyzer tests in Release, then run these commands from the repository root.

```sh
fixtures=tests/conformance/contracts/no-setters/legacy
runtime=tests/analyzers/AdamE.Oahu.Analyzers.Tests/bin/Release/net11.0/refs/System.Runtime.dll
dotnet run --file "$fixtures/Generate.cs" -p:RoslynVersion=3.11.0 -p:ManagePackageVersionsCentrally=false -- "$fixtures/CSharp9.cs" "$runtime"
dotnet run --file "$fixtures/Generate.cs" -p:RoslynVersion=4.0.1 -p:ManagePackageVersionsCentrally=false -- "$fixtures/CSharp10.cs" "$runtime"
```

## Compile the inputs

From the repository root, build both forms with the .NET SDK selected by `global.json`.

```sh
dotnet build tests/conformance/contracts/no-setters/NoSetters.csproj -c Release --artifacts-path artifacts/no-setters/source
dotnet build tests/conformance/contracts/no-setters/NoSetters.csproj -c Release -p:ReferenceValues=true --artifacts-path artifacts/no-setters/metadata
```

Both builds should compile as C#. The second supplies [Values.cs](Values.cs) through a project reference so the contract compilation reads its symbols from assembly metadata. The [analyzer tests](../../../analyzers/AdamE.Oahu.Analyzers.Tests) run the analyzer for each root in both modes and assert the results above. With the values in source, a diagnostic is on the member that breaks the rule. With referenced values, it is on the stream or parameter of the root that uses the value. Run them with `dotnet test tests/analyzers/AdamE.Oahu.Analyzers.Tests -c Release`.
