using AdamE.Oahu;
using Foundation;
using UIKit;

namespace ReferenceApp;

/// <summary>The extension's principal class, which Info.plist names. It holds the screen until the request ends.</summary>
[Register("ShareViewController")]
public sealed class ShareViewController : UIViewController
{
    private OahuContainer? _screen;

    // Diagnostic build only. Record fixed stage names in the extension's own container.
    private static void TraceShare(string stage)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "share-stages.txt"),
                $"{DateTime.UtcNow:HH:mm:ss.fff} {stage}\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public override void ViewDidLoad()
    {
        TraceShare("loading");
        base.ViewDidLoad();
        var note = new ShareNote(Complete);
        _screen = OahuScreens.CreateContainer<IShareNoteViewModel>(note);
        TraceShare("container");
        var child = _screen.ViewController;
        AddChildViewController(child);
        child.View!.Frame = View!.Bounds;
        child.View.AutoresizingMask = UIViewAutoresizing.FlexibleDimensions;
        View.AddSubview(child.View);
        child.DidMoveToParentViewController(this);
        TraceShare("attached");
        ReadLink(note);
        TraceShare("requested");
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        TraceShare("appeared");
    }

    // Done ends the request. The system does not call ViewDidDisappear after it.
    private void Complete() => ExtensionContext?.CompleteRequest([], _ => BeginInvokeOnMainThread(Close));

    // Swiping the sheet away ends the request too, and only this tells. A controller presented over this one can also
    // make it disappear, and is no end.
    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        TraceShare("disappeared");
        if (PresentedViewController is null)
            Close();
    }

    // The system can keep the process for the next share, so the screen is closed with its own request.
    private void Close()
    {
        _screen?.Dispose();
        _screen = null;
    }

    private void ReadLink(ShareNote note)
    {
        var provider = ExtensionContext?.InputItems
            .SelectMany(item => item.Attachments ?? [])
            .FirstOrDefault(attachment => attachment.CanLoadObject(typeof(NSUrl)));
        if (provider is null)
        {
            TraceShare("unavailable");
            note.Receive(null);
            return;
        }

        // The completion runs on a thread of the system's, and Oahu's state belongs to the main thread.
        provider.LoadObject<NSUrl>((url, _) =>
        {
            var link = url?.AbsoluteString;
            BeginInvokeOnMainThread(() =>
            {
                TraceShare("received");
                note.Receive(link);
            });
        });
    }
}
