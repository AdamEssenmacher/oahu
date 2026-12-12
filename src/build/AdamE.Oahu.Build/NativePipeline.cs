using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>
/// The emitters compiled into this build of the tool, by language. None yet: the Swift emitter joins with milestone 9
/// of the roadmap and the Kotlin emitter with milestone 16, each as one entry here. Until then a run that asks for a
/// language is <see cref="NativeRules.NoEmitter"/>.
/// </summary>
internal static class NativeEmitters
{
    /// <summary>Each language's emitter, made new for each run.</summary>
    internal static readonly ImmutableSortedDictionary<string, Func<INativeEmitter>> All =
        ImmutableSortedDictionary.Create<string, Func<INativeEmitter>>(StringComparer.Ordinal);
}

/// <summary>One language a run generates: its name, the absolute path of its owned folder, and its emitter's options.</summary>
/// <param name="Language">The language, as <see cref="NativeLanguage.Name"/>.</param>
/// <param name="Folder">The owned folder's absolute path.</param>
/// <param name="Options">The emitter's options, by name.</param>
internal sealed record LanguageRequest(string Language, string Folder, ImmutableSortedDictionary<string, string> Options);

/// <summary>What one run of the tool does: the assemblies it reads, the languages it generates, and whether it only checks.</summary>
/// <param name="Assemblies">The input assemblies' absolute paths.</param>
/// <param name="Languages">The languages, each once.</param>
/// <param name="Check">Whether the run checks that each folder is current, and writes nothing.</param>
internal sealed record PipelineRequest(EquatableArray<string> Assemblies, EquatableArray<LanguageRequest> Languages, bool Check);

/// <summary>
/// What a run gives: its exit code, its diagnostics, and the lines it prints, each one line.
/// </summary>
/// <param name="ExitCode">0 when it succeeded; 1 when it checked and a folder is not current; 2 for any error.</param>
/// <param name="Diagnostics">The diagnostics, in the order <see cref="NativePipeline"/> gives.</param>
/// <param name="Lines">
/// When it wrote, one summary line for each language; when it checked, one line for each difference, or one summary
/// line for a language whose folder is current; none when there is an error.
/// </param>
internal sealed record PipelineResult(int ExitCode, EquatableArray<NativeDiagnostic> Diagnostics, EquatableArray<string> Lines);

/// <summary>
/// The native code generator's pipeline: the input assemblies are read into one checked set of contracts, each language's
/// emitter plans its files, every plan is checked against its folder, and only then, when no language has an error, is
/// any folder written.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing is written on an error.</b> A run plans every language before it writes any: it reads the set
/// (<see cref="ContractSet.Read(IEnumerable{string}, CancellationToken)"/>), runs each emitter
/// (<see cref="EmitContext.Run"/>), and checks each plan against its folder with <see cref="OwnedFolder.Check"/>, which
/// changes nothing and finds what would refuse the write: a folder the tool will not own, a planned path taken by a
/// user's file. Two languages' folders that are one folder, or one inside the other, are refused first, as each write
/// would refuse the other's marker. Any error so far, of any language, and no folder is touched; otherwise each language
/// is written in turn. A write can still fail on the disk, as when a file is locked: that is
/// <see cref="NativeRules.FileSystemFailure"/>, and the next run repairs what was written.
/// </para>
/// <para>
/// <b>Diagnostics</b>, in this order: a language with no emitter, by language; two folders that overlap; the set's; then
/// each language's, in ordinal order of the language, its emitter's first and then its folder's. Each is one line.
/// </para>
/// <para>
/// <b>Lines</b>, in ordinal order of the language. Written: <c>swift: 3 written, 1 deleted, 9 unchanged in /abs/out</c>.
/// Checked: <c>swift: missing /abs/out/Board.swift</c>, one for each difference, in ordinal order of its relative path,
/// or <c>swift: current, 12 files in /abs/out</c>.
/// </para>
/// <para>
/// The pipeline takes absolute paths only: the command line resolves a relative path against the current folder, once.
/// It reads no environment, and its emitters are pure; the same assemblies and request give the same diagnostics, lines
/// and files.
/// </para>
/// </remarks>
internal static class NativePipeline
{
    /// <summary>Runs the request with the emitters compiled into the tool.</summary>
    internal static PipelineResult Run(PipelineRequest request, CancellationToken cancellationToken = default) =>
        Run(request, NativeEmitters.All, cancellationToken);

    /// <summary>Runs the request with the emitters given, by language: a test gives fake ones.</summary>
    /// <exception cref="ArgumentException">No assembly or no language, a path that is not absolute, or a language twice.</exception>
    /// <exception cref="OperationCanceledException">The token is cancelled.</exception>
    internal static PipelineResult Run(
        PipelineRequest request, IReadOnlyDictionary<string, Func<INativeEmitter>> emitters, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var languages = request.Languages.OrderBy(language => language.Language, StringComparer.Ordinal).ToList();
        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();

        foreach (var language in languages.Where(language => !emitters.ContainsKey(language.Language)))
        {
            diagnostics.Add(Error(NativeRules.NoEmitter,
                $"[{language.Language}] this build of the tool has no {language.Language} emitter, so it cannot generate the " +
                $"{language.Language} output for {language.Folder}. Leave the {language.Language} output out of the run, or " +
                "use a build of AdamE.Oahu.Build that has its emitter."));
        }

        diagnostics.AddRange(Overlaps(languages));

        var set = ContractSet.Read(request.Assemblies, cancellationToken);
        diagnostics.AddRange(set.Diagnostics);

        var planned = new List<(LanguageRequest Language, Emitted Emitted, FolderResult Checked)>();
        foreach (var language in languages.Where(language => emitters.ContainsKey(language.Language)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var emitted = EmitContext.Run(emitters[language.Language](), set, language.Options, cancellationToken);
            diagnostics.AddRange(emitted.Diagnostics);
            if (emitted.HasErrors)
                continue;

            var checkedFolder = OwnedFolder.Check(language.Folder, language.Language, emitted.Files, request.Assemblies, cancellationToken);
            planned.Add((language, emitted, checkedFolder));
        }

        if (request.Check || diagnostics.Any(IsError) || planned.Any(each => each.Checked.HasErrors))
        {
            foreach (var each in planned)
                diagnostics.AddRange(each.Checked.Diagnostics);
            if (diagnostics.Any(IsError))
                return new PipelineResult(2, diagnostics.ToImmutable(), []);

            var differences = planned.SelectMany(each => CheckLines(each.Language, each.Emitted, each.Checked)).ToImmutableArray();
            return new PipelineResult(planned.Any(each => !each.Checked.IsCurrent) ? 1 : 0, diagnostics.ToImmutable(), differences);
        }

        var lines = ImmutableArray.CreateBuilder<string>();
        foreach (var (language, emitted, _) in planned)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var written = OwnedFolder.Write(language.Folder, language.Language, emitted.Files, request.Assemblies, cancellationToken);
            diagnostics.AddRange(written.Diagnostics);
            lines.Add(WriteLine(language, emitted, written));
        }

        return new PipelineResult(diagnostics.Any(IsError) ? 2 : 0, diagnostics.ToImmutable(), diagnostics.Any(IsError) ? [] : lines.ToImmutable());
    }

    private static void Validate(PipelineRequest request)
    {
        if (request.Assemblies.IsEmpty)
            throw new ArgumentException("A run reads at least one assembly.", nameof(request));
        if (request.Languages.IsEmpty)
            throw new ArgumentException("A run generates at least one language.", nameof(request));
        if (request.Assemblies.Concat(request.Languages.Select(language => language.Folder)).FirstOrDefault(path => !Path.IsPathFullyQualified(path)) is { } relative)
            throw new ArgumentException($"The pipeline takes absolute paths, and {relative} is not one.", nameof(request));
        if (request.Languages.GroupBy(language => language.Language, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
            throw new ArgumentException($"The language {twice.Key} is asked for twice.", nameof(request));
    }

    // Two languages' folders that are one, or one inside the other, compared ignoring letter case as a file system may:
    // each write would find the other's marker and refuse, after the first had written.
    private static IEnumerable<NativeDiagnostic> Overlaps(List<LanguageRequest> languages)
    {
        for (var one = 0; one < languages.Count; one++)
        {
            for (var other = one + 1; other < languages.Count; other++)
            {
                var (a, b) = (Folder(languages[one].Folder), Folder(languages[other].Folder));
                if (!a.StartsWith(b, StringComparison.OrdinalIgnoreCase) && !b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                    continue;

                yield return Error(NativeRules.FolderRefused,
                    $"The {languages[one].Language} output folder {languages[one].Folder} and the {languages[other].Language} output " +
                    $"folder {languages[other].Folder} are {(a.Length == b.Length ? "one folder" : "one inside the other")}, and each " +
                    "language owns its folder whole. Give each language a folder of its own, beside the other's.");
            }
        }
    }

    // The folder's path with one separator at its end, so that a folder is not taken as inside one whose name it starts with.
    private static string Folder(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;

    private static IEnumerable<string> CheckLines(LanguageRequest language, Emitted emitted, FolderResult result)
    {
        if (result.Changes.IsEmpty)
        {
            yield return $"{language.Language}: current, {Count(emitted.Files.Length)} files in {language.Folder}";
            yield break;
        }

        foreach (var change in result.Changes)
            yield return $"{language.Language}: {change.Kind.ToString().ToLowerInvariant()} {Path.Join(language.Folder, change.Path.Replace('/', Path.DirectorySeparatorChar))}";
    }

    private static string WriteLine(LanguageRequest language, Emitted emitted, FolderResult result)
    {
        var files = emitted.Files.Select(file => file.Path.Relative).ToHashSet(StringComparer.Ordinal);
        var written = result.Changes.Count(change => change.Kind is FolderChangeKind.Missing or FolderChangeKind.Changed && files.Contains(change.Path));
        var deleted = result.Changes.Count(change => change.Kind == FolderChangeKind.Stale);
        return $"{language.Language}: {Count(written)} written, {Count(deleted)} deleted, {Count(files.Count - written)} unchanged in {language.Folder}";
    }

    private static bool IsError(NativeDiagnostic diagnostic) => diagnostic.Severity == NativeSeverity.Error;

    private static NativeDiagnostic Error(string id, string message) => new(id, NativeSeverity.Error, message, null);

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
}
