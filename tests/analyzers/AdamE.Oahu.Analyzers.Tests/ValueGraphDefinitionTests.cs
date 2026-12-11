using System.Text;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules across the records and unions a contract uses, checked against their definitions. The model finds what
/// they hold for in one pass over the fields. Here each definition is worked out the long way, over many small graphs
/// of types, and the model must report exactly the same types and fields.
/// </summary>
public sealed class ValueGraphDefinitionTests
{
    private const int Graphs = 600;

    // What a field is: an int, a record or union it holds, a nullable one, or a list of one.
    private enum Kind
    {
        Int,
        Held,
        Nullable,
        List,
    }

    [Fact]
    public void The_model_reports_what_the_definitions_say_for_every_graph_of_types()
    {
        var random = new Random(20261204);
        var reported = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var graph = 0; graph < Graphs; graph++)
        {
            var types = Types(random);
            var lists = Enumerable.Range(0, types.Length).Where(_ => random.Next(4) == 0).ToArray();
            var source = Source(types, lists);
            var expected = Expected(types, lists).Order(StringComparer.Ordinal).ToArray();

            var compilation = CSharpCompilation.Create(
                "Contracts",
                [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
                ValueDeclarationTests.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, source + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
            var (_, problems) = ContractModelBuilder.Build(
                compilation.GetTypeByMetadataName("IScreen")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);

            var actual = problems.Select(problem => $"{problem.Rule} {problem.Symbol.Name}").Order(StringComparer.Ordinal).ToArray();
            Assert.True(expected.SequenceEqual(actual),
                $"Graph {graph}: expected [{string.Join(", ", expected)}], and the model reports [{string.Join(", ", actual)}].{Environment.NewLine}{source}");
            foreach (var rule in expected.Select(problem => problem.Split(' ')[0]).Distinct(StringComparer.Ordinal))
                reported[rule] = reported.GetValueOrDefault(rule) + 1;
        }

        // The graphs break each rule often enough to tell.
        Assert.All(
            new[] { ContractRules.Buildable, ContractRules.Cycles, ContractRules.ListItems },
            rule => Assert.True(reported.GetValueOrDefault(rule) >= Graphs / 20, $"{rule} is broken in {reported.GetValueOrDefault(rule)} graphs."));
    }

    // Up to eight records and unions. A record has one part, its fields, and a union a part for each of its cases.
    private static Shape[] Types(Random random)
    {
        var count = random.Next(1, 9);
        return [.. Enumerable.Range(0, count).Select(type =>
        {
            var isUnion = random.Next(3) == 0;
            var parts = Enumerable.Range(0, isUnion ? random.Next(1, 4) : 1).Select(part =>
                Enumerable.Range(0, random.Next(4)).Select(field =>
                {
                    var kind = random.Next(10) switch { < 2 => Kind.Int, < 7 => Kind.Held, < 8 => Kind.Nullable, _ => Kind.List };
                    return new Field($"F{type}x{part}x{field}", kind, kind == Kind.Int ? -1 : random.Next(count));
                }).ToArray()).ToArray();

            // A record whose one parameter is the record itself has the signature of its copy constructor, which the
            // compiler refuses.
            if (!isUnion && parts[0] is [{ Kind: Kind.Held or Kind.Nullable } only] && only.Type == type)
                parts[0] = [only, new Field($"F{type}x0x1", Kind.Int, -1)];
            return new Shape(isUnion, parts);
        })];
    }

    // A contract with a stream of every type, so that it reaches them all, and a stream of a list of some of them.
    private static string Source(Shape[] types, int[] lists)
    {
        var source = new StringBuilder("using AdamE.Oahu;\n\n[OahuContract]\npublic interface IScreen\n{\n");
        for (var type = 0; type < types.Length; type++)
            source.Append($"    IOahuState<T{type}> S{type} {{ get; }}\n");
        foreach (var type in lists)
            source.Append($"    IOahuState<OahuList<T{type}>> L{type} {{ get; }}\n");
        source.Append("}\n");
        for (var type = 0; type < types.Length; type++)
        {
            if (!types[type].IsUnion)
            {
                source.Append($"\npublic sealed record T{type}({Parameters(types[type].Parts[0])});\n");
                continue;
            }

            source.Append($"\npublic abstract record T{type}\n{{\n");
            for (var part = 0; part < types[type].Parts.Length; part++)
                source.Append($"    public sealed record K{type}x{part}({Parameters(types[type].Parts[part])}) : T{type};\n");
            source.Append("}\n");
        }

        return source.ToString();

        static string Parameters(Field[] fields) => string.Join(", ", fields.Select(field => field.Kind switch
        {
            Kind.Int => $"int {field.Name}",
            Kind.Held => $"T{field.Type} {field.Name}",
            Kind.Nullable => $"T{field.Type}? {field.Name}",
            _ => $"OahuList<T{field.Type}> {field.Name}",
        }));
    }

    // Each rule as the contracts page states it, worked out by trying every type again until nothing changes.
    private static IEnumerable<string> Expected(Shape[] types, int[] lists)
    {
        var all = Enumerable.Range(0, types.Length).ToArray();

        // A record holds itself through record fields alone when a way of such fields leads from it back to it. The
        // records that reach each other so are one cause, reported once, at the one whose name comes first.
        var cycles = all.Where(type => !types[type].IsUnion && Reaches(types, type, type, recordsOnly: true)).ToArray();
        foreach (var type in cycles.Where(type => cycles.All(other => other == type ||
                     string.CompareOrdinal($"T{type}", $"T{other}") < 0 ||
                     !(Reaches(types, type, other, recordsOnly: true) && Reaches(types, other, type, recordsOnly: true)))))
            yield return $"{ContractRules.Cycles} T{type}";

        // A record can be built when everything it holds can, and a union when one of its cases can. A record that holds
        // itself is reported as that, and the rest is judged as if it were fixed.
        var built = new HashSet<int>(cycles);
        while (all.Where(type => types[type].Parts.Any(part => Held(part).All(built.Contains))).Count(built.Add) > 0)
        {
        }

        // A union that cannot be built is reported when it holds itself through types that cannot be built: a way back
        // through one that can is broken there. Any other type that cannot be built holds such a union.
        foreach (var type in all.Where(type => types[type].IsUnion && !built.Contains(type) &&
                     Reaches(types, type, type, recordsOnly: false, past: built)))
        {
            yield return $"{ContractRules.Buildable} T{type}";
        }

        // A record is no bytes when every field of it holds a record that is no bytes, as one with no fields does.
        var none = new HashSet<int>();
        while (all.Where(type => !types[type].IsUnion && types[type].Parts[0].All(field =>
                   field.Kind == Kind.Held && !types[field.Type].IsUnion && none.Contains(field.Type))).Count(none.Add) > 0)
        {
        }

        // A list's item is not a record that is no bytes: the list is a field's, or a stream's.
        foreach (var field in types.SelectMany(type => type.Parts).SelectMany(part => part)
                     .Where(field => field.Kind == Kind.List && none.Contains(field.Type)))
        {
            yield return $"{ContractRules.ListItems} {field.Name}";
        }

        foreach (var type in lists.Where(none.Contains))
            yield return $"{ContractRules.ListItems} L{type}";
    }

    // The records and unions a part holds: its fields that are neither nullable nor lists.
    private static IEnumerable<int> Held(Field[] part) => part.Where(field => field.Kind == Kind.Held).Select(field => field.Type);

    // Whether a way of held fields leads from one type to another, through records and unions or through records alone,
    // and through none of the types to go past.
    private static bool Reaches(Shape[] types, int from, int to, bool recordsOnly, HashSet<int>? past = null)
    {
        var seen = new HashSet<int>();
        var next = new Stack<int>([from]);
        while (next.TryPop(out var type))
        {
            foreach (var held in types[type].Parts.SelectMany(Held)
                         .Where(held => (!recordsOnly || !types[held].IsUnion) && past?.Contains(held) != true))
            {
                if (held == to)
                    return true;
                if (seen.Add(held))
                    next.Push(held);
            }
        }

        return false;
    }

    private sealed record Shape(bool IsUnion, Field[][] Parts);

    // A field, and the type it holds, has a nullable value of or lists, if it is not an int.
    private sealed record Field(string Name, Kind Kind, int Type);
}
