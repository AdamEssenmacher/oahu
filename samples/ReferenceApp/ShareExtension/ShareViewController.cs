using AdamE.Oahu;
using Foundation;
using UIKit;

namespace ReferenceApp;

/// <summary>The extension's principal class, which Info.plist names. It holds the screen while the share sheet shows it.</summary>
[Register("ShareViewController")]
public sealed class ShareViewController : UIViewController
{
    private OahuContainer? _screen;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var note = new ShareNote(() => ExtensionContext?.CompleteRequest([], null));
        _screen = OahuScreens.CreateContainer<IShareNoteViewModel>(note);
        var child = _screen.ViewController;
        AddChildViewController(child);
        child.View!.Frame = View!.Bounds;
        child.View.AutoresizingMask = UIViewAutoresizing.FlexibleDimensions;
        View.AddSubview(child.View);
        child.DidMoveToParentViewController(this);
        ReadLink(note);
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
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
            note.Receive(null);
            return;
        }

        // The completion runs on a thread of the system's, and Oahu's state belongs to the main thread.
        provider.LoadObject<NSUrl>((url, _) =>
        {
            var link = url?.AbsoluteString;
            BeginInvokeOnMainThread(() => note.Receive(link));
        });
    }
}
