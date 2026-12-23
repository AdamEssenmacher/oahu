using System.Runtime.InteropServices;
using AdamE.Oahu.Apple;
using AppKit;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using static AdamE.Oahu.iOS.Smoke.ContainerChecks;
using static AdamE.Oahu.iOS.Smoke.MountChecks;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>
/// What the shared checks need from this app, and the container checks only macOS has: a container's view controller in
/// a window that the app makes, shows and closes.
/// </summary>
internal static partial class PlatformChecks
{
    /// <summary>What the class name of a container's view controller contains.</summary>
    internal const string HostingController = "NSHostingController";

    private static readonly CGSize ContentSize = new(320, 240);

    private enum DisposeAt
    {
        WindowWillClose,
        WindowClosed,
        WindowOpen,
    }

    internal static async Task<bool> RunAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var passed = await HostLoopChecks.Check("a window made from a container's controller keeps the size the app sets, draws the screen and follows a change", VerifyWindowDrawsAsync);
        passed &= await HostLoopChecks.Check("a container disposed in its window's will-close handler closes in order and releases the model", () => VerifyDisposeAsync(DisposeAt.WindowWillClose, failures));
        passed &= await HostLoopChecks.Check("a container disposed after its window closed closes in order and releases the model", () => VerifyDisposeAsync(DisposeAt.WindowClosed, failures));
        passed &= await HostLoopChecks.Check("a container disposed while its window is open closes in order and releases the model", () => VerifyDisposeAsync(DisposeAt.WindowOpen, failures));
        return passed;
    }

    // The window an app makes: from the controller, with a content size of its own, since the host sets none. It is
    // ordered in without becoming key, as this app never takes the focus.
    private static NSWindow Show(OahuContainer container)
    {
        var window = NSWindow.GetWindowWithContentViewController(container.ViewController);
        // A window made by this class method releases itself as it closes, and the managed object would release it again.
        window.ReleaseWhenClosed(false);
        window.SetContentSize(ContentSize);
        window.OrderFrontRegardless();
        return window;
    }

    private static async Task VerifyWindowDrawsAsync()
    {
        Screens.Reset();
        var viewModel = new GreetingModel([], "Hello");
        using var container = OahuScreens.CreateContainer<ISmokeGreeting>(viewModel);
        using var window = Show(container);
        try
        {
            await WaitForAsync(() => Screens.Shown() == "Hello", "the window to draw the seeded greeting");
            viewModel.Source.Set("Changed");
            await WaitForAsync(() => Screens.Shown() == "Changed", "the window to draw a later greeting");
            if (!ReferenceEquals(container.ViewController.View.Window, window) || !window.IsVisible)
                throw new InvalidOperationException("The container's view is not in the window the app made.");
            var size = window.ContentView!.Frame.Size;
            if (size != ContentSize)
                throw new InvalidOperationException($"The window did not keep the content size the app set: {size}.");
        }
        finally
        {
            window.Close();
            container.Dispose();
            Screens.Reset();
        }
    }

    // Whenever the app disposes the container, the native screen closes once, the port and the handle are released, the
    // subscription and the running call end, and owned is disposed last, all within Dispose. The model goes soon after,
    // though the app keeps the container, its controller and the window: nothing but Dispose is asked of the app.
    private static async Task VerifyDisposeAsync(DisposeAt when, List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        Screens.Reset();
        var failuresBefore = failures.Count;
        var log = new List<string>();
        OahuContainer container;
        using (new NSAutoreleasePool())
            container = OahuScreens.CreateContainer<ISmokeGreeting>(new GreetingModel(log, "Hello"), new Owned(log));
        using var window = Show(container);
        var willCloses = 0;
        Exception? handlerFailure = null;
        using var observer = NSWindow.Notifications.ObserveWillClose(window, (_, _) =>
        {
            willCloses++;
            if (when == DisposeAt.WindowWillClose)
                handlerFailure = Catch(DisposeAndExpectClosed);
        });
        try
        {
            await WaitForAsync(() => Screens.Shown() == "Hello", "the window to draw the greeting");
            Screens.Hold();
            ExpectLog(log, "subscribe|hold", "before the close");
            Screens.HoldModelWeakly();
            if (!Screens.HasModel())
                throw new InvalidOperationException("The open screen does not hold its model.");

            if (when == DisposeAt.WindowOpen)
            {
                DisposeAndExpectClosed();
                if (!window.IsVisible)
                    throw new InvalidOperationException("Disposing the container closed the app's window.");
            }
            else
            {
                window.Close();
                if (willCloses != 1 || window.IsVisible)
                    throw new InvalidOperationException($"The window did not close once: {willCloses}.");
                if (handlerFailure is not null)
                    throw new InvalidOperationException("The dispose in the will-close handler went wrong.", handlerFailure);
                if (when == DisposeAt.WindowClosed)
                {
                    ExpectLog(log, "subscribe|hold", "after the window closed and before the dispose");
                    DisposeAndExpectClosed();
                }
            }

            await WaitForAsync(() => !Screens.HasModel(), "the closed screen's model to be released");
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "once the model was released");
            if (Screens.CloseCount() != 1 || failures.Count != failuresBefore)
                throw new InvalidOperationException($"The screen closed {Screens.CloseCount()} times, with {failures.Count - failuresBefore} failures.");
        }
        finally
        {
            window.Close();
            container.Dispose();
            Screens.Reset();
        }

        void DisposeAndExpectClosed()
        {
            // The pool takes back what the Swift calls returned autoreleased, so only the host's references are left.
            using (new NSAutoreleasePool())
                container.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "as Dispose returned");
            if (Screens.CloseCount() != 1)
                throw new InvalidOperationException("The native screen did not close once: " + Screens.CloseCount());
            if (Screens.LastPort() is not null)
                throw new InvalidOperationException("The port outlived the screen.");
            if (Screens.HasHandle())
                throw new InvalidOperationException("The host did not release the screen's handle.");
        }
    }
}

internal static partial class ContainerChecks
{
    internal static partial class Screens
    {
        internal static void HoldModelWeakly() => Send(ScreensClass, Selector.GetHandle("holdModelWeakly"));

        internal static bool HasModel() => SendReturnBool(ScreensClass, Selector.GetHandle("hasModel")) != 0;
    }
}
