using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Android.Runtime;
using AdamE.Oahu.Hosting;
using Java.Interop;
using Java.Nio;

namespace AdamE.Oahu.Android;

/// <summary>The Java peer for one screen. The host owns it until the native screen closes.</summary>
/// <remarks>
/// The port does not own its exporter: disposing the port releases its Java peer only. The screen's owner closes the
/// native screen, then disposes the port, then the exporter, in the core's teardown order.
/// The exporter reports a broken rule, such as a null sink, through its loop and returns. A failure that reaches a
/// catch here is the bridge's own, such as a JNI call that threw: <see cref="Fail"/> reports it through the same loop
/// and then ends the process, because the ABI lets nothing escape to the JVM.
/// </remarks>
internal sealed class AndroidExporterPort : Java.Lang.Object, Abi.IOahuPort
{
    private const string DisposedMessage =
        "The Android port was called after its host disposed it. The host owns the port until the native screen closes.";

    // Null only in a peer the runtime made for a Java call after Dispose.
    private readonly OahuExporter? _exporter;

    public AndroidExporterPort(OahuExporter exporter) => _exporter = exporter;

    // Kotlin holds the port weakly, so the Java object can outlive Dispose and still be called. Without this
    // constructor the runtime cannot make a peer for that call and throws into the JVM, which the ABI forbids.
    private AndroidExporterPort(IntPtr handle, JniHandleOwnership transfer)
        : base(handle, transfer)
    {
    }

    // The disposed exporter's loop is out of reach, so the call ends the app here, with no fault sink.
    private OahuExporter Exporter => _exporter ?? EndAfterDispose(null);

    public void Connect(Abi.IOahuSink sink)
    {
        try
        {
            // A null sink stays null, so the exporter reports it with its own diagnostic.
            Exporter.Connect(sink is null ? null! : new NativeSink(sink));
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
            Exporter.Subscribe(stream);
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
            Exporter.Unsubscribe(stream);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    public void Run(int member, ByteBuffer argument)
    {
        // A disposed buffer has no reference to pass. It is the caller's failure, not a null argument.
        if (argument is { PeerReference.IsValid: false })
        {
            Fail(new ObjectDisposedException(argument.GetType().FullName));
            return;
        }

        Run(member, argument?.PeerReference ?? default);
        GC.KeepAlive(argument);
    }

    /// <remarks>
    /// Runs the member as <see cref="Run(int, ByteBuffer)"/> does, with the same argument path, with
    /// <see cref="OahuExporter.RunAwaited"/>, and returns its answer: <see langword="true"/> when no completion follows,
    /// <see langword="false"/> when the sink's <c>complete</c> follows with <paramref name="call"/>. An argument the
    /// port reports as a fault runs nothing, and the port then returns <see langword="true"/>, as the core does for a
    /// call that was a fault, since no completion follows it.
    /// </remarks>
    public bool RunAwaited(int member, long call, ByteBuffer argument)
    {
        if (argument is { PeerReference.IsValid: false })
        {
            Fail(new ObjectDisposedException(argument.GetType().FullName));
            return true;
        }

        var completed = RunAwaited(member, call, argument?.PeerReference ?? default);
        GC.KeepAlive(argument);
        return completed;
    }

    /// <remarks>
    /// Asks the exporter to cancel a call run with <see cref="RunAwaited(int, long, ByteBuffer)"/>, with
    /// <see cref="OahuExporter.Cancel"/>: the token of the call's own, which a method that takes one was given, is
    /// cancelled within this call, and the sink's <c>complete</c> still follows once the method's <see cref="Task"/>
    /// ends. An id that names no call that can be cancelled is ignored.
    /// </remarks>
    public void Cancel(long call)
    {
        try
        {
            Exporter.Cancel(call);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    private static class ArgumentBuffer
    {
        internal static readonly JniType Type = new("java/nio/ByteBuffer");
        internal static readonly JniMethodInfo Position = Type.GetInstanceMethod("position", "()I");
        internal static readonly JniMethodInfo Remaining = Type.GetInstanceMethod("remaining", "()I");
        internal static readonly JniMethodInfo Duplicate = Type.GetInstanceMethod("duplicate", "()Ljava/nio/ByteBuffer;");
    }

    internal void Run(int member, JniObjectReference argument) => RunMember(member, null, argument);

    internal bool RunAwaited(int member, long call, JniObjectReference argument) => RunMember(member, call, argument);

    // Runs a member for run, with no call id, or for runAwaited. True when no completion follows.
    private unsafe bool RunMember(int member, long? call, JniObjectReference argument)
    {
        try
        {
            if (!argument.IsValid)
            {
                Exporter.ReportFault(
                    $"Member {member.ToString(CultureInfo.InvariantCulture)} was run with a null argument buffer.");
                return true;
            }

            var length = JniEnvironment.InstanceMethods.CallIntMethod(argument, ArgumentBuffer.Remaining);
            if (length == 0)
                return Dispatch(member, call, []);

            var address = JniEnvironment.IO.GetDirectBufferAddress(argument);
            if (address != IntPtr.Zero)
            {
                var offset = JniEnvironment.InstanceMethods.CallIntMethod(argument, ArgumentBuffer.Position);
                return Dispatch(member, call, new ReadOnlySpan<byte>((byte*)address + offset, length));
            }

            // The ABI accepts a heap buffer as well. Only advance our duplicate.
            var duplicate = JniEnvironment.InstanceMethods.CallObjectMethod(argument, ArgumentBuffer.Duplicate);
            using var view = Java.Lang.Object.GetObject<ByteBuffer>(duplicate.Handle, JniHandleOwnership.TransferLocalRef)
                ?? throw new InvalidOperationException("Could not duplicate the member buffer.");
            var bytes = new byte[length];
            view.Get(bytes);
            return Dispatch(member, call, bytes);
        }
        catch (Exception failure)
        {
            Fail(failure);
            return true;
        }
    }

    private bool Dispatch(int member, long? call, ReadOnlySpan<byte> argument)
    {
        if (call is { } id)
            return Exporter.RunAwaited(member, id, argument);
        Exporter.Run(member, argument);
        return true;
    }

    public void ReportFault(string message)
    {
        try
        {
            if (_exporter is null)
                EndAfterDispose(message);
            _exporter.ReportFault(message);
        }
        catch (Exception failure)
        {
            OahuLoop.EndProcess(failure);
        }
    }

    // The host's fault sink sees the failure first. In an app it ends the process there; a sink that returns does not
    // keep the screen running. The end names the port and the failure's type: EndProcess would read the message only
    // of an Oahu exception, and the failure's own message may run app code or carry app values.
    private void Fail(Exception failure)
    {
        var type = failure.GetType();
        var message = "The Android port failed with " + (type.FullName ?? type.Name) + ".";
        try
        {
            _exporter?.ReportFault(message, failure);
        }
        finally
        {
            Environment.FailFast(message);
        }
    }

    // Kotlin's own diagnostic is Oahu text with no application values, so it is kept.
    [DoesNotReturn]
    private static OahuExporter EndAfterDispose(string? nativeFault)
    {
        Environment.FailFast(nativeFault is null ? DisposedMessage : DisposedMessage + " It reported: " + nativeFault);
        throw new UnreachableException();
    }

    private sealed class NativeSink(Abi.IOahuSink target) : IOahuSink
    {
        private static readonly JniType SinkType = new("com/adamessenmacher/oahu/abi/OahuSink");
        private static readonly JniMethodInfo ReceiveMethod =
            SinkType.GetInstanceMethod("receive", "(ILjava/nio/ByteBuffer;)V");
        private static readonly JniMethodInfo CompleteMethod = SinkType.GetInstanceMethod("complete", "(J)V");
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

        // The Kotlin connection checks the id, and reports one that is not waiting as a fault through the port.
        public unsafe void Complete(long call)
        {
            var arguments = stackalloc JniArgumentValue[1];
            arguments[0] = new JniArgumentValue(call);
            try
            {
                JniEnvironment.InstanceMethods.CallVoidMethod(target.PeerReference, CompleteMethod, arguments);
            }
            finally
            {
                GC.KeepAlive(target);
            }
        }
    }
}
