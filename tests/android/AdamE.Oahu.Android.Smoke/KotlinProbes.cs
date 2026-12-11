using AdamE.Oahu.Android.Abi;
using Android.Runtime;
using Java.Interop;

namespace AdamE.Oahu.Android.Smoke;

/// <summary>Calls the Kotlin and Java probes in the smoke jar by their JNI names.</summary>
/// <remarks>
/// Each probe takes the ABI's <c>OahuPort</c>, whose binding is internal to AdamE.Oahu.Android. A binding generated
/// here cannot see that type and drops every probe method, so the smoke app binds nothing from its jar and calls the
/// probes through JNI. It reaches the internal binding through the assembly's InternalsVisibleTo, as it reaches the
/// exporter's port.
/// </remarks>
internal static unsafe class KotlinProbes
{
    private const string Port = "Lcom/adamessenmacher/oahu/abi/OahuPort;";
    private static readonly JniType Bridge = new("com/adamessenmacher/oahu/smoke/BridgeProbe");
    private static readonly JniType NullPort = new("com/adamessenmacher/oahu/smoke/NullPortProbe");

    internal static void VerifyCalls(IOahuPort port) => Call(Bridge, "verifyCalls", port);

    internal static void VerifyReadOnlyMessages(IOahuPort port) => Call(Bridge, "verifyReadOnlyMessages", port);

    internal static void VerifyRejectedBatch(IOahuPort port) => Call(Bridge, "verifyRejectedBatch", port);

    internal static void ConnectNull(IOahuPort port) => Call(NullPort, "connectNull", port);

    internal static void RunNull(IOahuPort port) => Call(NullPort, "runNull", port);

    /// <summary>A Kotlin port that forwards to <paramref name="port"/>, through the binding's invoker.</summary>
    internal static IOahuPort ForwardingPort(IOahuPort port)
    {
        var method = Bridge.GetStaticMethod("forwardingPort", "(" + Port + ")" + Port);
        var args = stackalloc JniArgumentValue[1];
        args[0] = new JniArgumentValue(port.PeerReference);
        var result = JniEnvironment.StaticMethods.CallStaticObjectMethod(Bridge.PeerReference, method, args);
        GC.KeepAlive(port);
        return Java.Lang.Object.GetObject<IOahuPort>(result.Handle, JniHandleOwnership.TransferLocalRef)!;
    }

    private static void Call(JniType type, string name, IOahuPort port)
    {
        var method = type.GetStaticMethod(name, "(" + Port + ")V");
        var args = stackalloc JniArgumentValue[1];
        args[0] = new JniArgumentValue(port.PeerReference);
        JniEnvironment.StaticMethods.CallStaticVoidMethod(type.PeerReference, method, args);
        GC.KeepAlive(port);
    }
}
