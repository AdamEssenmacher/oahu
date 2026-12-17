using AdamE.Oahu.Hosting;
using AdamE.Oahu.Wire;
using Android.App;
using Android.OS;
using Android.Runtime;
using Android.Util;
using Java.Interop;

namespace AdamE.Oahu.Android.Smoke;

[Activity(Name = "com.adamessenmacher.oahu.jnismoke.ProbeActivity", MainLauncher = true, Exported = true)]
public sealed class ProbeActivity : Activity
{
    // The checks run once per process: the process's loop they create stays. A recreated activity only finishes, and
    // logs nothing, so the runner sees one result.
    private static bool s_started;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (s_started)
        {
            Finish();
            return;
        }

        s_started = true;
        if (Intent?.GetStringExtra(ModeExtra) == ForeignRunMode)
        {
            RunOnForeignPort();
            return;
        }

        _ = RunChecksAsync();
    }

    // The runner's expected-crash case starts the activity with this extra. The activity then calls the JVM run
    // method of a managed port that is not the exporter's, which the run connector must answer by ending the process
    // with its message naming the type. Nothing is logged under the smoke tag, so neither PASS nor FAIL can appear.
    private const string ModeExtra = "oahu_mode";
    private const string ForeignRunMode = "foreign-run";

    private static unsafe void RunOnForeignPort()
    {
        var other = new OtherPort();
        using var portType = new JniType("com/adamessenmacher/oahu/abi/OahuPort");
        var run = portType.GetInstanceMethod("run", "(ILjava/nio/ByteBuffer;)V");
        using var payload = Java.Nio.ByteBuffer.AllocateDirect(1)!;
        var args = stackalloc JniArgumentValue[2];
        args[0] = new JniArgumentValue(0);
        args[1] = new JniArgumentValue(payload.PeerReference);
        JniEnvironment.InstanceMethods.CallVoidMethod(other.PeerReference, run, args);
        // Reached only if the connector let the call through.
        Log.Error("OahuJniSmoke", "FAIL The run connector returned from a call on a port other than the exporter's.");
    }

    // Starts inside OnCreate on the main thread; after an await it resumes there through the runtime's context.
    private async Task RunChecksAsync()
    {
        try
        {
            VerifyCalls();
            VerifyBorrowedBuffers();
            VerifyRejectedBatch();
            VerifyReadOnlyMessages();
            VerifyNullFault(KotlinProbes.ConnectNull, "null sink");
            VerifyNullFault(KotlinProbes.RunNull, "null argument buffer");
            VerifyNullFault(VerifyRunAwaitedNull, "null argument buffer");
            VerifyDisposedPortActivates();
            VerifyRunAcceptsOnlyTheExporterPort();
            await AwaitedChecks.VerifyAsync();
            // Last: the process's loop stays on the main thread, where the checks above create loops of their own.
            await HostLoopChecks.VerifyBeforeInitializeAsync(this);
            await HostLoopChecks.VerifyProcessLoopAsync();
            await ContainerChecks.VerifyAsync(this);
            await MountChecks.VerifyAsync(this);
            Log.Info("OahuJniSmoke", "PASS");
        }
        catch (Exception failure)
        {
            Log.Error("OahuJniSmoke", "FAIL " + failure);
        }
        finally
        {
            Finish();
        }
    }

    // The port does not own its exporter, so each check disposes both: the port first, as a screen's owner does.
    private static void VerifyCalls()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();
        using var port = new AndroidExporterPort(exporter);
        KotlinProbes.VerifyCalls(port);
        if (host.Faults.Count != 0 || exporter.Count.Current != 322)
            throw new InvalidOperationException("The managed exporter did not finish the screen calls.");
    }

    private static unsafe void VerifyBorrowedBuffers()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();
        using var port = new AndroidExporterPort(exporter);
        using var portType = new JniType("com/adamessenmacher/oahu/abi/OahuPort");
        using var bufferType = new JniType("java/nio/ByteBuffer");
        var run = portType.GetInstanceMethod("run", "(ILjava/nio/ByteBuffer;)V");
        var duplicate = bufferType.GetInstanceMethod("duplicate", "()Ljava/nio/ByteBuffer;");
        var args = stackalloc JniArgumentValue[2];
        args[0] = new JniArgumentValue(0);
        // Each call carries its own value, so a call that never reaches the exporter fails its own check.
        var expected = exporter.Count.Current;
        foreach (bool direct in new[] { false, true })
        {
            // A managed caller owns this peer. The second call gets a fresh Java view with no managed peer.
            using var managed = direct ? Java.Nio.ByteBuffer.AllocateDirect(1)! : Java.Nio.ByteBuffer.Allocate(1)!;
            managed.Put(0, EncodeSmallInt(++expected));
            args[1] = new JniArgumentValue(managed.PeerReference);
            JniEnvironment.InstanceMethods.CallVoidMethod(port.PeerReference, run, args);
            if (exporter.Count.Current != expected)
                throw new InvalidOperationException("A caller's own buffer did not reach the exporter.");
            if (managed.Remaining() != 1 || !ReferenceEquals(JniEnvironment.Runtime.ValueManager.PeekPeer(managed.PeerReference), managed))
                throw new InvalidOperationException("A member call disposed or replaced the caller's buffer peer.");

            managed.Put(0, EncodeSmallInt(++expected));
            var fresh = JniEnvironment.InstanceMethods.CallObjectMethod(managed.PeerReference, duplicate);
            try
            {
                args[1] = new JniArgumentValue(fresh);
                JniEnvironment.InstanceMethods.CallVoidMethod(port.PeerReference, run, args);
                if (exporter.Count.Current != expected)
                    throw new InvalidOperationException("A borrowed buffer did not reach the exporter.");
                if (JniEnvironment.Runtime.ValueManager.PeekPeer(fresh) is not null)
                    throw new InvalidOperationException("A member call registered a managed peer for a borrowed buffer.");
            }
            finally
            {
                JniObjectReference.Dispose(ref fresh);
            }
        }
        if (host.Faults.Count != 0)
            throw new InvalidOperationException("A borrowed buffer faulted.", host.Faults[0]);

        // Managed callers can also invoke a Kotlin implementation through the interface binding.
        using var kotlinPort = KotlinProbes.ForwardingPort(port);
        using var payload = Java.Nio.ByteBuffer.Wrap([42])!;
        kotlinPort.Run(0, payload);
        if (host.Faults.Count != 0 || exporter.Count.Current != 21 || payload.Position() != 0)
            throw new InvalidOperationException("The managed call through the Kotlin port lost its argument.");
    }

    // The one-byte wire form of a small non-negative int: its zigzag value.
    private static sbyte EncodeSmallInt(int value) => checked((sbyte)(value * 2));

    private static void VerifyReadOnlyMessages()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();
        using var port = new AndroidExporterPort(exporter);
        KotlinProbes.VerifyReadOnlyMessages(port);
        if (host.Faults.Count != 0)
            throw new InvalidOperationException("The read-only delivery faulted.", host.Faults[0]);
    }

    // The port leaves a null to the loop, so the host's fault sink receives Oahu's diagnostic and the call returns.
    private static void VerifyNullFault(Action<AndroidExporterPort> call, string expected)
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();
        using var port = new AndroidExporterPort(exporter);
        call(port);
        var fault = host.Faults.Single();
        if (fault is not OahuFaultException || !fault.Message.Contains(expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"The port did not report a {expected} through the loop.", fault);
    }

    // An awaited run whose argument is a fault runs nothing, and answers true, since no completion follows.
    private static void VerifyRunAwaitedNull(AndroidExporterPort port)
    {
        if (!KotlinProbes.RunAwaitedNull(port))
            throw new InvalidOperationException("An awaited run with a null argument buffer answered false.");
    }

    // Kotlin holds the port weakly, so its Java object can be called after Dispose. The runtime must then make a peer
    // that ends the app with Oahu's message, not throw into the JVM because it cannot make one.
    private static void VerifyDisposedPortActivates()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();
        var port = new AndroidExporterPort(exporter);
        var java = port.PeerReference.NewGlobalRef();
        try
        {
            port.Dispose();
            using var peer = Java.Lang.Object.GetObject<AndroidExporterPort>(java.Handle, JniHandleOwnership.DoNotTransfer);
            if (peer is null || ReferenceEquals(peer, port) || host.Faults.Count != 0)
                throw new InvalidOperationException("A disposed port's Java object has no managed peer for its calls.");
        }
        finally
        {
            JniObjectReference.Dispose(ref java);
        }
    }

    // A Java call of run that reaches any other managed object ends the process, which this activity cannot observe.
    // The decision before that end is checked here: the exporter's port is accepted, while another managed port and a
    // Kotlin port's invoker are refused with a message naming their type.
    private static void VerifyRunAcceptsOnlyTheExporterPort()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();
        using var port = new AndroidExporterPort(exporter);
        if (!ReferenceEquals(Abi.IOahuPortInvoker.FindRunTarget(port.Handle, out _), port))
            throw new InvalidOperationException("The run connector refused the exporter's port.");

        using var other = new OtherPort();
        using var kotlinPort = KotlinProbes.ForwardingPort(port);
        (Java.Lang.Object Candidate, string Name)[] refused =
            [(other, nameof(OtherPort)), ((Java.Lang.Object)kotlinPort, "IOahuPortInvoker")];
        foreach (var (candidate, name) in refused)
        {
            if (Abi.IOahuPortInvoker.FindRunTarget(candidate.Handle, out var rejection) is not null ||
                !rejection.Contains(name, StringComparison.Ordinal))
                throw new InvalidOperationException($"The run connector did not refuse {name} by name.");
        }
    }

    // A managed port other than the exporter's, which only this test assembly can write.
    private sealed class OtherPort : Java.Lang.Object, Abi.IOahuPort
    {
        public void Connect(Abi.IOahuSink sink) { }
        public void ReportFault(string message) { }
        public void Run(int member, Java.Nio.ByteBuffer argument) { }
        public bool RunAwaited(int member, long call, Java.Nio.ByteBuffer argument) => true;
        public void Cancel(long call) { }
        public void Subscribe(int stream) { }
        public void Unsubscribe(int stream) { }
    }

    private static void VerifyRejectedBatch()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var exporter = new ProbeExporter();
        using var port = new AndroidExporterPort(exporter);
        KotlinProbes.VerifyRejectedBatch(port);
        var fault = host.Faults.Single();
        if (!host.FaultWasOnUiThread || fault is not OahuFaultException ||
            !fault.Message.Contains("position 1", StringComparison.Ordinal) ||
            !fault.Message.Contains("list size 2", StringComparison.Ordinal) ||
            fault.StackTrace?.Contains("AndroidExporterPort.ReportFault", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("The keyed-list fault lost its delivery diagnostic.", fault);
    }

    private sealed class ProbeExporter() : OahuExporter("BridgeProbe", 1)
    {
        internal StateSource<int> Count { get; } = new(1);
        private readonly StateSource<bool> _invalidBatch = new(false);

        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            0 => Forward(stream, Count, static (writer, count) => writer.WriteInt(count)),
            1 => Forward(stream, _invalidBatch, WriteBatch),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case 0:
                    Call(argument, static (ref OahuReader reader) => reader.ReadInt(), Count.Set);
                    break;
                case 1:
                    Call(argument, () => Count.Set(Count.Current + 1));
                    break;
                case 2:
                    Call(argument, () => _invalidBatch.Set(true));
                    break;
            }
        }

        private sealed record Row(string Key) : IOahuKeyed;

        private static void WriteBatch(OahuWriter writer, bool invalid)
        {
            ListOp<Row>[] operations = invalid
                ? [new ListOp<Row>.Insert(1, new Row("b")), new ListOp<Row>.Remove(2)]
                : [new ListOp<Row>.Clear(), new ListOp<Row>.Insert(0, new Row("a"))];
            writer.WriteBatch(operations, static (rowWriter, row) => rowWriter.WriteString(row.Key));
        }
    }

    internal sealed class ProbeHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink, IDisposable
    {
        private readonly Handler _handler = new(Looper.MainLooper!);
        internal List<Exception> Faults { get; } = [];
        internal bool FaultWasOnUiThread { get; private set; }
        public bool IsOnThread => Looper.MyLooper() == Looper.MainLooper;
        public bool TryPost(Action action) => _handler.Post(action);
        public void HandleFatalFault(Exception cause)
        {
            FaultWasOnUiThread = IsOnThread;
            Faults.Add(cause);
        }
        public void ReportFailure(OahuFailure failure) => throw new InvalidOperationException("Unexpected member failure.", failure.Exception);
        public void Dispose() => _handler.Dispose();
    }
}
