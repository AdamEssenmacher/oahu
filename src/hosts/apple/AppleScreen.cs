using AdamE.Oahu.Hosting;
using ObjCRuntime;

namespace AdamE.Oahu.Apple;

/// <summary>
/// One native screen: a retained Swift <c>OAHUScreenHandle</c>, called by selector, and the port its model was
/// connected through. The core's <see cref="OahuScreen{TScreen}"/> owns it.
/// </summary>
internal sealed class AppleScreen
{
    private static readonly IntPtr ViewControllerSelector = ObjectiveC.Selector("viewController");
    private static readonly IntPtr CloseSelector = ObjectiveC.Selector("close");

    private IntPtr _handle;
    private readonly AppleExporterPort _port;

    private AppleScreen(IntPtr handle, AppleExporterPort port)
    {
        _handle = handle;
        _port = port;
    }

    private static readonly IntPtr RegisterSelector = ObjectiveC.Selector("registerScreen:");
    private static readonly IntPtr UnregisterSelector = ObjectiveC.Selector("unregisterMount:");

    // OahuSwiftUI's mount registry, looked up when first used.
    private static IntPtr s_mounts;
    private static string s_mountsClassName = "OAHUMounts";

    /// <summary>
    /// The registry's Objective-C class name, which the smoke app sets to a name no class has, to check a mount in an
    /// app without the registry. Setting it forgets the class looked up. Main thread.
    /// </summary>
    internal static string MountsClassName
    {
        get => s_mountsClassName;
        set
        {
            s_mountsClassName = value;
            s_mounts = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Registers the handle with OahuSwiftUI's mount registry, <c>OAHUMounts</c>, and returns the ID it issued. Main
    /// thread.
    /// </summary>
    /// <remarks>
    /// The registry cannot throw to .NET: a handle it refuses, one that is not an <c>OahuScreen</c>, already has a
    /// mount or a container, or is closed, ends the process from Swift, with a message that names the rule.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The app has no <c>OAHUMounts</c> class.</exception>
    internal long Register() => ObjectiveC.SendPointerReturnInt64(Mounts, RegisterSelector, _handle);

    /// <summary>Removes the ID from the mount registry, so that no new placement resolves it. Main thread.</summary>
    internal static void Unregister(long id) => ObjectiveC.SendInt64(Mounts, UnregisterSelector, id);

    private static IntPtr Mounts
    {
        get
        {
            if (s_mounts == IntPtr.Zero)
            {
                s_mounts = ObjectiveC.Class(s_mountsClassName);
                if (s_mounts == IntPtr.Zero)
                {
                    throw new InvalidOperationException(
                        "The app has no OAHUMounts class, so it cannot mount a screen. Oahu's SwiftUI library may not " +
                        "be built into the app.");
                }
            }

            return s_mounts;
        }
    }

    /// <summary>The handle's view controller, built on first read, for a container. Main thread.</summary>
    internal PlatformViewController ViewController =>
        Runtime.GetNSObject<PlatformViewController>(ObjectiveC.Send(_handle, ViewControllerSelector))
            ?? throw new InvalidOperationException("The native screen returned no view controller.");

    /// <summary>
    /// Connects the view model to a screen of its contract's Swift provider, and hands both, with
    /// <paramref name="owned"/>, to one owner.
    /// </summary>
    /// <remarks>
    /// Main thread, with the process's loop. The exporter is created first, for its contract's name, then the provider
    /// is found and created, then the core checks the hashes and the provider creates the screen. If anything throws,
    /// this disposes the exporter it created and rethrows; <paramref name="owned"/> is then still the caller's, as the
    /// core leaves it. On return the owner holds all of them. The provider is let go either way.
    /// </remarks>
    /// <param name="viewModel">The view model.</param>
    /// <param name="owned">What the owner disposes last, or null.</param>
    /// <param name="contractName">
    /// The contract's name, which this sets to the exporter's once the exporter exists, so a caller that cleans up
    /// after a failure can name the contract.
    /// </param>
    internal static OahuScreen<AppleScreen> Open<[OahuContractLookup] TContract>(TContract viewModel, IDisposable? owned,
        ref string contractName)
        where TContract : class
    {
        OahuExporter? exporter = null;
        try
        {
            exporter = OahuExporter.Create<TContract>(viewModel);
            contractName = exporter.ContractName;
            using var native = SwiftScreenProvider.Create(contractName);
            return exporter.CreateOwnedScreen(new Provider(native), static screen => screen.Close(), owned);
        }
        catch
        {
            // The core leaves the exporter to its creator when creation throws. If the exporter was disposed during
            // creation, this second dispose does nothing.
            exporter?.Dispose();
            throw;
        }
    }

    // The owner's close calls this inside a native call, after it marked the exporter closing, so the exporter sends
    // nothing from here on. The port goes after the handle has closed, since closing the model unsubscribes through
    // it, and even if the close throws. A standalone port's dispose disposes its exporter before it releases the
    // sink; here the exporter belongs to the owner, which is already closing, so the port's dispose of it only asks
    // the owner and returns. The port then releases the Swift connection, its sink, and this releases the handle.
    // The owner disposes the exporter after this returns: that ends the streams and cancels a member still running,
    // and with the exporter closing and then disposed, nothing it does reaches the released sink.
    private void Close()
    {
        try
        {
            ObjectiveC.Send(_handle, CloseSelector);
        }
        finally
        {
            _port.Dispose();
            var handle = _handle;
            _handle = IntPtr.Zero;
            ObjectiveC.Release(handle);
        }
    }

    // The core reads the hash, and calls CreateScreen only if it matches.
    private sealed class Provider(SwiftScreenProvider native) : IOahuScreenProvider<AppleScreen>
    {
        public ulong ContractHash => native.ContractHash;

        AppleScreen IOahuScreenProvider<AppleScreen>.CreateScreen(OahuExporter exporter)
        {
            var port = new AppleExporterPort(exporter);
            try
            {
                return new AppleScreen(native.CreateScreen(port), port);
            }
            catch
            {
                // No handle came back, so nothing will close through this port. Disposing it disposes the exporter,
                // which is the caller's to dispose too; a second dispose does nothing.
                port.Dispose();
                throw;
            }
        }
    }
}
