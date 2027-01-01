using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>Handlers for the GTK host. Default diagnostics omit application exception messages.</summary>
public sealed class OahuHostOptions
{
    /// <summary>Reports a failed call or cleanup on the UI thread.</summary>
    public Action<OahuFailure>? OnFailure { get; init; }

    /// <summary>Reports a fatal fault on its originating thread before the process ends.</summary>
    public Action<Exception>? OnFault { get; init; }

    /// <summary>Reports screen lifetimes on the UI thread.</summary>
    public Action<OahuTraceEvent>? OnTrace { get; init; }
}

/// <summary>Runs Oahu on the GLib main context on Linux.</summary>
public static class OahuScreens
{
    private static int s_started;

    /// <summary>Installs the Oahu loop and synchronization context, calls start and runs GLib until
    /// <see cref="Exit"/>. Call once per process on the Linux main thread.</summary>
    public static int Run(Action start, OahuHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The GTK host requires Linux.");
        if (GLib.GetThreadId() != Environment.ProcessId)
            throw new InvalidOperationException("Run GTK on the process main thread.");
        if (Interlocked.Exchange(ref s_started, 1) != 0)
            throw new InvalidOperationException("Only one GTK application can run in this process.");

        return new GlibDispatcher(options).Run(start);
    }

    /// <summary>Requests exit on a later GLib pass. Call on the UI thread. The first exit code wins.</summary>
    public static void Exit(int code = 0) => GlibDispatcher.Exit(code);

    /// <summary>Windows and mounts whose cleanup has not finished. Read on the GTK thread.</summary>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => GlibDispatcher.Active.OpenScreens;

    /// <summary>Shows a window for the contract. Close it from GTK or dispose the returned owner on the GTK thread.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class =>
        Create(viewModel, null, mounted: false);

    /// <summary>Shows a window and disposes the supplied resource after its exporter, or on creation failure.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned) where TContract : class =>
        Create(viewModel, owned ?? throw new ArgumentNullException(nameof(owned)), mounted: false);

    /// <summary>Builds the window's view model in a scope that closes after the window and its exporter.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory) where TContract : class =>
        Build(factory, mounted: false);

    /// <summary>Connects a child model without a window. Give its ID to OahuGtk.Mount in Vala. Dispose on the GTK thread.</summary>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class =>
        Create(viewModel, null, mounted: true).Register();

    /// <summary>Mounts a child and disposes the supplied resource after its exporter, or on creation failure.</summary>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned) where TContract : class =>
        Create(viewModel, owned ?? throw new ArgumentNullException(nameof(owned)), mounted: true).Register();

    /// <summary>Builds a mounted child in a scope. A pop during a callback unregisters its ID immediately.
    /// The model, exporter and scope close in order on a later GTK pass.</summary>
    public static OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory) where TContract : class =>
        Build(factory, mounted: true).Register();

    private static GtkScreen Build<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory, bool mounted)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        _ = GlibDispatcher.Active;
        var owner = new OahuScopeOwner();
        TContract viewModel;
        try
        {
            viewModel = owner.Build(factory);
        }
        catch
        {
            ReleaseAfterFailure(owner, typeof(TContract).Name);
            throw;
        }
        return Create(viewModel, owner, mounted);
    }

    private static GtkScreen Create<[OahuContractLookup] TContract>(TContract viewModel, IDisposable? owned, bool mounted)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        var dispatcher = GlibDispatcher.Active;
        OahuExporter? exporter = null;
        try
        {
            exporter = OahuExporter.Create(viewModel);
            var screen = new GtkScreen(dispatcher, exporter, mounted);
            screen.Open(owned);
            // From here the core owns cleanup, including registration failures.
            return screen;
        }
        catch
        {
            try { exporter?.Dispose(); }
            finally { ReleaseAfterFailure(owned, exporter?.ContractName ?? typeof(TContract).Name); }
            throw;
        }
    }

    private static void ReleaseAfterFailure(IDisposable? resource, string contract)
    {
        try { resource?.Dispose(); }
        catch (Exception error)
        {
            GlibDispatcher.Active.ReportFailure(new OahuFailure(error, contract, null));
        }
    }
}
