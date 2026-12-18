using Android.Runtime;
using Java.Interop;
using Java.Nio;

namespace AdamE.Oahu.Android.Abi;

internal partial interface IOahuPort
{
    /// <summary>Dispatch the member with the remaining bytes in the argument.</summary>
    [Register("run", "(ILjava/nio/ByteBuffer;)V", "GetRunHandler:AdamE.Oahu.Android.Abi.IOahuPortInvoker, AdamE.Oahu.Android")]
    void Run(int member, ByteBuffer argument);

    /// <summary>
    /// Dispatch the member awaited with the remaining bytes in the argument, and answer whether its work was over.
    /// </summary>
    [Register("runAwaited", "(IJLjava/nio/ByteBuffer;)Z", "GetRunAwaitedHandler:AdamE.Oahu.Android.Abi.IOahuPortInvoker, AdamE.Oahu.Android")]
    bool RunAwaited(int member, long call, ByteBuffer argument);
}

internal partial class IOahuPortInvoker
{
    // The generator emits a delegate type only for a signature its own bindings use, so these are declared here.
    [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Winapi)]
    private delegate void RunCallback(IntPtr env, IntPtr self, int member, IntPtr buffer);

    // A JNI jboolean is one unsigned byte, which byte marshals as it is.
    [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Winapi)]
    private delegate byte RunAwaitedCallback(IntPtr env, IntPtr self, int member, long call, IntPtr buffer);

    private static readonly RunCallback RunHandler = n_Run;

    private static readonly RunAwaitedCallback RunAwaitedHandler = n_RunAwaited;

    private static Delegate GetRunHandler() => RunHandler;

    private static Delegate GetRunAwaitedHandler() => RunAwaitedHandler;

    // Each callback has the name the binding generator gives a connector's: n_ and what the connector's name holds
    // between Get and Handler. The default build asks the connector for a delegate and never reads the name. The
    // SDK's trimmable type map, which a NativeAOT build uses, never calls the connector: it calls a static method of
    // this class by that name, with the two handles and then each JNI parameter, and for a jboolean it reads the
    // type the method declares. A callback under another name builds, and ends the app at Kotlin's first run.
    private static unsafe void n_Run(IntPtr env, IntPtr self, int member, IntPtr buffer) =>
        JniMarshal.SafeInvokeAction(env, self, member, buffer, &DispatchRun);

    private static unsafe byte n_RunAwaited(IntPtr env, IntPtr self, int member, long call, IntPtr buffer) =>
        JniMarshal.SafeInvokeFunc(env, self, member, call, buffer, &DispatchRunAwaited);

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

    // As DispatchRun, for runAwaited, which answers JNI_TRUE when no completion follows.
    private static byte DispatchRunAwaited(IntPtr env, IntPtr self, int member, long call, IntPtr buffer)
    {
        var exporter = FindRunTarget(self, out var rejection, "runAwaited");
        if (exporter is null)
            Environment.FailFast(rejection);
        return exporter.RunAwaited(member, call, new JniObjectReference(buffer)) ? (byte)1 : (byte)0;
    }

    /// <summary>The exporter's port behind a Java object that received run, or null and the reason to end.</summary>
    /// <remarks>
    /// The smoke app checks the decision here in process, and the failure in a launch of its own that must end the
    /// process with this message.
    /// </remarks>
    internal static AndroidExporterPort? FindRunTarget(IntPtr self, out string rejection, string method = "run")
    {
        var port = Java.Lang.Object.GetObject<Java.Lang.Object>(self, JniHandleOwnership.DoNotTransfer);
        if (port is AndroidExporterPort exporter)
        {
            rejection = "";
            return exporter;
        }

        var type = port?.GetType();
        rejection = "OahuPort." + method + " reached " + (type is null ? "no managed object" : type.FullName ?? type.Name) +
            ". Only the exporter's port may receive " + method + ".";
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

    public unsafe bool RunAwaited(int member, long call, ByteBuffer argument)
    {
        var args = stackalloc JniArgumentValue[3];
        args[0] = new JniArgumentValue(member);
        args[1] = new JniArgumentValue(call);
        args[2] = new JniArgumentValue(argument?.PeerReference ?? default);
        try
        {
            return JniPeerMembers.InstanceMethods.InvokeAbstractBooleanMethod(
                "runAwaited.(IJLjava/nio/ByteBuffer;)Z", this, args);
        }
        finally
        {
            GC.KeepAlive(argument);
        }
    }
}
