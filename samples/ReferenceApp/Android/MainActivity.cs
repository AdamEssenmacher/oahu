using AdamE.Oahu;
using AndroidX.Activity;

namespace ReferenceApp;

[Activity(Label = "Oahu", MainLauncher = true, Theme = "@style/OahuTheme")]
public sealed class MainActivity : ComponentActivity
{
    private OahuContainer? _container;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var gallery = new Gallery();
        _container = OahuScreens.CreateContainer<IGalleryViewModel>(this, gallery, gallery);
        SetContentView(_container.View);
    }

    protected override void OnDestroy()
    {
        _container?.Dispose();
        _container = null;
        base.OnDestroy();
    }
}
