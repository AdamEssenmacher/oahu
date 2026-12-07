# The contract model

> **Status:** the model, its canonical signature and the contract hash exist, and a signature is read back into its model, in the analyzer assembly, with the test vectors in [`tests/conformance/contract-model`](../tests/conformance/contract-model). That is milestone 5 of the [roadmap](roadmap.md). Milestone 6 has begun: the analyzer reports the rules of a contract's shape and some rules for its values. The other rules for values, the rules for names and the C# generator are the rest of it. The native code generator of milestone 10 reads no C# symbols: it generates from the signature.

The **contract model** is a contract as the generators see it: its native name, its streams and its members in their numbering, and the records, unions and enums it reaches. The analyzer and the C# generator read it from the contract's C# symbols, in the compilation that declares the contract. The records, unions and enums a contract uses may be declared beside it or in an assembly it refers to, and read the same from either. A contract itself is not read from a compiled assembly. Its **canonical signature** is that model as text, and the **contract hash** is a hash of the signature. Both halves of an app carry the hash, and the core compares them when a screen connects, as the [architecture](architecture.md#the-wire-format-and-the-fixed-interface) says.

The model also checks the rules of the [contracts page](contracts.md) as it reads a contract. Each rule the contract breaks is a problem, with the rule's ID, and then there is no model: the generators do not run on such a contract. One walk reads a contract and checks it, so a contract that has a model breaks none of these rules. [Rules](#rules) lists the rules it checks so far.

## Native names

A contract's **native name** is its interface's name without a leading `I` that an upper-case letter follows. `IDownloadViewModel` is `DownloadViewModel`, `IIOSSettings` is `IOSSettings`, and `Index` stays `Index`. The native name names the generated native model, starts the signature, and is the base of the class name by which a host finds the screen's provider.

Two contracts with one native name, compared ignoring ASCII letter case and underscores as every contract name is, are an error: every contract's native model lands in one generated module, where their C# namespaces cannot keep them apart. The analyzer reports the two within one assembly, and the native code generator reports them across the assemblies of an app, before it writes anything. Rename one of the interfaces.

## Numbering

- **Streams** are numbered in the order they are declared, from 0.
- **Members** are numbered in the order they are declared, from 0, apart from the streams. A member is a method, or an editable's edit. An editable is a stream, and its edit is a member at the editable's place: a contract that declares `Save()`, then an editable `Title`, then `Load()` has the members `Save` 0, `Title`'s edit 1 and `Load` 2.

## Values

A value's type is one of these, written in the signature as the second column shows. `T?` is a nullable value of any of them but `OahuUnit`, which is never nullable, as [No value](contracts.md#no-value) says. A nullable value is never itself nullable.

| In C# | In the signature |
| --- | --- |
| `bool` | `bool` |
| `int`, `long` | `int`, `long` |
| `double` | `double` |
| `string` | `string` |
| `DateTimeOffset` | `instant` |
| `TimeSpan` | `duration` |
| `OahuColor` | `color` |
| `OahuUnit` | `unit` |
| `OahuList<T>` | `list<T>` |
| An enum, a record or a union | its name |

A record's fields are its positional parameters, in order: a record with no parameter list has none. A record class and a readonly record struct are the same in the signature; the model keeps which it is for the C# generator, as [What only the C# generator reads](#what-only-the-c-generator-reads) says. A union is an abstract record, and its cases are the records nested in it that derive from it, in the order they are declared, each with its own fields. An enum is the names of its members, in order: the wire writes an enum by its position, so its members' numeric values are not in the model.

A record or a union that implements `IOahuKeyed` is a **row**, as [Rows and keys](contracts.md#rows-and-keys) says, and the model and the signature say so. It is a fact of the type and not of what uses it: a row is a row as a keyed list's row and as a state's value alike. Native code gives a row its identity from its key, and a type has one native declaration whatever uses it, so the type's own line has to say it. An enum is never a row.

The model lists every record, union and enum the contract reaches, in the order they are first reached: the streams in order, then the members in order, and each type when it is first reached, before the types that its fields, or its cases' fields, reach. A type that reaches itself, or a type listed before it, is listed once. A field's type, and every type that one reaches, is listed before the type of the next field: with `Pair(Left Left, Right Right)` and `Left(Inner Inner)`, the order is `Pair`, `Left`, `Inner`, `Right`. A chain of types may be as long as it likes: the [nesting limit](wire-format.md#nesting-depth) of the wire format is on a value, not on the types that describe it.

A value's type has at most 8 lists, one inside another, as [Lists](contracts.md#lists) says: `list<list<int>>` is two. A nullable list is a list, and `?` adds none. A record or a union between two lists is a type of its own, whose lists are counted on their own. The model cannot hold a deeper type, so whatever goes from a list to its item, in the model and in the code generated from it, goes through 8 at most. A contract with a ninth is a problem where the type is, and there is no model of it.

## The canonical signature

The signature covers everything the native code is generated from, and nothing else. A change to a contract that changes the native code generated from it changes the signature, and so the hash, and no other change to a contract does. A change to a generator is not a change to a contract: it changes the generated code and leaves the signature as it is. Native code is not generated from whether a method returns `void` or `Task`, from the cancellation token, from whether a record is a class or a struct, from namespaces, from accessibility or from an enum's numeric values, so they are not in it. Names are: two fields of one type swapped, or two methods that take the same value reordered, keep the bytes' shape and change what they mean, and only their names tell.

It is UTF-8 text, one line for the contract and then one for each stream, each member and each named type, in that order, separated by a line feed, with none after the last:

```text
oahu 1 contract DownloadViewModel
stream 0 state FileName: string
stream 1 state Status: DownloadStatus
stream 2 events Messages: string
member 0 method Cancel()
member 1 method SaveTo(destination: Destination)
member 2 method Retry()
type DownloadStatus = enum {Waiting, Running, Done, Failed}
type Destination = record {Folder: string, Overwrite: bool}
```

- **The contract.** `oahu 1 contract ` and the native name. `1` is the format's version, which goes up when the wire format or this text changes.
- **A stream.** `stream`, its number, its kind (`state`, `editable`, `events` or `list` for a keyed list), its name, `: ` and its value's type: a keyed list's is its row's.
- **A method.** `member`, its number, `method`, its name, and in parentheses its value parameter, as its name, `: ` and its type, or nothing.
- **An edit.** `member`, its number, `edit`, the editable's name, `: stream ` and the editable's stream number.
- **A record.** `type`, its name, ` = record {`, its fields as name, `: ` and type, separated by `, `, and `}`.
- **A union.** `type`, its name, ` = union {`, its cases, separated by `, `, each its name and its fields as a record's in braces, and `}`. A case with no fields is written `Name {}`.
- **A row.** A record or a union that is a row has `keyed ` before `record` or `union`: `type TaskRow = keyed record {Key: string, Done: bool}`.
- **An enum.** `type`, its name, ` = enum {`, its members' names separated by `, `, and `}`.

### Reading a signature

A signature is read back into the model it was written from. That is how anything that has a contract's signature and not its C# symbols gets the contract. The native code generator of milestone 10 is the first.

Only the text above is read, and nothing near it. Whatever is read writes back to the same text, character for character. So the hash of a signature that was read is the contract's hash, and no two texts are one contract. Anything else is refused, with the line that says so and why:

- **Another version.** A first line that is not `oahu 1 contract ` and a name is refused, and for another version the reason names both. Nothing reads an older or a newer signature: both halves of an app are generated by one version of Oahu.
- **Spacing.** One space where the text above has one, no carriage return, and no line feed after the last line.
- **Numbers.** Streams, and members, are numbered from 0 in order, and a number is written without a `0` before it.
- **Order of the lines.** Every stream, then every member, then every type.
- **Edits.** The edits, in the members' order, are of the editables, in the streams' order, one each, and each edit has its editable's name.
- **Lists.** A value's type has at most 8 lists, one inside another, as [Values](#values) says. A ninth is refused where it starts.
- **Rows.** `keyed ` is before `record` or `union` and nothing else: an enum is never a row. A keyed list's value is a row, a record or a union whose line says `keyed`, and is never nullable. A row has the field `Key: string`, its key, on the record or on each case of the union, and no field named `Id`, compared ignoring letter case and underscores.
- **`unit`.** `unit` is only ever the whole type of an events stream, and is never nullable.
- **Types.** Every named type that is used is listed, once, and the types are listed in the order they are first reached, as [Values](#values) says. A type that nothing reaches is not listed.
- **Unions and enums.** A union has at least one case, and an enum at least one member.
- **Equal names.** No two streams and methods have equal names, no two types have, and no type has the contract's native name. No two fields of a record or of a case have equal names, no two cases of a union have, no case has its union's name, and no two members of an enum have. Each is compared ignoring letter case and underscores. A case may have the name of a field of its union, since a signature writes a case's fields and not which of them are the union's own. A row's union is the exception: it has the field `Key`, which each case passes to it, so no case of a row is named `Key`.
- **Values that can be built.** No record holds itself through record fields alone, every union has a case that can be built, and no list's item is a record that is no bytes, as [Rules for values](contracts.md#rules-for-values) says. These rules are across a contract's records and unions, and are checked over the model alone, with no compiler symbol, so that reading a contract can check them the same way.
- **Names.** A name is ASCII: a letter, then letters, digits and underscores, as [Names](contracts.md#names) says of every name in a contract. The name of the contract, of a record, a union or an enum, and of a union's case starts with an upper-case letter.

That last rule is how a type's name is told from a built-in value. Each word the signature writes for a built-in value, from `bool` to `unit`, and `list`, starts with a lower-case letter, so no type's name is one of those words.

Each rule in [Rules](#rules) that a signature can break is one of these, and the reader refuses the text as the model refuses the contract. The others are about what a signature does not write, such as a member's accessibility, a method's return or a type's type parameters. A test lists every rule as one or the other, so a rule added later is not left out of the reader unnoticed.

The model read from a signature has everything the signature has. It has none of [what only the C# generator reads](#what-only-the-c-generator-reads): each of those facts is empty or false in it.

## What only the C# generator reads

The native code generator and the C# generator read one model: the C# generator reads it from the contract's symbols, and the native code generator from the signature. The C# generator also needs a few facts that native code is not generated from. The model holds them, each marked `[CSharpOnly]`, and the signature holds none of them, so changing one changes neither the signature nor the hash:

- **A method's return and token.** Whether a method returns a `Task`, and whether it takes the screen's `CancellationToken`.
- **Qualified names.** The contract interface, each record, union and enum, and each case of a union has its qualified name: the type as generated C# writes it. That is `global::`, then its namespaces and the types it is nested in, then its name, joined by dots, as in `global::App.Screens.BoardRow.Header` for the case `Header` of the union `BoardRow`. A type in the global namespace is `global::Name`. A namespace or a containing type whose name is a C# keyword is written with its `@`, as in `global::@namespace.Point`, so generated code writes a qualified name as it is. A case has its own qualified name and does not make it from its union's.
- **The contract's namespace and whether it is public.** The namespace the contract interface is in, as generated C# writes it after `namespace`: its names joined by dots, a keyword escaped, without `global::`, and empty for the global namespace. The types the interface is nested in are in its qualified name and not in its namespace. The contract is public when the interface and every type it is nested in are public.
- **Value types.** Whether a named type is a value type: a record struct or an enum, and not a record class. A nullable value of a value type is a `Nullable<T>` in C#, and a nullable value of a class is a reference that may be null, so the C# codecs for the two differ.

Names that the signature has, such as a field's or a method's, are the identifiers as the compiler knows them, without an `@`. The C# generator escapes one that is a keyword when it writes it.

The model holds no symbol of the compiler, and two models read from the same contract are equal, whether the types it uses are in source or in a compiled assembly: each fact is text, a number, a flag, one of the model's own records, or an array of those that equals another array with equal items in the same order. An incremental generator keeps the model from one run to the next and generates again only when it is not equal to the last one.

## The contract hash

The contract hash is the first 8 bytes of the SHA-256 of the signature's UTF-8 bytes, read as a big-endian 64-bit unsigned integer. The test vectors write it as 16 lower-case hexadecimal digits. SHA-256 is in the standard library of every platform Oahu targets, with its own published test vectors, so anything that recomputes the hash uses it as it is. The hash detects that the two halves of an app were generated from different contracts. It is not meant to resist someone who makes two signatures collide on purpose: both halves come from the app's own build.

## Test vectors

[`tests/conformance/contract-model`](../tests/conformance/contract-model) has one folder for each vector: a contract in `Contract.cs`, its signature in `signature.txt` and its hash in `hash.txt`, each file ending with a line feed that is not part of the value. Everything that computes the model, the signature or the hash passes them: the model from the contract, with the types it uses read from source and from a compiled assembly, the signature from the model, the hash from the signature, and the model from the signature. One vector, `states-of-a-record-and-a-row`, has one record twice as a state's value, a row the second time: its two types' lines differ in the name and in the word `keyed` alone. The vectors can all be generated into one module: each contract has a native name of its own, no two vectors list one type's name with two lines, and no type has a contract's native name.

## Rules

A problem has the ID of its rule, and is placed on what breaks the rule: the contract, a member, a parameter or a type. A problem is placed in the compilation's own source, so a problem of a type in a referenced assembly or project is on the nearest use of it in the compilation: the field of a record there, or else the contract's stream or parameter. A type of a referenced project is the project's even when the compilation has the file it is declared in, as a linked file. A problem placed on a use says first what breaks the rule and where it is declared, as in `Widget.Ratio, in Library:`, so that two problems at one use are two diagnostics. Two types with one name break no rule alone, so `OAHU022` is a problem of each contract that uses both, on the stream or parameter through which it reaches the second. A type with the contract's native name is a problem of that contract, on the stream or parameter through which it reaches the type. Each rule is on the [contracts page](contracts.md).

| ID | Rule |
| --- | --- |
| `OAHU004` | A contract is not generic, nor declared in a generic type. |
| `OAHU005` | A contract, and every type it is nested in, is public or internal, and not file-local. |
| `OAHU006` | A contract declares no type inside it. |
| `OAHU007` | A contract is one declaration: not partial, and extending no interface. |
| `OAHU008` | A contract declares streams and methods only: no other property, indexer, C# event or static member. |
| `OAHU009` | A stream is a get-only property, never nullable itself, nor its row, that does not return by reference. |
| `OAHU010` | A contract's member has no default implementation. |
| `OAHU011` | A contract's member is public, internal or protected internal. |
| `OAHU012` | A method returns `void` or `Task`. |
| `OAHU013` | A method takes one value at most. |
| `OAHU014` | A method's `CancellationToken` is its last parameter and its only token, with no default value, on a `Task` method. A value may come before it. |
| `OAHU015` | A method's parameter has no modifier: not `ref`, `out`, `in`, `ref readonly` or `params`; and a method takes no `__arglist`. |
| `OAHU016` | A method's value parameter is not optional. |
| `OAHU017` | A method is not generic. |
| `OAHU018` | No two of a contract's streams and methods have equal names, compared ignoring letter case and underscores. |
| `OAHU019` | A value's type is one a contract value may have. |
| `OAHU020` | A union's case is never used on its own. |
| `OAHU021` | `OahuUnit` is only the whole type of an events stream. |
| `OAHU022` | No two of the enums, records and unions a contract uses have equal names, and none has the contract's native name, compared ignoring letter case and underscores. |
| `OAHU023` | A record, a union, a union's case or an enum is not generic, nor declared in a generic type. |
| `OAHU044` | A value's type has at most 8 lists, one inside another. |

`OAHU001` to `OAHU003` are older, and check records on their own, as [Rules for values](contracts.md#rules-for-values) says.

## Diagnostics

The analyzer reports each problem as an error with its rule's ID, where the problem is placed. A problem of a record, union or enum in the compilation is reported from that type, once however many contracts use it, so an editor shows it while the type's own file is open.
