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
    // The port needs the JVM reference only during this call. The interface is internal, so the exporter's port is its
    // only managed implementation and the only one whose Java object can receive this call.
    private static void DispatchRun(IntPtr env, IntPtr self, int member, IntPtr buffer) =>
        Java.Lang.Object.GetObject<AndroidExporterPort>(env, self, JniHandleOwnership.DoNotTransfer)!
            .Run(member, new JniObjectReference(buffer));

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
