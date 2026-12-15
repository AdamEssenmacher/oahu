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

    /// <summary>Runs member 0 awaited with a null argument buffer, from Java, and returns the port's answer.</summary>
    internal static bool RunAwaitedNull(IOahuPort port)
    {
        var method = NullPort.GetStaticMethod("runAwaitedNull", "(" + Port + ")Z");
        var args = stackalloc JniArgumentValue[1];
        args[0] = new JniArgumentValue(port.PeerReference);
        var completed = JniEnvironment.StaticMethods.CallStaticBooleanMethod(NullPort.PeerReference, method, args);
        GC.KeepAlive(port);
        return completed;
    }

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

    /// <summary>Calls run awaited through the port and through a Kotlin connection, with <c>AwaitedProbe</c>.</summary>
    internal static class Awaited
    {
        private static readonly JniType Probe = new("com/adamessenmacher/oahu/smoke/AwaitedProbe");

        /// <summary>Connects a Kotlin sink that logs each message's stream and each completion's id.</summary>
        internal static void ConnectRecording(IOahuPort port) => Call(Probe, "connectRecording", port);

        /// <summary>Runs a member awaited with no argument through the port's JVM method, and returns its answer.</summary>
        internal static bool RunRaw(IOahuPort port, int member, long call)
        {
            var method = Probe.GetStaticMethod("runRaw", "(" + Port + "IJ)Z");
            var args = stackalloc JniArgumentValue[3];
            args[0] = new JniArgumentValue(port.PeerReference);
            args[1] = new JniArgumentValue(member);
            args[2] = new JniArgumentValue(call);
            var completed = JniEnvironment.StaticMethods.CallStaticBooleanMethod(Probe.PeerReference, method, args);
            GC.KeepAlive(port);
            return completed;
        }

        /// <summary>Opens a Kotlin connection on the port, with int stream 0.</summary>
        internal static void Open(IOahuPort port) => Call(Probe, "open", port);

        /// <summary>Opens the connection through a Kotlin port that forwards to the port and logs each cancel.</summary>
        internal static void OpenLoggingCancels(IOahuPort port) => Call(Probe, "openLoggingCancels", port);

        /// <summary>Cancels the coroutine of the last call started.</summary>
        internal static void CancelKept() =>
            JniEnvironment.StaticMethods.CallStaticVoidMethod(Probe.PeerReference, Probe.GetStaticMethod("cancelKept", "()V"));

        /// <summary>Runs a member awaited through the connection, in a coroutine on the main dispatcher.</summary>
        internal static void Start(int member)
        {
            var method = Probe.GetStaticMethod("start", "(I)V");
            var args = stackalloc JniArgumentValue[1];
            args[0] = new JniArgumentValue(member);
            JniEnvironment.StaticMethods.CallStaticVoidMethod(Probe.PeerReference, method, args);
        }

        /// <summary>Closes the connection.</summary>
        internal static void Close() =>
            JniEnvironment.StaticMethods.CallStaticVoidMethod(Probe.PeerReference, Probe.GetStaticMethod("close", "()V"));

        /// <summary>The lines logged since the last call, which it clears.</summary>
        internal static List<string> TakeLog()
        {
            var method = Probe.GetStaticMethod("takeLog", "()Ljava/lang/String;");
            var result = JniEnvironment.StaticMethods.CallStaticObjectMethod(Probe.PeerReference, method);
            var text = JniEnvironment.Strings.ToString(ref result, JniObjectReferenceOptions.CopyAndDispose) ?? "";
            return text.Length == 0 ? [] : [.. text.Split('\n')];
        }
    }

    /// <summary>What the test contracts' Kotlin screen providers did, from <c>SmokeProbe</c>.</summary>
    internal static class Screens
    {
        private static readonly JniType Probe = new("com/adamessenmacher/oahu/screens/SmokeProbe");

        /// <summary>The greeting of the last screen created, or null.</summary>
        internal static string? Greeting()
        {
            var method = Probe.GetStaticMethod("greeting", "()Ljava/lang/String;");
            var result = JniEnvironment.StaticMethods.CallStaticObjectMethod(Probe.PeerReference, method);
            return JniEnvironment.Strings.ToString(ref result, JniObjectReferenceOptions.CopyAndDispose);
        }

        /// <summary>Calls the method Hold through the last screen's model.</summary>
        internal static void Hold() => CallStatic("hold");

        internal static int Closes() => CallStaticInt("closes");

        /// <summary>The greeting a placed greeting screen last composed, or null if none has since the placement.</summary>
        internal static string? Shown()
        {
            var method = Probe.GetStaticMethod("shown", "()Ljava/lang/String;");
            var result = JniEnvironment.StaticMethods.CallStaticObjectMethod(Probe.PeerReference, method);
            return JniEnvironment.Strings.ToString(ref result, JniObjectReferenceOptions.CopyAndDispose);
        }

        /// <summary>How many times the current placement has composed.</summary>
        internal static int PlacementsComposed() => CallStaticInt("placementsComposed");

        /// <summary>Draws a mount ID with <c>OahuMount</c> in a view added to the activity's content.</summary>
        internal static unsafe void Place(global::Android.App.Activity activity, long id)
        {
            var method = Probe.GetStaticMethod("place", "(Landroid/app/Activity;J)V");
            var args = stackalloc JniArgumentValue[2];
            args[0] = new JniArgumentValue(activity.PeerReference);
            args[1] = new JniArgumentValue(id);
            JniEnvironment.StaticMethods.CallStaticVoidMethod(Probe.PeerReference, method, args);
            GC.KeepAlive(activity);
        }

        internal static void Unplace() => CallStatic("unplace");

        /// <summary>Whether the Compose library's registry resolves a mount ID now.</summary>
        internal static unsafe bool Resolves(long id)
        {
            var method = Probe.GetStaticMethod("resolves", "(J)Z");
            var args = stackalloc JniArgumentValue[1];
            args[0] = new JniArgumentValue(id);
            return JniEnvironment.StaticMethods.CallStaticBooleanMethod(Probe.PeerReference, method, args);
        }

        internal static int MismatchCreates() => CallStaticInt("mismatchCreates");

        internal static void Reset() => CallStatic("reset");

        /// <summary>A global reference to the port the last provider was given; invalid if none was.</summary>
        internal static JniObjectReference Port()
        {
            var method = Probe.GetStaticMethod("port", "()" + KotlinProbes.Port);
            var local = JniEnvironment.StaticMethods.CallStaticObjectMethod(Probe.PeerReference, method);
            try
            {
                return local.IsValid ? local.NewGlobalRef() : default;
            }
            finally
            {
                JniObjectReference.Dispose(ref local);
            }
        }

        private static void CallStatic(string name) =>
            JniEnvironment.StaticMethods.CallStaticVoidMethod(Probe.PeerReference, Probe.GetStaticMethod(name, "()V"));

        private static int CallStaticInt(string name) =>
            JniEnvironment.StaticMethods.CallStaticIntMethod(Probe.PeerReference, Probe.GetStaticMethod(name, "()I"));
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
