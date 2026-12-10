using System.Globalization;
using AdamE.Oahu.Hosting;
using Java.Interop;
using Java.Nio;

namespace AdamE.Oahu.Android;

/// <summary>The Java peer for one screen. The host owns it until the native screen closes.</summary>
/// <remarks>
/// The exporter reports a broken rule, such as a null sink, through its loop and returns. A failure that reaches a
/// catch here is the bridge's own, such as a JNI call that threw: <see cref="Fail"/> reports it through the same loop
/// and then ends the process, because the ABI lets nothing escape to the JVM.
/// </remarks>
internal sealed class AndroidExporterPort(OahuExporter exporter) : Java.Lang.Object, Abi.IOahuPort
{
    public void Connect(Abi.IOahuSink sink)
    {
        try
        {
            // A null sink stays null, so the exporter reports it with its own diagnostic.
            exporter.Connect(sink is null ? null! : new NativeSink(sink));
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    public void Subscribe(int stream)
    {
        try
        {
            exporter.Subscribe(stream);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    public void Unsubscribe(int stream)
    {
        try
        {
            exporter.Unsubscribe(stream);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    public unsafe void Run(int member, ByteBuffer argument)
    {
        try
        {
            if (argument is null)
            {
                exporter.ReportFault(
                    $"Member {member.ToString(CultureInfo.InvariantCulture)} was run with a null argument buffer.");
                return;
            }

            var offset = argument.Position();
            var length = argument.Limit() - offset;
            if (length == 0)
            {
                exporter.Run(member, []);
                return;
            }

            var address = JniEnvironment.IO.GetDirectBufferAddress(argument.PeerReference);
            if (address != IntPtr.Zero)
            {
                exporter.Run(member, new ReadOnlySpan<byte>((byte*)address + offset, length));
                GC.KeepAlive(argument);
                return;
            }

            // The ABI accepts a heap buffer as well. Only advance our duplicate.
            using var view = argument.Duplicate() ?? throw new InvalidOperationException("Could not duplicate the member buffer.");
            var bytes = new byte[length];
            view.Get(bytes);
            exporter.Run(member, bytes);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    public void ReportFault(string message)
    {
        try
        {
            exporter.ReportFault(message);
        }
        catch (Exception failure)
        {
            OahuLoop.EndProcess(failure);
        }
    }

    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing)
                exporter.Dispose();
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    // The host's fault sink sees the failure first. In an app it ends the process there; a sink that returns does not
    // keep the screen running.
    private void Fail(Exception failure)
    {
        try
        {
            var type = failure.GetType();
            exporter.ReportFault("The Android port failed with " + (type.FullName ?? type.Name) + ".", failure);
        }
        finally
        {
            OahuLoop.EndProcess(failure);
        }
    }

    private sealed class NativeSink(Abi.IOahuSink target) : IOahuSink
    {
        private static readonly JniType SinkType = new("com/adamessenmacher/oahu/abi/OahuSink");
        private static readonly JniMethodInfo ReceiveMethod =
            SinkType.GetInstanceMethod("receive", "(ILjava/nio/ByteBuffer;)V");
        private static readonly JniType BufferType = new("java/nio/ByteBuffer");
        private static readonly JniMethodInfo AsReadOnlyMethod =
            BufferType.GetInstanceMethod("asReadOnlyBuffer", "()Ljava/nio/ByteBuffer;");
        private static readonly byte[] EmptyBufferAddress = new byte[1];

        public unsafe void Receive(int stream, ReadOnlySpan<byte> message)
        {
            // NewDirectByteBuffer requires a non-null address even for a zero-length message.
            // Each active delivery owns its pin and local references until the callback returns.
            // The receiver gets a read-only view: the bytes are the exporter's, and may be reused after the callback.
            fixed (byte* start = message.IsEmpty ? EmptyBufferAddress : message)
            {
                var direct = JniEnvironment.IO.NewDirectByteBuffer((IntPtr)start, message.Length);
                var buffer = default(JniObjectReference);
                try
                {
                    buffer = JniEnvironment.InstanceMethods.CallObjectMethod(direct, AsReadOnlyMethod);
                    var arguments = stackalloc JniArgumentValue[2];
                    arguments[0] = new JniArgumentValue(stream);
                    arguments[1] = new JniArgumentValue(buffer);
                    JniEnvironment.InstanceMethods.CallVoidMethod(target.PeerReference, ReceiveMethod, arguments);
                }
                finally
                {
                    JniObjectReference.Dispose(ref buffer);
                    JniObjectReference.Dispose(ref direct);
                    GC.KeepAlive(target);
                }
            }
        }
    }
}
