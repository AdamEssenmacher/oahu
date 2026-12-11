using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The order the builder reports a contract's types of one name in, where two names' groups interleave with the
/// contract's native name among them.
/// </summary>
public sealed partial class ContractModelTests
{
    // The types are reached A.Go, A.Run, S.Screen, B.Go, B.Run, C.Go, T.Screen. They are reported by name, in the order
    // each name first appears, and within one name in the order reached: B.Go and C.Go, each with A.Go; B.Run, with
    // A.Run; and then S.Screen, the first of the contract's native name, before T.Screen, with S.Screen.
    [Fact]
    public void Types_of_one_name_are_reported_name_by_name_with_the_native_name_first_in_its_group()
    {
        var source = "using AdamE.Oahu;\nnamespace Order {\n[OahuContract]\npublic interface IScreen\n{\n" +
            "    IOahuState<A.Go> P1 { get; }\n    IOahuState<A.Run> P2 { get; }\n    IOahuState<S.Screen> P3 { get; }\n" +
            "    IOahuState<B.Go> P4 { get; }\n    IOahuState<B.Run> P5 { get; }\n    IOahuState<C.Go> P6 { get; }\n" +
            "    IOahuState<T.Screen> P7 { get; }\n}\n}\n" +
            "namespace A { public enum Go { X } public enum Run { X } }\nnamespace B { public enum Go { X } public enum Run { X } }\n" +
            "namespace C { public enum Go { X } }\nnamespace S { public enum Screen { X } }\nnamespace T { public enum Screen { X } }\n";

        var (model, problems) = Build(Compile(source), "Order.IScreen");

        Assert.Null(model);
        Assert.Equal(
            [
                "P4: Contract Order.IScreen uses the types A.Go and B.Go",
                "P6: Contract Order.IScreen uses the types A.Go and C.Go",
                "P5: Contract Order.IScreen uses the types A.Run and B.Run",
                "P3: Contract Order.IScreen uses the type S.Screen",
                "P7: Contract Order.IScreen uses the types S.Screen and T.Screen",
            ],
            problems.Select(problem => $"{problem.Symbol.Name}: {problem.Message[..problem.Message.IndexOf(", whose", StringComparison.Ordinal)]}"));
        Assert.All(problems, problem => Assert.Equal("OAHU022", problem.Rule));
    }
}
