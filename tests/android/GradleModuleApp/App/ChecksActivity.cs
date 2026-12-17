using AdamE.Oahu;
using Android.Content.PM;
using AndroidX.Activity;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using Color = Android.Graphics.Color;

namespace GradleModuleApp;

/// <summary>
/// Checks of the app as it ships, which tests/android/run-smoke.sh starts on an emulator: the counter's screen, shown
/// as <see cref="MainActivity"/> shows it, over a save that the checks end. It logs one line under
/// <see cref="Tag"/>: <see cref="Pass"/>, or a line that starts with FAIL.
/// </summary>
/// <remarks>
/// The checks read the screen as it draws: the bar's length is the count's last digit, blue once the save of its count
/// has ended and grey before. So they see that the host found the generated provider and showed the screen, that the
/// state reached Compose and a tap's call changed it, that the screen's awaitSave returned once the C# save ended and
/// not before, and that the newer count cancelled the token of the older count's save.
/// </remarks>
// The configuration changes are the activity's own, so that none recreates it, before or while the checks run: a new
// instance would call Initialize again and show a second screen.
[Activity(Label = "Gradle module app checks", Name = "com.adamessenmacher.oahu.gradlemoduleapp.ChecksActivity", Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize |
        ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.FontScale | ConfigChanges.UiMode |
        ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.Touchscreen |
        ConfigChanges.Locale | ConfigChanges.LayoutDirection | ConfigChanges.Mcc | ConfigChanges.Mnc |
        ConfigChanges.ColorMode)]
public sealed class ChecksActivity : ComponentActivity
{
    internal const string Tag = "GradleModuleApp";
    internal const string Pass = "PASS the counter's screen ran over its view model";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly Color Saved = Color.Blue, Saving = Color.Gray;

    private readonly List<Exception> _failures = [];
    private readonly List<(int Count, CancellationToken Cancellation, TaskCompletionSource Done)> _saves = [];
    private OahuContainer? _screen;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _ = RunAsync();
    }

    protected override void OnDestroy()
    {
        _screen?.Dispose();
        _screen = null;
        base.OnDestroy();
    }

    private async Task RunAsync()
    {
        try
        {
            OahuScreens.Initialize(new OahuHostOptions { OnFailure = failure => _failures.Add(failure.Exception) });
            await CheckAsync();
            if (_failures.Count > 0)
                throw new InvalidOperationException("The loop reported a failure: " + _failures[0]);
            Log.Info(Tag, Pass);
        }
        catch (Exception failure)
        {
            Log.Info(Tag, "FAIL " + failure.ToString().ReplaceLineEndings(" | "));
        }
    }

    private async Task CheckAsync()
    {
        var viewModel = new CounterViewModel(3, Save);
        _screen = OahuScreens.CreateContainer<ICounterViewModel>(this, viewModel);
        var view = _screen.View;
        SetContentView(view);

        // The count, 3, drawn grey while its save is at work.
        await Until(() => Bar(view, 3, Saving), "The screen did not draw the count 3, grey while it saves.");
        await Until(() => _saves.Count == 1, "The screen did not save 3.");
        var first = _saves.Single();
        if (first.Count != 3)
            throw new InvalidOperationException($"The screen saved {first.Count}, not 3.");
        await Task.Delay(500);
        if (!Bar(view, 3, Saving))
            throw new InvalidOperationException("The bar turned blue before the save of 3 ended: awaitSave returned early.");

        // A tap increments: the screen's call reaches the view model, and the new count reaches the screen. The newer
        // count's effect replaces the one that waits for 3's save, whose coroutine is cancelled, and so its token.
        Tap(view);
        await Until(() => viewModel.Count.Current == 4 && Bar(view, 4, Saving), "The tap did not show the count 4, grey while it saves.");
        await Until(() => first.Cancellation.IsCancellationRequested, "The cancelled wait for 3's save did not cancel its token.");
        await Until(() => _saves.Count == 2, "The screen did not save 4.");
        var second = _saves[1];
        if (second.Count != 4 || second.Cancellation.IsCancellationRequested)
            throw new InvalidOperationException($"The second save was of {second.Count}, or its token is cancelled.");

        // The save of 4 ends, and only then the bar turns blue.
        await Task.Delay(500);
        if (!Bar(view, 4, Saving))
            throw new InvalidOperationException("The bar turned blue before the save of 4 ended: awaitSave returned early.");
        second.Done.SetResult();
        await Until(() => Bar(view, 4, Saved), "The bar did not turn blue once the save of 4 ended.");
        if (_saves.Count != 2)
            throw new InvalidOperationException($"The screen saved {_saves.Count} times, not twice.");
    }

    // The save the view model is given: each call waits until the checks end it, or until its token is cancelled.
    private Task Save(int count, CancellationToken cancellation)
    {
        var done = new TaskCompletionSource();
        cancellation.Register(() => done.TrySetCanceled(cancellation));
        _saves.Add((count, cancellation, done));
        return done.Task;
    }

    // Whether the view draws the bar of the count's last digit in the color, and nothing of either bar color past it.
    private static bool Bar(View view, int count, Color color)
    {
        if (view.Width == 0 || view.Height == 0)
            return false;
        using var bitmap = Bitmap.CreateBitmap(view.Width, view.Height, Bitmap.Config.Argb8888!)!;
        using (var canvas = new Canvas(bitmap))
            view.Draw(canvas);
        int y = view.Height / 2, end = view.Width * (count % 10) / 10;
        var inside = new Color(bitmap.GetPixel(end - view.Width / 20, y));
        var outside = new Color(bitmap.GetPixel(end + view.Width / 20, y));
        return inside.ToArgb() == color.ToArgb() && outside.ToArgb() != Saved.ToArgb() && outside.ToArgb() != Saving.ToArgb();
    }

    // A press and a release at the view's center.
    private static void Tap(View view)
    {
        float x = view.Width / 2f, y = view.Height / 2f;
        var time = SystemClock.UptimeMillis();
        foreach (var action in new[] { MotionEventActions.Down, MotionEventActions.Up })
        {
            using var motion = MotionEvent.Obtain(time, SystemClock.UptimeMillis(), action, x, y, 0)!;
            view.DispatchTouchEvent(motion);
        }
    }

    // Waits on the main thread, in later passes of its looper, until the condition holds.
    private static async Task Until(Func<bool> condition, string failure)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new InvalidOperationException(failure);
            await Task.Delay(50);
        }
    }
}
