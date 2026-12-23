using System.Runtime.CompilerServices;
using AdamE.Oahu.Blazor;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// The Blazor host's entry point: it runs the Oahu loop on the browser's thread, in a standalone, single-threaded
/// Blazor WebAssembly app.
/// </summary>
/// <remarks>
/// <para>
/// Call <see cref="Initialize()"/> once before any view model uses Oahu, typically at the start of <c>Program.cs</c>.
/// It creates the app's <see cref="OahuLoop"/>. An <see cref="OahuComponent"/> calls it too as it observes its first
/// source, so an app that only uses the defaults may leave the call out. The loop lives as long as the page and is
/// never disposed.
/// </para>
/// <para>
/// The loop posts its work to the .NET thread pool, which single-threaded WebAssembly runs on its one thread, and never
/// runs it inside the call that posts it. The host installs no <see cref="SynchronizationContext"/>: with one thread,
/// the code after an <see langword="await"/> in a view model's method always resumes on the loop's thread.
/// </para>
/// </remarks>
public static class OahuScreens
{
    private static readonly LoopInitializer s_initializer = new(
        OperatingSystem.IsBrowser(),
        RuntimeFeature.IsMultithreadingSupported,
        static options => new BlazorMainThreadHost(options));

    /// <summary>The app's one initializer, for <see cref="OahuComponent"/>.</summary>
    internal static LoopInitializer Initializer => s_initializer;

    /// <summary>
    /// Creates the app's Oahu loop, with failures written to standard output and faults to standard error, both of which
    /// a browser shows in its console. Does nothing if the loop exists already.
    /// </summary>
    /// <remarks>A second call is a no-op whichever overload created the loop.</remarks>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The thread already has an <see cref="OahuLoop"/> that this method did not create and that is not disposed.
    /// </exception>
    public static void Initialize() => s_initializer.Start(null);

    /// <summary>Creates the app's Oahu loop, with the failure and fault handlers given.</summary>
    /// <remarks>
    /// Only one call may supply options, and it must be the one that creates the loop: the handlers are fixed for the
    /// life of the page. To make sure no earlier code created the loop with the defaults, call this first, at the start
    /// of <c>Program.cs</c>.
    /// </remarks>
    /// <param name="options">What the host does with failures and faults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The loop exists already, so the options would be ignored; or the thread already has an <see cref="OahuLoop"/>
    /// that this class did not create and that is not disposed.
    /// </exception>
    public static void Initialize(OahuHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        s_initializer.Start(options);
    }
}
