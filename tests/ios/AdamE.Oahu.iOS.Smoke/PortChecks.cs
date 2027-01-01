using AdamE.Oahu.Apple;
using AdamE.Oahu.Hosting;
using Foundation;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>
/// Checks of the port and the sink between the managed exporter and the Swift connection, through the fixture.
/// </summary>
/// <remarks>
/// No public API creates a port yet, so each check builds the pieces a host will: an
/// <see cref="AppleMainThreadHost"/> whose fault and end calls only record, an <see cref="OahuLoop"/> over it, a
/// <see cref="ProbeExporter"/>, an <see cref="AppleExporterPort"/> for it, and a fixture over the port. Each creates a
/// loop of its own on the main thread, so they run before the process's loop exists.
/// </remarks>
internal static class PortChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal static async Task<bool> RunAsync()
    {
        var passed = true;
        passed &= await HostLoopChecks.Check("Swift sees the port adopt OAHUPort", VerifyPortConforms);
        passed &= await HostLoopChecks.Check("a replay arrives inside subscribe, and a member runs during it", VerifyReplayAndNestedRun);
        passed &= await HostLoopChecks.Check("a string state replays, and an event arrives in a later turn", VerifyStringAndEventAsync);
        passed &= await HostLoopChecks.Check("a member runs with bytes and with none", VerifyRuns);
        passed &= await HostLoopChecks.Check("unsubscribe stops delivery", VerifyUnsubscribeAsync);
        passed &= await HostLoopChecks.Check("an empty message arrives as null bytes and a length of 0", VerifyEmptyMessage);
        passed &= await HostLoopChecks.Check("a negative length is a fault and runs nothing", () => VerifyBadLength(false, -1, "negative argument length, -1"));
        passed &= await HostLoopChecks.Check("a length past int.MaxValue is a fault and runs nothing", () => VerifyBadLength(false, unchecked((nint)int.MaxValue + 1), "2147483648 bytes"));
        passed &= await HostLoopChecks.Check("null bytes with a length are a fault and run nothing", () => VerifyBadLength(true, 3, "null argument and a length of 3"));
        passed &= await HostLoopChecks.Check("a throwing member is the method's failure and does not reach Swift", VerifyThrowingMember);
        passed &= await HostLoopChecks.Check("reportFault reaches OnFault with the managed stack on the main thread", () => VerifyReportFault(offMain: false));
        passed &= await HostLoopChecks.Check("reportFault reaches OnFault with the managed stack off the main thread", () => VerifyReportFault(offMain: true));
        passed &= await HostLoopChecks.Check("Swift's weak port is nil once the host disposes the port", VerifyWeakPortAsync);
        passed &= await HostLoopChecks.Check("the port releases the sink when it disposes the exporter", VerifySinkReleaseAsync);
        passed &= await HostLoopChecks.Check("a rejected batch reaches OnFault with the stack that delivered it", VerifyRejectedBatch);
        passed &= await HostLoopChecks.Check("an awaited run answers through the port, and its completion carries the 64-bit id", VerifyAwaitedRunThroughThePortAsync);
        passed &= await HostLoopChecks.Check("an awaited run through the connection returns after the change its Task made", VerifyAwaitedRunThroughTheConnectionAsync);
        passed &= await HostLoopChecks.Check("cancelling the awaiting task cancels the C# token, and the call returns once the method ends", VerifyAwaitedCancelAsync);
        return passed;
    }

    /// <summary>
    /// A separate launch: a fixture that wrongly kept the port strongly calls it after the host disposed it, and the
    /// process must end with the port's fixed message. The runner requires that message, not a PASS.
    /// </summary>
    internal static void CallDisposedPort()
    {
        using var screen = new Screen();
        screen.Fixture.KeepPortStrongly();
        screen.Port.Dispose();
        Console.WriteLine("Calling the port after its host disposed it.");
        screen.Fixture.CallKeptPort();
        Console.WriteLine("FAIL the disposed port's call returned");
    }

    // Swift code that gets the port untyped, as Any or NSObject, finds it by a cast to OahuPort, which asks the
    // Objective-C runtime whether the class adopts the protocol. A plain NSObject must not pass, or the check proves
    // nothing.
    private static void VerifyPortConforms()
    {
        using var screen = new Screen();
        using var plain = new NSObject();
        if (!Fixture.ConformsToPort(screen.Port) || Fixture.ConformsToPort(plain))
            throw new InvalidOperationException("Swift does not see the port, and only the port, as an OahuPort.");
    }

    /// <summary>
    /// A separate launch: the exporter sends a keyed-list batch whose second operation breaks a rule, to a connection
    /// that stops as in an app, under a host with the default handlers. The process must end with the loop's message,
    /// which carries Swift's report, before Swift's own stop. The runner requires that message, not a PASS.
    /// </summary>
    internal static void RejectBatchInApp()
    {
        using var screen = new Screen(endsProcess: true);
        screen.Fixture.ConnectStoppingProcess();
        screen.Fixture.OpenRows(ProbeExporter.Rows);
        Console.WriteLine("Sending a batch whose second operation breaks a rule.");
        screen.Fixture.RunEmpty(ProbeExporter.SendInvalidBatch);
        Console.WriteLine("FAIL the rejected batch did not end the process");
    }

    // The batch inserts at 1 into one row, then removes at 2 from two. The member only sets the state the list is
    // written from and returns; the exporter sends the batch as the outermost native call, the member's run, drains.
    // Swift reports the second operation, before applying any of the batch, while that delivery is on the stack: the
    // report reaches OnFault on the main thread with a stack through the port's reportFault and the sink's delivery
    // to the drain, and without the code that changed the state, which had returned: neither the member's handler
    // nor the state's setter is on it. The source's own delivery may be, as a frame of StateSource or not, as the
    // runtime inlines it or not, so only those two frames are forbidden. The fixture's stop returns, so the screen
    // keeps the rows it had and the stop logs Swift's message once.
    private static void VerifyRejectedBatch()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.OpenRows(ProbeExporter.Rows);
        screen.Fixture.RunEmpty(ProbeExporter.SendInvalidBatch);
        screen.Fixture.LogRows();
        var log = Fixture.TakeLog();

        var (fault, onMain) = screen.Faults.Single();
        if (fault is not OahuFaultException || !onMain ||
            !fault.Message.Contains("position 1", StringComparison.Ordinal) ||
            !fault.Message.Contains("list size 2", StringComparison.Ordinal))
            throw new InvalidOperationException("The rejected batch's report lost its diagnostic.", fault);
        var stack = fault.StackTrace ?? "";
        if (!stack.Contains("AppleExporterPort.ReportFault", StringComparison.Ordinal) ||
            !stack.Contains("NativeSink.Receive", StringComparison.Ordinal) ||
            !stack.Contains("OahuLoop.ExitNativeCall", StringComparison.Ordinal) ||
            stack.Contains("ProbeExporter.CallMember", StringComparison.Ordinal) ||
            stack.Contains("StateSource`1.Set(", StringComparison.Ordinal))
            throw new InvalidOperationException("The rejected batch's stack does not show its delivery: " + stack, fault);
        ExpectInOrder(log, "rows 4 = a", "stopped: " + fault.Message, "ran " + ProbeExporter.SendInvalidBatch, "holds a");
        if (log.Count(static line => line.StartsWith("stopped: ", StringComparison.Ordinal)) != 1 ||
            log.Any(static line => line.StartsWith("rows 4 = a,", StringComparison.Ordinal)) || screen.Failures.Count != 0)
            throw new InvalidOperationException("The rejected batch was applied, or stopped more than once: " + Join(log));
    }

    private static void VerifyReplayAndNestedRun()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        // The apply of the replayed 1 runs member 0 with 5, whose delivery arrives before the subscribe returns.
        screen.Fixture.OpenInt(0, member: 0, when: 1, run: 5);
        var log = Fixture.TakeLog();
        ExpectInOrder(log, "decode 0 = 1", "apply 0 = 1", "ran 0 with 5", "decode 0 = 5", "apply 0 = 5", "opened 0");
        if (log[^1] != "opened 0" || screen.Exporter.Count.Current != 5)
            throw new InvalidOperationException("The replay or the nested run did not finish inside subscribe: " + Join(log));
        screen.ExpectNoFaultOrFailure();
    }

    private static async Task VerifyStringAndEventAsync()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.OpenString(1);
        screen.Fixture.OpenEvent(2);
        var log = Fixture.TakeLog();
        ExpectInOrder(log, "decode 1 = first", "opened 1", "opened 2");
        if (log.Any(static line => line.StartsWith("decode 2", StringComparison.Ordinal)))
            throw new InvalidOperationException("An event stream replayed: " + Join(log));

        screen.Exporter.Events.Publish("hello");
        await WaitForLog(log, "decode 2 = hello");
        screen.ExpectNoFaultOrFailure();
    }

    private static void VerifyRuns()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.RunInt(0, 42);
        if (screen.Exporter.Count.Current != 42)
            throw new InvalidOperationException("A member's int argument did not arrive: " + screen.Exporter.Count.Current);
        screen.Fixture.RunEmpty(1);
        if (screen.Exporter.Count.Current != 43)
            throw new InvalidOperationException("A member without an argument did not run: " + screen.Exporter.Count.Current);
        screen.ExpectNoFaultOrFailure();
        Fixture.TakeLog();
    }

    private static async Task VerifyUnsubscribeAsync()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.OpenInt(0);
        Fixture.TakeLog();

        // Delivered in a later turn while subscribed, and not once unsubscribed.
        screen.Exporter.Count.Set(8);
        var log = new List<string>();
        await WaitForLog(log, "decode 0 = 8");
        screen.Fixture.Unsubscribe(0);
        screen.Exporter.Count.Set(9);
        await Task.Delay(200);
        log.AddRange(Fixture.TakeLog());
        if (!log.Contains("finish 0") || log.Contains("decode 0 = 9"))
            throw new InvalidOperationException("A change arrived after unsubscribe: " + Join(log));
        screen.ExpectNoFaultOrFailure();
    }

    private static void VerifyEmptyMessage()
    {
        using var screen = new Screen();
        screen.Fixture.ConnectRecordingSink();
        screen.Fixture.SubscribeRaw(3);
        screen.Fixture.SubscribeRaw(0);
        var log = Fixture.TakeLog();
        // The int 1 is the one byte 2, its zigzag value.
        ExpectInOrder(log, "raw 3 bytes null length 0", "raw 0 bytes set length 1 first 2");
        screen.ExpectNoFaultOrFailure();
    }

    private static void VerifyBadLength(bool nullBytes, nint length, string expected)
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.RunRaw(0, nullBytes, length);
        var fault = screen.Faults.Single().Fault;
        if (!fault.Message.Contains(expected, StringComparison.Ordinal) || screen.Exporter.Count.Current != 1 ||
            screen.Failures.Count != 0 || !Fixture.TakeLog().Contains("ran raw 0"))
            throw new InvalidOperationException("A bad argument length was not reported as a fault: " + fault.Message, fault);
    }

    private static void VerifyThrowingMember()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.RunEmpty(ProbeExporter.Throws);
        var log = Fixture.TakeLog();
        if (!log.Contains("ran " + ProbeExporter.Throws) || screen.Faults.Count != 0 ||
            screen.Failures.SingleOrDefault()?.Message != ProbeExporter.ThrowsMessage)
            throw new InvalidOperationException("A throwing member did not stay the method's failure: " + Join(log));
    }

    private static void VerifyReportFault(bool offMain)
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        var message = offMain ? "A native fault off the main thread." : "A native fault on the main thread.";
        if (offMain)
            screen.Fixture.ReportFaultOffMain(message);
        else
            screen.Fixture.ReportFault(message);
        var (fault, onMain) = screen.Faults.Single();
        if (!fault.Message.Contains(message, StringComparison.Ordinal) || onMain == offMain ||
            fault.StackTrace?.Contains("AppleExporterPort.ReportFault", StringComparison.Ordinal) != true)
            throw new InvalidOperationException($"The native fault lost its message, thread or stack (on main: {onMain}).", fault);
    }

    private static async Task VerifyWeakPortAsync()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        if (!screen.Fixture.HasPort)
            throw new InvalidOperationException("The fixture lost the port while the host held it.");
        screen.Port.Dispose();
        // Past the run loop's autorelease pool, which could hold the last reference.
        await Task.Delay(50);
        if (screen.Fixture.HasPort)
            throw new InvalidOperationException("Swift's weak port outlived the host's Dispose.");
        Fixture.TakeLog();
    }

    private static async Task VerifySinkReleaseAsync()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.OpenInt(0);
        // Only the port's sink keeps the connection now.
        screen.Fixture.DropConnection();
        await Task.Delay(50);
        var log = Fixture.TakeLog();
        if (log.Contains("connection released") || !screen.Port.HoldsSink)
            throw new InvalidOperationException("The connection was released while the port held it: " + Join(log));

        screen.Port.Dispose();
        await Task.Delay(50);
        log = Fixture.TakeLog();
        if (!log.Contains("connection released") || screen.Port.HoldsSink)
            throw new InvalidOperationException("Disposing the port did not release its sink: " + Join(log));
        screen.ExpectNoFaultOrFailure();
    }

    // The port's runMember:call:bytes:length: answers with a BOOL, and the sink's completeCall: carries the id, both
    // past 32 bits. A member that adds one has completed when the call returns, so no completion follows; Hold's Task
    // is still running, so the completion follows once it ends, in a later pass, on the main thread. A null argument
    // with a length is a fault, the member does not run, and no completion follows.
    private static async Task VerifyAwaitedRunThroughThePortAsync()
    {
        using var screen = new Screen();
        screen.Fixture.ConnectRecordingSink();
        const long Added = 0x1_0000_0001, Held = 0x1_0000_0002, Refused = 0x1_0000_0003;
        screen.Fixture.RunRawAwaited(1, Added, false, 0);
        screen.Fixture.RunRawAwaited(ProbeExporter.Hold, Held, false, 0);
        var log = Fixture.TakeLog();
        ExpectInOrder(log, $"ran awaited raw 1 call {Added} returned true", $"ran awaited raw {ProbeExporter.Hold} call {Held} returned false");
        await Task.Delay(100);
        log.AddRange(Fixture.TakeLog());
        if (log.Any(static line => line.StartsWith("complete", StringComparison.Ordinal)) || screen.Exporter.Count.Current != 2)
            throw new InvalidOperationException("A completion came before Hold ended, or a member did not run: " + Join(log));

        screen.Exporter.ReleaseHold();
        await WaitForLog(log, $"complete {Held}");
        if (log.Any(static line => line.StartsWith("complete", StringComparison.Ordinal) && line != $"complete {Held}") ||
            screen.Exporter.Count.Current != 102)
            throw new InvalidOperationException("The completion was not Hold's alone, on the main thread: " + Join(log));
        screen.ExpectNoFaultOrFailure();

        screen.Fixture.RunRawAwaited(1, Refused, true, 3);
        log = Fixture.TakeLog();
        var fault = screen.Faults.Single().Fault;
        if (!log.Contains($"ran awaited raw 1 call {Refused} returned true") ||
            !fault.Message.Contains("null argument and a length of 3", StringComparison.Ordinal) ||
            screen.Exporter.Count.Current != 102)
            throw new InvalidOperationException("A bad awaited argument was not a fault that returns true: " + Join(log), fault);
    }

    // Through the Swift connection. The fixture starts each call in a new task, so the member runs after the fixture's
    // call has returned: that scheduling is all the order of "started awaited 1" shows, not that the call suspends,
    // since a call the port answers at once returns without suspending. A member that completes at once lets the call
    // return after its change has been applied, and Hold's call waits until its Task ends, and returns after the change
    // the Task made before it ended has been applied.
    private static async Task VerifyAwaitedRunThroughTheConnectionAsync()
    {
        using var screen = new Screen();
        screen.Fixture.Connect();
        screen.Fixture.OpenInt(0);
        Fixture.TakeLog();
        screen.Fixture.RunAwaitedEmpty(1);
        var log = new List<string>();
        await WaitForLog(log, "awaited 1 returned");
        // The task runs the member in a later turn, after the fixture logged that it started it.
        ExpectInOrder(log, "started awaited 1", "decode 0 = 2", "apply 0 = 2", "awaited 1 returned");

        screen.Fixture.RunAwaitedEmpty(ProbeExporter.Hold);
        await Task.Delay(100);
        log.AddRange(Fixture.TakeLog());
        if (!log.Contains("started awaited " + ProbeExporter.Hold) || log.Contains($"awaited {ProbeExporter.Hold} returned"))
            throw new InvalidOperationException("Hold's call returned while its Task was running: " + Join(log));

        screen.Exporter.ReleaseHold();
        await WaitForLog(log, $"awaited {ProbeExporter.Hold} returned");
        ExpectInOrder(log, "started awaited " + ProbeExporter.Hold, "decode 0 = 102", "apply 0 = 102", $"awaited {ProbeExporter.Hold} returned");
        screen.ExpectNoFaultOrFailure();
    }

    // The fixture runs WaitForCancel through a port that logs each cancel the connection sends, keeps the call's task
    // and cancels it. The cancel reaches the port in a later turn, not inside the task's cancel, and the exporter's
    // Cancel cancels the method's own token. The call goes on waiting until the method ends, after a change it makes as
    // it stops, with the cancellation it ends with, which is expected and is not a failure. Then neither a cancel of the
    // task, which has returned, nor a cancelCall: straight to the port with that call's id or one never given, does
    // anything.
    private static async Task VerifyAwaitedCancelAsync()
    {
        using var screen = new Screen();
        screen.Fixture.ConnectLoggingCancels();
        screen.Fixture.OpenInt(0);
        Fixture.TakeLog();
        screen.Fixture.RunAwaitedKept(ProbeExporter.WaitForCancel);
        await Task.Delay(100);
        var log = Fixture.TakeLog();
        if (!log.Contains("started awaited " + ProbeExporter.WaitForCancel) || !screen.Exporter.Waiting ||
            log.Any(static line => line.StartsWith("cancel", StringComparison.Ordinal) || line.StartsWith("awaited", StringComparison.Ordinal)))
            throw new InvalidOperationException("WaitForCancel did not start, or returned or was cancelled at once: " + Join(log));

        screen.Fixture.CancelKeptCall();
        log.AddRange(Fixture.TakeLog());
        if (log.Contains("cancel sent 1") || screen.Exporter.TokenCancelled)
            throw new InvalidOperationException("The cancel reached the port inside the task's cancel: " + Join(log));
        await WaitForLog(log, $"awaited {ProbeExporter.WaitForCancel} returned");
        ExpectInOrder(
            log, "cancelled the awaited task", "cancel sent 1", "decode 0 = 1001", "apply 0 = 1001",
            $"awaited {ProbeExporter.WaitForCancel} returned");
        if (!screen.Exporter.TokenCancelled || screen.Exporter.Waiting || log.Count(static line => line.StartsWith("cancel sent", StringComparison.Ordinal)) != 1)
            throw new InvalidOperationException("The C# token was not cancelled once, or the method had not ended: " + Join(log));
        screen.ExpectNoFaultOrFailure();

        screen.Fixture.CancelKeptCall();
        screen.Fixture.CancelRaw(1);
        screen.Fixture.CancelRaw(0x1_0000_0009);
        await Task.Delay(100);
        log = Fixture.TakeLog();
        ExpectInOrder(log, "cancelled the awaited task", "cancelled raw 1", "cancelled raw " + 0x1_0000_0009);
        if (log.Any(static line => line.StartsWith("cancel sent", StringComparison.Ordinal)) || screen.Exporter.Count.Current != 1001)
            throw new InvalidOperationException("A cancel after the call returned did something: " + Join(log));
        screen.ExpectNoFaultOrFailure();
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
            log.AddRange(Fixture.TakeLog());
            if (log.Contains(line))
                return;
            await Task.Delay(20);
        }

        throw new TimeoutException($"'{line}' did not arrive: " + Join(log));
    }

    private static string Join(List<string> log) => string.Join(" | ", log);

    /// <summary>One screen's pieces, as a host will put them together.</summary>
    private sealed class Screen : IDisposable
    {
        // With endsProcess, the host is an app's: the default handlers, and a fault ends the process.
        internal Screen(bool endsProcess = false)
        {
            Host = endsProcess
                ? new AppleMainThreadHost(null)
                : new AppleMainThreadHost(
                    new OahuHostOptions
                    {
                        OnFailure = failure => Failures.Add(failure.Exception),
                        OnFault = fault => { lock (Faults) Faults.Add((fault, NSThread.IsMain)); },
                    },
                    endProcess: static _ => { },
                    failFast: static message => throw new InvalidOperationException("Unexpected fail-fast: " + message));
            Loop = new OahuLoop(Host, Host, Host);
            Exporter = new ProbeExporter();
            Port = new AppleExporterPort(Exporter);
            Fixture = Fixture.Create(Port);
            // What an earlier check's objects logged as they went, such as a connection released with its fixture.
            Fixture.TakeLog();
        }

        internal List<(Exception Fault, bool OnMain)> Faults { get; } = [];

        internal List<Exception> Failures { get; } = [];

        internal AppleMainThreadHost Host { get; }

        internal OahuLoop Loop { get; }

        internal ProbeExporter Exporter { get; }

        internal AppleExporterPort Port { get; }

        internal Fixture Fixture { get; }

        internal void ExpectNoFaultOrFailure()
        {
            if (Faults.Count != 0)
                throw new InvalidOperationException("Unexpected fault.", Faults[0].Fault);
            if (Failures.Count != 0)
                throw new InvalidOperationException("Unexpected failure.", Failures[0]);
        }

        public void Dispose()
        {
            Fixture.Dispose();
            Port.Dispose();
            Loop.Dispose();
        }
    }

    /// <summary>
    /// Streams 0, an int state; 1, a string state; 2, string events; 3, a state of no value, whose messages are empty;
    /// 4, a keyed list of string rows. Members 0, which sets the int; 1, which adds one to it; 2, which throws; 3, which
    /// has the keyed list send a batch whose second operation breaks a rule; 4, Hold, a Task that waits for
    /// <see cref="ReleaseHold"/> and then adds 100 to the int before it ends; 5, WaitForCancel, a Task that takes a
    /// token, waits until it is cancelled, then adds 1000 to the int and ends with the cancellation.
    /// </summary>
    private sealed class ProbeExporter() : OahuExporter("PortProbe", 3)
    {
        internal const int Throws = 2;
        internal const string ThrowsMessage = "The member threw.";
        internal const int Rows = 4;
        internal const int SendInvalidBatch = 3;
        internal const int Hold = 4;
        internal const int WaitForCancel = 5;

        private TaskCompletionSource? _held;

        private readonly StateSource<bool> _invalidBatch = new(false);

        internal StateSource<int> Count { get; } = new(1);

        /// <summary>Whether WaitForCancel is running.</summary>
        internal bool Waiting { get; private set; }

        /// <summary>Whether WaitForCancel saw its token cancelled.</summary>
        internal bool TokenCancelled { get; private set; }

        internal StateSource<string> Name { get; } = new("first");

        internal EventSource<string> Events { get; } = new();

        internal StateSource<OahuUnit> Unit { get; } = new(default);

        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            0 => Forward(stream, Count, static (writer, value) => writer.WriteInt(value)),
            1 => Forward(stream, Name, static (writer, value) => writer.WriteString(value)),
            2 => Forward(stream, Events, static (writer, value) => writer.WriteString(value)),
            3 => Forward(stream, Unit, static (_, _) => { }),
            Rows => Forward(stream, _invalidBatch, WriteBatch),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case 0:
                    Call(argument, static (ref Wire.OahuReader reader) => reader.ReadInt(), Count.Set);
                    break;
                case 1:
                    Call(argument, () => Count.Set(Count.Current + 1));
                    break;
                case Throws:
                    Call(argument, static () => throw new InvalidOperationException(ThrowsMessage));
                    break;
                case SendInvalidBatch:
                    Call(argument, () => _invalidBatch.Set(true));
                    break;
                case Hold:
                    CallTask(argument, HoldAsync);
                    break;
                case WaitForCancel:
                    CallTask(argument, WaitForCancelAsync);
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

        private async Task WaitForCancelAsync(CancellationToken token)
        {
            Waiting = true;
            try
            {
                await Task.Delay(System.Threading.Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                TokenCancelled = true;
                Count.Set(Count.Current + 1000);
                throw;
            }
            finally
            {
                Waiting = false;
            }
        }

        // The replay is one row; the invalid batch inserts a second and then removes at 2, past the end.
        private static void WriteBatch(Wire.OahuWriter writer, bool invalid)
        {
            ListOp<Row>[] operations = invalid
                ? [new ListOp<Row>.Insert(1, new Row("b")), new ListOp<Row>.Remove(2)]
                : [new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, new Row("a"))];
            writer.WriteBatch(operations, static (rowWriter, row) => rowWriter.WriteString(row.Key));
        }

        private sealed record Row(string Key) : IOahuKeyed;
    }
}
