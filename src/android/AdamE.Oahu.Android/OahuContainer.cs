using AdamE.Oahu.Android;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>A view model's screen in an Android view that the app places, from <see cref="OahuScreens.CreateContainer{TContract}(global::Android.Content.Context, TContract)"/>.</summary>
/// <remarks>
/// Keep it while the view is in use, and dispose it to close the screen. Disposing it is the only way the screen
/// closes: removing the view from its parent, or detaching it from the window, does not.
/// </remarks>
public sealed class OahuContainer : IDisposable
{
    private readonly OahuScreen<AndroidScreen> _screen;

    internal OahuContainer(OahuScreen<AndroidScreen> screen, global::Android.Views.View view)
    {
        _screen = screen;
        View = view;
    }

    /// <summary>The screen's view, to place in the app's view hierarchy.</summary>
    /// <remarks>
    /// Set a distinct, stable <see cref="global::Android.Views.View.Id"/> on it before it is attached if the screen
    /// keeps saved state. After <see cref="Dispose"/> the view stays, with nothing drawn in it.
    /// </remarks>
    public global::Android.Views.View View { get; }

    /// <summary>
    /// Closes the screen, on the main thread: the native screen closes first, then the view model's exporter is
    /// disposed, then the resource passed as <c>owned</c>, once each. A second call does nothing.
    /// </summary>
    /// <remarks>
    /// Inside a call from the native screen, such as a view model method it runs, the close waits for a later pass of
    /// the main thread. A failure while closing goes to <see cref="OahuHostOptions.OnFailure"/>, all of them together,
    /// after every step has run. A call on another thread is a fault, which ends the app.
    /// </remarks>
    public void Dispose() => _screen.Dispose();
}
