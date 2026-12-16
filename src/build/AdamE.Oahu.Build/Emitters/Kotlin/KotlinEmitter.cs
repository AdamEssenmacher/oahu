using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The Kotlin emitter: it generates, into one package that a run names, a source file for each record, union and enum
/// the run's contracts use, each with its codec, as <see cref="KotlinValueTypes"/> says, and for each contract its
/// model, as <see cref="KotlinModel"/> says, and its screen provider, as <see cref="KotlinScreenProvider"/> says.
/// </summary>
/// <remarks>
/// <para>
/// It takes one option, <see cref="PackageOption"/>, which a run must give: the package of every file it generates. A
/// file is in its package's folders, as Kotlin tools expect, and is named after its type: <c>a/b/c/Point.kt</c> for a
/// type <c>Point</c> and the package <c>a.b.c</c>; a model's file after the contract's native name,
/// <c>a/b/c/Download.kt</c> for a contract <c>Download</c>; and a provider's in the fixed package's folders, under the
/// same output folder, <c>com/adamessenmacher/oahu/screens/DownloadScreenProvider.kt</c>.
/// </para>
/// <para>
/// <b>Names.</b> It declares in <see cref="NameTable"/> every name it generates from a contract, each in the scope
/// Kotlin declares it in, as <see cref="Emit"/> lists them: each type and its codec, <c>TCodec</c>, in the package; a
/// union's cases in the union; a record's or a case's fields; and an enum's entries. A scope whose names are class
/// files compares them ignoring letter case, as the disk a build writes them to may; an enum reserves the names Kotlin
/// gives every enum. A model's name is in the package, beside the types; its members, the properties of its streams and
/// the functions of its methods, a <c>Task</c> method's suspend form <c>awaitX</c> among them, in a scope of the model;
/// their JVM getters, setters and methods in another, which reserves what every JVM object has; and each method's
/// parameter in a scope of its method. The app's screen of a model, <c>NScreen</c>, is in the package too, and the
/// provider's class in the fixed package, which ignores letter case as a package does. A name is written with <see
/// cref="KotlinNames.Escaped"/> wherever it is declared or referred to. A type that two contracts both use, with one
/// signature line, is one declaration and one file. A file is generated only for a type whose names were all declared,
/// and a model only when its names were and every type its contract uses was generated.
/// </para>
/// <para>
/// A contract with previews in the run, captured from its C# preview fixtures, also has its preview catalog, as
/// <see cref="KotlinCatalog"/> says: <c>{Model}Previews.kt</c> in the package's folders, a name of the package as the
/// model's is, planned as a preview file, which the run writes to its previews folder, as the debug source set's.
/// </para>
/// </remarks>
internal sealed class KotlinEmitter : INativeEmitter
{
    /// <summary>The option that names the package of the generated files, such as <c>com.example.app</c>.</summary>
    internal const string PackageOption = "package";

    // The names Kotlin gives every enum class, which no entry can have, as Emit says.
    private static readonly ImmutableArray<string> EnumReserved = ["entries", "name", "ordinal"];

    /// <inheritdoc />
    public string Language => NativeLanguage.Kotlin.Name;

    /// <inheritdoc />
    public ImmutableArray<EmitterOption> Options { get; } =
    [
        new(PackageOption, Required: true, Validate: KotlinNames.PackageProblem),
    ];

    /// <inheritdoc />
    public void Emit(EmitContext context)
    {
        var package = context.Option(PackageOption)!;
        var directories = package.Split('.').ToImmutableArray();
        // The scopes the emitter declares names in. What a contract lets through is in the remarks of EmitContext's
        // contracts: every name is ASCII letters, digits and underscores and starts with a letter; a type's and a case's
        // name starts with an upper-case one, so it is never a Kotlin keyword, which are all lower-case; a field or an
        // enum member may start with either, so it may be a hard keyword, a soft one or any other word.
        //
        // - The package: every type, and each type's codec object, top-level classes. Their class files, T.class and
        //   TCodec.class, are in one folder, and so are those nested in them, T$C.class, so the scope compares ignoring
        //   letter case: Order beside Ordercodec is a clash with OrderCodec. Nothing reserved: a name the package
        //   generates that is also one generated code refers to, such as String or OahuReader, is imported under an
        //   alias, as KotlinImports says.
        // - A union: its cases, classes nested in it, T$C.class, so ignoring letter case too. Nothing reserved: Kotlin
        //   takes a nested class of any upper-case name, Companion and Key beside a row's key property included, and a
        //   case named as a type that another case holds hides that type only in the union's body, where it is aliased.
        // - A record or a case: its fields, JVM fields of one class, compared with letter case. Nothing reserved: a data
        //   class takes a property named as its own members, such as copy, component1, equals, hashCode or toString,
        //   and a hard keyword in backticks.
        // - An enum: its entries, static fields of one class, compared with letter case. Kotlin refuses an entry named
        //   entries, name or ordinal, the enum's own properties, even in backticks, and the codec reads E.entries, so
        //   the scope reserves them. Every other spelling compiles, values, valueOf, compareTo or Companion as they are.
        //   An entry that is a keyword of any kind is written in backticks, as KotlinNames.Entry says: the parser reads
        //   init and constructor there as declarations, and backticks never depend on which words it reads so.
        // - Fields are also written as value.field in codecs and passed by position, never by name; there, as where they
        //   are declared, only a hard keyword needs backticks, and a soft or modifier keyword or it is an identifier.
        // - Beside the names, the data class of a record or a case has two JVM limits: its widest method, copy$default,
        //   takes no more than 255 parameter slots, as KotlinValueTypes.ParameterSlots counts them, OAHU403; and, when it
        //   does, its methods' descriptors and signatures fit one constant of a class file each, as KotlinLimits.Constants
        //   spells them, OAHU404, one diagnostic for the data class whichever is longest.
        // - A codec object: only its own read and write, and private helpers, never a contract's name, and a value's
        //   fields are read through it as value.field. So no scope.
        // - A model: its class, N.class, in the package, beside the types. Its Kotlin members, the properties of its
        //   streams and the functions of its methods, compared with letter case: a hard keyword is in backticks, and every
        //   other word is an identifier there, as a property, a function and a parameter alike. Its JVM methods: each
        //   property's getter and an editable's setter, as Kotlin names them (KotlinNames.Getter and Setter), and each
        //   method, compared by name whatever their parameters and results. The compiler refuses only two of one name,
        //   parameters and result: an editable Title's setTitle(String) beside a method SetTitle(string), and a method
        //   Wait, Notify or NotifyAll beside Object's final wait(), notify() and notifyAll(); toString() and hashCode()
        //   need override. It compiles a state Title beside a method GetTitle, getTitle() of another result, and a state
        //   Class beside Object's getClass(), but a Java caller, and the next change of a type, would meet them, so the
        //   scope compares names alone and reserves every method of Object. Each method's parameter in a scope of its own.
        //   A Task method's suspend form, awaitX, as KotlinModel.AwaitedName builds it, is a function of the model and a
        //   JVM method, declared in both scopes after the contract's own names, so that a stream or a method of its name
        //   is told on the Task method: Kotlin would compile a property beside it and an overload of other parameters,
        //   awaitSave(times: Int) beside awaitSave(), but the scopes compare names alone, as for every method.
        //   The model's own members, _connection and _close, its helpers and nested classes, and the locals of what it
        //   generates start with an underscore, which no contract's name does; a property's backing field is the
        //   compiler's x$delegate. What the model calls on the runtime and Compose it calls in its nested classes, where
        //   no member of the model is in scope, or on an explicit receiver: a method named mutableStateOf or checkNotNull
        //   hides nothing.
        // - A model's preview, the nested class N.Preview: a function for each stream and method, set, update, on or emit
        //   and the contract's name with its first letter in upper case, compared with letter case; a keyed list has set
        //   and update. Two can have one name only if two of the contract's names do, as the prefixes differ in their
        //   first letter and each is followed by an upper-case one, and an editable's setX and onX differ, which the
        //   contracts' rules refuse too. A prefix and an upper-case letter never spell a keyword or a method of every JVM
        //   object, so nothing is reserved. Its parameters, value, settle, handler, rows and operations, and its locals
        //   are fixed names, which shadow any
        //   member of the model's of their spelling, as the preview calls nothing of the model's by a simple name. The
        //   nested classes Preview and Companion hide a type of the package of their names in the model's class, so the
        //   model's file imports such a type under an alias, as KotlinModel.NestedTypes says.
        // - A model's screen provider: the class NScreenProvider in the fixed package com.adamessenmacher.oahu.screens, a
        //   scope of its own that ignores letter case, as its class files are in one folder; the run's package is never
        //   that package or inside Oahu's, in any letter case, OAHU401. And the app's screen, NScreen, a function
        //   the app writes in the package, declared in the package scope so that no type or model takes its name, nor a
        //   name of other case, which is a function's file facade apart but is refused as a class's would be. The
        //   provider's file imports the model and the screen from the package, and every other name it refers to, which
        //   takes an alias when a provider of the run has its spelling. A model's member of the screen's name hides
        //   nothing, as the provider calls the screen in a lambda with no receiver. A model whose names fail, or whose
        //   screen or provider clashes, is not generated, and neither is its provider. A clash of the screen, which the
        //   app writes, with a type or a model is told as that, by the emitter, as the name table's message would call
        //   the screen a generated name.
        //
        // What an earlier failure skips, so that one problem is one diagnostic and costs no other declaration:
        // - A type's name clashes: its codec, its members and its JVM limit are not declared, nor its file planned.
        // - A type's or a model's file is named for a device, OAHU402: it is not generated, and declares nothing more,
        //   as a declaration past a size limit; a model whose types are not all generated is not generated either.
        // - A type is past a size limit, OAHU404: its codec, its members and its cases' OAHU403 and OAHU400 are not
        //   declared or checked, and it is not generated.
        // - A union case's name clashes: its fields and its JVM limit are not declared, and the union is not generated.
        // - A model's name clashes, with a type, another model or an app's screen: nothing more of the contract is.
        // - A model member's name clashes: its getter, setter, JVM method and parameter are not declared.
        // - A model is past its size limit, OAHU404: its members, screen and provider are not declared.
        // - A model's members fail: its preview's functions are not declared, and its screen and provider are not, so
        //   that a contract named as that screen keeps its model.
        // - A model that is not generated reserves its own name and nothing it derives, its screen or its provider, so that
        //   no later contract is refused for a screen or a provider that is not generated. It is not generated when: its
        //   name is an app's screen's or clashes, and then it reserves nothing more; a file of it or of its provider is
        //   named for a device, OAHU402; it is past its size limit, OAHU404; its members' names fail; a type it
        //   uses is not generated; its screen is a type's or a model's name; or its class files' names, or its
        //   provider's, are too long, OAHU400, which no name within the 200-character source filename stem reaches
        //   today. Its provider's name cannot clash, as OAHU401 keeps the providers' package from the run's.
        // - A model's methods take at most one value, and nothing it generates has a default, so no method of it takes
        //   more than four JVM parameter slots, the receiver, a long or a double, and a suspend form's continuation, and
        //   the 255-slot limit cannot be reached there; its holders' widest, _Editable's constructor, takes six.
        var packageScope = $"package {package}";
        context.Names.Open(packageScope, [], ignoreCase: true);

        // Every name the package generates is declared before any file is made, as each file's imports depend on them all.
        var generated = new HashSet<string>(StringComparer.Ordinal);
        var types = new List<(NamedTypeModel Type, ModelRef Origin)>();
        // The types and models the package scope holds, as it compares, so that a clash with the app's screen, which the
        // emitter does not generate, is told as that.
        var declaredTypes = new Dictionary<string, ModelRef>(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal);
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            // The kinds of the contract's types, which a data class's fields name, indexed once for all its types.
            var jvm = new JvmClass(package, contract.Stamp.Model.Types.ToDictionary(each => each.Name, each => each.Kind, StringComparer.Ordinal));
            foreach (var type in contract.Stamp.Model.Types)
            {
                if (seen.TryGetValue(type.Name, out var first) && first == type)
                    continue;
                seen.TryAdd(type.Name, type);

                // A type whose name clashes declares nothing more, so that one clash is one diagnostic.
                var origin = new ModelRef(contract, type.Name);
                if (!Declare(context, packageScope, type.Name, origin, generated))
                    continue;
                declaredTypes[type.Name] = origin;

                // A type of a device's name declares nothing more, as a type past a size limit, so that it is one diagnostic.
                if (DeviceNamed(context, origin, type.Name, "the C# type of that name", "the C# type",
                        KotlinClassFiles.Of(type).Select(each => each.Name).Prepend(new OutputPath(directories, type.Name, NativeLanguage.Kotlin.Extension).FileName)))
                {
                    continue;
                }

                // A type past a size limit declares nothing more, so that it is one diagnostic, not also its members'.
                if (KotlinLimits.Problem(type) is { } typeTooLarge)
                {
                    context.Report(KotlinRules.TooLarge, origin, typeTooLarge);
                    continue;
                }

                // A type whose codec or members clash is not checked for its class files' names, so that a clash is
                // one diagnostic, not also OAHU400 for the clashing cases.
                var declared = Declare(context, packageScope, type.Name + "Codec", origin, generated);
                declared &= DeclareMembers(context, package, contract, type, jvm);
                if (declared && ClassFilesFit(context, directories, origin, type.Name, KotlinClassFiles.Of(type).Select(each => (each.Name, each.Case))))
                    types.Add((type, origin));
            }
        }

        // A model is generated only when every type its contract uses is, as its file names them: the type itself, not
        // another of its name, which a clash generated in its place.
        var written = types.Select(each => each.Type).ToHashSet();
        var models = new List<(ContractModel Model, ModelRef Origin)>();
        var screensScope = $"package {KotlinScreenProvider.Package}";
        var screens = KotlinScreenProvider.Package.Split('.').ToImmutableArray();
        context.Names.Open(screensScope, [], ignoreCase: true);
        var providers = new HashSet<string>(StringComparer.Ordinal);
        var declaredModels = new Dictionary<string, ModelRef>(StringComparer.OrdinalIgnoreCase);
        var appScreens = new Dictionary<string, (string Name, string Model, ModelRef Origin)>(StringComparer.OrdinalIgnoreCase);
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var model = contract.Stamp.Model;
            var origin = new ModelRef(contract);
            if (appScreens.TryGetValue(model.NativeName, out var screen))
            {
                context.Report(EmitRules.NameClash, origin,
                    $"the generated name {model.NativeName} is, in package {package}, the name of the app's screen function too, " +
                    $"{ScreenSignature(screen.Name, screen.Model)}, which the provider generated for {screen.Origin} calls: rename one of the contracts");
                continue;
            }

            if (!Declare(context, packageScope, model.NativeName, origin, generated))
                continue;
            declaredModels[model.NativeName] = origin;

            // A model of a device's name is not generated and declares nothing more, as a model past its size limit.
            var provider = KotlinScreenProvider.ClassName(model.NativeName);
            if (DeviceNamed(context, origin, model.NativeName, $"the model of the C# contract interface {contract.Stamp.FullName}", "the contract interface",
                    KotlinClassFiles.Of(model).Concat(KotlinClassFiles.OfProvider(model))
                        .Prepend(new OutputPath(screens, provider, NativeLanguage.Kotlin.Extension).FileName)
                        .Prepend(new OutputPath(directories, model.NativeName, NativeLanguage.Kotlin.Extension).FileName)))
            {
                continue;
            }

            // A model past its size limit is not generated and declares nothing more, as a model whose names fail.
            if (KotlinLimits.Problem(model) is { } modelTooLarge)
            {
                context.Report(KotlinRules.TooLarge, origin, modelTooLarge);
                continue;
            }

            // A model whose names fail is not generated, and declares neither its screen nor its provider, so that one
            // failure is one diagnostic and no other contract loses its model to it.
            if (!DeclareModel(context, $"{package}.{model.NativeName}", contract))
                continue;

            // A model whose types are not all generated is not generated either, as its file names them: it declares
            // neither its screen nor its provider, as a model whose names fail, and its types' diagnostics are the
            // run's.
            if (!model.Types.All(written.Contains))
                continue;

            // The app's screen, in the package, and the provider, in the fixed package, which OAHU401 keeps apart from
            // the run's, in any letter case. A type or a model of the screen's name is told as a clash with the screen
            // the provider calls, which the app writes.
            var screenName = KotlinScreenProvider.ScreenName(model.NativeName);
            var holder = declaredTypes.TryGetValue(screenName, out var type)
                ? $"type {type.Type}, generated for {type with { Type = null }}: rename the contract or the type"
                : declaredModels.TryGetValue(screenName, out var other)
                    ? $"the model generated for {other}: rename one of the contracts"
                    : null;
            if (holder is not null)
            {
                context.Report(EmitRules.NameClash, origin,
                    $"the app's screen function, {ScreenSignature(screenName, model.NativeName)}, which the generated provider calls, " +
                    $"has, in package {package}, the name of {holder}");
                continue;
            }

            // A model or a provider whose class files' names are too long, OAHU400, is not generated either, and declares
            // neither its screen nor its provider; both are checked, so that each is told.
            var fits = ClassFilesFit(context, directories, origin, model.NativeName, KotlinClassFiles.Of(model).Select(name => (name, (string?)null)));
            fits &= ClassFilesFit(
                context, screens, origin, provider,
                KotlinClassFiles.OfProvider(model).Select(name => (name, (string?)null)));
            if (!fits)
                continue;

            // The provider before the screen, so that a model whose provider is not declared declares no screen; and the
            // screen is one a later contract is told about only once the provider that calls it is declared. Neither
            // declaration fails here: the providers' scope holds only providers, each of a model whose name is unique in
            // the package ignoring case; a type or a model of the screen's name is told above, and every other name of
            // the package ends in a word of its own, Codec or ScreenProvider.
            if (!Declare(context, screensScope, provider, origin, providers))
                continue;
            if (!Declare(context, packageScope, screenName, origin, generated))
                continue;
            appScreens[screenName] = (screenName, model.NativeName, origin);
            models.Add((model, origin));
        }

        // The preview catalog of each generated model whose contract has previews, in the package, beside the types and
        // the models, and so declared before any file is made; its entries, each a preview's method's name as an enum's
        // entry, compared with letter case, which cannot be a name the enum has.
        var catalogs = new List<(ContractModel Model, ModelRef Origin, List<(CapturedPreview Preview, string Case)> Cases)>();
        foreach (var (model, origin) in models)
        {
            var previews = context.Previews.Where(preview => ReferenceEquals(preview.Contract, origin.Contract)).ToList();
            if (previews.Count == 0)
                continue;
            var name = KotlinCatalog.Name(model.NativeName);
            if (!context.Names.Declare(packageScope, name, origin, $"the preview catalog of contract {model.NativeName}"))
                continue;
            generated.Add(name);
            if (context.CatalogCases(origin, $"{package}.{name}", previews, entry => entry, KotlinCatalog.Reserved) is not { } cases)
                continue;
            if (KotlinCatalog.Check(model, cases) is { } catalogTooLarge)
                context.Report(KotlinRules.TooLarge, origin, catalogTooLarge);
            else
                catalogs.Add((model, origin, cases));
        }

        foreach (var (type, origin) in types)
            context.AddFile(new OutputPath(directories, type.Name, NativeLanguage.Kotlin.Extension), origin, KotlinValueTypes.Source(package, generated, type));
        foreach (var (model, origin) in models)
        {
            context.AddFile(new OutputPath(directories, model.NativeName, NativeLanguage.Kotlin.Extension), origin, KotlinModel.Source(package, generated, model));
            context.AddFile(
                new OutputPath(screens, KotlinScreenProvider.ClassName(model.NativeName), NativeLanguage.Kotlin.Extension),
                origin,
                KotlinScreenProvider.Source(package, providers, model));
        }

        foreach (var (model, origin, cases) in catalogs)
        {
            context.AddPreviewFile(
                new OutputPath(directories, KotlinCatalog.Name(model.NativeName), NativeLanguage.Kotlin.Extension),
                origin,
                KotlinCatalog.Source(package, generated, model, cases));
        }
    }

    // Whether a file the emitter would write for a declaration, its source file or a class file, is, before its first
    // dot, a name Windows reserves for a device, OAHU402, on every system. The first such file is the one told.
    private static bool DeviceNamed(EmitContext context, ModelRef origin, string name, string what, string rename, IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            if (KotlinClassFiles.DeviceName(file) is not { } device)
                continue;
            context.Report(
                KotlinRules.DeviceName,
                origin,
                $"the Kotlin class {name}, {what}, " +
                (file.EndsWith(".class", StringComparison.Ordinal) ? "compiles to the class file " : "is written to the source file ") +
                $"{file}, whose name before its first dot is {device}, a name Windows reserves for a device: a build on Windows " +
                "may not be able to write it, as one on Windows Server 2022 could not write AUX.class; so that a contract builds the " +
                $"same everywhere, the Kotlin emitter refuses each such name on every system, in any letter case; rename {rename}");
            return true;
        }

        return false;
    }

    // Whether every class file a generated file compiles to has a name a build can write, OAHU400. A name whose source
    // file's stem is too long is the core's OAHU232, on the file, and its class files are not checked, so that one long
    // name is one diagnostic; what is left is a union's case, whose class file is the union's name and the case's.
    private static bool ClassFilesFit(
        EmitContext context, ImmutableArray<string> directories, ModelRef origin, string stem, IEnumerable<(string Name, string? Case)> classes)
    {
        if (new OutputPath(directories, stem, NativeLanguage.Kotlin.Extension).FileStem.Length > NativeSourceWriter.MaxFileStemLength)
            return true;
        var fit = true;
        foreach (var (name, @case) in classes.Where(each => each.Name.Length > KotlinClassFiles.MaxNameLength))
        {
            fit = false;
            context.Report(
                KotlinRules.ClassFileNameTooLong,
                @case is null ? origin : origin with { Members = ImmutableArray.Create(@case) },
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"the class file {name} has a name of {name.Length} characters, and a build writes class files to a folder, " +
                    $"where a file's name has at most {KotlinClassFiles.MaxNameLength}: ") +
                (@case is null
                    ? "shorten the name"
                    : string.Create(CultureInfo.InvariantCulture, $"shorten the union's or the case's name, which together have at most {KotlinClassFiles.MaxNameLength - 7}")));
        }

        return fit;
    }

    // What every JVM object has, which no method or accessor of a model can be.
    private static readonly ImmutableArray<string> ObjectMethods =
        ["clone", "equals", "finalize", "getClass", "hashCode", "notify", "notifyAll", "toString", "wait"];

    // The Kotlin members of a model, its JVM methods and each method's parameter, as Emit says. A member whose own name
    // clashes declares nothing more, its getter, setter, JVM method or parameter, so that one clash is one diagnostic,
    // as a type's does.
    private static bool DeclareModel(EmitContext context, string qualified, SetContract contract)
    {
        var model = contract.Stamp.Model;
        var members = $"model {qualified}";
        var jvm = $"the JVM methods of {qualified}";
        context.Names.Open(members, [], ignoreCase: false);
        context.Names.Open(jvm, ObjectMethods, ignoreCase: false);
        var declared = true;
        foreach (var stream in model.Streams)
        {
            var origin = new ModelRef(contract, Members: ImmutableArray.Create(stream.Name));
            var name = KotlinNames.Member(stream.Name);
            if (!context.Names.Declare(members, name, origin))
            {
                declared = false;
                continue;
            }

            declared &= context.Names.Declare(jvm, KotlinNames.Getter(name), origin);
            if (stream.Kind == StreamKind.Editable)
                declared &= context.Names.Declare(jvm, KotlinNames.Setter(name), origin);
        }

        var awaited = new List<MemberModel>();
        foreach (var method in model.Members.Where(member => member.Kind == MemberKind.Method))
        {
            var origin = new ModelRef(contract, Members: ImmutableArray.Create(method.Name));
            var name = KotlinNames.Member(method.Name);
            if (!context.Names.Declare(members, name, origin))
            {
                declared = false;
                continue;
            }

            var jvmDeclared = context.Names.Declare(jvm, name, origin);
            declared &= jvmDeclared;
            if (method.ReturnsTask && jvmDeclared)
                awaited.Add(method);
            if (method.Value is { } value)
            {
                var parameters = $"method {qualified}.{name}";
                context.Names.Open(parameters, [], ignoreCase: false);
                declared &= context.Names.Declare(parameters, KotlinNames.Member(value.Name), new ModelRef(contract, Members: ImmutableArray.Create(method.Name, value.Name)));
            }
        }

        // The suspend form of each Task method, awaitX, a function of the model and a JVM method of its own, declared after
        // every name of the contract, so that a stream or a method of its name keeps it and the Task method is the one
        // told, as the generated form. Only a method whose own names, as a member and as a JVM method, are declared
        // declares it, for one diagnostic.
        foreach (var method in awaited)
        {
            var origin = new ModelRef(contract, Members: ImmutableArray.Create(method.Name));
            var name = KotlinModel.AwaitedName(method.Name);
            var described = $"the suspend form of method {method.Name}";
            if (!context.Names.Declare(members, name, origin, described))
            {
                declared = false;
                continue;
            }

            declared &= context.Names.Declare(jvm, name, origin, described);
        }

        // The preview's functions, each its own JVM method, as the preview has no property. Two of the contract's names that
        // clash as members clash in the preview too, so the preview is declared only when the members are, for one
        // diagnostic; uRLString and URLString clash in the preview alone, setURLString.
        if (!declared)
            return false;
        var preview = $"preview {qualified}.Preview";
        context.Names.Open(preview, [], ignoreCase: false);
        foreach (var (name, member) in KotlinModel.PreviewNames(model))
            declared &= context.Names.Declare(preview, name, new ModelRef(contract, Members: ImmutableArray.Create(member)));

        return declared;
    }

    // The app's screen function as the provider calls it.
    private static string ScreenSignature(string screen, string model) => $"@Composable fun {screen}(model: {model})";

    private static bool Declare(EmitContext context, string scope, string name, ModelRef origin, HashSet<string> generated)
    {
        if (!context.Names.Declare(scope, name, origin))
            return false;
        generated.Add(name);
        return true;
    }

    // The fields of a record, the cases of a union and the fields of each, and the members of an enum, each in the
    // scope of what declares them, in the spelling generated code gives them. The JVM class given is the contract's, of
    // no name, built once for its types: a record's or a case's data class takes its own name with it.
    private static bool DeclareMembers(EmitContext context, string package, SetContract contract, NamedTypeModel type, JvmClass jvm)
    {
        var qualified = $"{package}.{type.Name}";
        var declared = true;
        switch (type.Kind)
        {
            case NamedKind.Record:
                declared &= DeclareFields(context, $"record {qualified}", contract, type.Name, [], type.Fields);
                declared &= FitsTheJvm(context, $"record {type.Name}", jvm with { Name = type.Name }, new ModelRef(contract, type.Name), type.Fields);
                break;
            case NamedKind.Union:
                var scope = $"union {qualified}";
                context.Names.Open(scope, [], ignoreCase: true);
                foreach (var @case in type.Cases)
                {
                    // A case whose name clashes declares nothing more, as a type and a member do.
                    if (!context.Names.Declare(scope, @case.Name, new ModelRef(contract, type.Name, ImmutableArray.Create(@case.Name))))
                    {
                        declared = false;
                        continue;
                    }

                    declared &= DeclareFields(context, $"case {qualified}.{@case.Name}", contract, type.Name, [@case.Name], @case.Fields);
                    declared &= FitsTheJvm(
                        context,
                        $"case {@case.Name} of union {type.Name}",
                        jvm with { Name = $"{type.Name}${@case.Name}" },
                        new ModelRef(contract, type.Name, ImmutableArray.Create(@case.Name)),
                        @case.Fields);
                }

                break;
            case NamedKind.Enum:
                var entries = $"enum {qualified}";
                context.Names.Open(entries, EnumReserved, ignoreCase: false);
                foreach (var member in type.Members)
                    declared &= context.Names.Declare(entries, member, new ModelRef(contract, type.Name, ImmutableArray.Create(member)));
                break;
        }

        return declared;
    }

    // A data class's name in the package, and the kinds of the types its fields may name.
    private sealed record JvmClass(string Package, IReadOnlyDictionary<string, NamedKind> Kinds, string Name = "");

    // Whether the data class of a record or a case has no method of more parameter slots than the JVM loads, OAHU403, and
    // no descriptor or signature longer than one constant of a class file, OAHU404; if it has, that is reported, once,
    // and the type is not generated.
    private static bool FitsTheJvm(EmitContext context, string what, JvmClass jvm, ModelRef origin, EquatableArray<FieldModel> fields)
    {
        var slots = KotlinValueTypes.ParameterSlots(fields);
        if (slots <= KotlinValueTypes.MaxParameterSlots)
        {
            if (KotlinLimits.Problem(what, $"{jvm.Package.Replace('.', '/')}/{jvm.Name}", jvm.Package, jvm.Kinds, fields) is not { } tooLong)
                return true;
            context.Report(KotlinRules.TooLarge, origin, tooLong);
            return false;
        }

        context.Report(KotlinRules.TooManyParameterSlots, origin,
            string.Create(
                CultureInfo.InvariantCulture,
                $"the data class of {what}, of {fields.Length} fields, has a copy$default of {slots} JVM parameter slots, " +
                $"more than the {KotlinValueTypes.MaxParameterSlots} a method may have; a non-null long or double field takes two: ") +
            "move some fields into a record of their own");
        return false;
    }

    private static bool DeclareFields(
        EmitContext context, string scope, SetContract contract, string type, ImmutableArray<string> path, EquatableArray<FieldModel> fields)
    {
        context.Names.Open(scope, [], ignoreCase: false);
        var declared = true;
        foreach (var field in fields)
            declared &= context.Names.Declare(scope, KotlinNames.Member(field.Name), new ModelRef(contract, type, path.Add(field.Name)));
        return declared;
    }
}
