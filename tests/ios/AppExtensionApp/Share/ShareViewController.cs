using AdamE.Oahu;
using Foundation;
using UIKit;

namespace AppExtensionApp;

/// <summary>The extension's principal class, which shows the screen of its Swift package. Only built, never run.</summary>
[Register("ShareViewController")]
public sealed class ShareViewController : UIViewController
{
    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var container = OahuScreens.CreateContainer<IShareViewModel>(new ShareViewModel());
        AddChildViewController(container.ViewController);
        View!.AddSubview(container.ViewController.View!);
        container.ViewController.DidMoveToParentViewController(this);
    }
}

/// <summary>The view model behind the screen.</summary>
internal sealed class ShareViewModel : IShareViewModel
{
    public IOahuState<int> Count { get; } = new StateSource<int>(1);
}
