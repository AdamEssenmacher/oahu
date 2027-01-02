# Diagnostics

Every problem that Oahu's analyzer, generators and build report has an ID: `OAHU` and a number. This page lists each ID, says what it reports, and links to the section that explains it. Search the page for the ID in your build's output.

Each one is an error, except the four whose rows say **Warning**.

## Find an ID by its range

| IDs | Reported by | About |
| --- | --- | --- |
| [`OAHU001` to `OAHU053`](#contract-rules-oahu001-to-oahu053) | The analyzer, in the C# build | The rules of a contract and of the values it carries |
| [`OAHU054`, `OAHU055`, `OAHU100`, `OAHU900`](#other-diagnostics-of-the-c-build) | The analyzer and the C# generator | A view model's method, a contract in the wrong project, exporter lookup, and a contract with no exporter |
| [`OAHU200` to `OAHU214`](#the-native-code-generator-oahu200-to-oahu214) | The native code generator | The assemblies it reads and the folders it writes |
| [`OAHU215` to `OAHU229`](#the-apps-build-oahu215-to-oahu229) | The build targets, and for `OAHU229` the native code generator | The app's project, the Swift package's build, the Gradle module's build, and preview captures |
| [`OAHU230` to `OAHU234`](#generated-names-and-paths-oahu230-to-oahu234) | The native emitters | The names and the file paths of generated code |
| [`OAHU260` to `OAHU266`](#previews-the-gradle-modules-src-and-app-extensions-oahu260-to-oahu266) | The build targets, the Apple host packages' among them, and the preview runner | Preview fixtures and preview projects, the Gradle module's `src` folder, the Swift frameworks of an app and its app extensions, and an app's reference to an extension |
| [`OAHU268`](#the-web-hosts-build-oahu268) | The build targets of `AdamE.Oahu.Web`, on the `react` branch | A web app built with WebAssembly threads |
| [`OAHU300` to `OAHU304`](#swift-names-oahu300-to-oahu304) | The Swift emitter | Names that Swift cannot take |
| [`OAHU400` to `OAHU404`](#kotlin-names-and-limits-oahu400-to-oahu404) | The Kotlin emitter | Names and sizes that Kotlin or the JVM cannot take |
| [`OAHU500`](#qt-models) | The experimental Qt emitter | QML module names |
| [`OAHU550` and `OAHU551`](#vala-models) | The experimental Vala emitter | Namespace names and preview metadata |
| [`OAHU600`](#typescript-oahu600) | The TypeScript emitter, on the `react` branch | The module generated TypeScript imports the runtime from |

A contract rule keeps its ID wherever it is found, so the native code generator can report an `OAHU0nn` too.

## Contract rules: `OAHU001` to `OAHU053`

Each of these is a rule of a contract, a record, a union or an enum. [Rules](contract-model.md#rules) states every rule and says where its problem is placed, and [Contracts](contracts.md) explains the rules in prose. The numbers 049 and 052 are not used.

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU001` | A contract record or union has an instance property with a set accessor. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU002` | A contract record or union declares an init accessor. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU003` | A contract record struct is not readonly. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU004` | A contract is generic, or declared in a generic type. | [Rules](contract-model.md#rules) |
| `OAHU005` | A contract, or a type it is nested in, is not public or internal. | [Rules](contract-model.md#rules) |
| `OAHU006` | A contract declares a nested type. | [Rules](contract-model.md#rules) |
| `OAHU007` | A contract is partial or extends an interface. | [Rules](contract-model.md#rules) |
| `OAHU008` | A contract declares something other than streams and methods. | [Rules](contract-model.md#rules) |
| `OAHU009` | A stream has a setter or an init accessor, has no getter, is nullable, or returns by reference. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU010` | A contract's member has a default implementation. | [Rules](contract-model.md#rules) |
| `OAHU011` | A contract's member is not public, internal or protected internal. | [Rules](contract-model.md#rules) |
| `OAHU012` | A contract's method returns something other than void or Task. | [Rules](contract-model.md#rules) |
| `OAHU013` | A contract's method takes more than one value. | [Rules](contract-model.md#rules) |
| `OAHU014` | A method's cancellation token is not its last parameter, is one of several, has a default value, or is on a void method. | [Rules](contract-model.md#rules), [What a method takes](contracts.md#what-a-method-takes) |
| `OAHU015` | A contract method's parameter has a modifier. | [Rules](contract-model.md#rules) |
| `OAHU016` | A contract method's value parameter is optional. | [Rules](contract-model.md#rules) |
| `OAHU017` | A contract's method is generic. | [Rules](contract-model.md#rules) |
| `OAHU018` | Two of a contract's streams and methods have equal names, ignoring letter case and underscores. | [Rules](contract-model.md#rules) |
| `OAHU019` | A value has a type a contract value may not have. | [Rules](contract-model.md#rules) |
| `OAHU020` | A union's case is used on its own. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU021` | OahuUnit is used other than as the whole type of an events stream. | [Rules](contract-model.md#rules) |
| `OAHU022` | Two types a contract uses have equal names, ignoring letter case and underscores. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU023` | A record, a union, a union's case or an enum is generic, or declared in a generic type. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU024` | An enum, record or union a contract uses, or a type it is nested in, is not public or internal, is file-local, or is not accessible from the contract's assembly. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU025` | A contract record has state outside its primary constructor, such as a stored property, a field or a field-like event, or redeclares a positional property. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU026` | A contract record class declares its own copy constructor. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU027` | A contract record derives from a record other than its union, a record class other than a union is not sealed, or a case does not take and pass its union's parameters unchanged, or has a parameter named like a property it inherits, or a union's constructor has a higher [OverloadResolutionPriority] than the one that takes its fields. | [Rules](contract-model.md#rules) |
| `OAHU028` | A record suppresses the compiler's Deconstruct or marks one of its own [CompilerGenerated], a referenced record does not show its fields, or a record has no accessible constructor that takes its fields, or takes one by in or ref readonly, or one it can be built by has a higher [OverloadResolutionPriority], or a constructor of a record, union or case takes __arglist. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU029` | A contract record has a required member. | [Rules](contract-model.md#rules) |
| `OAHU030` | A union has no case, a case is not sealed, or another type in the union's assembly or the contract's derives from the union. | [Rules](contract-model.md#rules) |
| `OAHU031` | A union's cases are in more than one declaration, or a case has more than one part. | [Rules](contract-model.md#rules) |
| `OAHU032` | A contract enum has no member, has [Flags], or two members with one number or with equal names. | [Rules](contract-model.md#rules) |
| `OAHU033` | Two fields of a contract record have equal names, ignoring letter case and underscores. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU034` | A union a contract uses has no case that can be built. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU035` | A record holds itself through record fields alone. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU036` | A list's item is a record that is no bytes. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU037` | A record or union that implements IOahuKeyed has no positional string Key, has a Key that accepts or may return null, implements IOahuKeyed.Key otherwise, or has a field named Id, or a keyed list's row is not such a record or union. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU038` | A contract reference value lacks a nullable annotation, a written input or positional property accepts or may return null on a required value, or a decoded input disallows null on a nullable value. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU039` | A name in a contract has a character other than an ASCII letter, digit or underscore. | [Rules](contract-model.md#rules), [Names](contracts.md#names) |
| `OAHU040` | A name in a contract does not start with a letter. | [Rules](contract-model.md#rules), [Names](contracts.md#names) |
| `OAHU041` | The name of a contract, record, union, case or enum starts with a lower-case letter. | [Rules](contract-model.md#rules), [Names](contracts.md#names) |
| `OAHU042` | A union's case has its union's name, the name of one of its union's fields, or another case's name. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU043` | Across the contracts of an assembly, two contracts have one native name, a type one contract uses has another's native name, or two types that two contracts use have one name. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU044` | A value's type has more than 8 lists, one inside another. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU045` | A type that a contract's rules read, written by a referenced assembly or project or by a linked module, cannot be read: its assembly is not referenced, or not in a version that declares it, or the project does not compile. | [Rules](contract-model.md#rules) |
| `OAHU046` | A type a contract uses has no name in generated C#: under neither global:: nor an extern alias of the project's references does its name bind to it. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU047` | A stream or method's wire signature in the exporter differs from the contract as built, because of a part, type, base class or alias another source generator writes, which Oahu's generator does not see; or a union case that the exporter does not write or the build does not have; or the exporter is not the one Oahu's generator writes for the contract as built. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU048` | A zero-byte record requires more than 256 record constructions. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU050` | Every value of a contract member exceeds the maximum wire nesting depth. | [Rules](contract-model.md#rules), [Rules for values](contracts.md#rules-for-values) |
| `OAHU051` | A generator must see the contract and its attribute to write its exporter. | [Rules](contract-model.md#rules), [The generated exporter](contracts.md#the-generated-exporter) |
| `OAHU053` | A type or a namespace other than the generated exporter has a contract's exporter's full name. | [Rules](contract-model.md#rules), [The generated exporter](contracts.md#the-generated-exporter) |

## Other diagnostics of the C# build

These four are not rules of a contract.

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU054` | A call through a contract's void method runs an async void method. | [What a method returns](contracts.md#what-a-method-returns), [Diagnostics](contract-model.md#diagnostics) |
| `OAHU055` | A project that generates native code declares a contract, which the generator does not read. | [In an app's build](architecture.md#in-an-apps-build), [Diagnostics](contract-model.md#diagnostics) |
| `OAHU100` | **Warning.** Exporter lookup inferred an unregistered class instead of a contract interface. | [The generated exporter](contracts.md#the-generated-exporter), [Diagnostics](contract-model.md#diagnostics) |
| `OAHU900` | A contract has no generated exporter: the generator's error, which quotes the contract's problems. | [The generated exporter](contracts.md#the-generated-exporter), [Rules](contract-model.md#rules) |

## The native code generator: `OAHU200` to `OAHU214`

The native code generator reads the contracts that the app's assemblies register, and writes the Swift and Kotlin code into folders it owns, as [The native code generator](architecture.md#the-native-code-generator) says.

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU200` | **Warning.** An assembly the run was given registers no contract, so there is no native code to generate from it; the run still generates from its other assemblies. Or the run was given only references, and none of them registers a contract, so there is nothing to generate at all. | [The native code generator](architecture.md#the-native-code-generator) |
| `OAHU201` | A contract's registration has no signature: its assembly was built with a version of AdamE.Oahu that does not record one. Rebuild the assembly with the build tool's version of AdamE.Oahu. | Only here |
| `OAHU202` | A contract's signature is of a version this build tool does not read. Rebuild the assembly with the build tool's version of AdamE.Oahu. | Only here |
| `OAHU203` | An assembly, one of its attributes, or the signature it records for a contract, cannot be read. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU204` | An output folder the generator will not own: one that holds files and no marker of its own, one with another language's marker or a marker of a format it does not read, one a rail keeps it from, as the file system's root, or a path through a link the tool cannot follow, to the folder or to an input assembly. Two languages' output folders that are one folder, or one inside the other, are refused too. | [The native code generator](architecture.md#the-native-code-generator), [The Gradle module's build](architecture.md#the-gradle-modules-build) |
| `OAHU205` | The command line is not one the tool takes, or a run gives an emitter an option or a value it does not take, or leaves out an option it requires. | [The native code generator](architecture.md#the-native-code-generator), [Names](contracts.md#names) |
| `OAHU206` | The file system refuses to read, make, write, replace or delete a file or folder of an output folder. The message gives the path and the system's reason. | Only here |
| `OAHU207` | One assembly registers a contract more than once. A contract has one exporter, the one Oahu's generator writes for it: remove the others. | Only here |
| `OAHU208` | Two assemblies register one contract with different signatures: they were built from different versions of the contract, or one changed after it was built. Build each from the same version, or give only one of them. | Only here |
| `OAHU209` | The path of a file the generator would write in an output folder, or a folder on that path, holds something the generator did not write: a file, a folder or a link. Nothing is written. | Only here |
| `OAHU210` | **Warning.** An output folder holds files or links the generator did not write. It leaves them. | [The native code generator](architecture.md#the-native-code-generator) |
| `OAHU211` | An emitter failed. That is a bug of the emitter, not of a contract, and the language's files are not written. | Only here |
| `OAHU212` | A run asks for a language this build of the tool has no emitter for. | [The native code generator](architecture.md#the-native-code-generator) |
| `OAHU213` | The tool itself failed, with an exception it did not expect. That is its bug, not a contract's or an emitter's. | [The native code generator](architecture.md#the-native-code-generator) |
| `OAHU214` | The run was cancelled, as by Ctrl+C. The next run repairs what it had begun to write. | [The native code generator](architecture.md#the-native-code-generator) |

## The app's build: `OAHU215` to `OAHU229`

The build targets of `AdamE.Oahu.Build` report these, as [In an app's build](architecture.md#in-an-apps-build) and [The Gradle module's build](architecture.md#the-gradle-modules-build) say. `OAHU229` is the native code generator's own.

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU215` | The generator reported errors, which stops the build before the compiler, or stops `OahuCheckNative`; or it exited with no error of its own, as when the host cannot run it; or it, or the preview runner, is not where the targets look for it. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU216` | An `OahuNativeLanguage` item has no `Folder` or no `Name`, the `typescript` one has no `Folder` or has a `Name`, which it does not take, or the `kotlin` one has no `PreviewsFolder` though the app has preview captures; the app declares more than one `OahuSwiftPackage`, or one that is not a folder with a `Package.swift`; or it declares more than one `OahuGradleModule`, one without its `Package`, or one that is not a folder with a `build.gradle.kts` or a `build.gradle`. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU217` | `OahuCheckNative` found generated files that a build would change. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU218` | The project declares a Swift package and has no runtime identifier to build it for: it has neither a `RuntimeIdentifier` nor `RuntimeIdentifiers`, or it is a library with `RuntimeIdentifiers`, which the SDK never builds one by one. An app's outer build for several identifiers is accepted. Declare the package in the app's project, or build for one identifier. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU219` | **Warning.** The build is not on macOS, so it builds no Swift. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU220` | `OahuSwiftRuntimeFolder` is not set, or does not hold both of the runtime's XCFrameworks. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU221` | The app supports an iOS before 17, or an Android before API level 28, which the runtime does not. | [In an app's build](architecture.md#in-an-apps-build), [The Gradle module's build](architecture.md#the-gradle-modules-build) |
| `OAHU222` | The build's runtime identifier is not one the Swift package is built for. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU223` | xcodebuild could not build the Swift package. Each Swift error is the build's error at its file and line, without an ID; this one names the log. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU224` | `OahuBuildSwiftPackage` ran after the SDK read the app's native references, so the app would not embed its frameworks. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU225` | Two target frameworks' builds of one project generate into the same folder, and they can run at the same time. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU226` | The Gradle module is in no Gradle build, with no settings script in its folder or one above it, or that build has no Gradle wrapper. | [The Gradle module's build](architecture.md#the-gradle-modules-build) |
| `OAHU227` | `OahuAndroidMavenRepository` or `OahuAndroidVersion`, which `AdamE.Oahu.Android` sets, is not set, or the repository folder does not exist. | [The Gradle module's build](architecture.md#the-gradle-modules-build) |
| `OAHU228` | Gradle could not build the module, or handed back no AAR and POM. Each Kotlin error is the build's error at its file, line and column, without an ID; this one names the log. | [The Gradle module's build](architecture.md#the-gradle-modules-build) |
| `OAHU229` | A preview capture that no catalog can be generated from. The file cannot be read, is not JSON, is not the capture format or is of another version. Or a preview in it has a field of the wrong kind, an empty ID, a method name that a catalog cannot use as a case, or a stream whose value is not base64 or that is there twice. Or a preview is stale: it is of a contract the run does not have, or of another version of it. Or a preview does not have each state, editable and keyed list of its contract once, and no other stream. Or two previews have one ID. Most of these messages say to build the app again. | [Preview catalogs](architecture.md#preview-catalogs) |

## Generated names and paths: `OAHU230` to `OAHU234`

Each native emitter can report these as it plans its output. Each message starts with the language, as in `[swift]`.

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU230` | A name an emitter generates is one the scope it is declared in reserves, as a keyword or a name of the scope's own. | [Names](contracts.md#names), [Method names](contracts.md#method-names) |
| `OAHU231` | Two names an emitter generates in one scope are one name, as the scope compares names. So is a generated Kotlin name that is also the name of the app's screen function, and so are two previews of a Swift catalog whose IDs are one Swift string. | [Names](contracts.md#names), [Method names](contracts.md#method-names), [What generated Kotlin calls](architecture.md#what-generated-kotlin-calls), [Preview catalogs](architecture.md#preview-catalogs) |
| `OAHU232` | A generated source file's name has a stem of more than 200 characters. | Only here |
| `OAHU233` | Two output paths are one on a file system that ignores letter case, or one path is planned twice. | Only here |
| `OAHU234` | A part of an output path is a name that not every file system the generator writes for takes. The message says which part, and what a name may be. | Only here |

## Previews, the Gradle module's src, and app extensions: `OAHU260` to `OAHU266`

[App extensions](app-extensions.md) says how to add an extension without meeting the ones about extensions.

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU260` | The previews could not be captured: a fixture failed; the preview project is not built, or has no dependencies file; two preview projects build an assembly of one name; or the capture exited with no error of its own, wrote nothing, or was ended after `OahuPreviewTimeout`. | [When a fixture fails](previews.md#when-a-fixture-fails), [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU261` | A preview project is referenced without `ReferenceOutputAssembly="false"`. The message gives the line to write. | [Add a preview](previews.md#add-a-preview), [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU262` | A folder of the .NET build, `BaseIntermediateOutputPath`, `BaseOutputPath`, `IntermediateOutputPath`, `OutputPath` or `OutDir`, is the Gradle module's `src` folder or is inside it, so Gradle would build the .NET build's files into the module's AAR. The folders are compared ignoring letter case; two properties that are one folder give one message. Move the folder out of `src`. A module whose source sets point outside `src`, and a folder set apart from these five, such as `PublishDir`, are not checked. | [The Gradle module's build](architecture.md#the-gradle-modules-build) |
| `OAHU263` | `AdamE.Oahu.Build` and the app's host package, `AdamE.Oahu.iOS` or `AdamE.Oahu.macOS`, do not go together: a project builds a Swift package without the build targets of its host package, or with those of an older version, or with an `AdamE.Oahu.Build` older than its host package; or, for one of Oahu's runtime frameworks, `OahuRuntime` or `OahuSwiftUI`, the binaries that the app and its extensions would copy into the app's `Frameworks` folder are not all the same file contents, by the SHA-256 of the binary of the slice being copied. One source, or several with equal contents, is no error. The message names the host package, or the framework and each source by its project and folder. Reference both packages at one version in the app and in each app extension it embeds, or set `OahuSwiftRuntimeFolder` to one folder in all of them; and add the frameworks by hand, with `NativeReference`, in none of them, or in all of them from one folder. A copy that was signed again, stripped or thinned, or a runtime built again with another Xcode, counts as different. An extension built wholly with older packages whose runtime is byte-identical is not an error, and the app then does not clean its copy of that extension's Swift module. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU264` | The Swift packages of two projects whose frameworks the app embeds, as the app's own and an app extension's, have one module name, compared ignoring letter case. The app's `Frameworks` folder holds one framework of a name, and the last one copied would replace the other's files. Give each package a module of its own. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU265` | An app extension that builds a Swift package references `AdamE.Oahu.iOS` with `PrivateAssets` of `all` or `buildtransitive`, which keeps the package's build targets from the app that embeds it, so that app's build would not remove its copies of the extension's Swift frameworks before it copies them in. Remove `PrivateAssets` from the reference. The extension's build cannot see the app that embeds it, so an app that references `AdamE.Oahu.iOS` itself, which has the targets anyway, still gets the error; removing `PrivateAssets` changes nothing for it. An extension with no `OahuSwiftPackage`, or with `OahuSwift` set to `false`, is not checked. | [In an app's build](architecture.md#in-an-apps-build) |
| `OAHU266` | An iOS app that builds a Swift package references an app extension, a `ProjectReference` with `IsAppExtension="true"`, without excluding both its `compile` and its `runtime` assets. The extension's own references would become the app's, and the app would generate Swift for the extension's screens. Write `ExcludeAssets="compile;runtime"` on the reference, as the message shows. More assets may be excluded, or `all`, in any order and letter case, separated by semicolons. Only `ExcludeAssets` is read: `IncludeAssets` and `PrivateAssets` on the reference do not replace it. A reference with `ReferenceOutputAssembly="false"` is checked too, though NuGet leaves it out of the app's restore and nothing of the extension's reaches the app through it: write `ExcludeAssets` there as well, which changes nothing in that restore. An app with no `OahuSwiftPackage`, or with `OahuSwift` set to `false`, is not checked. | [In an app's build](architecture.md#in-an-apps-build) |

## The web host's build: `OAHU268`

The web host is on the `react` branch. `OAHU267` is the Blazor host's, on its own branch.

| ID | What is wrong | Rule |
| --- | --- | --- |
| `OAHU268` | A WebAssembly app that references `AdamE.Oahu.Web`, itself or through a library, sets `WasmEnableThreads` to `true`. The web host runs only on the single-threaded WebAssembly runtime, where every change to a view model and every call from the page is made on the browser's one thread, and it refuses to start on the other. Remove the property, or set it to `false`. Only the app's build is refused: a library that sets it, as through a `Directory.Build.props`, still builds. | [The web host](architecture.md#the-web-host) |

## Swift names: `OAHU300` to `OAHU304`

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU300` | The value of the option `module` is one no app module can have for the generated code: not an identifier, a Swift keyword, or a module generated code names. | [The native code generator](architecture.md#the-native-code-generator) |
| `OAHU301` | A type, or a contract's model, is named like a module generated code names, such as `Swift` or `Foundation`. | [Names](contracts.md#names) |
| `OAHU302` | A type, or a contract's model, is named `Self` or `Any`, which are Swift keywords, or `View`, the protocol every screen names. | [Names](contracts.md#names) |
| `OAHU303` | A record's field, an enum's member, a union's case, a stream or a method has the Swift name `self`. | [Names](contracts.md#names), [Method names](contracts.md#method-names) |
| `OAHU304` | A case of a keyed union has the Swift name `key`, the name of the row's key. | [Names](contracts.md#names) |

## Kotlin names and limits: `OAHU400` to `OAHU404`

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU400` | A class file the Kotlin compiler would write for a generated file has a name of more than 255 characters, though the source file's name fits. A union's case is the usual one: its class is named by the union and the case together. | [Names](contracts.md#names) |
| `OAHU401` | The run's Kotlin package is `com.adamessenmacher.oahu` or inside it, in any letter case. Those are Oahu's own packages. | [The native code generator](architecture.md#the-native-code-generator), [Names](contracts.md#names) |
| `OAHU402` | A file the Kotlin emitter would write for a type or a model has, before its first dot, a name Windows reserves for a device, such as `AUX`. It is refused on every system. | [Names](contracts.md#names) |
| `OAHU403` | A record's or a union case's data class would have a method of more than the 255 JVM parameter slots a method may have. | [Names](contracts.md#names) |
| `OAHU404` | More of something than the Kotlin emitter generates, because its class would pass a JVM limit or come near it: a model of more than 500 streams and members, an enum of more than 2,800 entries, a union of more than 1,900 cases or of more than 500 fields in its cases, a record or a case whose data class has a method descriptor or signature of more than 65,535 bytes, or a preview catalog that is too large. | [Names](contracts.md#names), [Preview catalogs](architecture.md#preview-catalogs) |

## Qt models

| ID | What it reports | Explained in |
| --- | --- | --- |
| `OAHU500` | A QML module name is empty or has an invalid part. Use a name such as `App.Screens`. | [Current limits](../tests/qt/README.md#current-limits) |

## Vala models

| ID | Problem | See |
| --- | --- | --- |
| `OAHU550` | The Vala namespace has a reserved or invalid part. Use a name such as `App.Screens`. | [GTK model generation](../tests/gtk/README.md#model-generation) |
| `OAHU551` | A preview ID or title contains U+0000. Remove the embedded NUL so the label fits in a Vala string. | [GTK previews](../tests/gtk/README.md#preview-alerts-on-gnome) |

## TypeScript: `OAHU600`

The TypeScript emitter is on the `react` branch. Its IDs are `OAHU600` to `OAHU649`.

| ID | What is wrong | Rule |
| --- | --- | --- |
| `OAHU600` | The value of the option `runtime`, which `--typescript-runtime` or the item's `Runtime` gives, is no bare module: it is empty, longer than 200 characters, starts with `.` or `/` as a path does, or has a character other than an ASCII letter or digit, `@`, `/`, `.`, `_`, `~`, `#` or `-`. | [The native code generator](architecture.md#the-native-code-generator) |
