using System.Globalization;
using System.Reflection;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

public sealed class WireDepthTests
{
    internal static string Records(int first) => string.Join("\n",
        Enumerable.Range(first, 64 - first).Select(i => $"public sealed record D{i}(D{i + 1} Next);")
            .Append("public sealed record D64(int N);"));

    [Fact]
    public void The_analyzer_checks_the_runtime_wire_depth_limit() =>
        Assert.Equal(AdamE.Oahu.Wire.OahuFormat.MaxNestingDepth, AdamE.Oahu.Analyzers.Model.ContractModelBuilder.MaxWireDepth);

    [Fact]
    public async Task Every_value_of_the_member_must_exceed_the_limit_before_it_is_refused()
    {
        var source = """
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen
            {
                void Take(D0 argument);
                IOahuKeyedList<Row> Rows { get; }
                IOahuEditable<D0> Required { get; }
                IOahuState<D0?> Optional { get; }
                IOahuState<OahuList<D0>> Many { get; }
                IOahuEvents<Choice> Choice { get; }
                IOahuState<OptionalField> Maybe { get; }
                IOahuState<ListField> WithList { get; }
            }

            public abstract record Choice
            {
                public sealed record Deep(D0 Value) : Choice;
                public sealed record Recur(Choice Value) : Choice;
                public sealed record End : Choice;
            }

            public readonly record struct Row(string Key, D1 Value) : IOahuKeyed;
            public sealed record OptionalField(D0? Value);
            public sealed record ListField(OahuList<D0> Values);
            """ + "\n" + Records(0);

        var diagnostics = await ValueDeclarationTests.Diagnostics(source);
        Assert.Equal(["Required", "Rows", "argument"], diagnostics.Select(diagnostic =>
            diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan)).Order(StringComparer.Ordinal));
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("OAHU050", diagnostic.Id);
            var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("value of nesting depth 65", message, StringComparison.Ordinal);
            Assert.Contains("wire limit is 64", message, StringComparison.Ordinal);
        });
        var run = Generated.Run(source);
        Assert.Empty(run.Files);
        Assert.Equal("OAHU900", Assert.Single(run.Diagnostics).Id);
    }

    [Fact]
    public async Task A_record_cycle_is_its_only_problem_unless_the_value_is_too_deep_however_the_cycle_is_fixed()
    {
        // Ends could be shallow once Loop is fixed, so only the cycle is reported for it. Pair holds a 65-level
        // chain whatever Loop becomes, so it is too deep either way. E1 holds Loop under 63 records, which is
        // depth 64 if Loop becomes a record of depth 1, so it is not refused.
        var source = """
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen
            {
                IOahuState<Ends> Ends { get; }
                IOahuState<Pair> Pair { get; }
                IOahuState<E1> Near { get; }
            }

            public abstract record Ends
            {
                public sealed record Looping(Loop Value) : Ends;
                public sealed record Deep(D0 Value) : Ends;
            }

            public sealed record Loop(Back Next);
            public sealed record Back(Loop Next);
            public sealed record Pair(D0 Deep, Loop Looping);
            public sealed record E63(Loop Next);
            """ + "\n" + Records(0) + "\n" + string.Join("\n",
                Enumerable.Range(1, 62).Select(i => $"public sealed record E{i}(E{i + 1} Next);"));

        var diagnostics = await ValueDeclarationTests.Diagnostics(source);
        Assert.Equal(["OAHU035 Back", "OAHU035 Loop", "OAHU050 Pair"], diagnostics.Select(diagnostic =>
            $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
            .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_required_chain_of_64_records_round_trips_through_the_generated_exporter()
    {
        var source = """
            using System;
            using AdamE.Oahu;
            using AdamE.Oahu.Hosting;

            [OahuContract]
            public interface IScreen
            {
                void Take(D1 argument);
                IOahuState<D1> Replay { get; }
            }

            public sealed class Probe : IScreen, IOahuDispatcher, IOahuSink, IOahuFaultSink, IOahuFailureSink
            {
                public IOahuState<D1> Replay { get; private set; } = null!;
                public void Take(D1 argument) => Replay = new StateSource<D1>(argument);

                private byte[]? message;
                private Exception? error;
                public bool IsOnThread => true;
                public bool TryPost(Action action) => false;
                public void Receive(int stream, ReadOnlySpan<byte> bytes) => message = bytes.ToArray();
                public void HandleFatalFault(Exception cause) => error = cause;
                public void ReportFailure(Exception cause) => error = cause;

                public static byte[] RoundTrip()
                {
                    var probe = new Probe();
                    using var loop = new OahuLoop(probe, probe, probe);
                    using var exporter = new ScreenExporter(probe);
                    exporter.Connect(probe);
                    exporter.Run(0, new byte[] { 42 });
                    exporter.Subscribe(0);
                    return probe.message ?? throw (probe.error ?? new Exception("Missing replay"));
                }
            }
            """ + "\n" + Records(1);

        var run = Generated.Run(source);
        Assert.Empty(run.Diagnostics);
        using var assembly = new MemoryStream();
        var emitted = run.Output.Emit(assembly, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, Generated.Lines(emitted.Diagnostics));
        var probe = Assembly.Load(assembly.ToArray()).GetType("Probe", throwOnError: true)!;
        Assert.Equal(new byte[] { 42 }, (byte[])probe.GetMethod("RoundTrip")!.Invoke(null, null)!);
    }
}
