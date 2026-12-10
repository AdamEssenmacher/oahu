using AdamE.Oahu.Hosting;
using AdamE.Oahu.Wire;
using Android.App;
using Android.OS;
using Android.Util;

namespace AdamE.Oahu.Android.Smoke;

[Activity(Name = "com.adamessenmacher.oahu.jnismoke.ProbeActivity", MainLauncher = true, Exported = true)]
public sealed class ProbeActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        try
        {
            VerifyCalls();
            VerifyRejectedBatch();
            VerifyReadOnlyMessages();
            VerifyNullFault(static port => port.Connect(null!), "null sink");
            VerifyNullFault(static port => port.Run(0, null!), "null argument buffer");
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

    private static void VerifyCalls()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        var exporter = new ProbeExporter();
        using var port = new AndroidExporterPort(exporter);
        BridgeProbe.VerifyCalls(port);
        if (host.Faults.Count != 0 || exporter.Count.Current != 322)
            throw new InvalidOperationException("The managed exporter did not finish the screen calls.");
    }

    private static void VerifyReadOnlyMessages()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var port = new AndroidExporterPort(new ProbeExporter());
        BridgeProbe.VerifyReadOnlyMessages(port);
        if (host.Faults.Count != 0)
            throw new InvalidOperationException("The read-only delivery faulted.", host.Faults[0]);
    }

    // The port leaves a null to the loop, so the host's fault sink receives Oahu's diagnostic and the call returns.
    private static void VerifyNullFault(Action<AndroidExporterPort> call, string expected)
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var port = new AndroidExporterPort(new ProbeExporter());
        call(port);
        var fault = host.Faults.Single();
        if (fault is not OahuFaultException || !fault.Message.Contains(expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"The port did not report a {expected} through the loop.", fault);
    }

    private static void VerifyRejectedBatch()
    {
        using var host = new ProbeHost();
        using var loop = new OahuLoop(host, host, host);
        using var port = new AndroidExporterPort(new ProbeExporter());
        BridgeProbe.VerifyRejectedBatch(port);
        var fault = host.Faults.Single();
        if (!host.FaultWasOnUiThread || fault is not OahuFaultException ||
            !fault.Message.Contains("position 1", StringComparison.Ordinal) ||
            !fault.Message.Contains("list size 2", StringComparison.Ordinal) ||
            fault.StackTrace?.Contains(nameof(AndroidExporterPort.ReportFault), StringComparison.Ordinal) != true)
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

    private sealed class ProbeHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink, IDisposable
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
        public void ReportFailure(Exception exception) => throw new InvalidOperationException("Unexpected member failure.", exception);
        public void Dispose() => _handler.Dispose();
    }
}
