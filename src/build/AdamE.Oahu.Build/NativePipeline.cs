using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>
/// The emitters compiled into this build of the tool, by language: Kotlin's, of milestone 16 of the roadmap, and
/// Swift's, of milestone 9. A run that asks for a language with no entry here is
/// <see cref="NativeRules.NoEmitter"/>.
/// </summary>
internal static class NativeEmitters
{
    /// <summary>Each language's emitter, made new for each run.</summary>
    internal static readonly ImmutableSortedDictionary<string, Func<INativeEmitter>> All =
        ImmutableSortedDictionary.CreateRange<string, Func<INativeEmitter>>(
            StringComparer.Ordinal,
            [
                new(NativeLanguage.Kotlin.Name, () => new Emitters.Kotlin.KotlinEmitter()),
                new(NativeLanguage.Swift.Name, () => new Emitters.Swift.SwiftEmitter()),
            ]);
}

/// <summary>
/// One language a run generates: its name, the absolute path of its owned folder, its emitter's options, and the
/// absolute path of its previews folder, for a language that writes its preview catalogs in a folder of their own.
/// </summary>
/// <param name="Language">The language, as <see cref="NativeLanguage.Name"/>.</param>
/// <param name="Folder">The owned folder's absolute path.</param>
/// <param name="Options">The emitter's options, by name.</param>
/// <param name="PreviewsFolder">
/// The previews folder's absolute path, owned as the language's folder is, under the name
/// <see cref="NativePipeline.PreviewsName"/> of the language; or null, for a language that writes its catalogs in its own
/// folder or a run with no previews folder.
/// </param>
internal sealed record LanguageRequest(string Language, string Folder, ImmutableSortedDictionary<string, string> Options, string? PreviewsFolder = null);

/// <summary>
/// What one run of the tool does: the assemblies it reads, the languages it generates, and whether it only checks.
/// </summary>
/// <param name="Assemblies">The input assemblies' absolute paths.</param>
/// <param name="Languages">The languages, each once.</param>
/// <param name="Check">Whether the run checks that each folder is current, and writes nothing.</param>
/// <param name="References">
/// The absolute paths of assemblies read as the input assemblies are, which may register no contract: a build passes
/// every assembly a project references, most of which register none, and is warned of none of them.
/// </param>
/// <param name="Previews">The absolute paths of the preview capture files, as <see cref="PreviewCaptures"/> reads them.</param>
internal sealed record PipelineRequest(
    EquatableArray<string> Assemblies, EquatableArray<LanguageRequest> Languages, bool Check, EquatableArray<string> References = default,
    EquatableArray<string> Previews = default)
{
    /// <summary>Every assembly the run reads: the input assemblies, then the references.</summary>
    internal IEnumerable<string> Inputs => Assemblies.Concat(References);
}

/// <summary>
/// What a run gives: its exit code, its diagnostics, and the lines it prints, each one line.
/// </summary>
/// <param name="ExitCode">0 when it succeeded; 1 when it checked and a write would change a folder; 2 for any error.</param>
/// <param name="Diagnostics">The diagnostics, in the order <see cref="NativePipeline"/> gives.</param>
/// <param name="Lines">
/// When it wrote, one summary line for each language; when it checked, one line for each difference, or one summary
/// line for a language whose folder is current; none when there is an error.
/// </param>
internal sealed record PipelineResult(int ExitCode, EquatableArray<NativeDiagnostic> Diagnostics, EquatableArray<string> Lines)
{
    internal ImmutableArray<NativeChange> Changes { get; init; } = [];
}

internal sealed record NativeChange(string Path, string Change)
{
    internal static IEnumerable<NativeChange> From(string folder, FolderResult result) =>
        result.Changes.Select(change => new NativeChange(
            System.IO.Path.Join(folder, change.Path.Replace('/', System.IO.Path.DirectorySeparatorChar)),
            change.Kind switch
            {
                FolderChangeKind.Missing => "create",
                FolderChangeKind.Changed => "update",
                FolderChangeKind.Stale => "remove",
                _ => throw new ArgumentOutOfRangeException(nameof(result))
            }));
}

/// <summary>
/// The native code generator's pipeline: the input assemblies are read into one checked set of contracts, each language's
/// emitter plans its files, every plan is checked against its folder, and only then, when no language has an error, is
/// any folder written.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing is written on an error.</b> A run plans every language before it writes any: it reads the set
/// (<see cref="ContractSet.Read(IEnumerable{string}, CancellationToken)"/>), runs each emitter
/// (<see cref="EmitContext.Run"/>), and rehearses each write with <see cref="OwnedFolder.Rehearse"/>, which runs the
/// write's own steps up to its first change and finds what the write would refuse: a folder the tool will not own, a
/// planned path taken by a user's file. Two languages' folders that are one folder, or one inside the other, are refused
/// first, as each write would refuse the other's marker; each is resolved as the file system resolves it, every link
/// followed, so one folder reached by two paths is one. Any error of the set, an emitter or a rehearsal, refused or not,
/// and no folder is touched: an error a write would go on past, as a stale file of the tool's it cannot read, is one
/// no run can repair, so stopping loses nothing. Warnings stop nothing. Otherwise each language is written in turn. A check runs <see cref="OwnedFolder.Check"/> in
/// place of the rehearsal, and writes nothing.
/// </para>
/// <para>
/// <b>What can still be half done.</b> Whatever fails on the disk as it is written, which no rehearsal can see before it
/// is tried: a file locked or not writable, a full disk, a read-only mount. The write reports it and goes on with the
/// rest of its folder, and the other languages are written too; it is <see cref="NativeRules.FileSystemFailure"/>,
/// exit 2, and the next run repairs what was written. Two folders that are
/// one by a way the resolved paths do not show, as a bind mount, or two spellings the file system takes as one, as
/// Unicode forms on macOS, pass the overlap check: the second write then refuses, as it finds the first's marker, once
/// the first is written. Another process changing a folder during a run is not guarded against.
/// </para>
/// <para>
/// <b>Diagnostics</b>, in this order: a language with no emitter, by language; two folders that overlap; the set's,
/// but for a reference's <see cref="NativeRules.NoContracts"/>, and one of the tool's in their place when no assembly is
/// given and no reference registers a contract; then the preview captures', as <see cref="PreviewCaptures"/> gives them;
/// then each language's, in ordinal order of the language, its emitter's first and then its folders'. Each is one line.
/// </para>
/// <para>
/// <b>Previews.</b> The capture files' previews are joined to the set's contracts and given to each emitter, which plans a
/// catalog for each contract that has any. A language with a previews folder, as Kotlin's, writes its catalogs there, a
/// folder it owns as it owns its own, under <see cref="PreviewsName"/>, which is compared with the other folders for
/// overlap and checked, rehearsed and written with them; it is written also when it holds no catalog, so that a catalog
/// whose previews are gone is deleted.
/// </para>
/// <para>
/// <b>Lines</b>, in ordinal order of the language, each language's folder and then its previews folder. Written:
/// <c>swift: 3 written, 1 deleted, 9 unchanged in /abs/out</c>. Checked: <c>swift: missing /abs/out/Board.swift</c>, one
/// for each difference, in ordinal order of its relative path, or <c>swift: current, 12 files in /abs/out</c>.
/// </para>
/// <para>
/// The pipeline takes absolute paths only: the command line resolves a relative path against the current folder, once.
/// It reads no environment, and its emitters are pure; the same assemblies and request give the same diagnostics, lines
/// and files.
/// </para>
/// </remarks>
internal static class NativePipeline
{
    /// <summary>
    /// The name a language's previews folder is owned under, which its marker and the run's lines give: the language's
    /// name and <c>previews</c>, as <c>kotlinpreviews</c>.
    /// </summary>
    internal static string PreviewsName(string language) => language + "previews";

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

        diagnostics.AddRange(Overlaps(Folders(languages)));

        // A reference that registers no contract is what most of a build's references are, and is no warning; when none
        // of the run's assemblies registers one, one warning says so.
        // Of an assembly and a reference that is a copy of it, the assembly is the one kept, so a warning of its own is not
        // taken for the reference's.
        var set = ContractSet.Read(request.Inputs, request.Assemblies, cancellationToken);
        var quiet = request.References.Except(request.Assemblies, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        bool Quiet(NativeDiagnostic diagnostic) =>
            diagnostic.Id == NativeRules.NoContracts && diagnostic.Assembly is { } path && quiet.Contains(path);
        diagnostics.AddRange(set.Diagnostics.Where(diagnostic => !Quiet(diagnostic)));
        if (request.Assemblies.IsEmpty && set.Diagnostics.Count(Quiet) == set.Assemblies.Length)
        {
            diagnostics.Add(new NativeDiagnostic(
                NativeRules.NoContracts,
                NativeSeverity.Warning,
                $"None of the {set.Assemblies.Length} referenced assemblies registers a contract, so there is no native code to " +
                "generate. A contract is registered by the exporter Oahu's generator writes for it, in a project that " +
                "references AdamE.Oahu; reference that project.",
                null));
        }

        // The previews of the capture files, joined to the set's contracts.
        var (previews, previewDiagnostics) = PreviewCaptures.Read(request.Previews, set, cancellationToken);
        diagnostics.AddRange(previewDiagnostics);

        // Each language's emitter, and then, when it planned with no error, the check or the rehearsal of each of its
        // folders: its own, and its previews folder when it has one.
        var runs = new List<(LanguageRequest Language, Emitted Emitted, List<(string Name, string Folder, EquatableArray<OutputFile> Files, FolderResult? Result)> Folders)>();
        foreach (var language in languages.Where(language => emitters.ContainsKey(language.Language)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var emitted = EmitContext.Run(emitters[language.Language](), set, language.Options, cancellationToken, previews);
            var folders = new List<(string Name, string Folder, EquatableArray<OutputFile> Files, FolderResult? Result)> { (language.Language, language.Folder, emitted.Files, null) };
            if (language.PreviewsFolder is { } previewsFolder)
                folders.Add((PreviewsName(language.Language), previewsFolder, emitted.PreviewFiles, null));
            else if (!emitted.PreviewFiles.IsEmpty)
                throw new InvalidOperationException($"The {language.Language} emitter planned preview catalogs, and the run gives it no previews folder.");
            for (var at = 0; at < folders.Count; at++)
            {
                var (name, folder, files, _) = folders[at];
                folders[at] = (name, folder, files, emitted.HasErrors
                    ? null
                    : request.Check
                        ? OwnedFolder.Check(folder, name, files, request.Inputs, cancellationToken)
                        : OwnedFolder.Rehearse(folder, name, files, request.Inputs, cancellationToken));
            }

            runs.Add((language, emitted, folders));
        }

        var stop = request.Check || diagnostics.Any(IsError) || runs.Any(run => run.Folders.Any(folder => folder.Result is null || folder.Result.HasErrors));
        if (stop)
        {
            foreach (var run in runs)
                diagnostics.AddRange(run.Emitted.Diagnostics.Concat(run.Folders.SelectMany(folder => folder.Result?.Diagnostics ?? [])));
            if (diagnostics.Any(IsError))
                return new PipelineResult(2, diagnostics.ToImmutable(), []);

            var folders = runs.SelectMany(run => run.Folders).ToList();
            var differences = folders.SelectMany(folder => CheckLines(folder.Name, folder.Folder, folder.Files, folder.Result!)).ToImmutableArray();
            return new PipelineResult(folders.Any(folder => !folder.Result!.IsCurrent) ? 1 : 0, diagnostics.ToImmutable(), differences)
            {
                Changes = folders.SelectMany(folder => NativeChange.From(folder.Folder, folder.Result!)).ToImmutableArray()
            };
        }

        var changes = ImmutableArray.CreateBuilder<NativeChange>();
        var lines = ImmutableArray.CreateBuilder<string>();
        foreach (var (_, emitted, folders) in runs)
        {
            diagnostics.AddRange(emitted.Diagnostics);
            foreach (var (name, folder, files, _) in folders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var written = OwnedFolder.Write(folder, name, files, request.Inputs, cancellationToken);
                diagnostics.AddRange(written.Diagnostics);
                changes.AddRange(NativeChange.From(folder, written));
                lines.Add(WriteLine(name, folder, files, written));
            }
        }

        return new PipelineResult(diagnostics.Any(IsError) ? 2 : 0, diagnostics.ToImmutable(), diagnostics.Any(IsError) ? [] : lines.ToImmutable())
        {
            Changes = diagnostics.Any(IsError) ? [] : changes.ToImmutable()
        };
    }

    private static void Validate(PipelineRequest request)
    {
        if (!request.Inputs.Any())
            throw new ArgumentException("A run reads at least one assembly.", nameof(request));
        if (request.Languages.IsEmpty)
            throw new ArgumentException("A run generates at least one language.", nameof(request));
        if (request.Inputs.Concat(request.Previews).Concat(request.Languages.Select(language => language.Folder))
                .Concat(request.Languages.Select(language => language.PreviewsFolder).OfType<string>()).FirstOrDefault(path => !Path.IsPathFullyQualified(path)) is { } relative)
            throw new ArgumentException($"The pipeline takes absolute paths, and {relative} is not one.", nameof(request));
        if (request.Languages.GroupBy(language => language.Language, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
            throw new ArgumentException($"The language {twice.Key} is asked for twice.", nameof(request));
    }

    // Each owned folder of the run, by the name it is owned under: each language's, and each previews folder.
    private static List<(string Name, string Folder)> Folders(List<LanguageRequest> languages) =>
        languages.SelectMany(language => language.PreviewsFolder is { } previews
            ? new[] { (language.Language, language.Folder), (PreviewsName(language.Language), previews) }
            : [(language.Language, language.Folder)]).ToList();

    // Two owned folders that are one, or one inside the other: each write would find the other's marker and refuse,
    // after the first had written. Each folder is resolved as the owned folder's rails resolve it, every link followed
    // and a part not there yet kept as given, and compared as they compare, letter case ignored. A folder whose path goes
    // through a link the walk cannot follow is compared with none: its own rails refuse it, once, before anything is
    // written.
    private static IEnumerable<NativeDiagnostic> Overlaps(List<(string Name, string Folder)> languages)
    {
        var resolved = languages.Select(language => OwnedFolder.Resolve(Path.TrimEndingDirectorySeparator(Path.GetFullPath(language.Folder)))).ToList();
        for (var one = 0; one < languages.Count; one++)
        {
            for (var other = one + 1; other < languages.Count; other++)
            {
                if (resolved[one].Unfollowed is not null || resolved[other].Unfollowed is not null)
                    continue;
                var (a, b) = (resolved[one].Path, resolved[other].Path);
                if (!OwnedFolder.Within(a, b) && !OwnedFolder.Within(b, a))
                    continue;

                var same = OwnedFolder.Within(a, b) && OwnedFolder.Within(b, a);
                yield return Error(NativeRules.FolderRefused,
                    $"The {languages[one].Name} output folder {languages[one].Folder} and the {languages[other].Name} output " +
                    $"folder {languages[other].Folder} are {(same ? "one folder" : "one inside the other")}, and each " +
                    "language owns its folder whole. Give each language a folder of its own, beside the other's.");
            }
        }
    }

    private static IEnumerable<string> CheckLines(string name, string folder, EquatableArray<OutputFile> files, FolderResult result)
    {
        if (result.Changes.IsEmpty)
        {
            yield return $"{name}: current, {Count(files.Length)} files in {folder}";
            yield break;
        }

        foreach (var change in result.Changes)
            yield return $"{name}: {change.Kind.ToString().ToLowerInvariant()} {Path.Join(folder, change.Path.Replace('/', Path.DirectorySeparatorChar))}";
    }

    private static string WriteLine(string name, string folder, EquatableArray<OutputFile> planned, FolderResult result)
    {
        var files = planned.Select(file => file.Path.Relative).ToHashSet(StringComparer.Ordinal);
        var written = result.Changes.Count(change => change.Kind is FolderChangeKind.Missing or FolderChangeKind.Changed && files.Contains(change.Path));
        var deleted = result.Changes.Count(change => change.Kind == FolderChangeKind.Stale);
        return $"{name}: {Count(written)} written, {Count(deleted)} deleted, {Count(files.Count - written)} unchanged in {folder}";
    }

    private static bool IsError(NativeDiagnostic diagnostic) => diagnostic.Severity == NativeSeverity.Error;

    private static NativeDiagnostic Error(string id, string message) => new(id, NativeSeverity.Error, message, null);

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
}
