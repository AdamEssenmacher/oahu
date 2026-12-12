using Android.Runtime;
using Java.Interop;
using Java.Nio;

namespace AdamE.Oahu.Android.Abi;

internal partial interface IOahuPort
{
    /// <summary>Dispatch the member with the remaining bytes in the argument.</summary>
    [Register("run", "(ILjava/nio/ByteBuffer;)V", "GetRunHandler:AdamE.Oahu.Android.Abi.IOahuPortInvoker, AdamE.Oahu.Android")]
    void Run(int member, ByteBuffer argument);
}

internal partial class IOahuPortInvoker
{
    // The generator emits a delegate type only for a signature its own bindings use, so this one is declared here.
    [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Winapi)]
    private delegate void RunCallback(IntPtr env, IntPtr self, int member, IntPtr buffer);

    private static readonly RunCallback RunHandler = NativeRun;

    private static Delegate GetRunHandler() => RunHandler;

    private static unsafe void NativeRun(IntPtr env, IntPtr self, int member, IntPtr buffer) =>
        JniMarshal.SafeInvokeAction(env, self, member, buffer, &DispatchRun);

    // The generated callback would call GetObject<ByteBuffer>, which reuses a caller's peer or registers a new one.
    // The port needs the JVM reference only during this call. No assembly outside this one and its named test
    // assembly can see the interface, and this connector accepts only the exporter's port. The peer is looked up
    // without a type the runtime would activate it as, so another implementation fails here, by name, rather than as
    // a port with no exporter. The ABI lets nothing escape to the JVM, so the failure ends the process.
    private static void DispatchRun(IntPtr env, IntPtr self, int member, IntPtr buffer)
    {
        var exporter = FindRunTarget(self, out var rejection);
        if (exporter is null)
            Environment.FailFast(rejection);
        exporter.Run(member, new JniObjectReference(buffer));
    }

    /// <summary>The exporter's port behind a Java object that received run, or null and the reason to end.</summary>
    /// <remarks>
    /// The smoke app checks the decision here in process, and the failure in a launch of its own that must end the
    /// process with this message.
    /// </remarks>
    internal static AndroidExporterPort? FindRunTarget(IntPtr self, out string rejection)
    {
        var port = Java.Lang.Object.GetObject<Java.Lang.Object>(self, JniHandleOwnership.DoNotTransfer);
        if (port is AndroidExporterPort exporter)
        {
            rejection = "";
            return exporter;
        }

        var type = port?.GetType();
        rejection = "OahuPort.run reached " + (type is null ? "no managed object" : type.FullName ?? type.Name) +
            ". Only the exporter's port may receive run.";
        return null;
    }

    public unsafe void Run(int member, ByteBuffer argument)
    {
        var args = stackalloc JniArgumentValue[2];
        args[0] = new JniArgumentValue(member);
        args[1] = new JniArgumentValue(argument?.PeerReference ?? default);
        try
        {
            JniPeerMembers.InstanceMethods.InvokeAbstractVoidMethod("run.(ILjava/nio/ByteBuffer;)V", this, args);
        }
        finally
        {
            GC.KeepAlive(argument);
        }
    }
}
