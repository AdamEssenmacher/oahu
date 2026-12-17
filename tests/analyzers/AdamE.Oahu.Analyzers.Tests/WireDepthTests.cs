using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis.Diagnostics;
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
        Assert.Equal(["OAHU035 Back", "OAHU050 Pair"], diagnostics.Select(diagnostic =>
            $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
            .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_required_union_with_a_chain_of_64_records_exceeds_the_wire_limit()
    {
        var source = """
            using AdamE.Oahu;
            [OahuContract]
            public interface IScreen { void Take(Choice argument); }

            public abstract record Choice
            {
                public sealed record Only(D1 Value) : Choice;
            }
            """ + "\n" + Records(1);

        var diagnostic = Assert.Single(await ValueDeclarationTests.Diagnostics(source));
        Assert.Equal("OAHU050", diagnostic.Id);
        Assert.Equal("argument", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("value of nesting depth 65", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var run = Generated.Run(source);
        Assert.Empty(run.Files);
        Assert.Equal("OAHU900", Assert.Single(run.Diagnostics).Id);
    }

    // The argument is read at depth 64, and the same value is written back at depth 64 as a state, as a keyed-list
    // row, which a batch and its operations add no depth to, and as an event.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_required_chain_at_depth_64_round_trips_through_the_generated_exporter(bool startsWithUnion)
    {
        var source = """
            using System;
            using System.Collections.Generic;
            using AdamE.Oahu;
            using AdamE.Oahu.Hosting;

            [OahuContract]
            public interface IScreen
            {
                void Take(D1 argument);
                IOahuState<D1> Replay { get; }
                IOahuKeyedList<Row> Rows { get; }
                IOahuEvents<D1> Sent { get; }
            }

            public readonly record struct Row(string Key, D2 Value) : IOahuKeyed;

            public sealed class Probe : IScreen, IOahuDispatcher, IOahuSink, IOahuFaultSink, IOahuFailureSink
            {
                private readonly KeyedListSource<Row> rows = new();
                private readonly EventSource<D1> sent = new();
                private D1? taken;
                public IOahuState<D1> Replay { get; private set; } = null!;
                public IOahuKeyedList<Row> Rows => rows;
                public IOahuEvents<D1> Sent => sent;

                public void Take(D1 argument)
                {
                    taken = argument;
                    Replay = new StateSource<D1>(argument);
                    rows.Reconcile([new Row("k", argument.Next)]);
                }

                private readonly Dictionary<int, byte[]> messages = [];
                private readonly Queue<Action> posted = new();
                private Exception? error;
                public bool IsOnThread => true;
                public bool TryPost(Action action)
                {
                    posted.Enqueue(action);
                    return true;
                }

                public void Receive(int stream, ReadOnlySpan<byte> bytes) => messages.Add(stream, bytes.ToArray());
                public void Complete(long call) { }
                public void HandleFatalFault(Exception cause) => error = cause;
                public void ReportFailure(OahuFailure failure) => error = failure.Exception;

                private void Drain()
                {
                    while (posted.Count > 0)
                        posted.Dequeue()();
                }

                public static Dictionary<int, byte[]> RoundTrip(byte[] argument)
                {
                    var probe = new Probe();
                    using var loop = new OahuLoop(probe, probe, probe);
                    using var exporter = new ScreenExporter(probe);
                    exporter.Connect(probe);
                    exporter.Run(0, argument);
                    exporter.Subscribe(0);
                    exporter.Subscribe(1);
                    exporter.Subscribe(2);
                    probe.Drain();
                    probe.sent.Publish(probe.taken!);
                    probe.Drain();
                    return probe.error is { } error ? throw error : probe.messages;
                }
            }
            """ + "\n" + (startsWithUnion ? """
            public abstract record D1(D2 Next)
            {
                public sealed record Only(D2 Next) : D1(Next);
            }
            """ + "\n" + Records(2) : Records(1));

        var run = Generated.Run(source);
        Assert.Empty(await run.Output.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
        Assert.Empty(run.Diagnostics);
        using var assembly = new MemoryStream();
        var emitted = run.Output.Emit(assembly, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, Generated.Lines(emitted.Diagnostics));
        var probe = Assembly.Load(assembly.ToArray()).GetType("Probe", throwOnError: true)!;
        byte[] argument = startsWithUnion ? [0, 42] : [42];
        var messages = (Dictionary<int, byte[]>)probe.GetMethod("RoundTrip")!.Invoke(null, [argument])!;
        Assert.Equal([0, 1, 2], messages.Keys.Order());
        Assert.Equal(argument, messages[0]);
        Assert.Equal(argument, messages[2]);
        Assert.Equal(42, messages[1][^1]);
    }
}
