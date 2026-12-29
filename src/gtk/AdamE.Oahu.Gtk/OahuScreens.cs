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

    /// <summary>Windows whose cleanup has not finished. Read on the GTK thread.</summary>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => GlibDispatcher.Active.OpenScreens;

    /// <summary>Opens a GTK window for the contract. Close the window or dispose its owner on the GTK thread.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        var dispatcher = GlibDispatcher.Active;
        var exporter = OahuExporter.Create(viewModel);
        try
        {
            return new GtkScreen(dispatcher, exporter).Open();
        }
        catch
        {
            exporter.Dispose();
            throw;
        }
    }
}
