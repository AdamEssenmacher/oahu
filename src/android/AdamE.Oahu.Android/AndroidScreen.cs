using AdamE.Oahu.Hosting;
using Android.Content;
using Android.Runtime;
using Java.Interop;

namespace AdamE.Oahu.Android;

/// <summary>
/// One native screen: a global reference to the Kotlin <c>OahuScreenHandle</c>, called by JNI name, and the port its
/// model was connected through. The core's <see cref="OahuScreen{TScreen}"/> owns it.
/// </summary>
internal sealed class AndroidScreen
{
    private JniObjectReference _handle;
    private readonly AndroidExporterPort _port;

    private AndroidScreen(JniObjectReference handle, AndroidExporterPort port)
    {
        _handle = handle;
        _port = port;
    }

    /// <summary>The handle's view, built on first read, for a container. Main thread.</summary>
    internal global::Android.Views.View View
    {
        get
        {
            var local = JniEnvironment.InstanceMethods.CallObjectMethod(_handle, Abi.GetView);
            return Java.Lang.Object.GetObject<global::Android.Views.View>(local.Handle, JniHandleOwnership.TransferLocalRef)
                ?? throw new InvalidOperationException("The native screen returned no view.");
        }
    }

    /// <summary>Registers the handle with the Compose library's mount registry, and returns the ID it issued. Main thread.</summary>
    internal unsafe long Register()
    {
        var arguments = stackalloc JniArgumentValue[1];
        arguments[0] = new JniArgumentValue(_handle);
        return JniEnvironment.StaticMethods.CallStaticLongMethod(Mounts.Type.PeerReference, Mounts.Register, arguments);
    }

    /// <summary>Removes a mount ID from the Compose library's registry. Main thread.</summary>
    internal static unsafe void Unregister(long id)
    {
        var arguments = stackalloc JniArgumentValue[1];
        arguments[0] = new JniArgumentValue(id);
        JniEnvironment.StaticMethods.CallStaticVoidMethod(Mounts.Type.PeerReference, Mounts.Unregister, arguments);
    }

    /// <summary>
    /// Connects the view model to a screen of its contract's Kotlin provider, and hands both, with
    /// <paramref name="owned"/>, to one owner.
    /// </summary>
    /// <remarks>
    /// Main thread, with the process's loop. The exporter is created first, for its contract's name, then the provider
    /// is found, then the core checks the hashes and the provider creates the screen. If anything throws, this
    /// disposes the exporter it created and rethrows; <paramref name="owned"/> is then still the caller's, as the core
    /// leaves it. On return the owner holds all of them.
    /// </remarks>
    /// <param name="context">
    /// The context the provider builds the screen with: the activity for a container, the application for a mount.
    /// </param>
    /// <param name="viewModel">The view model.</param>
    /// <param name="owned">What the owner disposes last, or null.</param>
    /// <param name="contractName">
    /// The contract's name, which this sets to the exporter's once the exporter exists, so a caller that cleans up
    /// after a failure can name the contract.
    /// </param>
    internal static OahuScreen<AndroidScreen> Open<[OahuContractLookup] TContract>(Context context, TContract viewModel,
        IDisposable? owned, ref string contractName) where TContract : class
    {
        OahuExporter? exporter = null;
        try
        {
            exporter = OahuExporter.Create<TContract>(viewModel);
            contractName = exporter.ContractName;
            var provider = new Provider(context, KotlinScreenProvider.Find(context, contractName));
            return exporter.CreateOwnedScreen(provider, static screen => screen.Close(), owned);
        }
        catch
        {
            // The core leaves the exporter to its creator when creation throws. If the exporter was disposed during
            // creation, this second dispose does nothing.
            exporter?.Dispose();
            throw;
        }
    }

    // The core's teardown calls this, then disposes the exporter. The port's peer goes after the handle has closed,
    // since closing the model unsubscribes through it, and even if the close throws.
    private void Close()
    {
        try
        {
            JniEnvironment.InstanceMethods.CallVoidMethod(_handle, Abi.Close);
        }
        finally
        {
            _port.Dispose();
            JniObjectReference.Dispose(ref _handle);
        }
    }

    // The core reads the hash, and calls CreateScreen only if it matches.
    private sealed class Provider(Context context, KotlinScreenProvider native) : IOahuScreenProvider<AndroidScreen>
    {
        public ulong ContractHash => native.ContractHash;

        AndroidScreen IOahuScreenProvider<AndroidScreen>.CreateScreen(OahuExporter exporter)
        {
            var port = new AndroidExporterPort(exporter);
            try
            {
                return new AndroidScreen(native.CreateScreen(context, port), port);
            }
            catch
            {
                // No handle came back, so nothing will close through this port. The exporter is the caller's.
                port.Dispose();
                throw;
            }
        }
    }

    // Loaded on the first mount, so an app that only creates containers never touches the registry.
    private static class Mounts
    {
        internal static readonly JniType Type = new("com/adamessenmacher/oahu/compose/abi/OahuMounts");
        internal static readonly JniMethodInfo Register = Type.GetStaticMethod(
            "register", "(Lcom/adamessenmacher/oahu/compose/abi/OahuScreenHandle;)J");
        internal static readonly JniMethodInfo Unregister = Type.GetStaticMethod("unregister", "(J)V");
    }

    private static class Abi
    {
        private static readonly JniType Handle = new("com/adamessenmacher/oahu/compose/abi/OahuScreenHandle");
        internal static readonly JniMethodInfo GetView = Handle.GetInstanceMethod("getView", "()Landroid/view/View;");
        internal static readonly JniMethodInfo Close = Handle.GetInstanceMethod("close", "()V");
    }
}
