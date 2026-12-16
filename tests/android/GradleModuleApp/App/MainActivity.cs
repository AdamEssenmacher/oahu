using AdamE.Oahu;
using Android.Content;
using AndroidX.Activity;

namespace GradleModuleApp;

/// <summary>
/// The app's activity: the counter's screen, over a count kept in the app's shared preferences. A ComponentActivity, as
/// a container's Compose view needs a view-tree lifecycle and saved-state owner above it.
/// </summary>
[Activity(Label = "Gradle module app", MainLauncher = true)]
public sealed class MainActivity : ComponentActivity
{
    private const string CountKey = "count";

    private OahuContainer? _screen;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var preferences = GetSharedPreferences("counter", FileCreationMode.Private)!;
        // Apply writes in the order of the calls, replaces the value whole and does not throw for a failed write, so
        // the save has ended when it returns.
        var viewModel = new CounterViewModel(preferences.GetInt(CountKey, 0), (value, _) =>
        {
            preferences.Edit()!.PutInt(CountKey, value)!.Apply();
            return Task.CompletedTask;
        });
        _screen = OahuScreens.CreateContainer<ICounterViewModel>(this, viewModel);
        SetContentView(_screen.View);
    }

    protected override void OnDestroy()
    {
        _screen?.Dispose();
        _screen = null;
        base.OnDestroy();
    }
}
