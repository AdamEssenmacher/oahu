using AdamE.Oahu.Android;
using AdamE.Oahu.Hosting;
using Android.OS;

namespace AdamE.Oahu;

/// <summary>The Android host's entry point: it runs the Oahu loop on the app's main thread.</summary>
/// <remarks>
/// <para>
/// Call <see cref="Initialize()"/> once on the main thread before any view model on that thread uses Oahu, typically
/// in <c>Application.OnCreate</c>. It creates this process's <see cref="OahuLoop"/> for the main thread. The loop lives
/// as long as the process and is never disposed.
/// </para>
/// <para>
/// The loop posts its work to the main looper through a <see cref="Handler"/>, and never runs it inside the call that
/// posts it. The host installs no <see cref="SynchronizationContext"/> of its own: the one the .NET Android runtime
/// gives the main thread stays, so the code after an <see langword="await"/> in a view model's method resumes on the
/// main thread.
/// </para>
/// </remarks>
public static class OahuScreens
{
    // The main thread's only: Initialize checks the thread before it reads or writes them.
    private static AndroidMainThreadHost? s_host;
    private static OahuLoop? s_loop;

    /// <summary>The host of the process's loop, once <see cref="Initialize()"/> has created it. For tests.</summary>
    internal static AndroidMainThreadHost? Host => s_host;

    /// <summary>
    /// Creates this process's Oahu loop on the main thread, with failures and faults written to logcat. Does nothing
    /// if the loop exists already.
    /// </summary>
    /// <remarks>
    /// A second call is a no-op whichever overload created the loop, so code that may run more than once, such as an
    /// activity's <c>OnCreate</c>, can call it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread, or the main thread already has an <see cref="OahuLoop"/> that this method
    /// did not create and that is not disposed.
    /// </exception>
    public static void Initialize() => Start(null);

    /// <summary>Creates this process's Oahu loop on the main thread, with the failure and fault handlers given.</summary>
    /// <remarks>
    /// Only one call may supply options, and it must be the one that creates the loop: the handlers are fixed for the
    /// life of the process. To make sure no earlier code created the loop with the defaults, call this first, in
    /// <c>Application.OnCreate</c>.
    /// </remarks>
    /// <param name="options">What the host does with failures and faults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the loop exists already, so the options would be ignored; or the main
    /// thread already has an <see cref="OahuLoop"/> that this class did not create and that is not disposed.
    /// </exception>
    public static void Initialize(OahuHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Start(options);
    }

    private static void Start(OahuHostOptions? options)
    {
        // A JNI call, which is fine here: this is not a hot path, and the dispatcher's own check uses no JNI.
        if (Looper.MainLooper?.IsCurrentThread != true)
        {
            throw new InvalidOperationException(
                "OahuScreens.Initialize must be called on the Android main thread, as in Application.OnCreate.");
        }

        if (s_loop is not null)
        {
            if (options is not null)
            {
                throw new InvalidOperationException(
                    "The Oahu loop exists already, so these options would be ignored. Call Initialize with options " +
                    "once, before anything else initializes Oahu, as in Application.OnCreate.");
            }

            return;
        }

        var host = new AndroidMainThreadHost(options);
        // Throws if code on this thread created a loop of its own: a thread has at most one.
        s_loop = new OahuLoop(host, host, host);
        s_host = host;
    }
}
