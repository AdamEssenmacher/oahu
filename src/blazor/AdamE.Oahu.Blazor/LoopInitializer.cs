using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Blazor;

/// <summary>
/// The rules of <see cref="OahuScreens.Initialize()"/>, and the loop and host it created. The app has one, which
/// <see cref="OahuScreens"/> holds; a test makes its own, with a runtime and a host of its choice.
/// </summary>
/// <param name="isBrowser">Whether the app runs in a browser.</param>
/// <param name="isMultithreaded">Whether the runtime supports more than one thread.</param>
/// <param name="createHost">Creates the host on the calling thread.</param>
internal sealed class LoopInitializer(
    bool isBrowser, bool isMultithreaded, Func<OahuHostOptions?, BlazorMainThreadHost> createHost)
{
    /// <summary>The mounts of the loop.</summary>
    internal MountRegistry Mounts => field ??= new MountRegistry(this);

    /// <summary>The loop, once <see cref="Start"/> has created it.</summary>
    internal OahuLoop? Loop { get; private set; }

    /// <summary>The host of <see cref="Loop"/>, once <see cref="Start"/> has created it.</summary>
    internal BlazorMainThreadHost? Host { get; private set; }

    /// <summary>Creates the loop; if it exists already, does nothing without options and throws with them.</summary>
    internal void Start(OahuHostOptions? options)
    {
        if (!isBrowser)
        {
            throw new PlatformNotSupportedException(
                "Oahu's Blazor host runs only in a browser, in a standalone Blazor WebAssembly app. A component " +
                "that observes or mounts is tested in a browser. Its view model is tested with OahuTestLoop.");
        }

        // A loop's work must run on its own thread, and a multithreaded runtime's pool runs it on others.
        if (isMultithreaded)
        {
            throw new PlatformNotSupportedException(
                "Oahu's Blazor host needs single-threaded WebAssembly, and this app runs on the multithreaded " +
                "runtime. Remove WasmEnableThreads from the app's project.");
        }

        if (Loop is not null)
        {
            if (options is not null)
            {
                throw new InvalidOperationException(
                    "The Oahu loop exists already, so these options would be ignored. Call Initialize with options " +
                    "once, before anything else initializes Oahu, as at the start of Program.cs.");
            }

            return;
        }

        var host = createHost(options);
        // Throws if code on this thread created a loop of its own: a thread has at most one.
        Loop = new OahuLoop(host, host, host) { OnTrace = options?.OnTrace };
        Host = host;
    }
}
