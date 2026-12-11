using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The order the builder reports names alike in, where two names' groups interleave: Go, Run, go, run and g_o are the
/// names go and run, each twice or more, in turns.
/// </summary>
public sealed partial class ContractModelTests
{
    // Streams' and methods' names, and a record's fields' names, are reported by name, in the order each name first
    // appears, and within one name in declaration order: go and g_o, each at Go, and then run, at Run.
    [Fact]
    public void Members_alike_by_name_are_reported_name_by_name()
    {
        var source = "using AdamE.Oahu;\nnamespace Order;\n[OahuContract]\npublic interface IScreen\n{\n" +
            "    void Go();\n    void Run();\n    void go();\n    void run();\n    void g_o();\n}\n";

        var (model, problems) = Build(Compile(source), "Order.IScreen");

        Assert.Null(model);
        Assert.Equal(
            ["OAHU018 go Go", "OAHU018 g_o Go", "OAHU018 run Run"],
            problems.Select(problem => $"{problem.Rule} {problem.Symbol.Name} {Named(problem.Message)}"));
        Assert.StartsWith("Method go has the name of Method Go, compared ignoring letter case and underscores.", problems[0].Message, StringComparison.Ordinal);

        static string Named(string message) => message.Split(" has the name of Method ")[1].Split(',')[0];
    }

    [Fact]
    public void Fields_alike_by_name_are_reported_name_by_name()
    {
        var source = "using AdamE.Oahu;\nnamespace Order;\n[OahuContract]\npublic interface IScreen { IOahuState<Query> Query { get; } }\n" +
            "public sealed record Query(int Go, int Run, int go, int run, int g_o);\n";

        var (model, problems) = Build(Compile(source), "Order.IScreen");

        Assert.Null(model);
        Assert.Equal(
            [
                "OAHU033 Field Query.go has the name of Go",
                "OAHU033 Field Query.g_o has the name of Go",
                "OAHU033 Field Query.run has the name of Run",
            ],
            problems.Select(problem => $"{problem.Rule} {problem.Message[..problem.Message.IndexOf(',', StringComparison.Ordinal)]}"));
    }

    // An enum's members are reported member by member, as its numbers are: go, then run, then g_o.
    [Fact]
    public void Enum_members_alike_by_name_are_reported_member_by_member()
    {
        var source = "using AdamE.Oahu;\nnamespace Order;\n[OahuContract]\npublic interface IScreen { IOahuState<Mode> Mode { get; } }\n" +
            "public enum Mode { Go, Run, go, run, g_o }\n";

        var (model, problems) = Build(Compile(source), "Order.IScreen");

        Assert.Null(model);
        Assert.Equal(
            [
                "OAHU032 Enum member Mode.go has the name of Go",
                "OAHU032 Enum member Mode.run has the name of Run",
                "OAHU032 Enum member Mode.g_o has the name of Go",
            ],
            problems.Select(problem => $"{problem.Rule} {problem.Message[..problem.Message.IndexOf(',', StringComparison.Ordinal)]}"));
    }
}
