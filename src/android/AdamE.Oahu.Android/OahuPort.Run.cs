using Android.Runtime;
using Java.Interop;
using Java.Nio;

namespace AdamE.Oahu.Android.Abi;

public partial interface IOahuPort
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

    // The generated callback calls GetObject<ByteBuffer>, which reuses a caller's peer or registers a new one.
    // The exporter needs the JVM reference only during this call. Other IOahuPort implementations receive the bound type.
    private static void DispatchRun(IntPtr env, IntPtr self, int member, IntPtr buffer)
    {
        var port = Java.Lang.Object.GetObject<IOahuPort>(env, self, JniHandleOwnership.DoNotTransfer)!;
        if (port is AndroidExporterPort exporter)
            exporter.Run(member, new JniObjectReference(buffer));
        else
            port.Run(member, Java.Lang.Object.GetObject<ByteBuffer>(buffer, JniHandleOwnership.DoNotTransfer)!);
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
