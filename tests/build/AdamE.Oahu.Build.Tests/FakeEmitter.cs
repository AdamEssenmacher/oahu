using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// An emitter that stands in for a real one, so that the core can be tested before one exists. It takes a required
/// option <c>module</c>, which may not be empty, and an optional <c>header</c>; and plans, deterministically and with
/// text that is trivial:
/// <list type="bullet">
/// <item><description>one shared file, <c>Oahu</c>, of the run itself, listing every contract's native name;</description></item>
/// <item><description>for each contract, <c>Contracts/&lt;native name&gt;/&lt;native name&gt;</c>, with its full name and hash;</description></item>
/// <item><description>for each record, union and enum of it, <c>Contracts/&lt;native name&gt;/Types/&lt;name&gt;</c>.</description></item>
/// </list>
/// Each contract's file has a negative and a fractional number in it, written as an emitter writes numbers, with the
/// invariant culture, so that the determinism test fails an emitter that writes them with the current culture.
/// It declares each contract's native name, and each type's name, in the scope of the module, which reserves
/// <c>Oahu</c>, so two contracts with one native name are a clash of names as well as of paths. The knobs below make
/// it report, plan a path twice, plan in reverse, or throw.
/// </summary>
internal sealed class FakeEmitter(string language = "swift") : INativeEmitter
{
    /// <summary>The native name of a contract it reports its language's first ID on, and plans nothing for.</summary>
    public string? Refuses { get; init; }

    /// <summary>Whether it plans the shared file a second time, after the contracts.</summary>
    public bool PlansSharedTwice { get; init; }

    /// <summary>Whether it adds its files in reverse order.</summary>
    public bool Reversed { get; init; }

    /// <summary>What it throws once it has planned the first contract's files, or null.</summary>
    public Exception? Throws { get; init; }

    /// <summary>The context it was given, kept past its run, as an emitter must not.</summary>
    public EmitContext? Kept { get; private set; }

    public string Language => language;

    /// <summary>The name of its required option, which names its module: <c>module</c>, or <c>package</c> as Kotlin's is.</summary>
    public string NameOption { get; init; } = "module";

    public ImmutableArray<EmitterOption> Options =>
    [
        new(NameOption, Required: true, Validate: value => value.Length == 0 ? (NativeRules.OptionInvalid, "a module has a name") : null),
        new("header", Required: false),
    ];

    private NativeLanguage Native => NativeLanguage.Named(language);

    public void Emit(EmitContext context)
    {
        Kept = context;
        var module = context.Option(NameOption)!;
        var header = context.Option("header") ?? "fake";
        var scope = $"module {module}";
        context.Names.Open(scope, ["Oahu"], ignoreCase: false);

        var planned = new List<(OutputPath Path, ModelRef Origin, string Text)>
        {
            (Path([], "Oahu"), ModelRef.Run, $"// {header}\r\n// {string.Join(", ", context.Contracts.Contracts.Select(contract => contract.Stamp.Model.NativeName))}\r\n"),
        };

        // A type's name is one type across the set's contracts (OAHU043), so a type two contracts share is declared once.
        var declaredTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contract in context.Contracts.Contracts)
        {
            context.Cancellation.ThrowIfCancellationRequested();
            var model = contract.Stamp.Model;
            var origin = new ModelRef(contract);
            if (model.NativeName == Refuses)
            {
                context.Report($"OAHU{Native.FirstRule.ToString(CultureInfo.InvariantCulture)}", origin, "the fake emitter refuses this contract");
                continue;
            }

            context.Names.Declare(scope, model.NativeName, origin);
            planned.Add((Path(["Contracts", model.NativeName], model.NativeName), origin,
                $"// {header}\n// {contract.Stamp.FullName} {model.Hash.ToString("x16", CultureInfo.InvariantCulture)}\n" +
                string.Create(CultureInfo.InvariantCulture, $"// {-model.Streams.Length} streams, {model.Types.Length + 0.5} types and a half\n")));
            foreach (var type in model.Types)
            {
                var typeOrigin = new ModelRef(contract, type.Name);
                if (declaredTypes.Add(type.Name))
                    context.Names.Declare(scope, type.Name, typeOrigin);
                planned.Add((Path(["Contracts", model.NativeName, "Types"], type.Name), typeOrigin, $"// {header}\n// {type.Kind} {type.Name}\n"));
            }

            if (Throws is not null)
            {
                foreach (var (path, from, text) in planned)
                    context.AddFile(path, from, text);
                throw Throws;
            }
        }

        if (PlansSharedTwice)
            planned.Add(planned[0]);
        if (Reversed)
            planned.Reverse();
        foreach (var (path, origin, text) in planned)
            context.AddFile(path, origin, text);
    }

    private OutputPath Path(string[] directories, string stem) => new(directories.ToImmutableArray(), stem, Native.Extension);
}

/// <summary>An emitter that runs what a test gives it, for what the fake does not do.</summary>
internal sealed class DelegateEmitter(Action<EmitContext> emit, string language = "swift", params EmitterOption[] options) : INativeEmitter
{
    public string Language => language;

    public ImmutableArray<EmitterOption> Options { get; } = [.. options];

    public void Emit(EmitContext context) => emit(context);
}

/// <summary>An emitter whose language, or whose options, throw when read.</summary>
internal sealed class ThrowingEmitter(bool language) : INativeEmitter
{
    public string Language => language ? throw new NotSupportedException("no language") : "swift";

    public ImmutableArray<EmitterOption> Options => throw new NotSupportedException("no options");

    public void Emit(EmitContext context) => throw new NotSupportedException("never run");
}

/// <summary>An exception whose message cannot be read.</summary>
internal sealed class UnreadableException : Exception
{
    public override string Message => throw new InvalidOperationException("no message");
}
