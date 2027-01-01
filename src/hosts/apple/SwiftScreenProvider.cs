namespace AdamE.Oahu.Apple;

/// <summary>
/// A contract's generated Swift screen provider, found by its Objective-C class name and called by selector. Nothing
/// of it is bound: the host only calls it, so it needs no managed type, and the trimmer has nothing to keep for it.
/// </summary>
/// <remarks>
/// The host creates one instance for each screen, as the provider protocol says, and lets go of it once the screen is
/// created or refused. Every member runs on the main thread.
/// </remarks>
internal sealed class SwiftScreenProvider : IDisposable
{
    private static readonly IntPtr Alloc = ObjectiveC.Selector("alloc");
    private static readonly IntPtr Init = ObjectiveC.Selector("init");
    private static readonly IntPtr ContractHashSelector = ObjectiveC.Selector("contractHash");
    private static readonly IntPtr CreateScreenSelector = ObjectiveC.Selector("createScreenWithPort:");

    // The instance, retained from its init until Dispose.
    private IntPtr _instance;

    private SwiftScreenProvider(string contractName, IntPtr instance)
    {
        ContractName = contractName;
        _instance = instance;
    }

    /// <summary>The native name of the contract the provider was looked up for.</summary>
    internal string ContractName { get; }

    /// <summary>A new provider for the contract, created with <c>init</c>.</summary>
    /// <exception cref="InvalidOperationException">
    /// The app has no class of that name, the Swift library that declares the provider protocol is not in the app,
    /// neither the class nor a superclass adopts the protocol, or <c>init</c> returned nil.
    /// </exception>
    internal static SwiftScreenProvider Create(string contractName)
    {
        var type = ObjectiveC.Class(ScreenProviderMessages.ClassName(contractName));
        if (type == IntPtr.Zero)
            throw new InvalidOperationException(ScreenProviderMessages.Missing(contractName));

        var protocol = ObjectiveC.Protocol("OAHUScreenProvider");
        if (protocol == IntPtr.Zero)
            throw new InvalidOperationException(ScreenProviderMessages.NoProtocol(contractName));

        // A provider can inherit its conformance, as Swift's cast to the protocol's type allows.
        if (!ObjectiveC.AdoptsProtocol(type, protocol))
            throw new InvalidOperationException(ScreenProviderMessages.NotProvider(contractName));

        // A Swift initializer cannot throw into the caller: one that fails stops the process.
        var instance = ObjectiveC.Send(ObjectiveC.Send(type, Alloc), Init);
        if (instance == IntPtr.Zero)
            throw new InvalidOperationException(ScreenProviderMessages.NilInstance(contractName));

        return new SwiftScreenProvider(contractName, instance);
    }

    /// <summary>The contract hash the provider was generated for.</summary>
    internal ulong ContractHash => ObjectiveC.SendReturnUInt64(Instance, ContractHashSelector);

    /// <summary>Calls the provider's <c>createScreenWithPort:</c>, and returns the handle, retained.</summary>
    /// <exception cref="InvalidOperationException">The provider returned nil.</exception>
    internal IntPtr CreateScreen(AppleExporterPort port)
    {
        var handle = ObjectiveC.SendPointer(Instance, CreateScreenSelector, port.Handle);
        GC.KeepAlive(port);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException(ScreenProviderMessages.NilScreen(ContractName));
        // Returned unowned, as Objective-C returns a method's result: the screen keeps it from here.
        return ObjectiveC.Retain(handle);
    }

    /// <summary>Releases the instance. A second call does nothing.</summary>
    public void Dispose()
    {
        var instance = _instance;
        _instance = IntPtr.Zero;
        if (instance != IntPtr.Zero)
            ObjectiveC.Release(instance);
    }

    private IntPtr Instance =>
        _instance != IntPtr.Zero ? _instance : throw new ObjectDisposedException(nameof(SwiftScreenProvider));
}
