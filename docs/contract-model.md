# The contract model

> **Status:** the model, its canonical signature and the contract hash exist, and a signature is read back into its model, in the analyzer assembly, with the test vectors in [`tests/conformance/contract-model`](../tests/conformance/contract-model). That is milestone 5 of the [roadmap](roadmap.md). Milestone 6 has begun: the analyzer reports every rule of the contracts page that it covers, for a contract's shape, its values and its names. The C# generator writes each contract's exporter, as [The generated exporter](contracts.md#the-generated-exporter) says. What is left of the milestone is in the [roadmap](roadmap.md). The native code generator of milestone 10 reads no C# symbols: it generates from the signature.

The **contract model** is a contract as the generators see it: its native name, its streams and its members in their numbering, and the records, unions and enums it reaches. The analyzer and the C# generator read it from the contract's C# symbols, in the compilation that declares the contract. The records, unions and enums a contract uses may be declared beside it or in an assembly it refers to, and read the same from either. A contract itself is not read from a compiled assembly. Its **canonical signature** is that model as text, and the **contract hash** is a hash of the signature. Both halves of an app carry the hash, and the core compares them when a screen connects, as the [architecture](architecture.md#the-wire-format-and-the-fixed-interface) says.

The model also checks the rules of the [contracts page](contracts.md) as it reads a contract. Each rule the contract breaks is a problem, with the rule's ID, and then there is no model: the generators do not run on such a contract. One walk reads a contract and checks it, so a contract that has a model breaks none of these rules. [Rules](#rules) lists the rules it checks so far. One rule is not the walk's: `OAHU043` compares the contracts of an assembly with each other, so what reads them all asks for it, as [Native names](#native-names) says, and a contract that breaks it still has its own model: what generates code from the models of an assembly asks for it first. Two other rules, `OAHU047` and `OAHU049`, compare the exporter the generator wrote with the project as built, so a contract that breaks either has its model and its exporter, and turning the rule off leaves an exporter written without what the generator did not see.

## Native names

A contract's **native name** is its interface's name without a leading `I` that an upper-case letter follows. `IDownloadViewModel` is `DownloadViewModel`, `IIOSSettings` is `IOSSettings`, and `Index` stays `Index`. The native name names the generated native model, starts the signature, and is the base of the class name by which a host finds the screen's provider.

Every contract's native model lands in one generated module, with the enums, records and unions the contracts use, where their C# namespaces cannot keep them apart. So a name there is one thing, compared ignoring ASCII letter case and underscores as every contract name is. Within one contract, two of its types with one name, or a type with the contract's own native name, are `OAHU022`. Across the contracts of an assembly the analyzer reports, as `OAHU043`: two contracts with one native name, each on its own interface; a type that one contract uses with another contract's native name, on the stream or parameter through which the contract that uses it reaches it; and two types of one name that two contracts use, which are not one type, on each contract's stream or parameter through which it reaches its own. One type that two contracts use is one name. A union's case is scoped to its union, and has no name in the module of its own. The native code generator reports these across the assemblies of an app, before it writes anything. Rename one of the interfaces or types.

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

Each word the signature writes for a built-in value, from `bool` to `list`, starts with a lower-case letter, and the name of an enum, a record or a union starts with an upper-case one, as `OAHU041` checks. So a name in the signature is never one of those words: a record named `unit`, or `@int`, has no model, and is not written as the value it is named after.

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
- **Rows.** `keyed ` is before `record` or `union` and nothing else: an enum is never a row.
- **Types.** Every named type that is used is listed, once, and the types are listed in the order they are first reached, as [Values](#values) says. A type that nothing reaches is not listed.
- **Names.** A name is ASCII: a letter, then letters, digits and underscores, as [Names](contracts.md#names) says of every name in a contract. The name of the contract, of a record, a union or an enum, and of a union's case starts with an upper-case letter.

That last rule is how a type's name is told from a built-in value. Each word the signature writes for a built-in value, from `bool` to `unit`, and `list`, starts with a lower-case letter, so no type's name is one of those words.

The reader holds this grammar and the one way a model is written, and none of the other [Rules](#rules). Oahu writes a signature only from a model read from a contract's symbols, which is where every rule of one contract is checked. The reader checks none of them again, and a signature that breaks one, such as a union with no case or a record that holds itself, is read as it is written. A few rules are also the grammar's, and the reader refuses a text that breaks them because it is not a signature: a line that is not a stream, a member or a type, a method with two values, a word that is no built-in value and no listed type, a union's case used as a type, a name that is not ASCII or starts with a digit, a type's name in lower case, and a ninth list, which the model cannot hold. A test lists those rules, and another reads back the signature of every model read from the contracts of the rules' tests, so the reader refuses no signature Oahu writes.

So a model read from a signature is not known to keep the rules. Oahu wrote the signature from one that did, but a signature is text in an assembly, and its hash is taken from that same text: a signature edited by hand still has the same hash on both halves of an app. A signature can break any rule in [Rules](#rules) that is about what a signature writes and is not the grammar above, and the test of the reader lists every such rule, each with a text that breaks it and is read. Whatever generates from a signature read from an assembly checks for itself, before it writes anything, each of those rules its own output relies on. Which of them the native code generator of milestone 10 relies on is decided with it, from the code it writes. Two are certain, as examples and not as the list: no two names it writes into one module are equal, compared ignoring letter case and underscores, as `Query` and `Q_UERY` are, which `OAHU018`, `OAHU022`, `OAHU032`, `OAHU033` and `OAHU042` keep; and no list's item is a record that is no bytes, `OAHU036`, which a reader of the wire format relies on when it compares a list's count with the bytes that remain.

A signature holds one contract, and says nothing of the contracts it is generated beside: two assemblies can each have a valid contract `IDownload`, and only together are they two `Download`s in one module. So the names across contracts, `OAHU043`, are checked by the analyzer across the contracts of an assembly, and by the native code generator across the assemblies of an app, as [Native names](#native-names) says.

The model read from a signature has everything the signature has. It has none of [what only the C# generator reads](#what-only-the-c-generator-reads): each of those facts is empty or false in it.

## What only the C# generator reads

The native code generator and the C# generator read one model: the C# generator reads it from the contract's symbols, and the native code generator from the signature. The C# generator also needs a few facts that native code is not generated from. The model holds them, each marked `[CSharpOnly]`, and the signature holds none of them, so changing one changes neither the signature nor the hash:

- **A method's return and token.** Whether a method returns a `Task`, and whether it takes the screen's `CancellationToken`.
- **Qualified names.** The contract interface, each record, union and enum, and each case of a union has its qualified name: the type as generated C# writes it. That is a qualifier and `::`, most often `global::`, then its namespaces and the types it is nested in, then its name, joined by dots, as in `global::App.Screens.BoardRow.Header` for the case `Header` of the union `BoardRow`. A type in the global namespace is its qualifier, `::` and its name, as in `global::Name`. A namespace or a containing type whose name is a C# keyword is written with its `@`, as in `global::@namespace.Point`, so generated code writes a qualified name as it is. A case's qualified name is its union's, then `.` and the case's name, so a case has one whenever its union has, and starts with its union's qualifier. The qualifier before `::` is the first under which the compiler binds the name to this type where the generated file names it, with every exporter of the project declared, of `global`, then each other extern alias of the project's references in ordinal order, then `@global` last: so a type of an assembly that the project references only by the alias `Models` is `@Models::Library.Point`. A qualifier names neither type when it reaches two types of the full name, or two of a name the type is in, such as the namespace `Library` and a type `Library`, or two types `Library.Outer` that hold one `Point` between them. An alias is always written with `@`, as in `@Models::Library.Point`, so that no keyword, such as `class`, and no contextual keyword, such as `not` or `scoped`, changes how C# reads it. An alias that C# would read as another, such as one with a soft hyphen, or not as an identifier at all, is one no declaration reaches, and is not tried. A reference that lists `global` among its aliases gives `@global`, an alias of the references that list it alone, which is why it comes last. An exporter's class hides a type or a namespace of its full name, and so every type in it, as the project's own class does in the project's code: a type `App.ScreenExporter.Point` of a library is not reached from `global::` beside the exporter of `App.IScreen`, and is named from another alias of its reference. Every contract counts as having its exporter, one with a problem too. Whether a contract has an exporter depends on these names, so the exporters that will be written cannot decide them; and the analyzer, which reads the project with the exporters written, and the generator, which reads it without them, give one name this way. Where the project itself declares a type or a namespace of an exporter's full name, which is the compiler's `CS0101` in the generated file, as [The generated exporter](contracts.md#the-generated-exporter) says, the name is bound to the project's own, as the project's code binds it. A type that no qualifier names is the problem `OAHU046`, unless it is file-local or in a file-local type, which no qualifier could name and the rules of access report.
- **Partial classes without a base class.** The exporter records which partial classes in the contract's lookup scopes derived directly from `object` when the generator read them. The analyzer uses their metadata names to identify a base class added after generation.
- **Types from referenced assemblies.** The model lists the names of the records, unions and enums read from a reference. The exporter records those names so the analyzer can recognize when generated source has replaced a referenced type, even if the codec parameter or return type now binds to the replacement.
- **Extern aliases.** The aliases the qualified names start with, each once, in ordinal order, as generated C# writes them, with `@`, so that it declares each with `extern alias` before it names a type from it: in the exporter's namespace, or at file scope for a contract in the global namespace. None when every qualified name starts with `global::`.
- **The contract's namespace and whether it is public.** The namespace the contract interface is in, as generated C# writes it after `namespace`: its names joined by dots, a keyword escaped, without `global::`, and empty for the global namespace. The types the interface is nested in are in its qualified name and not in its namespace. The contract is public when the interface and every type it is nested in are public.
- **Value types.** Whether a named type is a value type: a record struct or an enum, and not a record class. A nullable value of a value type is a `Nullable<T>` in C#, and a nullable value of a class is a reference that may be null, so the C# codecs for the two differ.
- **Union case candidates.** For a nested record whose base could bind to the union after generation, the exporter records the record's qualified name, its written base name and the written target of any using alias in scope for the base's first identifier, ignoring trivia. The analyzer reports `OAHU049` when the same declaration now derives from the union. For a candidate that matches, the analyzer checks whether the current project source already binds the record to the union. It includes unmarked files that the generator saw, identified by the same input path fingerprints used for field codecs, so post-initialization output is available in this check. Changing a handwritten namespace import, base name or alias in the editor can therefore make the case visible before the exporter is regenerated. A case that still needs another generator's ordinary output is reported. These names are used only for C# diagnostics and do not enter the signature or hash.
- **Field codecs.** For a contract with streams, method values or screen tokens, the exporter records the canonical signature it was generated from. It also records the names of methods that took only the screen’s cancellation token. Those methods have the same wire signature as parameterless methods. The analyzer follows the streams, parameters and fields in that signature to locate a changed nested type. The exporter also records path fingerprints for input files without MSBuild source markers. The analyzer uses them to recognize nested declarations in post-initialization output and edits to existing inputs. For contracts with positional fields, the exporter also records the names of visible global using aliases. If the built signature differs, the analyzer compares corresponding fields by wire type. For a named field it follows the wire definitions the field uses, including when two C# types share a wire name. It rebinds the current declaration with unseen generated aliases removed and reports `OAHU047` when those aliases change the field’s encoding. This includes fields of non-partial records and union cases. When several global aliases were unseen, the diagnostic lists them all as candidates.
- **Row identity.** When the exporter and the built contract disagree on whether a record or union implements `IOahuKeyed`, the analyzer binds the current project files with the inputs Oahu’s generator saw. A mismatch with the built contract shows that row identity changed after generation. An editor can also report it temporarily when a new project file has no MSBuild source marker. The interface can be reached through other interfaces.
- **Partial types' declarations.** How many declarations a record or union has, when one of them is `partial`, and none when no one is; and the partial interfaces it implements, those it implements through other interfaces included, each with how many declarations it has. Only a partial type can have a part another source generator writes, which Oahu's generator does not see, and a part of an interface can make a record a row. Only declarations in the project's own compilation count. A type's own declarations are compared, and an interface is counted, only when another generator of the project can write a part of it: not when it is file-local or in a file-local type, whose parts are all in one file, nor when a type it is nested in is not partial, whose one declaration holds all its parts. A type's own count is kept there too, so an edit that makes the type it is nested in partial is compared with the declarations it had. The exporter of a contract that uses such a type carries, in a constant, a line for each one: how many declarations of its own the generator read, or 0 for its one declaration when none is partial; then, when it has any partial interfaces, `+` and each one's full metadata name, `=` and its count, separated by `,`; then a space and the type's qualified name in C#; then a space and the type's line of the signature. For example, `2 global::App.Shape type Shape = record {Count: int}` or `0+App.IRow=1 global::App.Shape type Shape = record {Key: string}`. The analyzer compares a type with the line of the same qualified name, and an entry only where both have it: a type or an interface the contract reaches only after an edit is not one the generator read, and one with fewer declarations was edited, so neither is compared. An exporter whose contract uses no such type carries no such constant. The analyzer reads the model again from the project as built, with every generator's output, and compares each partial type with what the exporter carries: `OAHU047`.

Names that the signature has, such as a field's or a method's, are the identifiers as the compiler knows them, without an `@`. The C# generator escapes one that is a keyword when it writes it.

The model holds no symbol of the compiler, and two models read from the same contract are equal, whether the types it uses are in source or in a compiled assembly: each fact is text, a number, a flag, one of the model's own records, or an array of those that equals another array with equal items in the same order. An incremental generator keeps the model from one run to the next and generates again only when it is not equal to the last one.

## The contract hash

The contract hash is the first 8 bytes of the SHA-256 of the signature's UTF-8 bytes, read as a big-endian 64-bit unsigned integer. The test vectors write it as 16 lower-case hexadecimal digits. SHA-256 is in the standard library of every platform Oahu targets, with its own published test vectors, so anything that recomputes the hash uses it as it is. The hash detects that the two halves of an app were generated from different contracts. It is not meant to resist someone who makes two signatures collide on purpose: both halves come from the app's own build.

## Test vectors

[`tests/conformance/contract-model`](../tests/conformance/contract-model) has one folder for each vector: a contract in `Contract.cs`, its signature in `signature.txt` and its hash in `hash.txt`, each file ending with a line feed that is not part of the value. Everything that computes the model, the signature or the hash passes them: the model from the contract, with the types it uses read from source and from a compiled assembly, the signature from the model, the hash from the signature, and the model from the signature. One vector, `states-of-a-record-and-a-row`, has one record twice as a state's value, a row the second time: its two types' lines differ in the name and in the word `keyed` alone. The vectors can all be generated into one module: each contract has a native name of its own, no two vectors list one type's name with two lines, and no type has a contract's native name.

## Rules

A problem has the ID of its rule, and is placed on what breaks the rule: the contract, a member, a parameter or a type. A problem is placed in the compilation's own source, so a problem of a type in a referenced assembly or project is on the nearest use of it in the compilation: the field of a record there, or else the contract's stream or parameter. A type of a referenced project is the project's even when the compilation has the file it is declared in, as a linked file. A problem placed on a use says first what breaks the rule and where it is declared, as in `Widget.Ratio, in Library:`, so that two problems at one use are two diagnostics. Two types with one name break no rule alone, so `OAHU022` is a problem of each contract that uses both, on the stream or parameter through which it reaches the second. A type with the contract's native name is a problem of that contract, on the stream or parameter through which it reaches the type. A clash of names across contracts, `OAHU043`, is each contract's own, as [Native names](#native-names) says. Each rule is on the [contracts page](contracts.md).

| ID | Rule |
| --- | --- |
| `OAHU001` | No instance property of a record or union has a `set` accessor. |
| `OAHU002` | Only the property the compiler generates from a positional parameter has an `init` accessor. |
| `OAHU003` | A record struct is `readonly`. |
| `OAHU004` | A contract is not generic, nor declared in a generic type. |
| `OAHU005` | A contract, and every type it is nested in, is public or internal, and not file-local. |
| `OAHU006` | A contract declares no type inside it. |
| `OAHU007` | A contract is one declaration: not partial, and extending no interface. |
| `OAHU008` | A contract declares streams and methods only: no other property, indexer, C# event or static member. |
| `OAHU009` | A stream is a get-only property, never nullable itself, nor its row, that does not return by reference. The property and its getter return cannot be marked `[MaybeNull]`. |
| `OAHU010` | A contract's member has no default implementation. |
| `OAHU011` | A contract's member is public, internal or protected internal. |
| `OAHU012` | A method returns `void` or a non-nullable `Task`. A `Task` return cannot be marked `[return: MaybeNull]`. |
| `OAHU013` | A method takes one value at most. |
| `OAHU014` | A method's `CancellationToken` is its last parameter and its only token, with no default value, on a `Task` method. A value may come before it. A method taking several tokens receives one diagnostic on the method. |
| `OAHU015` | A method's parameter has no modifier: not `ref`, `out`, `in`, `ref readonly` or `params`; and a method takes no `__arglist`. |
| `OAHU016` | A method's value parameter is not optional. |
| `OAHU017` | A method is not generic. |
| `OAHU018` | No two of a contract's streams and methods have equal names, compared ignoring letter case and underscores. |
| `OAHU019` | A value's type is one a contract value may have. |
| `OAHU020` | A union's case is never used on its own. |
| `OAHU021` | `OahuUnit` is only the whole type of an events stream. |
| `OAHU022` | No two of the enums, records and unions a contract uses have equal names, and none has the contract's native name, compared ignoring letter case and underscores. |
| `OAHU023` | A record, a union, a union's case or an enum is not generic, nor declared in a generic type. |
| `OAHU024` | An enum, record or union a contract uses, each case of a union, and every type it is nested in, is public or internal and not file-local, and accessible from the contract's assembly. |
| `OAHU025` | All of a record's state is in its primary constructor's parameters: no stored property, no instance field, no field-like event, and no redeclared positional property. |
| `OAHU026` | A record class does not declare its own copy constructor, which takes the record by value. |
| `OAHU027` | A record derives from no record, except a union's case from its union, and a record class other than a union is sealed. A case takes each of its union's parameters, with its name and type, passes exactly those, and has no other parameter named like a property it inherits. No constructor of a union has an `[OverloadResolutionPriority]` above the one that takes its fields. |
| `OAHU028` | A record with fields keeps the `Deconstruct` the compiler writes, and no `Deconstruct` of the author's is marked `[CompilerGenerated]`. A record of a referenced assembly shows its fields: it was compiled by Roslyn 4.2 or later, and one `Deconstruct` has the mark, is public, returns nothing and gives each field `out`, and each field is a property or field of the record by its name and type that generated code can read. A record has an accessible constructor that takes its fields, none of them by `in` or `ref readonly`; for one with no parameter list, the one without parameters. No constructor that generated code can call has an `[OverloadResolutionPriority]` above the one that takes the fields. |
| `OAHU029` | A record has no `required` member. |
| `OAHU030` | A union has at least one case, each case is sealed, and no other type in the union's assembly or the contract's derives from the union. |
| `OAHU031` | A union's cases are all in one declaration, and each case is declared once. |
| `OAHU032` | An enum has at least one member, no `[Flags]`, and no two members with one number or with equal names. |
| `OAHU033` | No two fields of a record have equal names, compared ignoring letter case and underscores. |
| `OAHU034` | A union that holds itself through records and unions that cannot be built has a case that can be built. |
| `OAHU035` | No record holds itself through record fields alone, with no list, nullable value or union on the way. |
| `OAHU036` | A list's item is not a record that is no bytes. |
| `OAHU037` | A row, which is a record or union that implements `IOahuKeyed`, takes its key as a positional `string Key`, which is what `IOahuKeyed` returns, that accepts and returns only non-null strings, with no `[AllowNull]` on the parameter or its property and no `[MaybeNull]` on the property, and has no field named `Id`, compared ignoring letter case and underscores. A keyed list's row is a row. |
| `OAHU038` | No reference type among a contract's streams and its methods' parameters, or among the fields of a record, union or case it uses, is oblivious, with no nullable annotation. |
| `OAHU039` | A name in a contract is ASCII: letters, digits and underscores. |
| `OAHU040` | A name in a contract starts with a letter. |
| `OAHU041` | The name of a contract, record, union, case or enum starts with an upper-case letter. |
| `OAHU042` | A case's name is not its union's, not a field's of its union, and not another case's of its union, compared ignoring letter case and underscores. |
| `OAHU043` | Across the contracts of an assembly, a name in the generated module is one thing: no two contracts have one native name, no type a contract uses has another contract's native name, and no two types that two contracts use have one name unless they are one type, compared ignoring letter case and underscores. |
| `OAHU044` | A value's type has at most 8 lists, one inside another. |
| `OAHU045` | Every type a contract's rules read can be read. A type read from a referenced assembly or project, or from a module linked into the contract's assembly, can name a type that cannot be read, as its field, or an interface a keyed list's row implements that might extend `IOahuKeyed`: its assembly may not be referenced, or be referenced in a version that does not declare it, or the referenced project may not compile. The compiler reports nothing where the contract uses it, so it is reported at the contract's first use of each cause. A referenced project that does not compile is one cause, however many of its errors the contract meets: its own build names each error where it is, as dotnet build and editors report such a project. Oahu checks the same part of the declaration in the referenced project's original compilation. When it failed to bind there, the message names the type the use met and says what the project's compiler found, that it cannot find the type, that it is ambiguous or inaccessible, of another arity or no type, or that the project leaves out a type argument, and that the project's errors are to be fixed. Any other type is one cause for each generic definition and assembly, whatever its type arguments: the message names the type, the assembly or linked module that uses it and the assembly the compiler looked for it in, and asks for a version that declares it. A type forwarder can direct the search back to the assembly that uses the type. The contract's other problems are not reported until the type can be read. |
| `OAHU046` | Generated C# can name each record, union and enum a contract uses: its name under `global::` or under one extern alias of the project's references binds to it, where the generated file declares the aliases, beside every exporter of the project. |
| `OAHU047` | Oahu's generator reads every part of a partial record or union a contract uses: no part that another source generator writes in its ordinary output gives the type a field or `IOahuKeyed` that the exporter was written without, and no part of a partial interface it implements gives it `IOahuKeyed`. A generated nested type that changes the wire definition at a use is reported. An unseen global using alias that changes a field’s wire type, or an alias or interface that changes row identity, is also reported. |
| `OAHU048` | A zero-byte record requires at most 256 record constructions, counting itself and each nested field occurrence. |
| `OAHU049` | A nested record whose base binds to the union only after generation must be included in the exporter. |
| `OAHU050` | A stream value, keyed-list row or method argument has at least one representation within the wire depth limit of 64. |
| `OAHU051` | The exporter generator discovers the contract interface and its attribute during a build. |

### Rules that only source shows

The model finds the same rules broken whether the records, unions and enums a contract uses are in source or in a compiled assembly, apart from what is listed here, which a compiled assembly does not record or does not show to another assembly. These are checked on a type that the contract's compilation declares, and on no other.

A type the compilation does not declare is read as its reference assembly shows it, however the compiler is given it. A build gives the compiler a referenced project's reference assembly. An editor gives it the project itself, with its source and every member. The two must find the same rules broken, because the build decides whether a contract has an exporter: an error that only the editor showed could not be cleared from the contract's project, and the build would not have it. So a referenced project's type is read by what its reference assembly will show: the members that are public or protected, those that are internal or private protected only when the project gives the contract's assembly access with `InternalsVisibleTo`, and two kinds of member that are private: the fields of a struct, and what implements an interface's member explicitly.

What is listed here is reported where the type's own project has a contract that uses it, and nowhere else. Nothing checks it for a type in a project or an assembly with no contract of its own.

| ID | What only source shows |
| --- | --- |
| `OAHU001`, `OAHU002` | A `set` or `init` accessor that is private, or internal to an assembly that gives the contract's assembly no access with `InternalsVisibleTo`. |
| `OAHU002`, `OAHU025` | That a record redeclares a positional property, when it gives it the public `get` and `init` accessors the compiler would have written, as `public string Id { get; init; } = Id;` does. Any other redeclared one is told from the compiler's. |
| `OAHU025` | State that is private, or internal without that access: a field of a record class, a stored property, a field-like event, and what a property stores through the `field` keyword. A compiled assembly shows the fields of a struct, so a private field of a record struct is refused there too. Of a stored property with one accessor that is not shown, the other is still read. |
| `OAHU026` | A copy constructor the record declares. |
| `OAHU027` | What a case passes to its union's constructor; that a case's parameter has the name of a property of its union that is private, or internal without that access; and a constructor of a union with an `[OverloadResolutionPriority]` that is private, or internal without that access. |
| `OAHU028` | That a record declares the `Deconstruct` the compiler would have written. A compiled assembly then shows no fields, so the record is still refused, as a record with no parameter list whose properties are all its own: `OAHU002`, `OAHU025` and `OAHU028`, and `OAHU037` for a row, which then has no positional `Key`, and `OAHU027` for a case, which then takes none of its union's parameters. Also a private `Deconstruct` that the record marks `[CompilerGenerated]`. |
| `OAHU031` | In which declaration of a partial union a case is, and that a case has more than one part. |
| `OAHU047` | That a record or union, or an interface it implements, is partial, and which of its parts another source generator wrote. |
| `OAHU049` | Which nested records and base names the generator saw before a base bound to the union. |

## Diagnostics

The analyzer reports each problem as an error with its rule's ID, where the problem is placed. A problem of a record, union or enum in the compilation is reported from that type, once however many contracts use it, so an editor shows it while the type's own file is open. A contract whose rules read a type that cannot be found has no model, and none of its other problems is reported: the compiler reports the type where the contract's own project writes it, and the analyzer reports `OAHU045` where a referenced assembly or project, or a linked module, does. Linked modules are not supported: .NET 6 and later cannot load an assembly built from more than one module, and Oahu's packages target `net11.0`. The generator's error on the contract names the type, as [the contracts page](contracts.md) says.
