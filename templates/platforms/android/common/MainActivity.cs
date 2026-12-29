using AdamE.Oahu;
using AndroidX.Activity;

namespace @TemplateApp;

[Activity(Label = "TemplateApp", MainLauncher = true, Exported = true, Theme = "@style/OahuTheme")]
public sealed class MainActivity : ComponentActivity
{
    private OahuContainer? _screen;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        _screen = Startup.Create(this);
        SetContentView(_screen.View);
    }

    protected override void OnDestroy()
    {
        _screen?.Dispose();
        _screen = null;
        base.OnDestroy();
    }
}
