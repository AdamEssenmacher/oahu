namespace AdamE.Oahu.Build;

/// <summary>
/// The names an emitter generates, by the scopes it declares them in: a scope is a key the emitter chooses, such as a
/// Kotlin package or a Swift type, with the names it reserves and whether it compares names ignoring letter case. A
/// name declared twice in one scope, or one the scope reserves, is reported through the run's context, and the
/// emitter goes on with the next.
/// </summary>
/// <remarks>
/// A name is declared in its logical spelling: the one the emitter's language takes as the name, without the escape
/// a keyword takes, such as <c>fun</c> and not <c>`fun`</c>. The emitter keeps the spelling it writes. Each thing the
/// emitter generates is declared once in each scope it is declared in, however many contracts use it, so that a type two
/// contracts share is one declaration. Scopes span the run: one scope for one package holds the names of every
/// contract. That no two planned paths clash says nothing of names: two types in one source file, or two class files
/// that one source file compiles to, are the emitter's to declare and report.
/// </remarks>
internal sealed class NameTable
{
    private readonly EmitContext _context;
    private readonly Dictionary<string, Scope> _scopes = new(StringComparer.Ordinal);

    internal NameTable(EmitContext context) => _context = context;

    /// <summary>
    /// Opens a scope, or finds the one open by the key: opening a key again with the same reserved names and comparison
    /// does nothing.
    /// </summary>
    /// <param name="scope">The emitter's key for the scope, which a message names, such as <c>package com.example</c>.</param>
    /// <param name="reserved">The names the scope reserves, in their logical spelling.</param>
    /// <param name="ignoreCase">Whether the scope compares names ignoring ASCII letter case, as a file system may.</param>
    /// <exception cref="InvalidOperationException">A key open with other reserved names or another comparison.</exception>
    internal void Open(string scope, IEnumerable<string> reserved, bool ignoreCase)
    {
        _context.Accept(ModelRef.Run, nameof(scope));
        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var names = new HashSet<string>(reserved, comparer);
        if (_scopes.TryGetValue(scope, out var open))
        {
            if (open.IgnoreCase != ignoreCase || !open.Reserved.SetEquals(names) || open.Reserved.Count != names.Count)
                throw new InvalidOperationException($"The scope {scope} is open with other reserved names or another comparison.");
            return;
        }

        _scopes.Add(scope, new Scope(ignoreCase, names, new Dictionary<string, (string Name, ModelRef Origin, string? Described)>(comparer)));
    }

    /// <summary>
    /// Declares a name in an open scope, for what it is generated from. A name the scope reserves is
    /// <see cref="EmitRules.ReservedName"/>, and one declared before, as the scope compares names,
    /// <see cref="EmitRules.NameClash"/>; either is reported about the origin, and the name is not declared.
    /// </summary>
    /// <param name="scope">The scope's key.</param>
    /// <param name="name">The name in its logical spelling.</param>
    /// <param name="origin">What the name is generated from.</param>
    /// <param name="described">
    /// What the name is, when its origin alone does not say: a noun phrase, such as <c>the screen the app writes for
    /// contract Clock</c>. A clash then names the name as that, whether it is declared first or second. Without it, the
    /// name is the generated name of its origin.
    /// </param>
    /// <returns>Whether the name is declared.</returns>
    /// <exception cref="InvalidOperationException">A scope that is not open.</exception>
    internal bool Declare(string scope, string name, ModelRef origin, string? described = null)
    {
        _context.Accept(origin, nameof(origin));
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!_scopes.TryGetValue(scope, out var open))
            throw new InvalidOperationException($"The scope {scope} is not open.");

        var subject = described is null ? $"the generated name {name}" : $"the name {name} of {described}";
        if (open.Reserved.Contains(name))
        {
            _context.Report(EmitRules.ReservedName, origin, $"{subject} is reserved in {scope}");
            return false;
        }

        if (open.Declared.TryGetValue(name, out var first))
        {
            _context.Report(EmitRules.NameClash, origin,
                $"{subject} is, in {scope}, the name {first.Name} too" +
                (first.Described is null ? "" : $", the name of {first.Described}") + ", generated for " +
                (first.Origin.Contract is null ? "the run itself" : first.Origin.ToString()));
            return false;
        }

        open.Declared.Add(name, (name, origin, described));
        return true;
    }

    /// <summary>
    /// The name in lower camel case, as every emitter spells a member, a parameter or a local value: the leading run of
    /// upper-case letters is lower-cased, all of it when a digit, an underscore or the end follows it, and all but its
    /// last letter when a lower-case letter follows a run of more than one. <c>Save</c> is <c>save</c>, <c>ID</c>
    /// <c>id</c>, <c>URLString</c> <c>urlString</c>, <c>URL2Path</c> <c>url2Path</c> and <c>IPv4Address</c>
    /// <c>iPv4Address</c>. A name that starts with a lower-case letter or an underscore is as it is.
    /// </summary>
    /// <remarks>
    /// Two names with one lower-camel spelling, declared in one scope, are <see cref="EmitRules.NameClash"/>.
    /// </remarks>
    /// <param name="name">An ASCII name.</param>
    internal static string LowerCamel(string name)
    {
        var run = 0;
        while (run < name.Length && char.IsAsciiLetterUpper(name[run]))
            run++;
        if (run == 0)
            return name;

        var lowered = run > 1 && run < name.Length && char.IsAsciiLetterLower(name[run]) ? run - 1 : run;
        return string.Concat(name[..lowered].ToLowerInvariant(), name[lowered..]);
    }

    private sealed record Scope(
        bool IgnoreCase, HashSet<string> Reserved, Dictionary<string, (string Name, ModelRef Origin, string? Described)> Declared);
}
