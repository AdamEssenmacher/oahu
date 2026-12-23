using AdamE.Oahu.Apple;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>A view model's screen in a view controller that the app presents, from <see cref="OahuScreens.CreateContainer{TContract}(TContract)"/>.</summary>
/// <remarks>
/// Keep it while the view controller is in use, and dispose it to close the screen. Disposing it is the only way the
/// screen closes: dismissing the view controller, or removing it from its parent, does not.
/// </remarks>
public sealed class OahuContainer : IDisposable
{
    private readonly OahuScreen<AppleScreen> _screen;

    internal OahuContainer(OahuScreen<AppleScreen> screen, PlatformViewController viewController)
    {
        _screen = screen;
        ViewController = viewController;
    }

    /// <summary>The screen's view controller, to present or to add to the app's view controller hierarchy.</summary>
    /// <remarks>After <see cref="Dispose"/> the view controller stays, with nothing drawn in it.</remarks>
    public PlatformViewController ViewController { get; }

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
