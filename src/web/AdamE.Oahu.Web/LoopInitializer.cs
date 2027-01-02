using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Web;

/// <summary>
/// The rules of <see cref="OahuScreens.Initialize()"/>, and the loop and host it created. The app has one, which
/// <see cref="OahuScreens"/> holds; a test makes its own, with a runtime, a host and a page of its choice.
/// </summary>
/// <param name="isBrowser">Whether the app runs in a browser.</param>
/// <param name="isMultithreaded">Whether the runtime supports more than one thread.</param>
/// <param name="createHost">Creates the host on the calling thread, with the page it tells of a fault.</param>
/// <param name="page">The page's side of the binding.</param>
/// <param name="failFast">Ends the process when the binding itself fails. Only a test passes one that returns.</param>
internal sealed class LoopInitializer(
    bool isBrowser,
    bool isMultithreaded,
    Func<OahuHostOptions?, IOahuPage, WebMainThreadHost> createHost,
    IOahuPage page,
    Action<string>? failFast = null)
{
    /// <summary>The screens of the loop.</summary>
    internal WebScreens Screens => field ??= new WebScreens(this, page, failFast);

    /// <summary>The loop, once <see cref="Start"/> has created it.</summary>
    internal OahuLoop? Loop { get; private set; }

    /// <summary>The host of <see cref="Loop"/>, once <see cref="Start"/> has created it.</summary>
    internal WebMainThreadHost? Host { get; private set; }

    /// <summary>Creates the loop; if it exists already, does nothing without options and throws with them.</summary>
    internal void Start(OahuHostOptions? options)
    {
        if (!isBrowser)
        {
            throw new PlatformNotSupportedException(
                "Oahu's web host runs only in a browser, in .NET on WebAssembly. A screen written in JavaScript is " +
                "tested with the preview port of @oahu/runtime. Its view model is tested with OahuTestLoop.");
        }

        // A loop's work must run on its own thread, and a multithreaded runtime's pool runs it on others.
        if (isMultithreaded)
        {
            throw new PlatformNotSupportedException(
                "Oahu's web host needs single-threaded WebAssembly, and this app runs on the multithreaded " +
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

        var host = createHost(options, page);
        // Throws if code on this thread created a loop of its own: a thread has at most one.
        Loop = new OahuLoop(host, host, host) { OnTrace = options?.OnTrace };
        Host = host;
    }
}
