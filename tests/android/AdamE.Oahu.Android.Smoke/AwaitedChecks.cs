using AdamE.Oahu.Hosting;
using AdamE.Oahu.Wire;

namespace AdamE.Oahu.Android.Smoke;

/// <summary>
/// Checks of a member run awaited, between the managed exporter and the Kotlin runtime: the port's
/// <c>runAwaited</c> and its answer, the sink's <c>complete</c> and the 64-bit id it carries, and a Kotlin
/// connection's <c>callAwaited</c>, which returns once the method's <see cref="Task"/> has ended or the screen closed.
/// </summary>
/// <remarks>
/// Each check creates a loop of its own on the main thread, as the activity's other checks do, and waits for what the
/// loop and the Kotlin side do in later passes of the main looper with <see cref="Task.Delay(int)"/>, which resumes on
/// the main thread.
/// </remarks>
internal static class AwaitedChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal static async Task VerifyAsync()
    {
        await VerifyAwaitedRunThroughThePortAsync();
        await VerifyAwaitedRunThroughTheConnectionAsync();
        await VerifyCloseReturnsAWaitingCallOnceAsync();
    }

    // The port's runAwaited answers with a JNI boolean, and the sink's complete carries the id, both past 32 bits. A
    // member that adds one has completed when the call returns, so no completion follows; Hold's Task is still
    // running, so the completion follows once it ends, in a later pass, on the main thread.
    private static async Task VerifyAwaitedRunThroughThePortAsync()
    {
        using var screen = new Screen();
        KotlinProbes.Awaited.ConnectRecording(screen.Port);
        const long Added = 0x1_0000_0001, Held = 0x1_0000_0002;
        if (!KotlinProbes.Awaited.RunRaw(screen.Port, AwaitedExporter.AddOne, Added) ||
            KotlinProbes.Awaited.RunRaw(screen.Port, AwaitedExporter.Hold, Held))
            throw new InvalidOperationException("The port did not answer true for one, and false for Hold.");
        await Task.Delay(100);
        var log = KotlinProbes.Awaited.TakeLog();
        if (log.Any(static line => line.StartsWith("complete", StringComparison.Ordinal)) || screen.Exporter.Count.Current != 2)
            throw new InvalidOperationException("A completion came before Hold ended, or a member did not run: " + Join(log));

        screen.Exporter.ReleaseHold();
        await WaitForLog(log, $"complete {Held}");
        if (log.Count(static line => line.StartsWith("complete", StringComparison.Ordinal)) != 1 || screen.Exporter.Count.Current != 102)
            throw new InvalidOperationException("The completion was not Hold's alone: " + Join(log));
        screen.ExpectNoFault();
    }

    // Through the Kotlin connection. The port answers a member that adds one at once, so the call returns within the
    // coroutine's first turn, after its change has been applied. Hold's call waits until its Task ends, and returns
    // after the change the Task made before it ended has been applied.
    private static async Task VerifyAwaitedRunThroughTheConnectionAsync()
    {
        using var screen = new Screen();
        KotlinProbes.Awaited.Open(screen.Port);
        KotlinProbes.Awaited.TakeLog();
        KotlinProbes.Awaited.Start(AwaitedExporter.AddOne);
        var log = KotlinProbes.Awaited.TakeLog();
        ExpectInOrder(log, $"started awaited {AwaitedExporter.AddOne}", "decode 0 = 2", "apply 0 = 2", $"awaited {AwaitedExporter.AddOne} returned");

        KotlinProbes.Awaited.Start(AwaitedExporter.Hold);
        await Task.Delay(100);
        log = KotlinProbes.Awaited.TakeLog();
        if (!log.Contains($"started awaited {AwaitedExporter.Hold}") || log.Any(static line => line.StartsWith("awaited", StringComparison.Ordinal)))
            throw new InvalidOperationException("Hold's call returned while its Task was running: " + Join(log));

        screen.Exporter.ReleaseHold();
        await WaitForLog(log, $"awaited {AwaitedExporter.Hold} returned");
        ExpectInOrder(log, "decode 0 = 102", "apply 0 = 102", $"awaited {AwaitedExporter.Hold} returned");
        KotlinProbes.Awaited.Close();
        screen.ExpectNoFault();
    }

    // A close lets a waiting call return once, in a later pass, never inside the close. The completion that the
    // exporter, still alive, sends once Hold ends reaches a closed screen, which ignores it.
    private static async Task VerifyCloseReturnsAWaitingCallOnceAsync()
    {
        using var screen = new Screen();
        KotlinProbes.Awaited.Open(screen.Port);
        KotlinProbes.Awaited.Start(AwaitedExporter.Hold);
        await Task.Delay(100);
        var log = KotlinProbes.Awaited.TakeLog();
        if (log.Any(static line => line.StartsWith("awaited", StringComparison.Ordinal)))
            throw new InvalidOperationException("Hold's call returned while its Task was running: " + Join(log));

        KotlinProbes.Awaited.Close();
        if (KotlinProbes.Awaited.TakeLog().Any(static line => line.StartsWith("awaited", StringComparison.Ordinal)))
            throw new InvalidOperationException("The waiting call returned inside the close.");
        await WaitForLog(log, $"awaited {AwaitedExporter.Hold} returned");

        screen.Exporter.ReleaseHold();
        await Task.Delay(200);
        log.AddRange(KotlinProbes.Awaited.TakeLog());
        if (log.Count(static line => line.StartsWith("awaited", StringComparison.Ordinal)) != 1 || screen.Exporter.Count.Current != 101)
            throw new InvalidOperationException("The closed screen's call did not return exactly once: " + Join(log));
        screen.ExpectNoFault();
    }

    private static void ExpectInOrder(List<string> log, params string[] expected)
    {
        var at = -1;
        foreach (var line in expected)
        {
            var found = log.FindIndex(at + 1, candidate => candidate == line);
            if (found < 0)
                throw new InvalidOperationException($"'{line}' is missing or out of order in: " + Join(log));
            at = found;
        }
    }

    private static async Task WaitForLog(List<string> log, string line)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            log.AddRange(KotlinProbes.Awaited.TakeLog());
            if (log.Contains(line))
                return;
            await Task.Delay(20);
        }

        throw new TimeoutException($"'{line}' did not arrive: " + Join(log));
    }

    private static string Join(List<string> log) => string.Join(" | ", log);

    /// <summary>One screen's managed pieces. The port is disposed before the exporter, as a screen's owner does.</summary>
    private sealed class Screen : IDisposable
    {
        internal Screen()
        {
            Host = new ProbeActivity.ProbeHost();
            Loop = new OahuLoop(Host, Host, Host);
            Exporter = new AwaitedExporter();
            Port = new AndroidExporterPort(Exporter);
        }

        internal ProbeActivity.ProbeHost Host { get; }

        internal OahuLoop Loop { get; }

        internal AwaitedExporter Exporter { get; }

        internal AndroidExporterPort Port { get; }

        internal void ExpectNoFault()
        {
            if (Host.Faults.Count != 0)
                throw new InvalidOperationException("Unexpected fault.", Host.Faults[0]);
        }

        public void Dispose()
        {
            Port.Dispose();
            Exporter.Dispose();
            Loop.Dispose();
            Host.Dispose();
        }
    }

    /// <summary>
    /// Stream 0, an int state. Members 1, which adds one to it, and 4, Hold, a Task that waits for
    /// <see cref="ReleaseHold"/> and then adds 100 to the int before it ends.
    /// </summary>
    private sealed class AwaitedExporter() : OahuExporter("AwaitedProbe", 1)
    {
        internal const int AddOne = 1;
        internal const int Hold = 4;

        private TaskCompletionSource? _held;

        internal StateSource<int> Count { get; } = new(1);

        protected override IDisposable? OpenStream(int stream) =>
            stream == 0 ? Forward(stream, Count, static (writer, value) => writer.WriteInt(value)) : null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case AddOne:
                    Call(argument, () => Count.Set(Count.Current + 1));
                    break;
                case Hold:
                    CallTask(argument, HoldAsync);
                    break;
            }
        }

        /// <summary>Lets the running Hold end, on the main thread.</summary>
        internal void ReleaseHold() => _held?.SetResult();

        private async Task HoldAsync()
        {
            _held = new TaskCompletionSource();
            await _held.Task;
            Count.Set(Count.Current + 100);
        }
    }
}
