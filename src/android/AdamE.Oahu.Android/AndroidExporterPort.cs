using AdamE.Oahu.Hosting;
using Java.Interop;
using Java.Nio;

namespace AdamE.Oahu.Android;

/// <summary>The Java peer for one screen. The host owns it until the native screen closes.</summary>
internal sealed class AndroidExporterPort(OahuExporter exporter) : Java.Lang.Object, Abi.IOahuPort
{
    public void Connect(Abi.IOahuSink sink)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(sink);
            exporter.Connect(new NativeSink(sink));
        }
        catch (Exception failure)
        {
            OahuLoop.EndProcess(failure);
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
            OahuLoop.EndProcess(failure);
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
            OahuLoop.EndProcess(failure);
        }
    }

    public unsafe void Run(int member, ByteBuffer argument)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(argument);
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
            OahuLoop.EndProcess(failure);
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

    private sealed class NativeSink(Abi.IOahuSink target) : IOahuSink
    {
        private static readonly JniType SinkType = new("com/adamessenmacher/oahu/abi/OahuSink");
        private static readonly JniMethodInfo ReceiveMethod =
            SinkType.GetInstanceMethod("receive", "(ILjava/nio/ByteBuffer;)V");
        private static readonly byte[] EmptyBufferAddress = new byte[1];

        public unsafe void Receive(int stream, ReadOnlySpan<byte> message)
        {
            // NewDirectByteBuffer requires a non-null address even for a zero-length message.
            // Each active delivery owns its pin and local reference until the callback returns.
            fixed (byte* start = message.IsEmpty ? EmptyBufferAddress : message)
            {
                var buffer = JniEnvironment.IO.NewDirectByteBuffer((IntPtr)start, message.Length);
                try
                {
                    var arguments = stackalloc JniArgumentValue[2];
                    arguments[0] = new JniArgumentValue(stream);
                    arguments[1] = new JniArgumentValue(buffer);
                    JniEnvironment.InstanceMethods.CallVoidMethod(target.PeerReference, ReceiveMethod, arguments);
                }
                finally
                {
                    JniObjectReference.Dispose(ref buffer);
                    GC.KeepAlive(target);
                }
            }
        }
    }
}
