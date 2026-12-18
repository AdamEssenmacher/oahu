using Android.Content;
using Android.Content.PM;
using AdamE.Oahu;
using AndroidX.Activity;

namespace ReferenceApp;

[Activity(Label = "Oahu", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop, Theme = "@style/OahuTheme",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize |
        ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout)]
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "oahu-reference", DataHost = "task", DataPathPrefix = "/")]
public sealed class MainActivity : ComponentActivity
{
    private OahuContainer? _container;
    private Gallery? _gallery;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var mode = Intent?.GetStringExtra("oahu.planner");
        var directory = FilesDir!.AbsolutePath;
        var plannerPath = PlannerStore.PathForLaunch(directory, mode);
        _container = OahuScreens.CreateContainer<IGalleryViewModel>(this, scope => _gallery = new Gallery(new Children(scope), plannerPath));
        if (savedInstanceState is null)
            OpenLink(Intent);
        SetContentView(_container.View);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        OpenLink(intent);
    }

    private void OpenLink(Intent? intent)
    {
        if (intent?.Action == Intent.ActionView && !intent.Flags.HasFlag(Android.Content.ActivityFlags.LaunchedFromHistory))
            _gallery?.OpenLink(intent.DataString);
    }

    protected override void OnDestroy()
    {
        _container?.Dispose();
        _container = null;
        _gallery = null;
        base.OnDestroy();
    }
}

internal sealed class Children(OahuScope scope) : IChildScreens
{
    public OahuMount Mount<T>(T model) where T : class => scope.Add(OahuScreens.Mount<T>(model));
}
