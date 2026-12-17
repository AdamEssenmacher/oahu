using System.Collections.Immutable;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>
/// What a diagnostic or a planned file of an emitter is about: a contract of the run's set, and in it a type, and in
/// that a short path of members; or, with no contract, the run itself, as a file every contract shares is.
/// </summary>
/// <param name="Contract">The contract, one of <see cref="EmitContext.Contracts"/>, or null for the run itself.</param>
/// <param name="Type">The name of a record, union or enum of the contract, or null for the contract itself.</param>
/// <param name="Members">
/// A path of names below the type or the contract, each one of the model's own: below a record, one of its fields;
/// below a union, one of its cases, and then one of that case's fields; below an enum, one of its members; and with no
/// type, below the contract, one of its streams, or one of its methods or edits, and then a method's value parameter.
/// Empty for the type or the contract itself. A context refuses any other path.
/// </param>
internal sealed record ModelRef(SetContract? Contract, string? Type = null, EquatableArray<string> Members = default)
{
    /// <summary>The run itself, of no contract: the origin of a diagnostic about no assembly.</summary>
    internal static readonly ModelRef Run = new(Contract: null);

    /// <summary>
    /// The reference as a message starts with it: <c>contract App.IScreenViewModel</c>, then <c>, type Pet</c>, then the
    /// members joined by dots, as in <c>, type Pet, Cat.Name</c> or <c>, Find.query</c>; empty for the run.
    /// </summary>
    public override string ToString()
    {
        if (Contract is null)
            return "";

        var text = new StringBuilder("contract ").Append(Contract.Stamp.FullName);
        if (Type is not null)
            text.Append(", type ").Append(Type);
        if (!Members.IsEmpty)
            text.Append(", ").AppendJoin('.', Members);
        return text.ToString();
    }
}

/// <summary>
/// What one emitter plans for a run: its language; the files, in ordinal order of their relative paths, each path
/// checked; and the diagnostics, in the order <see cref="INativeEmitter"/> gives.
/// </summary>
/// <param name="Language">The language's name.</param>
/// <param name="Files">The files whose paths no diagnostic refuses, their text with line feeds alone.</param>
/// <param name="Diagnostics">The options', the emitter's and the paths' diagnostics.</param>
/// <param name="PreviewFiles">
/// The files for the language's previews folder, of a language that writes its preview catalogs in a folder of their
/// own, checked as <paramref name="Files"/> are; empty for any other.
/// </param>
internal sealed record Emitted(
    string Language, EquatableArray<OutputFile> Files, EquatableArray<NativeDiagnostic> Diagnostics, EquatableArray<OutputFile> PreviewFiles = default)
{
    /// <summary>Whether any diagnostic is an error, which fails the run.</summary>
    internal bool HasErrors => Diagnostics.Any(diagnostic => diagnostic.Severity == NativeSeverity.Error);
}

/// <summary>
/// What an emitter is given for one run: the contracts, the options, the names it declares, and what takes the files it
/// plans and the diagnostics it reports. Only <see cref="Run"/> makes one, and once the emitter's
/// <see cref="INativeEmitter.Emit"/> returns, or throws, the context refuses every call.
/// </summary>
/// <remarks>
/// A diagnostic an emitter reports is an error of the run. Its message is the language in brackets, then what it is
/// about, then the emitter's own words: <c>[swift] contract App.IScreenViewModel, type Pet: the name …</c>, and it is
/// about the assembly of its contract, the first that registers it, or about none for the run itself.
/// </remarks>
internal sealed class EmitContext
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly NativeLanguage _language;
    private readonly IReadOnlyDictionary<string, string> _options;
    private readonly HashSet<string> _declared;
    private readonly HashSet<SetContract> _contracts;
    private readonly List<(OutputFile File, ModelRef Origin)> _files = [];
    private readonly List<(OutputFile File, ModelRef Origin)> _previewFiles = [];
    private readonly ImmutableArray<NativeDiagnostic>.Builder _diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();
    private bool _done;

    private EmitContext(
        NativeLanguage language, ImmutableArray<EmitterOption> declared, ContractSet contracts, IReadOnlyDictionary<string, string> options,
        IReadOnlyList<CapturedPreview> previews, CancellationToken cancellation)
    {
        _language = language;
        _declared = new HashSet<string>(declared.Select(option => option.Name), StringComparer.Ordinal);
        _options = options;
        _contracts = new HashSet<SetContract>(contracts.Contracts, ReferenceEqualityComparer.Instance);
        Contracts = contracts;
        Previews = previews.Where(preview => _contracts.Contains(preview.Contract)).ToImmutableArray();
        Cancellation = cancellation;
        Names = new NameTable(this);
    }

    /// <summary>The run's contracts, as <see cref="INativeEmitter"/> says an emitter may take them.</summary>
    internal ContractSet Contracts { get; }

    /// <summary>
    /// The previews captured from the app's fixtures, each of a contract of <see cref="Contracts"/>, in ordinal order of
    /// their IDs, which are unique: the emitter plans a catalog for each contract that has any.
    /// </summary>
    internal ImmutableArray<CapturedPreview> Previews { get; }

    /// <summary>The names the emitter declares, by scopes it opens, which report the names that clash or are reserved.</summary>
    internal NameTable Names { get; }

    /// <summary>Cancels the run; the emitter checks it between contracts and lets its exception go.</summary>
    internal CancellationToken Cancellation { get; }

    /// <summary>The emitter's language.</summary>
    internal NativeLanguage Language => _language;

    /// <summary>The value the run gives the option, which its validator took, or null for an option it does not give.</summary>
    /// <param name="name">The name of one of the emitter's options.</param>
    /// <exception cref="ArgumentException">A name that is not one of the emitter's options.</exception>
    internal string? Option(string name)
    {
        Live();
        if (!_declared.Contains(name))
            throw new ArgumentException($"\"{name}\" is not an option of the {_language.Name} emitter.", nameof(name));
        return _options.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>
    /// The cases of a catalog, each preview's method named by the language's rule, or null when a case is a name the
    /// catalog reserves or two previews have one case: each such problem is reported, naming the methods.
    /// </summary>
    internal List<(CapturedPreview Preview, string Case)>? CatalogCases(
        ModelRef origin, string catalog, IReadOnlyList<CapturedPreview> previews, Func<string, string> caseName,
        IReadOnlyList<string> reserved)
    {
        var cases = new List<(CapturedPreview Preview, string Case)>();
        var byCase = new Dictionary<string, CapturedPreview>(StringComparer.Ordinal);
        var usable = true;
        foreach (var preview in previews)
        {
            var @case = caseName(preview.Name);
            if (reserved.Contains(@case, StringComparer.Ordinal))
            {
                Report(EmitRules.ReservedName, origin,
                    $"the preview {preview.Source}, of ID \"{preview.Id}\", is the case {@case} of the preview catalog {catalog}, " +
                    $"which has a member {@case} of its own: rename the method");
                usable = false;
            }
            else if (byCase.TryGetValue(@case, out var first))
            {
                Report(EmitRules.NameClash, origin,
                    $"the previews {first.Source} and {preview.Source} are both the case {@case} of the preview catalog {catalog}: " +
                    "rename one of the methods");
                usable = false;
            }
            else
            {
                byCase.Add(@case, preview);
                cases.Add((preview, @case));
            }
        }

        return usable ? cases : null;
    }

    /// <summary>Reports an error that keeps what it is about from being generated.</summary>
    /// <param name="id">One of <see cref="EmitRules"/>, or one of the language's own range.</param>
    /// <param name="on">What it is about.</param>
    /// <param name="message">
    /// The emitter's words, which the message ends with: cut to their first 1,000 characters, and written on one line, as
    /// <see cref="NativeDiagnostic"/> says.
    /// </param>
    /// <exception cref="ArgumentException">
    /// An ID of neither range, or a reference to no contract of the set: an emitter's bug, which <see cref="Run"/> gives
    /// as <see cref="NativeRules.EmitterFailed"/>.
    /// </exception>
    internal void Report(string id, ModelRef on, string message)
    {
        Live();
        ArgumentNullException.ThrowIfNull(message);
        if (!IsEmitRule(id) && !_language.Owns(id))
        {
            throw new ArgumentException(
                $"{id} is not an ID an emitter reports: those are OAHU230 to OAHU259 and the {_language.Name} emitter's " +
                $"OAHU{_language.FirstRule} to OAHU{_language.LastRule}.", nameof(id));
        }

        Check(on, nameof(on));
        _diagnostics.Add(Diagnostic(id, on, Cut(message, MostReport)));
    }

    /// <summary>Plans a source file.</summary>
    /// <param name="path">Where it goes, with the language's extension. The core checks the rest of it.</param>
    /// <param name="origin">What it is generated from, which a diagnostic about its path names.</param>
    /// <param name="text">Its text, with any line breaks: the core writes them as line feeds.</param>
    /// <exception cref="ArgumentException">
    /// A path with another extension than the language's, a reference to no contract of the set, or a text that is not
    /// well-formed UTF-16: an emitter's bug, which <see cref="Run"/> gives as <see cref="NativeRules.EmitterFailed"/>.
    /// </exception>
    internal void AddFile(OutputPath path, ModelRef origin, string text) => Add(_files, path, origin, text);

    /// <summary>
    /// Plans a source file for the language's previews folder, a folder of its own beside the language's, as
    /// <see cref="AddFile"/> plans one for the language's folder.
    /// </summary>
    /// <param name="path">Where it goes in the previews folder.</param>
    /// <param name="origin">What it is generated from.</param>
    /// <param name="text">Its text.</param>
    internal void AddPreviewFile(OutputPath path, ModelRef origin, string text) => Add(_previewFiles, path, origin, text);

    private void Add(List<(OutputFile File, ModelRef Origin)> files, OutputPath path, ModelRef origin, string text)
    {
        Live();
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        if (path.Extension != _language.Extension)
            throw new ArgumentException($"A {_language.Name} source file has the extension {_language.Extension}, and not \"{path.Extension}\".", nameof(path));
        Check(origin, nameof(origin));
        try
        {
            Utf8.GetByteCount(text);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException($"The text of {path.Relative} is not well-formed UTF-16.", nameof(text), exception);
        }

        files.Add((new OutputFile(path, text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')), origin));
    }

    /// <summary>
    /// Runs the emitter over the set with the options: checks the options, and when none is refused, lets the emitter
    /// plan its files, then checks every planned path, as <see cref="INativeEmitter"/> says.
    /// </summary>
    /// <remarks>
    /// An emitter that throws, or that misuses the seam, which throws an <see cref="ArgumentException"/> or an
    /// <see cref="InvalidOperationException"/> where it does (a file of another language's extension, an ID of no range
    /// of its own, a reference to no contract of the set, a scope opened twice another way), has a bug, and the run gives
    /// <see cref="NativeRules.EmitterFailed"/> rather than crash: the emitter's own diagnostics so far, then that one,
    /// and no file. So does an emitter of no language, with two options of one name, or whose validator throws or
    /// refuses with an ID of no range of its own. Only the <see cref="OperationCanceledException"/> of a cancelled run
    /// leaves it; one of another token is a failure as any other exception is.
    /// </remarks>
    /// <param name="emitter">The emitter.</param>
    /// <param name="contracts">The run's contracts.</param>
    /// <param name="options">The options the run gives, by name.</param>
    /// <param name="cancellationToken">Cancels the run, before the emitter and while it runs.</param>
    /// <param name="previews">The previews captured from the app's fixtures, as <see cref="Previews"/> gives them, or none.</param>
    internal static Emitted Run(
        INativeEmitter emitter, ContractSet contracts, IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default,
        IReadOnlyList<CapturedPreview>? previews = null)
    {
        ArgumentNullException.ThrowIfNull(emitter);
        ArgumentNullException.ThrowIfNull(contracts);
        ArgumentNullException.ThrowIfNull(options);

        // The language is read once, on its own: a getter that throws is a failure too, and the failure's message then
        // names no language of the emitter's.
        string named;
        try
        {
            named = emitter.Language;
        }
        catch (Exception exception) when (!IsRunCancelled(exception, cancellationToken))
        {
            return Failed(Unknown, [], exception);
        }

        EmitContext? context = null;
        try
        {
            var language = NativeLanguage.Named(named);
            var declared = emitter.Options;
            if (declared.Select(option => option.Name).Distinct(StringComparer.Ordinal).Count() != declared.Length)
                throw new ArgumentException($"The {language.Name} emitter has two options of one name.", nameof(emitter));

            context = new EmitContext(language, declared, contracts, options, previews ?? [], cancellationToken);
            context.CheckOptions(declared);
            if (context._diagnostics.Count > 0)
                return new Emitted(language.Name, [], context._diagnostics.ToImmutable());

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                emitter.Emit(context);
            }
            finally
            {
                context._done = true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return context.Planned();
        }
        catch (Exception exception) when (!IsRunCancelled(exception, cancellationToken))
        {
            return Failed(context?._language.Name ?? (named is null ? Unknown : Bounded(named)), context?._diagnostics.ToImmutable() ?? [], exception);
        }
    }

    // The language a failure names when the emitter's cannot be read.
    private const string Unknown = "unknown";

    // The most characters of an exception's message a diagnostic gives.
    private const int MostMessage = 300;

    // The most characters of an emitter's own words a diagnostic gives: room for a sentence that names a few
    // generated names, and no more, so that a runaway message cannot fill a build's log.
    private const int MostReport = 1000;

    // Whether the exception is the run's own cancellation, which leaves the run: an OperationCanceledException of the
    // run's token, once that is cancelled. Any other, one of another token included, is the emitter's failure.
    private static bool IsRunCancelled(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException cancelled && cancellationToken.IsCancellationRequested && cancelled.CancellationToken == cancellationToken;

    // The failure, after the diagnostics reported before it, and no file. The exception's message is read once, and a
    // message that cannot be read is said to be so.
    private static Emitted Failed(string language, ImmutableArray<NativeDiagnostic> reported, Exception exception)
    {
        string message;
        try
        {
            message = Bounded(exception.Message);
        }
        catch (Exception)
        {
            message = "(its message cannot be read)";
        }

        return new Emitted(language, [], reported.Add(new NativeDiagnostic(
            NativeRules.EmitterFailed,
            NativeSeverity.Error,
            $"[{language}] the emitter failed: {exception.GetType().FullName}: {message}",
            null)));
    }

    // The first line of an exception's message: cut at its first line break, a carriage return, a line feed, U+0085,
    // U+2028 or U+2029, and to its first MostMessage characters. A diagnostic writes any other control character in it
    // as an escape.
    internal static string Bounded(string? text)
    {
        var line = (text ?? "").AsSpan();
        var end = line.IndexOfAny("\r\n\u0085\u2028\u2029");
        return Cut((end >= 0 ? line[..end] : line).ToString(), MostMessage);
    }

    // The text cut to its first most characters, one fewer when the cut would split a surrogate pair, with an ellipsis
    // when cut.
    private static string Cut(string text, int most)
    {
        if (text.Length <= most)
            return text;

        var cut = char.IsHighSurrogate(text[most - 1]) ? most - 1 : most;
        return string.Concat(text.AsSpan(0, cut), "\u2026");
    }

    // The options given that are none of the emitter's, a required option not given, and each value a validator
    // refuses, in ordinal order of the option's name.
    private void CheckOptions(ImmutableArray<EmitterOption> declared)
    {
        var byName = declared.ToDictionary(option => option.Name, StringComparer.Ordinal);
        foreach (var name in _options.Keys.Union(byName.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!byName.TryGetValue(name, out var option))
            {
                OptionError(NativeRules.OptionInvalid, $"the option {name} is not one the {_language.Name} emitter takes" +
                    (byName.Count == 0 ? ", which takes none" : $", which takes {string.Join(", ", byName.Keys.Order(StringComparer.Ordinal))}"));
                continue;
            }

            if (!_options.TryGetValue(name, out var value))
            {
                if (option.Required)
                    OptionError(NativeRules.OptionInvalid, $"the option {name} is required");
                continue;
            }

            if (option.Validate?.Invoke(value) is { } refused)
            {
                if (refused.Id != NativeRules.OptionInvalid && !_language.Owns(refused.Id))
                    throw new ArgumentException($"The {_language.Name} emitter's option {name} refuses a value with {refused.Id}, which is not an ID it reports.");
                OptionError(refused.Id, $"the option {name} cannot be \"{value}\": {refused.Message}");
            }
        }
    }

    private void OptionError(string id, string message) =>
        _diagnostics.Add(new NativeDiagnostic(id, NativeSeverity.Error, $"[{_language.Name}] {message}.", null));

    // The planned files in ordinal order of their paths, a path planned twice in the order it was added; each path a
    // file system does not take, and each that is one with a path before it, reported with what it was planned for.
    private Emitted Planned()
    {
        var found = new List<(string Path, NativeDiagnostic Diagnostic)>();
        var files = Checked(_files, found);
        var previewFiles = Checked(_previewFiles, found);
        _diagnostics.AddRange(found
            .OrderBy(each => each.Path, StringComparer.Ordinal)
            .ThenBy(each => each.Diagnostic.Message, StringComparer.Ordinal)
            .Select(each => each.Diagnostic));
        return new Emitted(_language.Name, files, _diagnostics.ToImmutable(), previewFiles);
    }

    // The files of one folder whose paths no problem refuses, each problem added to those found.
    private ImmutableArray<OutputFile> Checked(List<(OutputFile File, ModelRef Origin)> planned, List<(string Path, NativeDiagnostic Diagnostic)> found)
    {
        var usable = new List<(OutputFile File, ModelRef Origin)>();
        foreach (var (file, origin) in planned.OrderBy(each => each.File.Path.Relative, StringComparer.Ordinal))
        {
            var problems = file.Path.Problems().ToList();
            foreach (var (rule, problem) in problems)
                found.Add((file.Path.Relative, Diagnostic(rule, origin, problem + ".")));
            if (problems.Count == 0)
                usable.Add((file, origin));
        }

        var clashes = OutputPath.Clashes(usable.Select(each => each.File.Path.Relative).ToList()).ToDictionary(clash => clash.At);
        foreach (var (at, other, problem) in clashes.Values)
        {
            var first = usable[other].Origin;
            found.Add((usable[at].File.Path.Relative, Diagnostic(EmitRules.PathCollision, usable[at].Origin,
                $"{problem}, and planned before for {(first.Contract is null ? "the run itself" : first.ToString())}.")));
        }

        return usable.Where((_, at) => !clashes.ContainsKey(at)).Select(each => each.File).ToImmutableArray();
    }

    private NativeDiagnostic Diagnostic(string id, ModelRef on, string message) =>
        new(id, NativeSeverity.Error, on.Contract is null ? $"[{_language.Name}] {message}" : $"[{_language.Name}] {on}: {message}", on.Contract?.Assembly);

    /// <summary>Refuses a reference <see cref="Report"/> refuses, or any once the run has ended: for the name table.</summary>
    internal void Accept(ModelRef reference, string parameter)
    {
        Live();
        Check(reference, parameter);
    }

    // Refuses a reference to a contract that is not one of the set's own, a type or members with no contract, and a type
    // or a path of members the contract's model does not have, as ModelRef says.
    private void Check(ModelRef reference, string parameter)
    {
        ArgumentNullException.ThrowIfNull(reference, parameter);
        if (reference.Contract is null ? reference.Type is not null || !reference.Members.IsEmpty : !_contracts.Contains(reference.Contract))
            throw new ArgumentException("A reference is to a contract of the run's set, or to the run itself with no type or member.", parameter);
        if (reference.Contract is { } contract && !Has(contract.Stamp.Model, reference.Type, reference.Members))
            throw new ArgumentException($"Contract {contract.Stamp.FullName} has no {Named(reference)}.", parameter);
    }

    // What a reference names below its contract: "type Time", "Time.Hour", or "Find.query" with no type.
    private static string Named(ModelRef reference) =>
        reference.Type is { } type && reference.Members.IsEmpty
            ? $"type {type}"
            : string.Join('.', (reference.Type is null ? [] : new[] { reference.Type }).Concat(reference.Members));

    // Whether the model has the type and the path of members below it, or below the contract when there is no type.
    private static bool Has(ContractModel model, string? typeName, EquatableArray<string> members)
    {
        if (typeName is null)
        {
            return members.Length switch
            {
                0 => true,
                1 => model.Streams.Any(stream => stream.Name == members[0]) || model.Members.Any(member => member.Name == members[0]),
                2 => model.Members.Any(member => member.Name == members[0] && member.Value?.Name == members[1]),
                _ => false,
            };
        }

        var type = model.Types.FirstOrDefault(each => each.Name == typeName);
        if (type is null)
            return false;
        return (type.Kind, members.Length) switch
        {
            (_, 0) => true,
            (NamedKind.Record, 1) => type.Fields.Any(field => field.Name == members[0]),
            (NamedKind.Enum, 1) => type.Members.Contains(members[0]),
            (NamedKind.Union, 1) => type.Cases.Any(@case => @case.Name == members[0]),
            (NamedKind.Union, 2) => type.Cases.Any(@case => @case.Name == members[0] && @case.Fields.Any(field => field.Name == members[1])),
            _ => false,
        };
    }

    // Refuses every call once the emitter has returned or thrown.
    private void Live()
    {
        if (_done)
            throw new InvalidOperationException("The emitter's run has ended, and its context takes nothing more.");
    }

    private static bool IsEmitRule(string id) => NativeLanguage.Number(id) is >= 230 and <= 259;
}
