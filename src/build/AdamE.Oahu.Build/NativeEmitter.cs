using System.Collections.Immutable;
using System.Globalization;

namespace AdamE.Oahu.Build;

/// <summary>
/// A native language the generator emits: its name, as an emitter's <see cref="INativeEmitter.Language"/> and an owned
/// folder's marker name it; the extension of its source files; and the range of diagnostic IDs its emitter has to
/// itself, beside the range every emitter shares, <see cref="EmitRules"/>.
/// </summary>
/// <param name="Name">The name, in ASCII lower-case letters.</param>
/// <param name="Extension">The extension of every source file its emitter plans, with its dot.</param>
/// <param name="FirstRule">The first number of its own diagnostic IDs.</param>
/// <param name="LastRule">The last number of its own diagnostic IDs.</param>
internal sealed record NativeLanguage(string Name, string Extension, int FirstRule, int LastRule)
{
    /// <summary>Swift: <c>.swift</c> files, and IDs <c>OAHU300</c> to <c>OAHU349</c>.</summary>
    internal static readonly NativeLanguage Swift = new("swift", ".swift", 300, 349);

    /// <summary>Kotlin: <c>.kt</c> files, and IDs <c>OAHU400</c> to <c>OAHU449</c>.</summary>
    internal static readonly NativeLanguage Kotlin = new("kotlin", ".kt", 400, 449);

    /// <summary>Qt C++ headers for QML models.</summary>
    internal static readonly NativeLanguage Qt = new("qt", ".h", 500, 549);

    /// <summary>TypeScript: <c>.ts</c> files, and IDs <c>OAHU600</c> to <c>OAHU649</c>.</summary>
    internal static readonly NativeLanguage TypeScript = new("typescript", ".ts", 600, 649);

    /// <summary>Vala models for GTK and GLib.</summary>
    internal static readonly NativeLanguage Vala = new("vala", ".vala", 550, 599);

    /// <summary>Every language, in ordinal order of its name.</summary>
    internal static readonly IReadOnlyList<NativeLanguage> All = [Kotlin, Qt, Swift, TypeScript, Vala];

    /// <summary>The language of the name.</summary>
    /// <exception cref="ArgumentException">A name that is no language's.</exception>
    internal static NativeLanguage Named(string name) =>
        All.FirstOrDefault(language => language.Name == name) ??
        throw new ArgumentException($"\"{name}\" is not a language the generator emits: {string.Join(", ", All.Select(language => language.Name))}.", nameof(name));

    /// <summary>Whether the ID is one of the language's own: <c>OAHU</c> and a number of its range, written with three digits.</summary>
    internal bool Owns(string id) => Number(id) is { } number && number >= FirstRule && number <= LastRule;

    /// <summary>The number of an ID written as <c>OAHU</c> and three digits, or null.</summary>
    internal static int? Number(string id) =>
        id.Length == 7 && id.StartsWith("OAHU", StringComparison.Ordinal) && id[4..].All(char.IsAsciiDigit)
            ? int.Parse(id[4..], CultureInfo.InvariantCulture)
            : null;
}

/// <summary>
/// An option an emitter takes for a run, such as the Swift module's name: its name, whether a run must give it, and
/// what tells a value it does not take.
/// </summary>
/// <param name="Name">The name, as a run gives it to the emitter, unique among the emitter's options.</param>
/// <param name="Required">Whether a run must give it. A run that does not is <see cref="NativeRules.OptionInvalid"/>.</param>
/// <param name="Validate">
/// What a value given is checked with: null for a value the emitter takes, or the ID of the diagnostic and its message,
/// without the language or the option's name, which the run adds. The ID is <see cref="NativeRules.OptionInvalid"/> or
/// one of the language's own. It is called once for each value given, before <see cref="INativeEmitter.Emit"/>, and is
/// pure as the emitter is. Null takes every value.
/// </param>
internal sealed record EmitterOption(string Name, bool Required, Func<string, (string Id, string Message)?>? Validate = null);

/// <summary>
/// What turns the contracts of a run into the source files of one native language: an emitter. It plans files and
/// reports diagnostics through the <see cref="EmitContext"/> it is given, and the core does all the rest: it checks the
/// options before the emitter runs, checks every planned path, orders the files, writes them as UTF-8 without a byte
/// order mark with line feeds, and writes or checks the folder, through <see cref="OwnedFolder"/>.
/// <see cref="EmitContext.Run"/> runs an emitter.
/// </summary>
/// <remarks>
/// <para>
/// <b>What an emitter may assume of <see cref="EmitContext.Contracts"/>.</b> Its contracts, the set's
/// <see cref="ContractSet.Contracts"/>, are in ordinal order of their native names, then of the names of the assemblies
/// that define them, then of their full names, and each is there once, however many assemblies register it. Each model
/// was read from the contract's signature, so a fact marked <c>CSharpOnly</c>, such as its namespace, is empty or false.
/// The signature's grammar holds: every name is ASCII letters, digits and underscores and starts with a letter, and the
/// name of a contract, a type or a case starts with an upper-case letter. And each contract breaks none of the rules
/// <see cref="ContractSet.Read(IEnumerable{string}, CancellationToken)"/> checks again, which its remarks list: the
/// shape's, <c>OAHU009</c>, <c>OAHU018</c>, <c>OAHU021</c>, <c>OAHU030</c>, <c>OAHU032</c>, <c>OAHU033</c> and
/// <c>OAHU037</c> as far as a model tells them; the graph's, <c>OAHU034</c>, <c>OAHU035</c>, <c>OAHU036</c>,
/// <c>OAHU048</c> and <c>OAHU050</c>; and the names', <c>OAHU022</c>, no two types of one contract with one name and no
/// type with the contract's native name, and <c>OAHU042</c>, a case's name. Across the set, <c>OAHU043</c> holds: no two
/// contracts have one native name, no type has another contract's native name, and two types of one name, compared
/// ignoring letter case and underscores, are one type, by one signature line, wherever a contract uses them.
/// </para>
/// <para>
/// Those rules compare the contract's own names. The names an emitter generates, in its language's casing, with words
/// of its own and beside its language's keywords and its runtime's names, can still clash, so it declares each name it
/// generates in <see cref="EmitContext.Names"/>, which reports a clash, once for each thing it generates in each scope:
/// a type two contracts share is declared once. Nor does it read anything from <see cref="ContractSet.Diagnostics"/>:
/// the set may have errors, and the contracts they left out are not in it; the run, and not the emitter, decides what
/// an error stops.
/// </para>
/// <para>
/// <b>What an emitter must not do.</b> It is pure: it reads nothing but its context and its own constants, and touches
/// no file, folder, console, environment variable, clock, time zone, current culture, thread or random number; two runs
/// on equal sets and options plan the same files with the same text and report the same diagnostics in the same order,
/// as a test runs each emitter to show. So it never depends on the order of a hash set or a dictionary it did not sort,
/// nor on threads finishing in an order, and it formats and compares text with the invariant culture or ordinally.
/// An interpolated string formats its numbers with the current culture, and no analyzer flags it: text with a number
/// in it is built with <c>string.Create(CultureInfo.InvariantCulture, $"…")</c>. The determinism test runs each
/// emitter under a culture with another minus sign and decimal separator, so that one written otherwise fails it.
/// </para>
/// <para>
/// It does not keep its context after <see cref="Emit"/> returns: the context then refuses every call. It reports what
/// a contract makes impossible to generate with <see cref="EmitContext.Report"/>, and does not throw for it. A throw is
/// an emitter's bug, and so is a call the context refuses with an exception, as a file of another language's extension
/// or a reference to a name the contract does not have: the run gives either as
/// <see cref="NativeRules.EmitterFailed"/>, after the diagnostics reported before it, and plans no file. It does not
/// catch the <see cref="OperationCanceledException"/> of <see cref="EmitContext.Cancellation"/>, which it checks
/// between contracts.
/// </para>
/// <para>
/// It writes text with any line breaks and lets the core write them as line feeds, and does not add a byte order mark.
/// It does not turn a name into a file's name for a device Windows reserves, nor check a path's length or a collision
/// of paths: <see cref="OutputPath"/> and the core do. A union case is in its union's file. Its source lives under the
/// folder <c>Emitters/</c> of the build project, in a namespace of its own under <c>AdamE.Oahu.Build.Emitters</c>,
/// where the culture analyzers are errors and a test looks for what it must not use.
/// </para>
/// <para>
/// <b>Order.</b> The core orders the planned files in ordinal order of their relative paths, whatever order they are
/// added in. The diagnostics are the options' first, in ordinal order of the option's name; then the emitter's, in the
/// order it reports them, which should follow the order of the contracts; then those of the planned paths, in ordinal
/// order of the path and then of the message.
/// </para>
/// </remarks>
internal interface INativeEmitter
{
    /// <summary>The language, by <see cref="NativeLanguage.Name"/>, such as <c>swift</c>.</summary>
    string Language { get; }

    /// <summary>The options it takes, each name once.</summary>
    ImmutableArray<EmitterOption> Options { get; }

    /// <summary>Plans the files of every contract of the context's set, and reports what keeps one from being generated.</summary>
    /// <param name="context">The run's contracts, options and names, and what takes the planned files and the diagnostics.</param>
    void Emit(EmitContext context);
}
