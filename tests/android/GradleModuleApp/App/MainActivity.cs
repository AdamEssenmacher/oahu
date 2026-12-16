using System.Globalization;
using AdamE.Oahu;
using AndroidX.Activity;

namespace GradleModuleApp;

/// <summary>
/// The app's activity: the counter's screen, over a count kept in a file of the app's. A ComponentActivity, as a
/// container's Compose view needs a view-tree lifecycle and saved-state owner above it.
/// </summary>
[Activity(Label = "Gradle module app", MainLauncher = true)]
public sealed class MainActivity : ComponentActivity
{
    private OahuContainer? _screen;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var file = Path.Combine(FilesDir!.AbsolutePath, "count");
        var count = File.Exists(file) && int.TryParse(File.ReadAllText(file), CultureInfo.InvariantCulture, out var saved) ? saved : 0;
        var viewModel = new CounterViewModel(
            count, (value, cancellation) => File.WriteAllTextAsync(file, value.ToString(CultureInfo.InvariantCulture), cancellation));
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
